using System.Numerics;
using static AETHER.Engine.VideoSamples;

namespace AETHER.Engine;

/// <summary>SMPTE RDD 36. Each independently coded slice is reconstructed at
/// 12-bit precision, including 4:4:4 chroma, before conversion to the SDR surface.</summary>
internal sealed class ProRes(int width, int height)
{
    static readonly byte[] Progressive = Inverse([
        0,1,4,5,16,17,21,22, 2,3,6,7,18,20,23,28,
        8,9,12,13,19,24,27,29, 10,11,14,15,25,26,30,31,
        32,33,37,38,45,46,53,54, 34,36,39,44,47,52,55,60,
        35,40,43,48,51,56,59,61, 41,42,49,50,57,58,62,63
    ]);
    static readonly byte[] Field = Inverse([
        0,2,8,10,32,34,35,41, 1,3,9,11,33,36,40,42,
        4,6,12,14,37,39,43,49, 5,7,13,15,38,44,48,50,
        16,18,19,25,45,47,51,57, 17,20,24,26,46,52,56,58,
        21,23,27,30,53,55,59,62, 22,28,29,31,54,60,61,63
    ]);
    static byte[] Inverse(ReadOnlySpan<byte> positions)
    {
        byte[] index = new byte[64];
        for (byte i = 0; i < 64; i++) index[positions[i]] = i;
        return index;
    }

    // Scratch is bounded by the maximum slice width of eight macroblocks.
    readonly byte[] luma = new byte[64], chroma = new byte[64];
    readonly ushort[] yPlane = new ushort[2048], cb = new ushort[2048], cr = new ushort[2048];
    readonly byte[] opacity = new byte[2048];
    readonly float[] coefficients = new float[2048];
    readonly bool[] detail = new bool[32];

    public byte[] Decode(ReadOnlySpan<byte> frame)
    {
        Require(frame.Length >= 36 && U32(frame, 0) == frame.Length && frame[4..8].SequenceEqual("icpf"u8));
        int pos = U16(frame, 8) + 8;
        Require(pos >= 28 && pos <= frame.Length && U16(frame, 10) <= 1);
        Require(U16(frame, 16) == width && U16(frame, 18) == height);
        int layout = frame[20] >> 2 & 3, format = frame[20] >> 6, alpha = frame[25] & 15;
        Require(format >= 2 && layout < 3 && alpha <= 2);
        var color = new StudioVideoMath.Color(frame[24]);
        int p = 28;
        if ((frame[27] & 2) == 0) Array.Fill(luma, (byte)4);
        else
        {
            Require(p + 64 <= pos);
            frame.Slice(p, 64).CopyTo(luma);
            p += 64;
        }
        if ((frame[27] & 1) == 0) luma.CopyTo(chroma, 0);
        else
        {
            Require(p + 64 <= pos);
            frame.Slice(p, 64).CopyTo(chroma);
        }

        byte[] pixels = new byte[width * height * 4];
        var output = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(pixels.AsSpan());
        int step = layout == 0 ? 1 : 2;
        for (int field = 0; field < step; field++)
        {
            int parity = layout == 2 ? 1 - field : field;
            int lines = (height + step - 1 - parity) / step;
            Require(pos <= frame.Length - 8);
            int header = frame[pos] >> 3, bytes = (int)U32(frame, pos + 1);
            Require(header >= 8 && bytes >= header && bytes <= frame.Length - pos);
            var picture = frame.Slice(pos, bytes);
            pos += bytes;
            int desired = 1 << (picture[7] >> 4 & 3);
            int cols = (width + 15) / 16;
            int slices = (cols / desired + BitOperations.PopCount((uint)(cols % desired))) * ((lines + 15) / 16);
            int offset = header + slices * 2;
            Require(offset <= bytes);
            for (int y = 0; y < lines; y += 16)
            for (int x = 0, mb = desired; x < cols; x += mb)
            {
                while (mb > cols - x) mb >>= 1;
                int length = U16(picture, header);
                header += 2;
                Require(length >= 6 && length <= picture.Length - offset);
                int rows = Math.Min(16, lines - y);
                Slice(picture.Slice(offset, length), mb, rows, format, alpha, step == 1 ? Progressive : Field);
                offset += length;

                int stride = mb * 16;
                int visible = Math.Min(stride, width - x * 16);
                for (int row = 0; row < rows; row++)
                {
                    int dest = ((y + row) * step + parity) * width + x * 16;
                    for (int column = 0; column < visible; column++)
                    {
                        int n = row * stride + column, c = n >> (3 - format);
                        output[dest + column] = color.Pixel(yPlane[n], cb[c], cr[c], alpha == 0 ? 255u : opacity[n]);
                    }
                }
            }
        }
        return pixels;
    }

