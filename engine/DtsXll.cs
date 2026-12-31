// SPDX-License-Identifier: GPL-3.0-or-later
// Independent implementation of ETSI TS 102 114 V1.5.1, clauses 7.4 and 8.
// One primary channel set, one band, independent PCM residuals. An ExSS sync
// or a decoded Core by itself never establishes lossless playback.
using System.Buffers.Binary;
using System.Numerics;

namespace AETHER.Engine;

public sealed partial class DtsDecoder
{
    internal const uint XllSync = 0x41a29547;
    public int XllDepth { get; private set; }
    public bool XllDecoded => XllDepth != 0;
    uint xllMask;

    internal readonly record struct XllInfo(int Rate, int Channels, int Samples, int Depth, uint Mask);
    readonly record struct Coding(bool Rice, int Exceptions, int Warm, int Width);
    static void CheckXll(bool ok)
    {
        if (!ok) throw new InvalidDataException("DTS-HD XLL: damaged frame.");
    }
    static void Profile(bool ok)
    {
        if (!ok) throw new NotSupportedException("DTS-HD XLL: unsupported coding profile.");
    }

    // Only the first substream, carrying one asset, can be handled without a
    // persistent peak-rate buffer. The extension and asset have separate bounds.
    static ReadOnlySpan<byte> XllBody(ReadOnlySpan<byte> ext, out int channels, out int precision,
                                     out int rateCode, out int samples, out int referenceRate, int indexLength = 0)
    {
        channels = precision = rateCode = samples = referenceRate = 0;
        if (ext.Length < 16 || BinaryPrimitives.ReadUInt32BigEndian(ext) != DtsStream.ExSS) return [];
        Reader bits = new(ext) { Position = 40 };
        if (bits.Take(2) != 0) return [];
        bool large = bits.Take(1) != 0;
        int offset = bits.Take(large ? 12 : 8) + 1;
        int width = large ? 20 : 16;
        int total = bits.Take(width) + 1;
        CheckXll(total == (indexLength == 0 ? ext.Length : indexLength) && offset <= ext.Length - 4);
        if (total - offset < 4 || BinaryPrimitives.ReadUInt32BigEndian(ext[offset..]) != XllSync) return [];
        CheckXll(CrcValid(ext[5..offset]));
        bits.Limit = (offset - 2) * 8;
        Profile(bits.Take(1) == 1); // Static metadata present.
        referenceRate = bits.Take(2) switch { 0 => 32000, 1 => 44100, 2 => 48000, _ => 0 };
        samples = (bits.Take(3) + 1) * 512;
        if (bits.Take(1) != 0) { bits.Take(18); bits.Take(18); }
        Profile(bits.Take(6) == 0 && bits.Take(1) == 1 && bits.Take(8) == 1 && bits.Take(1) == 0);
        int size = bits.Take(width) + 1;
        int origin = bits.Position;
        int limit = origin + (bits.Take(9) + 1) * 8;
        CheckXll(limit <= bits.Limit && size <= total - offset);
        bits.Limit = limit;
        Profile(bits.Take(3) == 0);
        if (bits.Take(1) != 0) bits.Take(4);
        if (bits.Take(1) != 0) bits.Take(24);
        if (bits.Take(1) != 0) { int text = bits.Take(10) + 1; bits.Position += 8 * text; }
        precision = bits.Take(5) + 1;
        rateCode = bits.Take(4);
        channels = bits.Take(8) + 1;
        Profile(channels <= 8 && bits.Take(1) == 1); // One-to-one speaker mapping.
        if (channels > 2) Profile(bits.Take(1) == 0);
        if (channels > 6) Profile(bits.Take(1) == 0);
        if (bits.Take(1) != 0) bits.Take((bits.Take(2) + 1) * 4);
        Profile(bits.Take(3) == 0);
        if (bits.Take(1) != 0) bits.Take(8);
        if (bits.Take(1) != 0) bits.Take(5);
        int mode = bits.Take(2);
        Profile(mode == 1 || (mode == 0 && bits.Take(12) is 0x200 or 0x201));
        int length = bits.Take(width) + 1;
        CheckXll(length <= size);
        Profile(bits.Take(1) == 1);
        bits.Take(4);
        int delayBits = bits.Take(5) + 1;
        Profile(bits.Take(delayBits) == 0 && bits.Take(width) == 0);
        bits.Take(3); // Stream identifier, no state crosses frame boundaries here.
        return indexLength == 0 ? ext.Slice(offset, length) : ext[offset..];
    }

