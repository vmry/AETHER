// AETHER DTS Coherent Acoustics core – ETSI TS 102 114 V1.5.1, clauses 5, C.2, D.
// One decoder per timeline. Accept complete groups of access units.
// One-channel-set XBR and independent XLL are separate. Unsupported extensions can play as Core.
using System;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace AETHER.Engine;

public sealed partial class DtsDecoder : IDisposable
{
    private static readonly int[] Rates = [0,8000,16000,32000,0,0,11025,22050,44100,0,0,12000,24000,48000,0,0];
    private static readonly int[] Speakers = [1,2,2,2,2,3,3,4,4,5];
    private static readonly int[] PrefixBase = [0,0,5,8,11,19,22,29,36,43,55];
    private static readonly int[] PrefixCount = [0,1,3,3,3,3,7,7,7,7,7];
    private static readonly int[] Radix = [0,3,5,7,9,13,17,25];
    private static readonly int[] PackedWidth = [0,7,10,12,13,15,17,19];
    private static readonly double[] Adjustment = [1,1.125,1.25,1.4375];
    private const int BandCount = 32;
    private const int GroupSize = 8;
    private const double Q22 = 1.0 / (1 << 22);
    // Map the normalized synthesis bank to signed 32-bit full scale.
    private static readonly double MainGain = 32768.0 * Math.Sqrt(2);
    private const double BassGain = 256.0;

    private sealed class Channel
    {
        public int Bands, Direct, Joint, JointCodec, Transient, ScaleCodec, AllocationCodec, Destination;
        public readonly int[] Book = new int[11];
        public readonly double[] Adjust = new double[11];
        public readonly int[] Bits = new int[BandCount];
        public readonly int[] Split = new int[BandCount];
        public readonly double[] Gain1 = new double[BandCount], Gain2 = new double[BandCount];
        public readonly double[] Samples = new double[GroupSize * BandCount];
        public readonly double[] History = new double[512];
        public int Cursor;
    }

    private ref struct Reader(ReadOnlySpan<byte> buffer)
    {
        private readonly ReadOnlySpan<byte> _buffer = buffer;
        public int Position;
        public int Limit = buffer.Length * 8;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Take(int width)
        {
            if ((uint)width > 32 || Position + width > Limit) throw new InvalidDataException("DTS: short frame.");
            if (width == 0) return 0;
            int remaining = 8 - (Position & 7);
            int index = Position >> 3;
            Position += width;
            if (width <= remaining) return (_buffer[index] >> (remaining - width)) & ((1 << width) - 1);
            int value = _buffer[index] & ((1 << remaining) - 1);
            while ((width -= remaining) > 8)
            {
                value = (value << 8) | _buffer[++index];
                remaining = 8;
            }
            return (value << width) | (_buffer[index + 1] >> (8 - width));
        }

        public int Signed(int width) => (Take(width) << (32 - width)) >> (32 - width);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Symbol(int tree)
        {
            short[] nodes = Trees[tree];
            int i = 0;
            do i = nodes[i + Take(1)]; while (i > 0);
            return i + 128;
        }

        public int Parameter(int codec) => codec < 5 ? Symbol(50 + codec) : Take(codec + 1);
        public int Scale(int codec, ref int previous)
        {
            int value = Parameter(codec);
            previous = codec < 5 ? previous + value : value;
            int index = codec == 6 ? previous : previous * 2;
            if ((uint)index >= Levels.Length) throw new InvalidDataException("DTS: scale factor.");
            return Levels[index];
        }
    }

    private readonly Channel[] _channels = [new(), new(), new(), new(), new()];
    private readonly double[] _bass = new double[8];
    private int _mode = -1, _lfe, _bassIndex;
    private bool _disposed;

    public int Channels { get; private set; }
    public int SampleRate { get; private set; }

    /// <summary>WAVEFORMATEXTENSIBLE speaker bits, emitted in ascending bit order.</summary>
    public uint ChannelMask => XllDecoded ? xllMask : (_mode switch
    {
        0 => 0x004u,             // FC
        1 or 2 or 3 or 4 => 3u, // FL, FR
        5 => 0x007u,             // FL, FR, FC
        6 => 0x103u,             // FL, FR, BC
        7 => 0x107u,             // FL, FR, FC, BC
        8 => 0x603u,             // FL, FR, SL, SR
        9 => 0x607u,             // FL, FR, FC, SL, SR
        _ => 0u
    }) | (_mode >= 0 && _lfe != 0 ? 8u : 0u);