    void Slice(ReadOnlySpan<byte> slice, int mb, int rows, int format, int alpha, byte[] scan)
    {
        int p = slice[0] >> 3, q = slice[1];
        Require(p >= (alpha == 0 ? 6 : 8) && p <= slice.Length && q is >= 1 and <= 224);
        int scale = q <= 128 ? q : 128 + (q - 128) * 4;
        int a = U16(slice, 2), b = U16(slice, 4), c = alpha == 0 ? slice.Length - p - a - b : U16(slice, 6);
        Require(a > 0 && b > 0 && c > 0 && p + a + b + c <= slice.Length);
        Plane(slice.Slice(p, a), scan, mb, 2, luma, scale, yPlane);
        Plane(slice.Slice(p + a, b), scan, mb, format - 1, chroma, scale, cb);
        Plane(slice.Slice(p + a + b, c), scan, mb, format - 1, chroma, scale, cr);
        if (alpha != 0) Alpha(slice[(p + a + b + c)..], alpha == 1 ? 8 : 16, mb * 16 * rows);
    }

    void Alpha(ReadOnlySpan<byte> data, int bits, int count)
    {
        var reader = new StudioBits(data);
        int mask = (1 << bits) - 1, previous = -1;
        for (int i = 0; i < count;)
        {
            int delta = reader.Read(1) != 0 ? reader.Read(bits)
                : (reader.Read(bits == 8 ? 3 : 6) + 1) * (1 - 2 * reader.Read(1));
            previous = (previous + delta) & mask;
            int repeat = 1;
            if (reader.Read(1) == 0)
            {
                repeat = reader.Read(4);
                if (repeat == 0) repeat = reader.Read(11);
                repeat++;
            }
            // Some encoders include the bottom padded rows in the last run.
            opacity.AsSpan(i, Math.Min(repeat, count - i)).Fill((byte)((previous * 255 + mask / 2) / mask));
            i += repeat;
        }
    }

    static int Signed(int symbol) => (symbol >> 1) ^ -(symbol & 1);

    void Plane(ReadOnlySpan<byte> data, byte[] scan, int mb, int across, byte[] weights, int scale, ushort[] dst)
    {
        var reader = new StudioBits(data);
        int count = 2 * mb * across;
        Array.Clear(coefficients, 0, count * 64);
        Array.Clear(detail, 0, count);
        int dc = Signed(reader.Golomb(5));
        int difference = 3;
        for (int i = 0; i < count; i++)
        {
            if (i != 0)
            {
                int symbol = Math.Abs(difference) switch
                {
                    0 => reader.Golomb(0), 1 => reader.Golomb(1),
                    2 => reader.Golomb(3, 1, 2), _ => reader.Golomb(3)
                };
                difference = Signed(symbol) * (difference < 0 ? -1 : 1);
                dc += difference;
            }
            Require(dc is >= -65536 and <= 65535);
            // RDD36 uses /8 in dequantization and *8 for 12-bit samples.
            coefficients[i * 64] = (float)dc * weights[0] * scale;
        }

        int cursor = count, run = 4, level = 1, shift = BitOperations.Log2((uint)count);
        while (reader.Window() != 0)
        {
            run = run switch
            {
                <= 1 => reader.Golomb(1, 2), <= 3 => reader.Golomb(1, 1), 4 => reader.Golomb(0),
                <= 8 => reader.Golomb(2, 1, 1), <= 14 => reader.Golomb(1), _ => reader.Golomb(2)
            };
            cursor += run;
            Require(cursor < count * 64);
            level = level switch
            {
                0 => reader.Golomb(2, 2), 1 => reader.Golomb(1, 1), 2 => reader.Golomb(1, 2),
                3 => reader.Golomb(0), <= 7 => reader.Golomb(1), _ => reader.Golomb(2)
            };
            int block = cursor & (count - 1), k = scan[cursor >> shift];
            detail[block] = true;
            coefficients[block * 64 + k] = (reader.Read(1) != 0 ? -1f : 1f) * (level + 1) * weights[k] * scale;
            cursor++;
        }
        Require(reader.Remaining <= 31);
        Span<float> pixels = stackalloc float[64];
        int stride = across * mb * 8;
        static ushort Sample(float v) => (ushort)Math.Clamp((int)(v + 2048.5f), 16, 4079);
        for (int block = 0; block < count; block++)
        {
            // RDD 36 figures 6–8. Chroma runs down columns even in 4:4:4.
            int x = (dst == yPlane ? block / 4 * 2 + block % 2 : block / 2) * 8;
            int y = (dst == yPlane ? block / 2 % 2 : block % 2) * 8;
            if (detail[block]) StudioVideoMath.Transform(coefficients.AsSpan(block * 64, 64), pixels);
            ushort flat = Sample(coefficients[block * 64] * 0.125f);
            for (int j = 0; j < 8; j++)
            {
                var row = dst.AsSpan(stride * (y + j) + x, 8);
                if (!detail[block]) row.Fill(flat);
                else for (int i = 0; i < 8; i++) row[i] = Sample(pixels[j * 8 + i]);
            }
        }
    }
}