    // The raw-stream index only needs the ExSS descriptor. Limit the amount
    // read for each sample to the header plus the first word of the asset.
    internal static XllInfo XllFormat(ReadOnlySpan<byte> prefix, int frameSize)
    {
        var body = XllBody(prefix,out int channels,out int depth,out int index,out int ticks,out int clock,frameSize);
        int rate = XllRate(index);
        Profile(!body.IsEmpty && rate != 0 && clock != 0);
        CheckXll((ticks * rate) % clock == 0);
        return new(rate,channels,ticks * rate / clock,depth,0);
    }

    static int XllRate(int index) => index switch { 2=>32000,6=>44100,7=>88200,12=>48000,13=>96000,_=>0 };
    static int Fold(uint v) => (int)(v >> 1) ^ -(int)(v & 1);
    static int Scalar(ref Reader bits, bool rice, int width)
    {
        uint code = 0;
        if (rice)
        {
            while (bits.Take(1) == 0) CheckXll(++code <= 65535);
            CheckXll(width < 32 && code <= (uint.MaxValue >> width));
        }
        if (width > 0) code = (code << width) | (uint)bits.Take(width);
        return Fold(code);
    }
    static int ReadWidth(ref Reader bits, int count, bool rice)
    {
        int width = bits.Take(count);
        return width == 0 || rice ? width : width + 1;
    }

    static void Segment(ReadOnlySpan<byte> data, Span<int> pcm, int channels, int count, bool first,
                        int width, ReadOnlySpan<int> orders, Span<Coding> coding, ref bool common)
    {
        Reader stream = new(data);
        if (first || stream.Take(1) == 0)
        {
            common = stream.Take(1) == 1;
            int sets = common ? 1 : channels;
            for (int c = 0; c < sets; c++)
            {
                bool rice = stream.Take(1) == 1;
                int exceptions = rice && !common && stream.Take(1) != 0 ? stream.Take(width) + 1 : 0;
                coding[c] = new Coding(rice, exceptions, 0, 0);
            }
            for (int c = 0; c < sets; c++)
            {
                bool rice = coding[c].Rice;
                int warm = first ? ReadWidth(ref stream,width,rice) : 0;
                coding[c] = coding[c] with { Warm = warm, Width = ReadWidth(ref stream,width,rice) };
            }
        }
        Span<byte> exceptionsAt = stackalloc byte[512];
        for (int c = 0; c < channels; c++)
        {
            var code = coding[common ? 0 : c];
            int leading = first ? orders[common ? channels : c] : 0;
            CheckXll(leading <= count);
            for (int i = 0; i < leading; i++)
                pcm[i * channels + c] = Scalar(ref stream,code.Rice,code.Warm);
            if (code.Exceptions > 0)
            {
                exceptionsAt[..count].Clear();
                int location = BitOperations.Log2((uint)count);
                int tally = location > 0 ? stream.Take(location) : 0;
                CheckXll(tally <= count - leading);
                for (int n = 0; n < tally; n++)
                {
                    int i = stream.Take(location) + leading;
                    CheckXll(i < count && exceptionsAt[i] == 0);
                    exceptionsAt[i] = 1;
                }
            }
            for (int i = leading; i < count; i++)
            {
                bool literal = code.Exceptions > 0 && exceptionsAt[i] != 0;
                pcm[i * channels + c] = Scalar(ref stream,!literal && code.Rice,literal ? code.Exceptions : code.Width);
            }
        }
        int padding = stream.Limit - stream.Position;
        CheckXll(padding <= 7 && (padding == 0 || stream.Take(padding) == 0));
    }

    // Build the predictor on the stack. For nonzero LAR indices the bin
    // midpoint gives the quantized coefficient in Q16. No copied lookup table.
    internal static int Reflection(int index)
    {
        if (index == 0) return 0;
        CheckXll(Math.Abs(index) < 128);
        return (int)Math.Round(65536 * Math.Tanh((index + Math.Sign(index) * .5) / 32));
    }
    static void Predictor(ref Reader bits, scoped Span<int> taps)
    {
        Span<int> backup = stackalloc int[15];
        for (int i = 0; i < taps.Length; i++)
        {
            int value = Reflection(Fold((uint)bits.Take(8)));
            taps[..i].CopyTo(backup);
            for (int j = 0; j < i; j++)
                taps[j] += (int)(((long)value * backup[i-j-1] + 32768) >> 16);
            taps[i] = value;
        }
    }

