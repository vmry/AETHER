using System.Runtime.CompilerServices;

namespace AETHER.Engine;

public sealed partial class AvcRgbDecoder
{
    private readonly byte[] state = new byte[1024];
    private int range, code;

    private void InitArithmetic(int init)
    {
        Seed(init,qp);
        StartRange();
    }

    private int Delta()
    {
        if (Bin(lastDelta == 0 ? 60 : 61) == 0) return 0;
        int n = 1;
        while (Bin(n == 1 ? 62 : 63) != 0) Need(++n <= 52+qpAdjust);
        return (n & 1) == 1 ? (n+1)/2 : -n/2;
    }

    private void StartRange()
    {
        range = 510;
        code = Bits(9);
        Need(code < range);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Normalize()
    {
        while (range < 256)
        {
            range <<= 1;
            code = 2*code + Bit();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Bin(int ctx)
    {
        int packed = state[ctx], index = packed >> 1, bit = packed & 1;
        int minority = Ranges[4*index + ((range >> 6)&3)];
        range -= minority;
        if (code >= range)
        {
            code -= range;
            range = minority;
            state[ctx] = (byte)(2*LowerState[index] + (index == 0 ? 1-bit : bit));
            bit ^= 1;
        }
        else if (index < 62) state[ctx] = (byte)(packed+2);
        Normalize();
        return bit;
    }

    private bool EndBin()
    {
        range -= 2;
        if (code >= range) return true;
        Normalize();
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Raw()
    {
        code = code*2 + Bit();
        if (code < range) return 0;
        code -= range;
        return 1;
    }

    private int Suffix(int k)
    {
        int value = 0;
        while (Raw() != 0)
        {
            Need(k <= 14);
            value += 1 << k++;
        }
        while (--k >= 0) value += Raw() << k;
        return value;
    }

    private int SkipBin(int m) => Bin(11 + (macro[m-1].Type is 0 or Skipped ? 0 : 1)
        + (macro[m-columns-1].Type is 0 or Skipped ? 0 : 1));

    private bool WideFlag(int m) => (cabac ? Bin(399 + (macro[m-1].Wide ? 1 : 0)
        + (macro[m-columns-1].Wide ? 1 : 0)) : Bit()) != 0;

    private int MacroType(int m)
    {
        if (!iSlice && Bin(14) == 0)
            return Bin(15) == 0 ? 3*Bin(16)-5 : -3-Bin(17);
        int start = iSlice ? 3 + (macro[m-1].Type is Large or Pcm ? 1 : 0)
            + (macro[m-columns-1].Type is Large or Pcm ? 1 : 0) : 17;
        if (Bin(start) == 0) return 0;
        if (EndBin()) return 25;
        int coded = Bin(iSlice ? 6 : 18);
        Need(Bin(iSlice ? 7 : 19) == 0);
        return 1 + coded*12 + 2*Bin(iSlice ? 9 : 20) + Bin(iSlice ? 10 : 20);
    }

    private int Pattern(int m)
    {
        var left = macro[m-1];
        var top = macro[m-columns-1];
        int l = left.Type == 0 ? 15 : left.Cbp;
        int t = top.Type == 0 ? 15 : top.Cbp;
        int a = Bin(76-((l>>1)&1)-(t&4)/2);
        int b = Bin(76-a-(t&8)/4);
        int c = Bin(76-((l>>3)&1)-2*a);
        int d = Bin(76-c-2*b);
        return a + 2*b + 4*c + 8*d;
    }

    private int Difference(int start, int a, int b)
    {
        int sum = Math.Abs(a)+Math.Abs(b);
        if (Bin(start + (sum < 3 ? 0 : sum <= 32 ? 1 : 2)) == 0) return 0;
        int v = 1;
        while (v < 9 && Bin(start+Math.Min(v+2,6)) != 0) v++;
        if (v == 9) v += Suffix(3);
        return Raw() == 0 ? v : -v;
    }

    // The four columns for each component are Intra16 DC, Intra16 AC, 4x4 and 8x8.
    private void ArithmeticBlock(int m, int j, int c, int kind, Span<int> block, ReadOnlySpan<byte> scan)
    {
        ReadOnlySpan<ushort> cbf = [85,89,93,1012, 460,464,468,1016, 472,476,480,1020];
        ReadOnlySpan<ushort> sig = [105,120,134,402, 484,499,513,660, 528,543,557,718];
        ReadOnlySpan<ushort> end = [166,181,195,417, 572,587,601,690, 616,631,645,748];
        ReadOnlySpan<ushort> mag = [227,237,247,426, 952,962,972,708, 982,992,1002,766];
        int cat = c*4+kind;
        int absent = macro[m].Type == InterMb ? 0 : 1;
        bool wide = kind == 3;
        int baseCell = j+c*planeCells;
        if (kind == 0)
        {
            var a = macro[m-1]; var b = macro[m-columns-1];
            int x = a.Type == 0 ? absent : (a.Dc>>c)&1;
            int y = b.Type == 0 ? absent : (b.Dc>>c)&1;
            if (Bin(cbf[cat]+x+2*y) == 0) return;
            macro[m].Dc |= 1<<c;
        }
        else
        {
            int min = wide ? 2 : 1;
            int x = cells[j-1].Type == 0 ? absent : count[baseCell-1] >= min ? 1 : 0;
            int y = cells[j-grid].Type == 0 ? absent : count[baseCell-grid] >= min ? 1 : 0;
            if (Bin(cbf[cat]+x+2*y) == 0) return;
            if (wide)
            {
                count[baseCell] = count[baseCell+1] = 2;
                count[baseCell+grid] = count[baseCell+grid+1] = 2;
            }
            else count[baseCell] = 1;
        }
        Span<byte> locations = stackalloc byte[64];
        int n = 0;
        for (int i = 0; i < scan.Length; i++)
        {
            if (i == scan.Length-1)
            {
                locations[n++] = scan[i];
                break;
            }
            if (Bin(sig[cat]+(wide ? Significance8[i] : i)) == 0) continue;
            locations[n++] = scan[i];
            if (Bin(end[cat]+(wide ? Last8[i] : i)) != 0) break;
        }
        int ones = 0, larger = 0, start = mag[cat];
        while (n > 0)
        {
            int v = 1;
            if (Bin(start+(larger == 0 ? Math.Min(ones+1,4) : 0)) != 0)
            {
                int ctx = start+5+Math.Min(larger,4);
                v = 2;
                while (v < 15 && Bin(ctx) != 0) v++;
                if (v == 15) v += Suffix(0);
                larger++;
            }
            else ones++;
            block[locations[--n]] = Raw() == 0 ? v : -v;
        }
    }

    private static class Vlc
    {
        internal static readonly short[][] Tokens = Trees(TokenCodes);
        internal static readonly short[][] Zeros = Trees(ZerosCodes);
        internal static readonly short[][] Run = Trees(RunsCodes);
        private static short[][] Trees(string[] tables)
        {
            short[][] all = new short[tables.Length][];
            for (int i = 0; i < all.Length; i++)
            {
                var codes = tables[i].Split(' ');
                short[] edges = new short[4*codes.Length];
                int next = 2;
                for (int symbol = 0; symbol < codes.Length; symbol++)
                {
                    if (codes[symbol] == "-") continue;
                    int node = 0;
                    foreach (char bit in codes[symbol])
                    {
                        ref short edge = ref edges[node+bit-'0'];
                        if (edge == 0) { edge = (short)next; next += 2; }
                        node = edge;
                    }
                    // Replace the terminal pointer by a negative leaf. Tree construction
                    // runs once, before the first CAVLC picture is decoded.
                    int parent = Array.IndexOf(edges,(short)node);
                    edges[parent] = (short)~symbol;
                }
                all[i] = edges;
            }
            return all;
        }
    }

    private int Symbol(short[] tree)
    {
        int node = 0;
        do
        {
            node = tree[node+Bit()];
            Need(node != 0);
        } while (node >= 0);
        return ~node;
    }

    private byte VlcBlock(int j, int c, Span<int> block, ReadOnlySpan<byte> scan, int interleave = -1)
    {
        int k = c*planeCells + j;
        int a = cells[j-1].Type == 0 ? -1 : count[k-1];
        int b = cells[j-grid].Type == 0 ? -1 : count[k-grid];
        int n = a < 0 || b < 0 ? Math.Max(a,b) : (a+b+1)>>1;
        int token;
        if (n >= 8)
        {
            int bits = Bits(6);
            token = bits == 3 ? 0 : bits+4;
        }
        else token = Symbol(Vlc.Tokens[n < 2 ? 0 : n < 4 ? 1 : 2]);
        if (token == 0) return 0;
        int total = token>>2, trailing = token&3;
        Need(total <= scan.Length && trailing <= total);
        Span<int> levels = stackalloc int[16];
        int suffix = total > 10 && trailing < 3 ? 1 : 0;
        for (int i = 0; i < trailing; i++) levels[i] = 1-2*Bit();
        for (int i = trailing; i < total; i++)
        {
            int prefix = 0;
            while (Bit() == 0) Need(++prefix <= 23);
            int length = prefix >= 15 ? prefix-3 : prefix == 14 && suffix == 0 ? 4 : suffix;
            int value = (Math.Min(prefix,15) << suffix) + Bits(length);
            if (prefix >= 15 && suffix == 0) value += 15;
            if (prefix >= 16) value += (1<<(prefix-3))-4096;
            if (i == trailing && trailing < 3) value += 2;
            int level = (value>>1)+1;
            Need(level <= 32768);
            levels[i] = (value&1)==0 ? level : -level;
            if (suffix == 0) suffix++;
            if (suffix < 6 && level > (3 << (suffix-1))) suffix++;
        }
        int zeros = total == scan.Length ? 0 : Symbol(Vlc.Zeros[total-1]);
        Need(zeros+total <= scan.Length);
        for (int i = 0; i < total; i++)
        {
            int u = zeros+total-i-1;
            block[interleave < 0 ? scan[u] : Scan8[4*u+interleave]] = levels[i];
            if (i+1 < total && zeros > 0)
            {
                zeros -= Symbol(Vlc.Run[Math.Min(zeros,7)-1]);
                Need(zeros >= 0);
            }
        }
        return (byte)total;
    }
}
