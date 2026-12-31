using System.Numerics;
using static AETHER.Engine.VideoSamples;

namespace AETHER.Engine;

/// <summary>Sorenson Spark (FLV CodecID 2), non-arithmetic I/P/disposable pictures.
/// The two reference buffers are planar 4:2:0 and are only swapped after a successful frame.</summary>
internal sealed class FlvSpark
{
    // ITU-T H.263 (02/98), tables 7, 8, 13, 14 and 16. The marker above
    // each prefix preserves all leading zeros. Entries map directly to syntax.
    sealed class Codebook
    {
        readonly (int Width, int Value)[] lookup;
        readonly int bits;
        internal Codebook(int width, params string[] prefixes)
        {
            bits = width;
            lookup = new (int, int)[1 << bits];
            for (int i = 0; i < prefixes.Length; i++) Add(Convert.ToUInt32("1" + prefixes[i], 2), i);
        }
        internal void Add(uint marked, int value)
        {
            int length = BitOperations.Log2(marked);
            int start = (int)(marked - (1u << length)) << (bits - length);
            Array.Fill(lookup, (length, value), start, 1 << (bits - length));
        }
        internal int Next(ref StudioBits reader)
        {
            var match = lookup[reader.Window() >> (32 - bits)];
            Require(match.Width != 0);
            reader.Skip(match.Width);
            return match.Value;
        }
    }

    static readonly Codebook I = new(9, "1","001","010","011","0001","000001","000010","000011","000000001");
    static readonly Codebook P = new(9,
        "1","0011","0010","000101", "011","0000111","0000110","000000101",
        "010","0000101","0000100","00000101", "00011","00000100","00000011","0000011",
        "000100","000000100","000000011","000000010","000000001");
    static readonly Codebook Luma = new(6,
        "0011","00101","00100","1001","00011","0111","000010","1011",
        "00010","000011","0101","1010","0100","1000","0110","11");
    static readonly Codebook Motion = new(12,
        "1","01","001","0001","000011","0000101","0000100","0000011",
        "000001011","000001010","000001001","0000010001","0000010000",
        "0000001111","0000001110","0000001101","0000001100","0000001011",
        "0000001010","0000001001","0000001000","0000000111","0000000110",
        "0000000101","0000000100","00000000111","00000000110","00000000101",
        "00000000100","00000000011","00000000010","000000000011","000000000010");
    static readonly Codebook Event = CoefficientCodes();
    static Codebook CoefficientCodes()
    {
        // Rows 0..26 give run lengths before a non-final coefficient.
        // Rows 27..67 give run lengths before a final coefficient.
        // Within each row the column is the magnitude minus one.
        ushort[][] runs = [
            [0x6, 0x1f, 0x55, 0x97, 0x11f, 0x225, 0x224, 0x421, 0x420, 0x807, 0x806, 0x820],
            [0xe, 0x54, 0x11e, 0x40f, 0x821, 0x1050], [0x1e, 0x11d, 0x40e, 0x1051], [0x2d, 0x223, 0x40d],
            [0x2c, 0x222, 0x1052], [0x2b, 0x40c, 0x1053], [0x53, 0x40b, 0x1054], [0x52, 0x40a],
            [0x51, 0x409], [0x50, 0x408], [0x96, 0x1055], [0x95], [0x94], [0x11c], [0x11b], [0x221],
            [0x220], [0x21f], [0x21e], [0x21d], [0x21c], [0x21b], [0x21a], [0x822], [0x823], [0x1056],
            [0x1057], [0x17, 0x219, 0x805], [0x4f, 0x804], [0x4e], [0x4d], [0x4c], [0x93], [0x92],
            [0x91], [0x90], [0x11a], [0x119], [0x118], [0x117], [0x116], [0x115], [0x114], [0x113],
            [0x218], [0x217], [0x216], [0x215], [0x214], [0x213], [0x212], [0x211], [0x407], [0x406],
            [0x405], [0x404], [0x824], [0x825], [0x826], [0x827], [0x1058], [0x1059], [0x105a], [0x105b],
            [0x105c], [0x105d], [0x105e], [0x105f]
        ];
        var result = new Codebook(12);
        for (int row = 0; row < runs.Length; row++)
        for (int j = 0; j < runs[row].Length; j++)
        {
            int run = row < 27 ? row : row - 27 + 64;
            result.Add(runs[row][j], (run << 4) + j + 1);
        }
        result.Add(0x83, 0); // Escape.
        return result;
    }