    static void Reconstruct(Span<int> pcm, int channels, int depth, ReadOnlySpan<int> orders,
                             ReadOnlySpan<int> fixedOrders, ReadOnlySpan<int> taps,
                             ReadOnlySpan<int> decorrelation, ReadOnlySpan<int> routes)
    {
        for (int c = 0; c < channels; c++)
        {
            for (int d = 0; d < fixedOrders[c]; d++)
                for (int i = c + channels; i < pcm.Length; i += channels)
                    pcm[i] = checked(pcm[i] + pcm[i-channels]);
            int order = orders[c];
            if (order == 0) continue;
            for (int i = c + order * channels; i < pcm.Length; i += channels)
            {
                long prediction = 32768;
                for (int j = 0; j < order; j++)
                    prediction += (long)taps[c * 15 + j] * pcm[i-(j+1)*channels];
                pcm[i] = checked(pcm[i] - (int)Math.Clamp(prediction >> 16,-8388608,8388607));
            }
        }
        Span<int> sample = stackalloc int[8];
        int top = 1 << (depth-1);
        for (int i = 0; i < pcm.Length; i += channels)
        {
            for (int c = 0; c < channels; c++)
            {
                long value = pcm[i+c];
                if ((c & 1) != 0)
                    value += ((long)decorrelation[c/2] * pcm[i+c-1] + 4) >> 3;
                CheckXll(value >= -top && value < top);
                sample[routes[c]] = (int)value << (32-depth);
            }
            sample[..channels].CopyTo(pcm[i..]);
        }
    }

