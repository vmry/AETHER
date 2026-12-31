using static AETHER.Engine.VideoSamples;

namespace AETHER.Engine;

internal static class Qtrle
{
    // Animation's skips are relative to the preceding, fully reconstructed image.
    // Decode directly to straight-alpha BGRA without a YUV round trip.
    public static void Unpack(ReadOnlySpan<byte> src, Span<byte> image, int width, int height, int depth)
    {
        Require(src.Length >= 4 && (U32(src, 0) & 0x3FFFFFFF) == src.Length);
        if (src.Length == 4) return;
        Require(src.Length >= 6);
        int start = 0, lines = height, p = 6;
        if ((U16(src, 4) & 8) != 0)
        {
            Require(src.Length >= 14);
            start = U16(src, 6);
            lines = U16(src, 10);
            Require(start + lines <= height);
            p = 14;
        }
        int bytes = depth / 8;
        var pixels = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(image);
        for (int line = start; line < start + lines; line++)
        {
            Require(p < src.Length);
            int x = src[p++] - 1;
            if (x == -1) return;
            Require(x <= width);
            while (true)
            {
                Require(p < src.Length);
                int run = (sbyte)src[p++];
                if (run == -1) break;
                if (run == 0)
                {
                    Require(p < src.Length && src[p] > 0);
                    x += src[p++] - 1;
                    Require(x <= width);
                    continue;
                }

                int count = Math.Abs(run);
                Require(count <= width - x && (run < 0 ? 1 : count) * bytes <= src.Length - p);
                Span<uint> row = pixels.Slice(width * line + x, count);
                if (run < 0) row.Fill(Color(src, ref p, depth));
                else for (int j = 0; j < count; j++) row[j] = Color(src, ref p, depth);
                x += count;
            }
        }
    }

    static uint Color(ReadOnlySpan<byte> src, ref int p, int depth)
    {
        if (depth == 32)
        {
            uint pixel = U32(src, p);
            p += 4;
            return pixel;
        }
        if (depth == 16)
        {
            static uint Extend(int channel) => (uint)(((channel & 31) << 3) | ((channel & 31) >> 2));
            int pixel = U16(src, p);
            p += 2;
            return 0xff000000u | (Extend(pixel >> 10) << 16) | (Extend(pixel >> 5) << 8) | Extend(pixel);
        }
        uint rgb = (uint)((src[p] << 16) | (src[p + 1] << 8) | src[p + 2]);
        p += 3;
        return 0xff000000u | rgb;
    }
}