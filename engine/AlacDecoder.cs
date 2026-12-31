using System.Buffers.Binary;
using System.Numerics;

namespace AETHER.Engine;

// A frame is independently decodable. Keep residuals signed until interlacing
// has been reversed, then restore uncompressed low bytes before normalising.
public sealed class AlacDecoder
{
    readonly int maximum, factor, initial, limit;
    public int Bits { get; }
    public int Channels { get; }
    public int Rate { get; }

    public AlacDecoder(ReadOnlySpan<byte> cookie)
    {
        Check(cookie.Length == 24);
        maximum = BinaryPrimitives.ReadInt32BigEndian(cookie);
        Bits = cookie[5]; factor = cookie[6]; initial = cookie[7]; limit = cookie[8];
        Channels = cookie[9]; Rate = BinaryPrimitives.ReadInt32BigEndian(cookie[20..]);
        Check(maximum is > 0 and <= 65536 && cookie[4] == 0 && Bits is 16 or 20 or 24 or 32 &&
              limit is >= 1 and <= 24 && Channels is 1 or 2 && Rate is >= 8000 and <= 384000);
    }
    static void Check(bool valid)
    {
        if (!valid) throw new InvalidDataException("Invalid ALAC frame or configuration");
    }
    ref struct Cursor(ReadOnlySpan<byte> input)
    {
        readonly ReadOnlySpan<byte> data = input;
        int offset;
        public uint Get(int n)
        {
            Check((uint)n <= 32 && data.Length * 8 - offset >= n);
            uint value = 0;
            while (n > 0)
            {
                int available = 8 - (offset & 7), take = Math.Min(available, n);
                value = (value << take) | (uint)((data[offset >> 3] >> (available - take)) & ((1 << take) - 1));
                offset += take; n -= take;
            }
            return value;
        }
        public uint Scalar(int k, int raw)
        {
            uint ones = 0;
            while (ones < 9 && Get(1) != 0) ones++;
            if (ones == 9) return Get(raw);
            if (k == 1) return ones;
            uint prefix = Get(k - 1);
            return ones * ((1u << k) - 1) + (prefix == 0 ? 0u : (prefix << 1) + Get(1) - 1);
        }
        public readonly int Remaining => data.Length * 8 - offset;
    }
    static int Signed(long value, int width) => (int)value << (32 - width) >> (32 - width);

    void Residual(ref Cursor bits, Span<int> samples, int width, int multiplier, CancellationToken token)
    {
        int history = initial;
        uint bias = 0;
        for (int i = 0; i < samples.Length;)
        {
            if ((i & 511) == 0) token.ThrowIfCancellationRequested();
            int k = Math.Min(limit, BitOperations.Log2((uint)(3 + (history >> 9))));
            uint code = bits.Scalar(k, width) + bias;
            bias = 0;
            samples[i++] = (int)(code >> 1) ^ -(int)(code & 1);
            history = code > 65535 ? 65535 : history + (int)code * multiplier - (int)(((long)history * multiplier) >> 9);
            if (history >= 128 || i == samples.Length) continue;
            k = Math.Min(limit, 7 - BitOperations.Log2((uint)history) + ((history + 16) >> 6));
            uint zeros = bits.Scalar(k, 16);
            Check(zeros <= samples.Length - i);
            i += (int)zeros; // fresh output buffers are zero-filled
            if (zeros < 65535) bias = 1;
            history = 0;
        }
    }

    static void Predict(Span<int> x, Span<short> weights, int shift, int width, CancellationToken token)
    {
        int order = weights.Length;
        if (order == 0) return;
        int warmup = order == 31 ? x.Length : Math.Min(x.Length, order + 1);
        for (int i = 1; i < warmup; i++) x[i] = Signed((long)x[i] + x[i - 1], width);
        if (order == 31) return;
        Check(shift > 0);
        for (int i = warmup; i < x.Length; i++)
        {
            if ((i & 511) == 0) token.ThrowIfCancellationRequested();
            int anchor = x[i - order - 1];
            long sum = 1L << (shift - 1);
            for (int j = 0; j < order; j++) sum += ((long)x[i - 1 - j] - anchor) * weights[j];
            long error = x[i];
            x[i] = Signed(anchor + (sum >> shift) + error, width);
            int direction = Math.Sign(error);
            for (int j = order - 1; j >= 0 && direction * error > 0; j--)
            {
                long difference = (long)anchor - x[i - 1 - j];
                int delta = direction * Math.Sign(difference);
                weights[j] -= (short)delta;
                error -= ((difference * delta) >> shift) * (order - j);
            }
        }
    }

    public int[] Decode(ReadOnlySpan<byte> packet, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        Check(packet.Length is >= 4 and <= 1048576);
        var src = new Cursor(packet);
        Check(src.Get(3) == Channels - 1);
        _ = src.Get(4);
        Check(src.Get(12) == 0);
        bool shortFrame = src.Get(1) != 0;
        int low = (int)src.Get(2) * 8;
        bool verbatim = src.Get(1) != 0;
        int count = shortFrame ? (int)src.Get(32) : maximum;
        Check(count > 0 && count <= maximum && low <= 16 && low < Bits);
        int[] output = new int[count * Channels];
        int normalise = 32 - Bits;
        if (verbatim)
        {
            Check(low == 0);
            for (int n = 0; n < output.Length; n++) output[n] = (int)src.Get(Bits) << normalise;
        }
        else
        {
            int width = Bits - low + Channels - 1;
            int shift = (int)src.Get(8), weight = (int)src.Get(8);
            Check(width <= 32 && shift <= 31 && (Channels == 2 || weight == 0));
            Span<int> mode = stackalloc int[2], q = stackalloc int[2], rice = stackalloc int[2], order = stackalloc int[2];
            Span<short> all = stackalloc short[64];
            for (int c = 0; c < Channels; c++)
            {
                mode[c] = (int)src.Get(4);
                Check(mode[c] is 0 or 15);
                q[c] = (int)src.Get(4);
                rice[c] = (int)src.Get(3) * factor / 4;
                order[c] = (int)src.Get(5);
                for (int i = 0; i < order[c]; i++) all[32 * c + i] = (short)src.Get(16);
            }
            if (low != 0)
                for (int n = 0; n < output.Length; n++) output[n] = (int)src.Get(low);
            var planes = new int[output.Length];
            for (int c = 0; c < Channels; c++)
            {
                var plane = planes.AsSpan(c * count, count);
                Residual(ref src, plane, width, rice[c], token);
                if (mode[c] == 15) Predict(plane, all[..31], 0, width, token);
                Predict(plane, all.Slice(32 * c, order[c]), q[c], width, token);
            }
            for (int i = 0, n = 0; i < count; i++, n += Channels)
            {
                int left = planes[i];
                if (Channels == 2)
                {
                    int right = planes[i + count];
                    if (weight != 0)
                    {
                        int side = right;
                        right = left - (int)(((long)side * weight) >> shift);
                        left = right + side;
                    }
                    output[n + 1] = ((right << low) | output[n + 1]) << normalise;
                }
                output[n] = ((left << low) | output[n]) << normalise;
            }
        }
        Check(src.Get(3) == 7 && src.Remaining < 8);
        return output;
    }
}
