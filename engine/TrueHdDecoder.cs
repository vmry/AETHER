// SPDX-License-Identifier: GPL-3.0-or-later
using System.Buffers.Binary;
namespace AETHER.Engine;

/// <summary>
/// Channel-based TrueHD (MLP FBA). One state per track, discard on seek.
/// Decode accepts complete access units and returns interleaved full-scale signed PCM.
/// Bits 7..0 are zero because TrueHD has up to 24 meaningful bits.
/// Transport syntax and error checks: Dolby TrueHD high-level bitstream description,
/// sections 3 and 4 (2018). Residual/predictor path implemented independently.
/// </summary>
public sealed class TrueHdDecoder : IDisposable
{
    const int MaxChannels = 8, MaxFrames = 160;
    const uint Sync = 0xf8726fba;
    readonly Segment[] streams = [new(), new(), new()];
    readonly int[] pcm = new int[MaxFrames * MaxChannels];
    int streamCount, frames;
    bool ready, disposed;
    public int Channels { get; private set; }
    public int SampleRate { get; private set; }
    public uint ChannelMask { get; private set; }
    // Bit 7 announces a separate extended presentation. It does not certify
    // object metadata, and this renderer only selects channel substreams 0..2.
    public bool ExtendedPresentation { get; private set; }
    public int Substreams => streamCount;
    public int SelectedStreams => presentation;
    readonly int[] waveOrder = new int[MaxChannels];
    bool reorder;
    int presentation;

    // Dolby TrueHD high-level bitstream description, tables 7, 10, 11 and 15.
    // TrueHD places surrounds before rear speakers. WAVE uses ascending mask bits.
    // A height/width position with no direct WAVE counterpart is not a side channel.
    void MapSpeakers(ReadOnlySpan<byte> header, int count)
    {
        int assignment = Word(header[10..]) & 0x1fff;
        bool alternate = (Word(header[14..]) & 0x800) != 0;
        ReadOnlySpan<uint> groups = [3,4,8,0x600,0x5000,0xc0,0x30,0x100,0x800,0,0,0x2000,0];
        if (alternate && (assignment & ~15) != 0)
            throw new NotSupportedException("TrueHD: alternate height layout.");
        Span<uint> order = stackalloc uint[MaxChannels];
        int channels = 0;
        uint mask = 0;
        for (int i = 0; i < groups.Length; i++)
        {
            if ((assignment & (1 << i)) == 0) continue;
            uint group = groups[i];
            if (group == 0) throw new NotSupportedException("TrueHD: no WAVE speaker mapping.");
            mask |= group;
            while (group != 0)
            {
                Require(channels < MaxChannels);
                uint bit = group & (~group + 1);
                order[channels++] = bit;
                group -= bit;
            }
        }
        Require(count == channels);
        ChannelMask = mask;
        reorder = false;
        for (int i = 0; i < channels; i++)
        {
            waveOrder[i] = System.Numerics.BitOperations.PopCount(mask & (order[i] - 1));
            reorder |= waveOrder[i] != i;
        }
    }

    void ToWaveOrder(int count)
    {
        Span<int> sample = stackalloc int[MaxChannels];
        for (int i = 0; i < count; i += Channels)
        {
            for (int c = 0; c < Channels; c++) sample[waveOrder[c]] = pcm[i+c];
            sample[..Channels].CopyTo(pcm.AsSpan(i));
        }
    }

    public void Dispose()
    {
        ready = false;
        disposed = true;
    }

