using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using static AETHER.Engine.VideoSamples;

namespace AETHER.Engine;

/// <summary>Big-endian codes, no speculative reads beyond the packet.</summary>
internal ref struct StudioBits(ReadOnlySpan<byte> data)
{
    readonly ReadOnlySpan<byte> src = data;
    int position;
    public readonly int Remaining => src.Length * 8 - position;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly uint Window()
    {
        int p = position >> 3;
        uint word = 0;
        if (p <= src.Length - 4) word = BinaryPrimitives.ReadUInt32BigEndian(src[p..]);
        else for (int i = p; i < src.Length; i++) word |= (uint)src[i] << (24 - 8 * (i - p));
        return word << (position & 7);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Skip(int n)
    {
        Require((uint)n <= Remaining);
        position += n;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Read(int n)
    {
        if (n == 0) return 0;
        Require(n is > 0 and <= 24);
        uint window = Window();
        Skip(n);
        return (int)(window >> (32 - n));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Golomb(int exp, int last = -1, int rice = 0)
    {
        int zeros = BitOperations.LeadingZeroCount(Window());
        Require(zeros <= 19);
        Skip(zeros + 1);
        if (zeros <= last) return (zeros << rice) + Read(rice);
        int prefix = zeros - last - 1;
        return ((last + 1) << rice) + (((1 << prefix) - 1) << exp) + Read(prefix + exp);
    }
}

internal static class StudioVideoMath
{
    // One vector contains all eight spatial coordinates of a horizontal basis function.
    static readonly Vector256<float>[] Basis = MakeBasis();
    static Vector256<float>[] MakeBasis()
    {
        var functions = new Vector256<float>[8];
        Span<float> row = stackalloc float[8];
        for (int frequency = 0; frequency < 8; frequency++)
        {
            for (int pixel = 0; pixel < 8; pixel++)
                row[pixel] = (float)(frequency == 0 ? Math.Sqrt(0.125)
                    : 0.5 * Math.Cos(Math.PI * (2 * pixel + 1) * frequency / 16));
            functions[frequency] = Vector256.Create<float>(row);
        }
        return functions;
    }

    // Separable, normalized inverse DCT. Keep precision through both passes.
    public static void Transform(ReadOnlySpan<float> dequantized, Span<float> samples)
    {
        Span<Vector256<float>> rows = stackalloc Vector256<float>[8];
        var basis = Basis;
        for (int v = 0; v < 8; v++)
        {
            var row = dequantized.Slice(v * 8, 8);
            var sum = basis[0] * row[0];
            for (int u = 1; u < 8; u++)
                if (row[u] != 0) sum += basis[u] * row[u];
            rows[v] = sum;
        }
        for (int y = 0; y < 8; y++)
        {
            var sum = rows[0] * basis[0][y];
            for (int v = 1; v < 8; v++) sum += rows[v] * basis[v][y];
            sum.CopyTo(samples[(y * 8)..]);
        }
    }

    internal readonly struct Color
    {
        readonly int rv, gu, gv, bu;
        public Color(int matrix)
        {
            (double red, double blue) = matrix switch
            {
                1 => (.2126, .0722), 9 => (.2627, .0593), _ => (.299, .114)
            };
            const double scale = 4096 * 255 / 224d;
            rv = (int)Math.Round(scale * (2 - 2 * red));
            bu = (int)Math.Round(scale * (2 - 2 * blue));
            gu = (int)Math.Round(bu * blue / (1 - red - blue));
            gv = (int)Math.Round(rv * red / (1 - red - blue));
        }

        // All SDR inputs use studio swing normalized to 12 bits. Round only once, on output.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint Pixel(int y, int cb, int cr, uint alpha = 255)
        {
            static uint Channel(int value) => (uint)Math.Clamp(value >> 16, 0, 255);
            int luma = 4770 * (y - 256) + 32768, u = cb - 2048, v = cr - 2048;
            return (alpha << 24) | (Channel(luma + rv * v) << 16)
                | (Channel(luma - gu * u - gv * v) << 8) | Channel(luma + bu * u);
        }
    }
}