    static int[] Lossless(ReadOnlySpan<byte> ext, out XllInfo details)
    {
        details = default;
        var body = XllBody(ext,out int channels,out int depth,out int rateIndex,out int ticks,out int clockRate);
        if (body.IsEmpty) return [];
        Reader common = new(body) { Position = 32 };
        Profile(common.Take(4) == 0);
        int start = common.Take(8) + 1;
        CheckXll(start >= 12 && start <= body.Length && CrcValid(body[4..start]));
        common.Limit = (start - 2) * 8;
        int nBits = common.Take(5) + 1;
        CheckXll(common.Take(nBits) == body.Length - 1);
        Profile(common.Take(4) == 0); // Multiple sets require undoing hierarchical mixing.
        int segments = 1 << common.Take(4);
        int count = 1 << common.Take(4);
        int slot = common.Take(5) + 1;
        int crc = common.Take(2);
        bool split = common.Take(1) != 0;
        int maskBits = common.Take(5) + 1;
        int fixedWidth = split ? common.Take(4) : 0;
        int rate = XllRate(rateIndex);
        Profile(rate != 0 && segments <= 128 && count <= (rate > 48000 ? 512 : 256));
        CheckXll(clockRate != 0 && segments * count * clockRate == ticks * rate);
        var sub = body[start..];
        Reader section = new(sub);
        int header = section.Take(10) + 1;
        CheckXll(header >= 8 && header <= sub.Length && CrcValid(sub[..header]));
        section.Limit = (header-2)*8;
        CheckXll(section.Take(4) == channels-1);
        Profile(section.Take(channels) == (1 << channels) - 1); // No subtraction of a lossy core.
        CheckXll(section.Take(5) + 1 == depth);
        Profile(depth is 16 or 24 && section.Take(5) + 1 == depth && section.Take(4) == rateIndex);
        Profile(section.Take(4) == 0 && section.Take(2) == 2); // Primary, no replacement or embedded downmix.
        section.Take(1); // No other sets in this presentation.
        Profile(section.Take(1) == 1);
        int speakers = section.Take(maskBits);
        // Input speaker order C,L,R,Ls,Rs,LFE,Cs,Lsr,Rsr. Output in ascending WAVE order.
        ReadOnlySpan<uint> waveBits = [4,1,2,512,1024,8,256,16,32];
        Profile((uint)speakers <= 511 && BitOperations.PopCount((uint)speakers) == channels);
        uint mask = 0;
        Span<uint> order = stackalloc uint[8];
        for (int c = 0; c < channels; c++, speakers &= speakers-1)
            mask |= order[c] = waveBits[BitOperations.TrailingZeroCount((uint)speakers)];
        Span<int> routes = stackalloc int[8], pairs = stackalloc int[4];
        bool shuffled = section.Take(1) != 0;
        int routeBits = BitOperations.Log2((uint)(channels-1)) + 1;
        int seen = 0;
        for (int c = 0; c < channels; c++)
        {
            int channel = shuffled && channels > 1 ? section.Take(routeBits) : c;
            CheckXll(channel < channels && (seen & (1 << channel)) == 0);
            seen |= 1 << channel;
            routes[c] = BitOperations.PopCount(mask & (order[channel]-1));
        }
        for (int p = 0; p < channels/2; p++)
            pairs[p] = shuffled && section.Take(1) == 1 ? Fold((uint)section.Take(7)) : 0;
        Span<int> orders = stackalloc int[9], fixedOrders = stackalloc int[8], taps = stackalloc int[8*15];
        orders[channels] = 0;
        for (int c = 0; c < channels; c++)
        {
            orders[c] = section.Take(4);
            orders[channels] = Math.Max(orders[channels],orders[c]);
        }
        for (int c = 0; c < channels; c++) fixedOrders[c] = orders[c] == 0 ? section.Take(2) : 0;
        for (int c = 0; c < channels; c++) Predictor(ref section,taps.Slice(c*15,orders[c]));
        int lowSize = 0;
        Span<int> lowWidth = stackalloc int[8];
        if (split)
        {
            lowSize = section.Take(slot);
            int perSample = 0;
            for (int c = 0; c < channels; c++)
            {
                int n = section.Take(4);
                Profile(n < depth && (fixedWidth == 0 || n == fixedWidth));
                lowWidth[c] = n;
                perSample += n;
            }
            // Only masters with all lower bits present are lossless.
            for (int c = 0; c < channels; c++) Profile(section.Take(4) == 0);
            CheckXll(lowSize > 0 && lowSize == (perSample * count + 7) / 8 + (crc > 1 ? 2 : 0));
        }
        var index = sub[header..];
        int navSize = (slot * segments + 7)/8 + 2;
        CheckXll(navSize <= index.Length && CrcValid(index[..navSize]));
        Reader navigation = new(index[..navSize]);
        var data = index[navSize..];
        int[] pcm = new int[channels * count * segments];
        Span<Coding> coding = stackalloc Coding[8];
        bool shared = false;
        for (int n = 0; n < segments; n++)
        {
            int size = navigation.Take(slot) + 1;
            CheckXll(size > 0 && size <= data.Length);
            CheckXll(size > lowSize);
            var part = data[..(size-lowSize)];
            data = data[size..];
            if (crc != 0)
            {
                CheckXll(part.Length >= 3 && CrcValid(part));
                part = part[..^2];
            }
            Segment(part,pcm.AsSpan(n*count*channels,count*channels),channels,count,n == 0,
                    depth > 16 ? 5 : 4,orders,coding,ref shared);
        }
        CheckXll(data.Length <= 3 && !data.ContainsAnyExcept((byte)0));
        Reconstruct(pcm,channels,depth,orders,fixedOrders,taps,pairs,routes);
        if (split)
        {
            // The low plane refers to the original channel order, after both
            // prediction and inverse channel decorrelation. Revisit only NAVI
            // to avoid a second full-frame sample buffer.
            navigation.Position = 0;
            data = index[navSize..];
            for (int n = 0; n < segments; n++)
            {
                int size = navigation.Take(slot) + 1;
                var part = data.Slice(size-lowSize,lowSize);
                data = data[size..];
                if (crc > 1)
                {
                    CheckXll(CrcValid(part));
                    part = part[..^2];
                }
                Reader low = new(part);
                for (int c = 0; c < channels; c++)
                {
                    int width = lowWidth[c];
                    if (width == 0) continue;
                    int dst = BitOperations.PopCount(mask & (order[c]-1));
                    for (int j = 0; j < count; j++)
                    {
                        int p = (n*count+j)*channels+dst;
                        long value = ((long)pcm[p] << width) + ((long)low.Take(width) << (32-depth));
                        pcm[p] = checked((int)value);
                    }
                }
            }
        }
        details = new(rate,channels,segments * count,depth,mask);
        return pcm;
    }
}