    public int[] Decode(byte[] packet)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(packet);
        if (packet.Length == 0) return [];
        ReadOnlySpan<byte> remaining = packet;
        List<int>? grouped = null;
        int extension = -1;
        uint mask = 0;
        int rate = 0;
        try
        {
            while (!remaining.IsEmpty)
            {
                if (remaining.Length < 4) throw new InvalidDataException("DTS: short packet.");
                uint sync = BinaryPrimitives.ReadUInt32BigEndian(remaining);
                int bytes;
                int[]? samples = null;
                if (sync == DtsStream.ExSS)
                {
                    bool standalone = mask == 0 || (XllDecoded && remaining.Length >= 6 && (remaining[5] >> 6) == 0);
                    if (standalone) extension = -1;
                    bytes = DtsStream.ExtensionSize(remaining,ref extension);
                    if (bytes > remaining.Length) throw new InvalidDataException("DTS: short extension.");
                    if (standalone)
                    {
                        samples = TryIndependent(remaining[..bytes], null);
                        if (samples == null)
                        {
                            if (mask == 0) return [];
                            throw new NotSupportedException("DTS: mixed XLL formats.");
                        }
                    }
                }
                else
                {
                    extension = -1;
                    var frame = DtsStream.Parse(remaining);
                    bytes = frame.Bytes;
                    if (bytes > remaining.Length) throw new InvalidDataException("DTS: truncated core.");
                    ReadOnlySpan<byte> core = remaining[..bytes];
                    if (sync != 0x7ffe8001)
                    {
                        bool packed = sync != 0xfe7f0180;
                        byte[] unpacked = new byte[packed ? bytes * 7 / 8 : bytes];
                        DtsStream.Unpack(core, unpacked, packed, sync != 0x1fffe800);
                        core = unpacked;
                    }
                    var extra = FirstExtension(remaining[bytes..],(-bytes) & 3);
                    if (!extra.IsEmpty) samples = TryIndependent(extra,frame);
                    if (samples == null)
                    {
                        XllDepth = 0;
                        samples = ReadFrame(core, extra);
                    }
                    if (!extra.IsEmpty)
                    {
                        int gap = (-bytes) & 3;
                        if (gap > 0 && !remaining.Slice(bytes,gap).ContainsAnyExcept((byte)0)) bytes += gap;
                        bytes += extra.Length;
                        extension = 0;
                    }
                }
                if (samples != null)
                {
                    if (bytes == remaining.Length && grouped == null) return samples;
                    if (mask != 0 && (mask != ChannelMask || rate != SampleRate))
                        throw new InvalidDataException("DTS: mixed packet formats.");
                    mask = ChannelMask;
                    rate = SampleRate;
                    grouped ??= new List<int>(samples.Length * 2);
                    if (grouped.Count + samples.Length > 2097152) throw new InvalidDataException("DTS: packet budget.");
                    grouped.AddRange(samples.AsSpan());
                }
                remaining = remaining[bytes..];
                int pad = (-bytes) & 3;
                if (pad > 0 && pad <= remaining.Length && !remaining[..pad].ContainsAnyExcept((byte)0))
                    remaining = remaining[pad..];
            }
            return grouped?.ToArray() ?? [];
        }
        catch { Reset(); throw; }
    }

    private int[]? TryIndependent(ReadOnlySpan<byte> ext, DtsStream.Frame? core)
    {
        try
        {
            var samples = Lossless(ext,out var decoded);
            if (samples.Length == 0) return null;
            if (core is { } frame)
                CheckXll((long)decoded.Rate * frame.Samples == (long)frame.Rate * decoded.Samples);
            if (_mode != -1) Reset();
            xllMask = decoded.Mask;
            XllDepth = decoded.Depth;
            XbrDecoded = false;
            SampleRate = decoded.Rate;
            Channels = decoded.Channels;
            return samples;
        }
        catch (NotSupportedException) when (core.HasValue)
        {
            // A valid but unimplemented extension can still use its associated core.
            return null;
        }
        catch (OverflowException ex)
        {
            throw new InvalidDataException("DTS-HD XLL: sample overflow.", ex);
        }
    }

    private int[] ReadFrame(ReadOnlySpan<byte> core, ReadOnlySpan<byte> extension)
    {
        Reader r = new(core) { Position = 32 };
        bool normal = r.Take(1) != 0;
        int valid = r.Take(5) + 1;
        bool crc = r.Take(1) != 0;
        int blocks = r.Take(7) + 1;
        int length = r.Take(14) + 1;
        if (length > core.Length || length < 96 || (normal && (valid != 32 || blocks % 8 != 0)))
            throw new InvalidDataException("DTS: inconsistent core size.");
        r.Limit = length * 8;
        int mode = r.Take(6);
        int rate = Rates[r.Take(4)];
        int[] steps = r.Take(5) == 31 ? StepLossless : StepLossy;
        if (mode >= Speakers.Length) throw new NotSupportedException("DTS: unsupported speaker layout.");
        if (r.Take(1) != 0 || rate == 0) throw new InvalidDataException("DTS: header.");
        bool drc = r.Take(1) != 0;
        r.Take(7); // timestamp, AUX, HDCD and extension metadata
        bool syncEach = r.Take(1) != 0;
        int lfe = r.Take(2);
        if (lfe == 3) throw new InvalidDataException("DTS: LFE mode.");
        r.Take(1);
        if (crc) r.Take(16);
        double[] kernel = r.Take(1) == 0 ? Standard : Perfect;
        r.Take(9);
        bool front = r.Take(1) != 0 || mode == 3;
        bool rear = r.Take(1) != 0;
        r.Take(4);
        int subframes = r.Take(4) + 1;
        int primary = r.Take(3) + 1;
        if (primary != Speakers[mode]) throw new InvalidDataException("DTS: primary channel count.");
        if (_mode != mode || _lfe != lfe || SampleRate != rate)
        {
            Reset();
            _mode = mode;
            _lfe = lfe;
            SampleRate = rate;
            Channels = primary + (lfe != 0 ? 1 : 0);
            bool center = mode is 5 or 7 or 9;
            _bassIndex = center ? 3 : Math.Min(primary, 2);
            for (int i = 0; i < primary; i++)
            {
                int speaker = center && i < 3 ? (i + 2) % 3 : i;
                _channels[i].Destination = speaker + (lfe != 0 && speaker >= _bassIndex ? 1 : 0);
            }
        }
        Span<Channel> channels = _channels.AsSpan(0, primary);
        var residue = StartXbr(extension, primary);
        Reader xbr = new(residue);
        ReadCoding(ref r, channels);
        if (crc) r.Take(16);
        int groups = (blocks + 7) / 8;
        int[] result = new int[groups * 256 * Channels];
        int done = 0;
        for (int part = 0; part < subframes; part++)
        {
            int count = r.Take(2) + 1;
            r.Take(3);
            if (done + count > groups) throw new InvalidDataException("DTS: subframe overflow.");
            ReadAllocation(ref r, channels, count, steps);
            if (!residue.IsEmpty) ResidualHeader(ref xbr);
            if (drc) r.Take(8); // preserve uncompressed dynamics
            if (crc) r.Take(16);
            if (lfe != 0) Bass(ref r, count, result.AsSpan(done * Channels * 256));
            for (int group = 0; group < count; group++, done++)
            {
                foreach (Channel c in channels) ReadSamples(ref r, c, group);
                if ((syncEach || group == count - 1) && r.Take(16) != 0xffff)
                    throw new InvalidDataException("DTS: missing data sync.");
                Reconstruct(channels, front, rear);
                if (!residue.IsEmpty) ApplyResidual(ref xbr, group, syncEach || group == count - 1);
                foreach (Channel c in channels) Synthesize(c, kernel, result.AsSpan(done * Channels * 256 + c.Destination));
            }
        }
        if (done != groups) throw new InvalidDataException("DTS: subframe underflow.");
        XbrDecoded = !residue.IsEmpty;
        if (!normal) Array.Resize(ref result, ((blocks - 1) * BandCount + valid) * Channels);
        return result;
    }

    private static void ReadCoding(ref Reader r, Span<Channel> channels)
    {
        foreach (Channel c in channels)
        {
            c.Bands = r.Take(5) + 2;
            if (c.Bands > BandCount) throw new InvalidDataException("DTS: invalid band count.");
        }
        foreach (Channel c in channels)
        {
            c.Direct = r.Take(5) + 1;
            if (c.Direct > c.Bands) throw new InvalidDataException("DTS: invalid cutoff.");
            if (c.Bands > c.Direct) throw new NotSupportedException("DTS: HF VQ.");
        }
        for (int i = 0; i < channels.Length; i++)
        {
            channels[i].Joint = r.Take(3) - 1;
            if (channels[i].Joint >= i) throw new InvalidDataException("DTS: joint channel order.");
        }
        foreach (Channel c in channels) c.Transient = r.Take(2);
        foreach (Channel c in channels) c.ScaleCodec = r.Take(3);
        foreach (Channel c in channels)
        {
            c.AllocationCodec = r.Take(3);
            if (c.ScaleCodec == 7 || c.AllocationCodec == 7) throw new InvalidDataException("DTS: invalid codebook.");
        }
        for (int q = 1; q <= 10; q++)
            foreach (Channel c in channels) c.Book[q] = r.Take(q == 1 ? 1 : q <= 5 ? 2 : 3);
        for (int q = 1; q <= 10; q++)
            foreach (Channel c in channels) c.Adjust[q] = c.Book[q] < PrefixCount[q] ? Adjustment[r.Take(2)] : 1;
    }

    private static void ReadAllocation(ref Reader r, Span<Channel> channels, int count, int[] steps)
    {
        foreach (Channel c in channels)
            for (int b = 0; b < c.Bands; b++)
                if (r.Take(1) != 0) throw new NotSupportedException("DTS: ADPCM.");
        foreach (Channel c in channels)
        {
            int codec = c.AllocationCodec;
            for (int b = 0; b < c.Direct; b++)
            {
                int q = codec < 5 ? r.Symbol(14 + codec) : r.Take(codec - 1);
                if ((uint)q > 26) throw new InvalidDataException("DTS: bit allocation.");
                c.Bits[b] = q;
            }
        }
        foreach (Channel c in channels)
            for (int b = 0; b < c.Direct; b++)
                c.Split[b] = count > 1 && c.Bits[b] != 0 ? r.Symbol(1 + c.Transient) : 0;
        foreach (Channel c in channels)
        {
            int last = 0;
            for (int b = 0; b < c.Direct; b++)
            {
                int q = c.Bits[b];
                if (q == 0) continue;
                double step = steps[q] * Q22 * (q <= 10 ? c.Adjust[q] : 1);
                c.Gain1[b] = step * r.Scale(c.ScaleCodec, ref last);
                if (c.Split[b] != 0) c.Gain2[b] = step * r.Scale(c.ScaleCodec, ref last);
            }
        }
        foreach (Channel c in channels) if (c.Joint >= 0) c.JointCodec = r.Take(3);
        foreach (Channel c in channels)
        {
            if (c.Joint < 0) continue;
            if (c.JointCodec == 7) throw new InvalidDataException("DTS: joint book.");
            for (int b = c.Bands; b < channels[c.Joint].Bands; b++)
            {
                int i = r.Parameter(c.JointCodec) + 64;
                if ((uint)i >= JointScale.Length) throw new InvalidDataException("DTS: joint scale.");
                c.Gain1[b] = JointScale[i];
            }
        }
    }

    private static void ReadSamples(ref Reader r, Channel c, int group)
    {
        Array.Clear(c.Samples);
        for (int b = 0; b < c.Direct; b++)
        {
            int q = c.Bits[b];
            if (q == 0) continue;
            double scale = c.Split[b] == 0 || group < c.Split[b] ? c.Gain1[b] : c.Gain2[b];
            if (q <= 10 && c.Book[q] < PrefixCount[q])
            {
                int tree = PrefixBase[q] + c.Book[q];
                for (int j = b; j < c.Samples.Length; j += BandCount) c.Samples[j] = r.Symbol(tree) * scale;
            }
            else if (q <= 7)
            {
                int radix = Radix[q];
                for (int t = 0; t < 2; t++)
                {
                    int number = r.Take(PackedWidth[q]);
                    for (int j = 0; j < 4; j++)
                    {
                        c.Samples[b + (4 * t + j) * BandCount] = ((number % radix) - radix / 2) * scale;
                        number /= radix;
                    }
                    if (number != 0) throw new InvalidDataException("DTS: packed index overflow.");
                }
            }
            else for (int j = b; j < c.Samples.Length; j += BandCount) c.Samples[j] = r.Signed(q - 3) * scale;
        }
    }

    private void Reconstruct(Span<Channel> channels, bool front, bool rear)
    {
        foreach (Channel c in channels)
            if (c.Joint >= 0)
            {
                Channel src = channels[c.Joint];
                for (int b = c.Bands; b < src.Bands; b++)
                    for (int i = b; i < c.Samples.Length; i += BandCount)
                        c.Samples[i] = src.Samples[i] * c.Gain1[b];
            }
        if (front) SumDiff(channels, 0, 1);
        if (rear && _mode is 8 or 9) SumDiff(channels, Channels - 2, Channels - 1);

        static void SumDiff(Span<Channel> channels, int left, int right)
        {
            double[]? a = null, b = null;
            foreach (Channel c in channels)
            {
                if (c.Destination == left) a = c.Samples;
                if (c.Destination == right) b = c.Samples;
            }
            if (a == null || b == null) return;
            for (int i = 0; i < a.Length; i++) (a[i], b[i]) = (a[i] + b[i], a[i] - b[i]);
        }
    }

    private void Bass(ref Reader r, int groups, Span<int> output)
    {
        int n = 2 * groups * _lfe;
        Span<int> low = stackalloc int[16];
        for (int i = 0; i < n; i++) low[i] = r.Signed(8);
        int index = r.Take(8);
        if (index >= Levels.Length) throw new InvalidDataException("DTS: LFE gain.");
        double scale = Levels[index] * .035 * BassGain;
        double[] kernel = _lfe == 2 ? Lfe64 : Lfe128;
        int ratio = 128 / _lfe;
        int dest = _bassIndex;
        for (int i = 0; i < n; i++)
        {
            _bass.AsSpan(0, 7).CopyTo(_bass.AsSpan(1));
            _bass[0] = low[i] * scale;
            for (int k = 0; k < ratio; k++, dest += Channels)
            {
                double sum = 0;
                for (int p = k, j = 0; p < 512; p += ratio, j++)
                    sum += kernel[p < 256 ? p : 511 - p] * _bass[j];
                output[dest] = Pcm(sum);
            }
        }
    }

    // One inverse 32-band cosine transform per time slot, followed by 16 polyphase
    // taps. FIR antisymmetry allows the entire kernel to fit in 256 coefficients.
    private static readonly double[] Matrix = BuildMatrix();
    private static double[] BuildMatrix()
    {
        double[] m = new double[BandCount * BandCount];
        for (int b = 0; b < BandCount; b++)
            for (int k = 0; k < BandCount; k++)
                m[b * BandCount + k] = .25 * MainGain * Math.Cos((2 * b + 1) * (2 * k + 1) * Math.PI / 128);
        return m;
    }

    private void Synthesize(Channel c, double[] kernel, Span<int> output)
    {
        Span<double> sum = stackalloc double[BandCount];
        int dest = 0;
        for (int block = 0; block < GroupSize; block++)
        {
            int start = c.Cursor = (c.Cursor - BandCount) & 511;
            Span<double> slot = c.History.AsSpan(start, BandCount);
            slot.Clear();
            for (int b = 0; b < BandCount; b++)
            {
                double value = c.Samples[BandCount * block + b];
                if (value == 0) continue;
                var gain = new Vector<double>(value);
                for (int k = 0; k < BandCount; k += Vector<double>.Count)
                {
                    var v = new Vector<double>(Matrix, b * BandCount + k);
                    (gain * v + new Vector<double>(slot[k..])).CopyTo(slot[k..]);
                }
            }
            sum.Clear();
            for (int tap = 0; tap < 512; tap += BandCount)
            {
                int src = (start + tap) & 511;
                for (int k = 0; k < BandCount; k++)
                {
                    double a = c.History[src + k], b = c.History[src + 31 - k];
                    double h = tap < 256 ? kernel[tap + k] : -kernel[511 - tap - k];
                    sum[k] += h * ((tap & 32) == 0 ? a - b : -a - b);
                }
            }
            for (int k = 0; k < BandCount; k++, dest += Channels) output[dest] = Pcm(sum[k]);
        }
    }

    private static int Pcm(double value) => (int)Math.Clamp(Math.Round(value), int.MinValue, int.MaxValue);

    private void Reset()
    {
        foreach (Channel c in _channels)
        {
            Array.Clear(c.History);
            c.Cursor = 0;
        }
        Array.Clear(_bass);
        _mode = -1;
        Channels = SampleRate = 0;
        XbrDecoded = false;
        XllDepth = 0;
    }

    public void Dispose()
    {
        _disposed = true;
        Reset();
    }
}