    static readonly byte[] Zigzag = [
        0,1,8,16,9,2,3,10, 17,24,32,25,18,11,4,5, 12,19,26,33,40,48,41,34, 27,20,13,6,7,14,21,28,
        35,42,49,56,57,50,43,36, 29,22,15,23,30,37,44,51, 58,59,52,45,38,31,39,46, 53,60,61,54,47,55,62,63
    ];

    readonly int width, height, pitch, padded, area, vectorPitch;
    readonly record struct MV(int X, int Y);
    readonly MV[] vectors;
    byte[] prior, work;
    byte[] current;

    public FlvSpark(int w, int h)
    {
        width = w;
        height = h;
        pitch = (width + 15) & ~15;
        padded = (height + 15) & ~15;
        area = pitch * padded;
        prior = new byte[area + area / 2];
        work = new byte[prior.Length];
        current = prior;
        vectorPitch = pitch / 8 + 2;
        vectors = new MV[vectorPitch * (padded / 8 + 1)];
    }

    public static (int, int) Dimensions(ReadOnlySpan<byte> src)
    {
        var reader = new StudioBits(src);
        return Header(ref reader, out _);
    }

    static (int, int) Header(ref StudioBits reader, out int version)
    {
        Require(reader.Read(17) == 1);
        version = reader.Read(5);
        Require(version <= 1);
        reader.Skip(8); // FLV packet timestamps are authoritative.
        return reader.Read(3) switch
        {
            0 => (reader.Read(8), reader.Read(8)), 1 => (reader.Read(16), reader.Read(16)),
            2 => (352,288), 3 => (176,144), 4 => (128,96),
            5 => (320,240), 6 => (160,120), _ => throw new InvalidDataException("FLV1 format")
        };
    }

    public void Unpack(ReadOnlySpan<byte> src, bool sync)
    {
        var reader = new StudioBits(src);
        Require(Header(ref reader, out int version) == (width, height));
        int kind = reader.Read(2);
        Require(kind < 3 && (!sync || kind == 0));
        reader.Skip(1); // Optional postprocessing hint. Do not filter prediction references.
        int quantizer = reader.Read(5);
        Require(quantizer > 0);
        while (reader.Read(1) != 0) reader.Skip(8);
        Array.Clear(vectors);
        for (int y = 0; y < padded; y += 16)
        for (int x = 0; x < pitch; x += 16)
            Macroblock(ref reader, version, kind == 0, x, y, ref quantizer);
        current = work;
        if (kind != 2) (prior, work) = (work, prior);
    }

    void Macroblock(ref StudioBits reader, int version, bool key, int x, int y, ref int q)
    {
        int symbol;
        do
        {
            if (!key && reader.Read(1) != 0)
            {
                Copy(x, y, 16, pitch, 0);
                Copy(x / 2, y / 2, 8, pitch / 2, area);
                Copy(x / 2, y / 2, 8, pitch / 2, area + area / 4);
                return;
            }
            symbol = key ? I.Next(ref reader) + 12 : P.Next(ref reader);
        } while (symbol == 20);
        int mode = symbol >> 2;
        bool intra = mode is 3 or 4;
        int pattern = ((Luma.Next(ref reader) ^ (intra ? 0 : 15)) << 2) | (symbol & 3);
        if (mode is 1 or 4)
        {
            q += reader.Read(2) switch { 0 => -1, 1 => -2, 2 => 1, _ => 2 };
            Require(q is >= 1 and <= 31);
        }
        int first = (y / 8 + 1) * vectorPitch + x / 8 + 1;
        MV chroma = default;
        if (!intra)
        {
            MV v = default;
            int sx = 0, sy = 0;
            for (int k = 0; k < 4; k++)
            {
                int at = first + (k & 1) + (k >> 1) * vectorPitch;
                if (k == 0 || mode == 2)
                {
                    MV a = vectors[at - 1], b = vectors[at - vectorPitch];
                    MV c = vectors[at - vectorPitch + (k == 0 ? 2 : k == 3 ? -1 : 1)];
                    if (y == 0 && k < 2) b = c = a;
                    v = new MV(Component(ref reader, a.X, b.X, c.X), Component(ref reader, a.Y, b.Y, c.Y));
                }
                vectors[at] = v;
                sx += v.X;
                sy += v.Y;
            }
            chroma = new MV(RoundChroma(sx), RoundChroma(sy));
        }
        for (int k = 0; k < 6; k++)
        {
            bool coded = (pattern & (32 >> k)) != 0;
            if (k < 4)
            {
                int bx = k & 1, by = k >> 1;
                MV vector = vectors[first + bx + by * vectorPitch];
                Block(ref reader, version, q, intra, coded, x + bx * 8, y + by * 8, 0, vector);
            }
            else Block(ref reader, version, q, intra, coded, x >> 1, y >> 1, area + (k - 4) * (area >> 2), chroma);
        }
    }