    public int[] Decode(byte[] packet)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(packet);
        ReadOnlySpan<byte> remaining = packet;
        List<int>? grouped = null;
        int packetRate = 0, packetChannels = 0, units = 0;
        uint packetMask = 0;
        try
        {
            while (!remaining.IsEmpty)
            {
                Require(++units <= 16384 && remaining.Length >= 4);
                int bytes = (Word(remaining) & 4095) * 2;
                Require(bytes >= 8 && bytes <= remaining.Length);
                var unit = remaining[..bytes];
                remaining = remaining[bytes..];
                bool major = BinaryPrimitives.ReadUInt32BigEndian(unit[4..]) == Sync;
                if (!major && !ready) continue;
                int count = ReadAccessUnit(unit, major);
                if (packetRate != 0) Require(packetRate == SampleRate && packetChannels == Channels && packetMask == ChannelMask);
                packetMask = ChannelMask;
                packetRate = SampleRate;
                packetChannels = Channels;
                if (grouped is null && remaining.IsEmpty) return pcm.AsSpan(0, count).ToArray();
                grouped ??= new List<int>(count * 2);
                Require(grouped.Count + count <= 2 * 1024 * 1024);
                grouped.AddRange(pcm.AsSpan(0, count));
            }
            return grouped?.ToArray() ?? [];
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            // A partially updated predictor must never leak across a discontinuity.
            ready = false;
            throw;
        }
    }

    int ReadAccessUnit(ReadOnlySpan<byte> unit, bool major)
    {
        int pos = 4;
        if (major)
        {
            ready = false;
            Require(unit.Length >= 32 && Word(unit[12..]) == 0xb752);
            pos = 32 + ((unit[29] & 1) == 0 ? 0 : 2 * (1 + (unit[30] >> 4)));
            Require(unit.Length >= pos);
            var header = unit[4..(pos - 2)];
            Require(Check(header, 0, header.Length * 8, 0x1002d, 16) == Word(unit[(pos - 2)..]));
            int rateCode = unit[8] >> 4;
            int exponent = rateCode & 7;
            Require(exponent <= 2);
            SampleRate = ((rateCode & 8) == 0 ? 48000 : 44100) << exponent;
            frames = 40 << exponent;
            streamCount = unit[20] >> 4;
            Require(streamCount is >= 1 and <= 4);
            ExtendedPresentation = (unit[21] & 128) != 0;
            presentation = (unit[21] >> 4) & 7;
            Require(presentation > 0 && presentation < (1 << streamCount));
        }

        Span<int> entries = stackalloc int[4];
        int parity = unit[0] ^ unit[1] ^ unit[2] ^ unit[3];
        for (int i = 0; i < streamCount; i++)
        {
            Require(pos + 2 <= unit.Length);
            int entry = entries[i] = Word(unit[pos..]);
            int end = pos + ((entry & 0x8000) == 0 ? 2 : 4);
            Require(end <= unit.Length);
            while (pos < end) parity ^= unit[pos++];
        }
        Require(((parity ^ (parity >> 4)) & 15) == 15);

        // A 4th substream may hold extensions. Never feed object metadata into the
        // channel decoder. Only the channel presentation is exposed to the renderer.
        int last = System.Numerics.BitOperations.Log2((uint)presentation);
        int offset = pos, activeChannels = 0, trim = 0;
        for (int i = 0; i < streamCount; i++)
        {
            int entry = entries[i];
            int stop = pos + (entry & 4095) * 2;
            Require(stop >= offset && stop <= unit.Length);
            var payload = unit[offset..stop];
            offset = stop;
            if ((entry & 0x2000) != 0)
            {
                Require(payload.Length >= 2);
                byte xor = 0xa9, crc = 0xa2;
                foreach (byte value in payload[..^2])
                {
                    xor ^= value;
                    crc = (byte)(Crc8[crc] ^ value);
                }
                Require(payload[^2] == xor && payload[^1] == crc);
                payload = payload[..^2];
            }
            if ((presentation & (1 << i)) == 0) continue;
            bool restart = (entry & 0x4000) == 0;
            Require(!major || restart);
            var stream = streams[i];
            int tail = stream.Decode(payload, restart, activeChannels, frames, pcm, i == last);
            if (activeChannels > 0) Require(tail == trim);
            trim = tail;
            activeChannels = stream.Last + 1;
        }
        var final = streams[last];
        Require(activeChannels == final.Outputs && trim <= frames);
        if (!major) Require(activeChannels == Channels);
        Channels = activeChannels;
        if (major) MapSpeakers(unit, Channels);
        ready = true;
        int count = Channels * (frames - trim);
        if (reorder) ToWaveOrder(count);
        return count;
    }

    sealed class Segment
    {
        readonly Channel[] channels = Enumerable.Range(0, MaxChannels).Select(_ => new Channel()).ToArray();
        readonly int[] order = new int[MaxChannels], shifts = new int[MaxChannels];
        readonly Matrix[] matrices = Enumerable.Range(0, 15).Select(_ => new Matrix()).ToArray();
        int first, flags, length, matrixCount;
        public int Last { get; private set; }
        public int Outputs { get; private set; }

        public int Decode(ReadOnlySpan<byte> data, bool restart, int begin, int frames, int[] pcm, bool terminal)
        {
            var bits = new Bits(data);
            int start = 0;
            do
            {
                bool header = bits.Flag();
                bool reset = header && bits.Flag();
                Require(reset == (restart && start == 0));
                if (reset) ReadRestart(ref bits, data);
                Require(first == begin);
                if (header) ReadParameters(ref bits);
                Require(length > 0 && start + length <= frames);
                for (int i = start; i < start + length; i++)
                {
                    for (int m = 0; m < matrixCount; m++) matrices[m].ReadBypass(ref bits, i);
                    for (int c = first; c <= Last; c++)
                        pcm[i * MaxChannels + c] = channels[c].Reconstruct(ref bits);
                }
                // The next block can update matrix coefficients, quantizers and shifts.
                // Finish this block before accepting its successor's side information.
                if (terminal)
                {
                    Require(Last + 1 == Outputs);
                    Export(pcm, start, start + length);
                }
                start += length;
            }
            while (!bits.Flag());
            Require(start == frames && bits.Read((-bits.Position) & 15) == 0);
            if (bits.Position == data.Length * 8) return 0;
            Require(bits.Position + 32 == data.Length * 8 && bits.Read(18) == 0x348d3);
            if (bits.Flag()) return bits.Read(13);
            Require(bits.Read(13) == 0x1234);
            return 0;
        }

        void ReadRestart(ref Bits bits, ReadOnlySpan<byte> data)
        {
            int sync = bits.Read(14);
            // 0x31EB permits eight speaker channels with no matrix noise inputs.
            // Matrix.Read rejects any request to synthesize noise channels.
            if (sync is not (0x31ea or 0x31eb)) throw new NotSupportedException("TrueHD restart type");
            bits.Read(16); // output timing
            first = bits.Read(4);
            Last = bits.Read(4);
            Outputs = bits.Read(4) + 1;
            Require(first <= Last && Last < MaxChannels && Outputs <= MaxChannels);
            bits.Read(4); bits.Read(23); bits.Read(19); // dither, declared maxima
            if (bits.Flag()) throw new NotSupportedException("TrueHD protected block");
            bits.Read(24); // rolling lossless check and reserved
            int seen = 0;
            for (int c = 0; c < Outputs; c++)
            {
                int target = order[c] = bits.Read(6);
                Require(target < Outputs && (seen & (1 << target)) == 0);
                seen |= 1 << target;
            }
            int expected = Check(data, 2, bits.Position, 0x11d, 8);
            Require(expected == bits.Read(8));
            matrixCount = 0;
            flags = 255;
            length = 8;
            Array.Clear(shifts);
            foreach (var channel in channels) channel.Reset();
        }

        void ReadParameters(ref Bits bits)
        {
            if ((flags & 128) != 0 && bits.Flag()) flags = bits.Read(8);
            if ((flags & 64) != 0 && bits.Flag()) length = bits.Read(9);
            if ((flags & 32) != 0 && bits.Flag())
            {
                matrixCount = bits.Read(4);
                for (int i = 0; i < matrixCount; i++) matrices[i].Read(ref bits, Outputs);
            }
            if ((flags & 16) != 0 && bits.Flag())
                for (int c = 0; c < Outputs; c++) shifts[c] = bits.Signed(4);
            if ((flags & 8) != 0 && bits.Flag())
                for (int c = 0; c <= Last; c++) channels[c].Quantization = bits.Read(4);
            for (int c = first; c <= Last; c++)
                if (bits.Flag()) channels[c].Read(ref bits, flags);
        }

        void Export(int[] pcm, int start, int end)
        {
            Span<int> sample = stackalloc int[MaxChannels];
            for (int i = start; i < end; i++)
            {
                var decoded = pcm.AsSpan(i * MaxChannels, Outputs);
                for (int m = 0; m < matrixCount; m++)
                {
                    var matrix = matrices[m];
                    matrix.Apply(decoded, i, channels[matrix.Target].Quantization);
                }
                for (int c = 0; c < Outputs; c++)
                {
                    int shift = shifts[c], value = pcm[i * MaxChannels + c];
                    sample[order[c]] = (shift < 0 ? value >> -shift : value << shift) << 8;
                }
                sample[..Outputs].CopyTo(pcm.AsSpan(i * Outputs));
            }
        }
    }

    // Each primitive changes exactly one element of the vector. Apply in order,
    // keeping the unmatrixed predictors independent from the final presentation.
    sealed class Matrix
    {
        readonly int[] weights = new int[MaxChannels];
        readonly byte[] low = new byte[MaxFrames];
        int precision;
        bool bypass;
        public int Target { get; private set; }

        public void Read(ref Bits bits, int outputs)
        {
            Target = bits.Read(4);
            precision = bits.Read(4);
            Require(Target < outputs && precision <= 14);
            bypass = bits.Flag();
            for (int c = 0; c < outputs; c++)
                weights[c] = bits.Flag() ? bits.Signed(precision + 2) : 0;
            if (bits.Read(2) != 0) throw new NotSupportedException("TrueHD dither channels");
        }

        public void ReadBypass(ref Bits bits, int i) => low[i] = (byte)(bypass ? bits.Read(1) : 0);

        public void Apply(Span<int> decoded, int i, int quantization)
        {
            long sum = 0;
            for (int c = 0; c < decoded.Length; c++) sum += (long)weights[c] * decoded[c];
            decoded[Target] = ((int)(sum >> precision) & (-1 << quantization)) + low[i];
        }
    }

    sealed class Channel
    {
        readonly int[] history = new int[8], taps = new int[8];
        // FIR works on reconstructed samples, IIR on the previous full precision
        // prediction errors. The two histories have different restart semantics.
        readonly int[] errors = new int[8], feedback = new int[4];
        int cursor, order, scale, iirOrder, iirScale, offset, book, width;
        public int Quantization;
        public void Reset()
        {
            Array.Clear(history);
            Array.Clear(errors);
            cursor = order = scale = iirOrder = iirScale = offset = book = Quantization = 0;
            width = 24;
        }

        public void Read(ref Bits bits, int flags)
        {
            if ((flags & 4) != 0 && bits.Flag())
            {
                order = bits.Read(4);
                Require(order <= taps.Length);
                if (order != 0)
                {
                    scale = bits.Read(4);
                    int precision = bits.Read(5), shift = bits.Read(3);
                    Require(precision is > 0 and <= 16 && precision + shift <= 16);
                    for (int i = 0; i < order; i++) taps[i] = bits.Signed(precision) << shift;
                    Require(!bits.Flag());
                }
            }
            if ((flags & 2) != 0 && bits.Flag())
            {
                iirOrder = bits.Read(4);
                Require(iirOrder <= feedback.Length);
                if (iirOrder > 0)
                {
                    iirScale = bits.Read(4);
                    int precision = bits.Read(5), shift = bits.Read(3);
                    Require(precision is > 0 and <= 16 && precision + shift <= 16);
                    for (int i = 0; i < iirOrder; i++) feedback[i] = bits.Signed(precision) << shift;
                    if (bits.Flag())
                    {
                        int width = bits.Read(4), power = bits.Read(4);
                        Require(width > 0 && width + power <= 24);
                        for (int i = 0; i < iirOrder; i++)
                            errors[(cursor + i) & 7] = bits.Signed(width) << power;
                    }
                }
            }
            Require(order + iirOrder <= 8 && (order == 0 || iirOrder == 0 || scale == iirScale));
            if ((flags & 1) != 0 && bits.Flag()) offset = bits.Signed(15);
            book = bits.Read(2);
            width = bits.Read(5);
            Require(width <= 24);
        }

        public int Reconstruct(ref Bits bits)
        {
            int raw = width - Quantization;
            Require(raw >= 0);
            int prefix = 0;
            if (book != 0)
            {
                // Three symmetric variable-length codes. The central interval
                // has 4, 2 or 1 values. Tails encode sign followed by unary distance.
                if (bits.Flag())
                {
                    int n = 3 - book;
                    prefix = bits.Read(n) - ((1 << n) / 2);
                }
                else
                {
                    bool positive = bits.Flag();
                    int distance = 1;
                    while (!bits.Flag()) Require(++distance <= 7);
                    prefix = positive ? distance + (book == 1 ? 1 : 0) : -distance - (3 - book);
                }
            }
            int center = book is 0 or 3 ? (1 << raw) / 2 : 0;
            int residual = ((prefix << raw) + bits.Read(raw) - center + offset) << Quantization;
            long estimate = 0;
            for (int k = 0; k < order; k++)
                estimate += (long)taps[k] * history[(cursor + k) & 7];
            for (int k = 0; k < iirOrder; k++)
                estimate += (long)feedback[k] * errors[(cursor + k) & 7];
            int prediction = (int)(estimate >> (order == 0 ? iirScale : scale));
            int value = (prediction & (-1 << Quantization)) + residual;
            cursor = (cursor - 1) & 7;
            errors[cursor] = value - prediction;
            history[cursor] = value;
            return value;
        }
    }

    ref struct Bits(ReadOnlySpan<byte> input)
    {
        readonly ReadOnlySpan<byte> data = input;
        public int Position { get; private set; }
        public bool Flag() => Read(1) != 0;
        public int Signed(int count) => (Read(count) << (32 - count)) >> (32 - count);
        public int Read(int count)
        {
            Require(count >= 0 && Position + count <= data.Length * 8);
            int value = 0;
            while (count != 0)
            {
                int left = 8 - (Position & 7);
                int take = Math.Min(left, count);
                value = (value << take) | (((1 << take) - 1) & (data[Position >> 3] >> (left - take)));
                Position += take;
                count -= take;
            }
            return value;
        }
    }

    static int Word(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt16BigEndian(data);
    static void Require(bool good)
    {
        if (!good) throw new InvalidDataException("Malformed TrueHD access unit.");
    }

    static int Check(ReadOnlySpan<byte> data, int first, int end, int polynomial, int width, int state = 0)
    {
        for (int i = first; i < end; i++)
        {
            state = (state << 1) | ((data[i >> 3] >> (7 - (i & 7))) & 1);
            if ((state >> width) != 0) state ^= polynomial;
        }
        return state;
    }

    static readonly byte[] Crc8 = Enumerable.Range(0, 256)
        .Select(a => (byte)Check([0], 0, 8, 0x163, 8, a)).ToArray();
}