    static int RoundChroma(int sum)
    {
        int tail = sum & 15;
        return (sum >> 4) * 2 + (tail <= 2 ? 0 : tail >= 14 ? 2 : 1);
    }

    static int Component(ref StudioBits reader, int a, int b, int c)
    {
        int median = a + b + c - Math.Min(a, Math.Min(b, c)) - Math.Max(a, Math.Max(b, c));
        int delta = Motion.Next(ref reader);
        if (delta > 0 && reader.Read(1) != 0) delta = -delta;
        return ((median + delta + 32) & 63) - 32;
    }

    void Copy(int x, int y, int size, int stride, int offset)
    {
        int start = offset + y * stride + x;
        for (int j = 0; j < size; j++, start += stride)
            prior.AsSpan(start, size).CopyTo(work.AsSpan(start));
    }

    void Predict(int x, int y, int plane, int stride, MV displacement)
    {
        if (displacement == default) { Copy(x, y, 8, stride, plane); return; }
        // Motion compensation uses complete reconstructed macroblocks.
        // Crop the padded edge only when presenting, never during prediction.
        int maxX = stride - 1;
        int maxY = (plane == 0 ? padded : padded / 2) - 1;
        int fromX = x + (displacement.X >> 1), fromY = y + (displacement.Y >> 1);
        int fx = displacement.X & 1, fy = displacement.Y & 1;
        for (int j = 0; j < 8; j++)
        {
            int dst = plane + (y + j) * stride + x;
            int top = plane + Math.Clamp(fromY + j, 0, maxY) * stride;
            int bottom = plane + Math.Clamp(fromY + j + fy, 0, maxY) * stride;
            for (int i = 0; i < 8; i++)
            {
                int left = Math.Clamp(fromX + i, 0, maxX);
                int right = Math.Clamp(fromX + i + fx, 0, maxX);
                work[dst + i] = (byte)((prior[top + left] + prior[top + right]
                    + prior[bottom + left] + prior[bottom + right] + 2) >> 2);
            }
        }
    }

    void Block(ref StudioBits reader, int version, int q, bool intra, bool coded, int x, int y, int plane, MV v)
    {
        int stride = plane == 0 ? pitch : pitch / 2;
        int pos = plane + y * stride + x;
        int dc = 0;
        if (intra)
        {
            dc = reader.Read(8);
            Require(dc != 0);
            if (dc == 255) dc = 128;
        }
        else Predict(x, y, plane, stride, v);
        if (!coded)
        {
            if (intra)
                for (int j = 0; j < 8; j++, pos += stride) work.AsSpan(pos, 8).Fill((byte)dc);
            return;
        }
        Span<float> freq = stackalloc float[64], spatial = stackalloc float[64];
        freq.Clear();
        freq[0] = dc * 8;
        int n = intra ? 1 : 0;
        bool last;
        do
        {
            int e = Event.Next(ref reader);
            int level;
            if (e == 0)
            {
                int bits = version == 0 ? 8 : reader.Read(1) == 0 ? 7 : 11;
                last = reader.Read(1) != 0;
                n += reader.Read(6);
                int sign = 1 << (bits - 1);
                level = (reader.Read(bits) ^ sign) - sign;
                Require(level != 0 && level != -sign);
            }
            else
            {
                last = (e & 1024) != 0;
                n += (e >> 4) & 63;
                level = (e & 15) * (1 - 2 * reader.Read(1));
            }
            Require(n < 64);
            int value = ((2 * Math.Abs(level) + 1) * q) - (1 - (q & 1));
            freq[Zigzag[n++]] = Math.Clamp(level < 0 ? -value : value, -2048, 2047);
        } while (!last);
        StudioVideoMath.Transform(freq, spatial);
        for (int j = 0; j < 8; j++, pos += stride)
        for (int i = 0; i < 8; i++)
        {
            int sample = (int)MathF.Floor(spatial[j * 8 + i] + .5f) + (intra ? 0 : work[pos + i]);
            work[pos + i] = (byte)Math.Clamp(sample, 0, 255);
        }
    }

    public byte[] Display()
    {
        byte[] image = new byte[width * height * 4];
        var pixels = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(image.AsSpan());
        var color = new StudioVideoMath.Color(6);
        for (int y = 0, i = 0; y < height; y++)
        {
            int u = area + (y / 2) * (pitch / 2), v = u + area / 4;
            for (int x = 0; x < width; x++, i++)
                pixels[i] = color.Pixel(current[y * pitch + x] << 4, current[u + (x >> 1)] << 4, current[v + (x >> 1)] << 4);
        }
        return image;
    }
}