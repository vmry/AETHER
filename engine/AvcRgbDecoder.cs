using System.Runtime.CompilerServices;

namespace AETHER.Engine;

/// <summary>
/// Stateful 8-, 10- and 12-bit AVC High 4:4:4 Predictive decoder for tagged GBR or YCbCr. One
/// progressive slice per picture, up to four short-term references, display order I/P.
/// The caller supplies SPS and PPS before the first IDR (also after seeking).
/// Unsupported syntax or a corrupt picture invalidates the prediction chain.
/// </summary>
public sealed partial class AvcRgbDecoder
{
    private readonly int width, height, pitch, rows, columns, grid, planeCells;
    private readonly Cell[] cells;
    private readonly Macro[] macro;
    private readonly byte[] count;
    private readonly int[] weight = new int[3*ReferenceLimit], offset = new int[3*ReferenceLimit], denominator = new int[3];
    private byte[] rbsp = [];
    private int pos, limit, tail, lastDelta;
    private int sequence = -1, picture = -1, frameBits, expectedFrame, qpBase, qp;
    private bool ready, cabac, weighted, deblock, allow8, bypass, lossless, iSlice;
    private readonly int[] chromaOffset = new int[3];

    private struct Cell
    {
        public int X, Y, Dx, Dy;
        public byte Mode, Type, Ref;
        public readonly bool Inter => Type is InterMb or Skipped;
        public readonly bool Zero => Inter && Ref == 0 && (X | Y) == 0;
    }

    private struct Macro
    {
        public int Cbp, Dc, Qp;
        public byte Type;
        public bool Wide;
    }

    private const byte NxN = 1, Large = 2, Pcm = 3, InterMb = 4, Skipped = 5;

    public AvcRgbDecoder(int width, int height)
    {
        if (width <= 0 || width > 8192 || height <= 0 || height > 8192 || (long)width * height > 9_000_000)
            throw new InvalidDataException("AVC RGB dimensions");
        this.width = width;
        this.height = height;
        columns = (width + 15) / 16;
        rows = (height + 15) / 16;
        pitch = columns * 16;
        grid = columns * 4 + 2;
        planeCells = grid * (rows * 4 + 2);
        cells = new Cell[planeCells];
        count = new byte[3 * planeCells];
        macro = new Macro[(columns + 1) * (rows + 1)];
    }

    public byte[] Decode(ReadOnlySpan<byte> annexB, CancellationToken cancel = default)
    {
        bool predicted = ready;
        ready = false;
        Need(annexB.Length is > 4 and <= 67108864);
        bool seen = false, sps = false;
        int units = 0;
        while (!annexB.IsEmpty)
        {
            cancel.ThrowIfCancellationRequested();
            Need(++units <= 256);
            int start = annexB.IndexOf((ReadOnlySpan<byte>)[0,0,1]);
            Need(start >= 0 && start + 3 < annexB.Length);
            annexB = annexB[(start+3)..];
            int end = annexB.IndexOf((ReadOnlySpan<byte>)[0,0,1]);
            var nal = end < 0 ? annexB : annexB[..end];
            annexB = end < 0 ? [] : annexB[end..];
            Need(nal.Length > 0 && nal[0] < 128);
            int kind = nal[0] & 31;
            if (kind is 6 or 9 or 10 or 11 or 12) continue;
            Need(!seen && kind is 7 or 8 or 1 or 5);
            Unpack(nal[1..]);
            if (kind == 7)
            {
                Need(!sps);
                sps = true;
                ReadSequence();
            }
            else if (kind == 8) ReadPicture();
            else
            {
                bool idr = kind == 5;
                Need((nal[0] & 96) != 0 && (idr || predicted && !sps));
                Slice(idr, cancel);
                seen = true;
            }
        }
        Need(seen);
        var bgra = GC.AllocateUninitializedArray<byte>(width * height * 4);
        for (int y = 0; y < height; y++)
        {
            cancel.ThrowIfCancellationRequested();
            WriteRow(bgra.AsSpan(y*width*4,width*4), y*pitch);
        }
        RetainPicture();
        ready = true;
        return bgra;
    }

    private void Unpack(ReadOnlySpan<byte> data)
    {
        if (rbsp.Length < data.Length) rbsp = new byte[data.Length];
        int n = 0, zeros = 0;
        foreach (byte value in data)
        {
            if (zeros >= 2 && value == 3) { zeros = 0; continue; }
            rbsp[n++] = value;
            zeros = value == 0 ? zeros + 1 : 0;
        }
        pos = 0;
        limit = n * 8;
        while (n > 0 && rbsp[n-1] == 0) n--;
        Need(n > 0);
        tail = n * 8 - 1 - System.Numerics.BitOperations.TrailingZeroCount((uint)rbsp[n-1]);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Need(bool condition)
    {
        if (!condition) throw new InvalidDataException("Invalid or unsupported AVC RGB syntax");
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Bit()
    {
        Need(pos < limit);
        int p = pos++;
        return (rbsp[p >> 3] >> (7-(p & 7))) & 1;
    }

    private int Bits(int n)
    {
        Need((uint)n <= 30 && n <= limit - pos);
        int v = 0;
        while (n > 0)
        {
            int k = Math.Min(8-(pos&7), n);
            v = (v << k) | ((rbsp[pos>>3] >> (8-(pos&7)-k)) & ((1<<k)-1));
            pos += k;
            n -= k;
        }
        return v;
    }
    private int Ue()
    {
        int n = 0;
        while (Bit() == 0) Need(++n <= 25);
        return (1<<n) - 1 + Bits(n);
    }
    private int Se()
    {
        int t = Ue();
        return (t&1) != 0 ? (t+1)/2 : -t/2;
    }

    private void ReadSequence()
    {
        picture = -1;
        Need(Bits(8) == 244);
        Bits(16);
        int id = Ue();
        Need(id <= 31 && Ue() == 3 && Bit() == 0);
        int bits = Ue()+8;
        Need(Ue()+8 == bits);
        bypass = Bit() != 0;
        Need(Bit() == 0);
        frameBits = Ue() + 4;
        Need(frameBits <= 16 && Ue() == 2);
        int refs = Ue();
        Need(Bit() == 0);
        Need(Ue()+1 == columns && Ue()+1 == rows && Bit() == 1);
        Bit();
        int right = 0, bottom = 0;
        if (Bit() != 0)
        {
            Need(Ue() == 0);
            right = Ue();
            Need(Ue() == 0);
            bottom = Ue();
        }
        Need(pitch-right == width && rows*16-bottom == height);
        // Never guess the matrix of an untagged 4:4:4 track.
        Need(Bit() == 1);
        if (Bit() == 1 && Bits(8) == 255) { Bits(16); Bits(16); }
        if (Bit() == 1) Bit();
        Need(Bit() == 1);
        Bits(3);
        bool full = Bit() != 0;
        Need(Bit() == 1);
        Bits(8);
        int transfer = Bits(8), matrixCode = Bits(8);
        Need(transfer is 1 or 2 or 4 or 5 or 6 or 7 or 13 or 14 or 15);
        Need(pos <= tail);
        SetMatrix(bits,matrixCode,full);
        Format(bits,refs);
        sequence = id;
    }

    private void ReadPicture()
    {
        picture = -1;
        int id = Ue();
        Need(id < 256 && Ue() == sequence);
        cabac = Bit() == 1;
        Need(Bit() == 0 && Ue() == 0);
        ppsRefs = Ue()+1;
        Need(ppsRefs <= 32);
        Ue();
        weighted = Bit() == 1;
        Bits(2);
        qpBase = 26 + Se();
        Need(qpBase >= -qpAdjust && qpBase <= 51);
        Se();
        chromaOffset[1] = chromaOffset[2] = Se();
        deblock = Bit() == 1;
        Need(Bits(2) == 0);
        allow8 = false;
        if (pos < tail)
        {
            allow8 = Bit() == 1;
            Need(Bit() == 0);
            chromaOffset[2] = Se();
        }
        Need(pos == tail && Math.Abs(chromaOffset[1]) <= 12 && Math.Abs(chromaOffset[2]) <= 12);
        picture = id;
    }

    private void Slice(bool idr, CancellationToken cancellation)
    {
        Need(Ue() == 0);
        int type = Ue();
        Need(type is 0 or 2 or 5 or 7 && Ue() == picture);
        iSlice = type % 5 == 2;
        int frame = Bits(frameBits);
        Need(idr ? iSlice && frame == 0 : frame == expectedFrame);
        expectedFrame = (frame+1) & ((1<<frameBits)-1);
        if (idr) { Ue(); kept = 0; }
        if (!iSlice)
        {
            active = Bit() != 0 ? Ue()+1 : ppsRefs;
            BuildList();
            if (weighted)
            {
                denominator[0] = Ue();
                denominator[1] = denominator[2] = Ue();
                Need(denominator[0] <= 7 && denominator[1] <= 7);
                for (int r = 0; r < active; r++)
                for (int c = 0; c < 3; )
                {
                    bool custom = Bit() == 1;
                    int stop = c == 0 ? 1 : 3;
                    for (; c < stop; c++)
                    {
                        int index = r*3+c;
                        weight[index] = custom ? Se() : 1 << denominator[c];
                        offset[index] = custom ? Se() : 0;
                        Need(weight[index] is >= -128 and <= 128 && offset[index] is >= -128 and < 128);
                    }
                }
            }
        }
        if (idr) { Bit(); Need(Bit() == 0); }
        else Need(Bit() == 0);
        int init = !cabac || iSlice ? 0 : Ue() + 1;
        qp = qpBase + Se();
        Need(qp >= -qpAdjust && qp <= 51 && init < 4);
        lastDelta = 0;
        lossless = qp == -qpAdjust && bypass;
        int disabled = deblock ? Ue() : 0;
        Need(disabled <= 2);
        int alpha = 0, beta = 0;
        if (deblock && disabled != 1)
        {
            alpha = 2*Se();
            beta = 2*Se();
            Need(Math.Abs(alpha) <= 12 && Math.Abs(beta) <= 12);
        }
        if (cabac)
        {
            while ((pos & 7) != 0) Need(Bit() == 1);
            InitArithmetic(init);
        }
        Array.Clear(cells);
        Array.Clear(count);
        Array.Clear(macro);
        int skip = -1, total = rows * columns;
        for (int i = 0; i < total; i++)
        {
            if (i % columns == 0) cancellation.ThrowIfCancellationRequested();
            int m = i + columns + 2 + i/columns;
            int k = (4*(i/columns)+1) * grid + (i%columns)*4 + 1;
            int at = i/columns*16*pitch + i%columns*16;
            if (!iSlice)
            {
                if (cabac) skip = SkipBin(m);
                else if (skip < 0) { skip = Ue(); Need(skip <= total - i); }
            }
            ReadMacro(m, k, at, skip-- > 0);
            macro[m].Qp = macro[m].Type == Pcm ? 0 : qp;
            if (cabac) Need(EndBin() == (i == total-1));
        }
        if (!cabac) Need(pos == tail);
        if (disabled != 1) Deblock(alpha,beta,cancellation);
    }

    private static int X4(int n) => (n & 1) + ((n >> 1) & 2);
    private static int Y4(int n) => ((n >> 1) & 1) + ((n >> 2) & 2);

    private void ReadMacro(int m, int k, int at, bool skip)
    {
        ref var mb = ref macro[m];
        if (skip)
        {
            lastDelta = 0;
            mb.Type = Skipped;
            Partition(k, at, 4, 4, true);
            return;
        }
        int type = cabac ? MacroType(m) : Ue() - (iSlice ? 0 : 5);
        Need(type is >= -5 and <= 25);
        mb.Type = type switch { < 0 => InterMb, 0 => NxN, 25 => Pcm, _ => Large };
        int mode = (type-1)&3;
        bool canWide = allow8;
        if (type < 0) canWide &= Motion(k, at, type+5);
        else if (mb.Type == Pcm)
        {
            lastDelta = 0;
            // Some encoders finish the CABAC byte with a low stop bit.
            int alignment = Bits((8-(pos&7))&7);
            Need(alignment == 0 || cabac && alignment == 1);
            for (int c = 0; c < 3; c++)
            {
                for (int y = 0; y < 16; y++)
                {
                    for (int x = 0; x < 16; x++) target[c][at+y*pitch+x] = Bits(depth);
                }
                for (int y = 0; y < 4; y++)
                    count.AsSpan(c*planeCells+k+y*grid,4).Fill(16);
            }
            Fill(k,4,4,new Cell { Type = Pcm });
            mb.Dc = 7; mb.Cbp = 15;
            if (cabac) StartRange();
            return;
        }
        else if (mb.Type == Large)
        {
            Need(type <= 4 || type is >= 13 and <= 16);
            Fill(k, 4, 4, new Cell { Type = Large });
        }
        else
        {
            mb.Wide = allow8 && WideFlag(m);
            int size = mb.Wide ? 2 : 1;
            for (int n = 0; n < 16; n += size*size)
            {
                int j = k + X4(n) + Y4(n)*grid;
                var left = cells[j-1]; var top = cells[j-grid];
                int predicted = left.Type == 0 || top.Type == 0 ? 2 :
                    Math.Min(left.Type == NxN ? left.Mode : 2, top.Type == NxN ? top.Mode : 2);
                bool same = (cabac ? Bin(68) : Bit()) != 0;
                if (!same)
                {
                    int rem = cabac ? Bin(69) + 2*Bin(69) + 4*Bin(69) : Bits(3);
                    predicted = rem >= predicted ? rem+1 : rem;
                }
                Fill(j, size, size, new Cell { Type = NxN, Mode = (byte)predicted });
            }
        }
        if (mb.Type == Large) mb.Cbp = type >= 13 ? 15 : 0;
        else
        {
            ReadOnlySpan<byte> intra = [15,0,7,11,13,14,3,5,10,12,1,2,4,8,6,9];
            ReadOnlySpan<byte> inter = [0,1,2,4,8,3,5,10,12,15,7,11,13,14,6,9];
            if (cabac) mb.Cbp = Pattern(m);
            else
            {
                int n = Ue();
                Need(n < 16);
                mb.Cbp = (type < 0 ? inter : intra)[n];
            }
            if (type < 0 && mb.Cbp != 0 && canWide) mb.Wide = WideFlag(m);
        }
        if (mb.Cbp != 0 || mb.Type == Large)
        {
            int delta = cabac ? Delta() : Se();
            int half = 26 + qpAdjust/2;
            Need(delta >= -half && delta < half);
            lastDelta = delta;
            qp = (qp + delta + qpAdjust + half*2) % (half*2) - qpAdjust;
            lossless = qp == -qpAdjust && bypass;
        }
        else lastDelta = 0;
        for (int c = 0; c < 3; c++) Reconstruct(m, k, at, c, mode);
    }

    private void Fill(int k, int w, int h, Cell value)
    {
        for (int y = 0; y < h; y++)
            cells.AsSpan(k+y*grid,w).Fill(value);
    }

    // H.264 8.2.4. Use the implicit newest-first order unless explicitly
    // reordered. A weighted duplicate may refer to a frame already selected.
    private void BuildList()
    {
        Need(active <= ReferenceLimit && kept > 0);
        Span<int> order = stackalloc int[ReferenceLimit*2];
        int n = kept;
        for (int i = 0; i < n; i++) order[i] = i;
        if (Bit() != 0)
        {
            int age = 0;
            for (int at = 0; ; at++)
            {
                int op = Ue();
                if (op == 3) break;
                Need(at < active && op <= 1);
                int distance = Ue()+1;
                Need(distance <= (1<<frameBits));
                age = (age + (op == 0 ? distance : -distance)) & ((1<<frameBits)-1);
                Need(age > 0 && age <= kept && at <= n);
                int selected = age-1;
                int end = at;
                while (end < n && order[end] != selected) end++;
                order.Slice(at,end-at).CopyTo(order[(at+1)..]);
                if (end == n) n++;
                order[at] = selected;
            }
        }
        Need(n >= active);
        order[..active].CopyTo(list);
    }

    private void ReferenceIndex(int at, int w, int h, bool implicitZero)
    {
        int r = 0;
        if (!implicitZero && active > 1)
        {
            if (cabac)
            {
                int ctx = (cells[at-1].Ref > 0 ? 1 : 0) + (cells[at-grid].Ref > 0 ? 2 : 0);
                while (Bin(54+ctx) != 0)
                {
                    Need(++r < active);
                    ctx = r == 1 ? 4 : 5;
                }
            }
            else r = active == 2 ? 1-Bit() : Ue();
            Need(r < active);
        }
        // Type remains unavailable until its motion vector has been decoded.
        Fill(at, w, h, new Cell { Ref = (byte)r });
    }

    private bool Motion(int k, int at, int partition)
    {
        if (partition < 3)
        {
            int w = partition == 2 ? 2 : 4;
            int h = partition == 1 ? 2 : 4;
            for (int y = 0; y < 4; y += h)
            for (int x = 0; x < 4; x += w)
                ReferenceIndex(k+y*grid+x, w, h, false);
            for (int y = 0; y < 4; y += h)
            for (int x = 0; x < 4; x += w)
                Partition(k+y*grid+x, at+4*(y*pitch+x), w, h, false);
            return true;
        }
        Span<int> parts = stackalloc int[4];
        bool wide = true;
        for (int i = 0; i < 4; i++)
        {
            int p = cabac ? Bin(21) == 1 ? 0 : Bin(22) == 0 ? 1 : 3-Bin(23) : Ue();
            Need(p <= 3);
            parts[i] = p;
            wide &= p == 0;
        }
        for (int i = 0; i < 4; i++)
            ReferenceIndex(k+(i&2)*grid+(i&1)*2, 2, 2, partition == 4);
        for (int i = 0; i < 4; i++)
        {
            int w = (parts[i] & 2) != 0 ? 1 : 2, h = (parts[i] & 1) != 0 ? 1 : 2;
            for (int y = i&2; y < (i&2)+2; y += h)
            for (int x = (i&1)*2; x < (i&1)*2+2; x += w)
                Partition(k+y*grid+x, at+4*(y*pitch+x), w, h, false);
        }
        return wide;
    }

    private static int Median(int x, int y, int z) => Math.Max(Math.Min(x,y),Math.Min(Math.Max(x,y),z));
    private void Partition(int k, int at, int w, int h, bool skip)
    {
        Cell a = cells[k-1], b = cells[k-grid], c = cells[k-grid+w];
        if (c.Type == 0) c = cells[k-grid-1];
        byte r = skip ? (byte)0 : cells[k].Ref;
        Cell mv = new() { Type = skip ? Skipped : InterMb, Ref = r };
        if (!skip || a.Type != 0 && b.Type != 0 && !a.Zero && !b.Zero)
        {
            Cell special = (w,h) switch
            {
                (4,2) => at/pitch % 16 == 0 ? b : a,
                (2,4) => at%16 == 0 ? a : c,
                _ => default
            };
            if (!special.Inter || special.Ref != r)
            {
                bool aa = a.Inter && a.Ref == r, bb = b.Inter && b.Ref == r, cc = c.Inter && c.Ref == r;
                if ((aa?1:0)+(bb?1:0)+(cc?1:0) == 1) special = aa ? a : bb ? b : c;
                else special = b.Type == 0 && c.Type == 0 ? a : default;
            }
            mv.X = special.Inter ? special.X : Median(a.X,b.X,c.X);
            mv.Y = special.Inter ? special.Y : Median(a.Y,b.Y,c.Y);
        }
        if (!skip)
        {
            mv.Dx = cabac ? Difference(40, a.Dx, b.Dx) : Se();
            mv.Dy = cabac ? Difference(47, a.Dy, b.Dy) : Se();
            Need(Math.Abs(mv.Dx) < 32768 && Math.Abs(mv.Dy) < 32768);
            mv.X = (short)(mv.X+mv.Dx);
            mv.Y = (short)(mv.Y+mv.Dy);
        }
        Fill(k,w,h,mv);
        int sx = at%pitch + (mv.X>>2), sy = at/pitch + (mv.Y>>2);
        for (int p = 0; p < 3; p++)
        {
            int wi = r*3+p;
            var src = history[list[r]][p];
            bool adjust = weighted && (weight[wi] != (1 << denominator[p]) || offset[wi] != 0);
            for (int y = 0, dest = at; y < h*4; y++, dest+=pitch)
            {
                if (!adjust && ((mv.X | mv.Y) & 3) == 0 && sx >= 0 && sx+w*4 <= pitch)
                {
                    src.CopyTo(Math.Clamp(sy+y,0,16*rows-1)*pitch+sx,target[p],dest,w*4);
                    continue;
                }
                for (int x = 0; x < w*4; x++)
                {
                    int v = Quarter(src, sx+x, sy+y, mv.X&3, mv.Y&3);
                    if (adjust)
                        v = ((v*weight[wi] + ((1 << denominator[p])>>1)) >> denominator[p]) + (offset[wi] << (depth-8));
                    target[p][dest+x] = Clip(v);
                }
            }
        }
    }

    private int Clip(int n) => Math.Clamp(n,0,maxSample);

    // All three GBR planes have luma sample geometry, including the separable
    // six-tap interpolation and the unrounded intermediate diagonal samples.
    private int Quarter(Plane src, int x, int y, int dx, int dy)
    {
        int V(int i, int j) => src[Math.Clamp(j,0,rows*16-1)*pitch + Math.Clamp(i,0,pitch-1)];
        static int Tap(int a,int b,int c,int d,int e,int f) => a+f - 5*(b+e) + 20*(c+d);
        int H(int j) => Tap(V(x-2,j),V(x-1,j),V(x,j),V(x+1,j),V(x+2,j),V(x+3,j));
        if ((dx | dy) == 0) return V(x,y);
        int i = x+(dx>>1), j = y+(dy>>1);
        int hor = Clip((H(j)+16)>>5);
        if (dy == 0) return dx == 2 ? hor : (hor+V(i,y)+1)>>1;
        int ver = Clip((Tap(V(i,y-2),V(i,y-1),V(i,y),V(i,y+1),V(i,y+2),V(i,y+3))+16)>>5);
        if (dx == 0) return dy == 2 ? ver : (ver+V(x,j)+1)>>1;
        if (dx != 2 && dy != 2) return (hor+ver+1)>>1;
        int both = Clip((Tap(H(y-2),H(y-1),H(y),H(y+1),H(y+2),H(y+3))+512)>>10);
        return dx == dy ? both : (both+(dx == 2 ? hor : ver)+1)>>1;
    }

    private static ReadOnlySpan<byte> Scan4 => [0,1,4,8,5,2,3,6,9,12,13,10,7,11,14,15];
    private static ReadOnlySpan<byte> Scan8 =>
    [
        0,1,8,16,9,2,3,10,17,24,32,25,18,11,4,5,
        12,19,26,33,40,48,41,34,27,20,13,6,7,14,21,28,
        35,42,49,56,57,50,43,36,29,22,15,23,30,37,44,51,
        58,59,52,45,38,31,39,46,53,60,61,54,47,55,62,63
    ];
    private static ReadOnlySpan<byte> Scale => [10,13,16, 11,14,18, 13,16,20, 14,18,23, 16,20,25, 18,23,29];
    private static int PlaneQp(int q, int adjust)
    {
        ReadOnlySpan<byte> chroma = [29,30,31,32,32,33,34,34,35,35,36,36,37,37,37,38,38,38,39,39,39,39];
        return q >= 30 ? chroma[Math.Min(q,51)-30] : Math.Max(-adjust,q);
    }

    private void Reconstruct(int m, int k, int at, int c, int mode)
    {
        ref var mb = ref macro[m];
        bool large = mb.Type == Large, intra = mb.Type != InterMb;
        int q = qpAdjust + (c == 0 ? qp : PlaneQp(qp+chromaOffset[c],qpAdjust));
        var plane = target[c];
        Span<int> dc = stackalloc int[16], coeff = stackalloc int[64];
        if (large)
        {
            dc.Clear();
            if (cabac) ArithmeticBlock(m,k,c,0,dc,Scan4);
            else VlcBlock(k,c,dc,Scan4);
            if (!lossless)
            {
                Butterfly(dc,true);
                int factor = Scale[q%6*3] << (q/6);
                for (int i = 0; i < 16; i++)
                {
                    long sample = ((long)dc[i]*factor+2)>>2;
                    Need(sample >= -(1L<<(depth+7)) && sample < (1L<<(depth+7)));
                    dc[i] = (int)sample;
                }
            }
            Predict(plane, at, 16, mode, false);
        }
        int size = mb.Wide ? 8 : 4;
        for (int n = 0; n < 16; n += mb.Wide ? 4 : 1)
        {
            int x = X4(n), y = Y4(n);
            int j = k+y*grid+x, a = at+4*(y*pitch+x);
            if (mb.Type == NxN)
            {
                mode = cells[j].Mode;
                bool extra = (a%pitch + 2*size <= pitch)
                    && (mb.Wide ? n != 12 : n is not (3 or 7 or 11 or 13 or 15));
                Predict(plane,a,size,mode,extra);
            }
            bool dpcm = lossless && intra && mode < 2;
            int dcValue = large ? dc[y*4+x] : 0;
            bool coded = (mb.Cbp & (1<<(n/4))) != 0;
            if (!coded && dcValue == 0 && !dpcm) continue;
            var block = coeff[..(size*size)];
            block.Clear();
            if (coded)
            {
                if (cabac)
                    ArithmeticBlock(m,j,c,mb.Wide ? 3 : large ? 1 : 2,block,mb.Wide ? Scan8 : large ? Scan4[1..] : Scan4);
                else if (mb.Wide)
                {
                    for (int r = 0; r < 4; r++)
                    {
                        int sub = j+(r&1)+(r>>1)*grid;
                        count[c*planeCells+sub] = VlcBlock(sub,c,block,Scan4,r);
                    }
                }
                else count[c*planeCells+j] = VlcBlock(j,c,block,large ? Scan4[1..] : Scan4);
            }
            if (large) block[0] = dcValue;
            if (!lossless && mb.Wide) Transform8(block,q);
            else if (!lossless)
            {
                for (int t = large ? 1 : 0; t < 16; t++)
                {
                    long sample = (long)block[t] * (Scale[q%6*3 + (t&1) + ((t>>2)&1)] << (q/6));
                    Need(sample >= -(1L<<(depth+7)) && sample < (1L<<(depth+7)));
                    block[t] = (int)sample;
                }
                Butterfly(block,false);
            }
            for (int v = 0, t = 0; v < size; v++)
            for (int u = 0; u < size; u++, t++)
            {
                int addr = a+v*pitch+u;
                bool prior = dpcm && (mode == 0 ? v != 0 || large && y != 0 : u != 0 || large && x != 0);
                int pred = prior ? plane[addr - (mode == 0 ? pitch : 1)] : plane[addr];
                int value = pred + (lossless ? block[t] : (block[t]+32)>>6);
                plane[addr] = Clip(value);
            }
        }
    }

    private static void Butterfly(Span<int> v, bool hadamard)
    {
        for (int step = 1; step <= 4; step *= 4)
        for (int i = 0; i < 4; i++)
        {
            int p = step == 1 ? i*4 : i;
            int a = v[p], b = v[p+step], c = v[p+2*step], d = v[p+3*step];
            if (hadamard)
            {
                v[p] = a+b+c+d;
                v[p+step] = a+b-c-d;
                v[p+2*step] = a-b-c+d;
                v[p+3*step] = a-b+c-d;
            }
            else
            {
                int odd1 = b+(d>>1), odd2 = (b>>1)-d;
                v[p] = a+c+odd1;
                v[p+step] = a-c+odd2;
                v[p+2*step] = a-c-odd2;
                v[p+3*step] = a+c-odd1;
            }
        }
    }

    private static int Smooth(int a, int b, int c) => (a+2*b+c+2)>>2;
    private void Predict(Plane plane, int a, int n, int mode, bool extra)
    {
        int middle = 1 << (depth-1);
        bool top = a >= pitch, left = a%pitch != 0;
        Need(mode switch
        {
            0 or 7 => top,
            1 or 8 => left,
            2 => true,
            3 when n < 16 => top,
            _ => top && left
        });
        // Positive offsets from corner hold top samples. Negative offsets
        // hold the left column. Repeat the edge if top right is unavailable.
        const int center = 20;
        Span<int> e = stackalloc int[42];
        e[center] = top && left ? plane[a-pitch-1] : middle;
        for (int i = 1; i <= n; i++)
        {
            e[center+i] = top ? plane[a-pitch+i-1] : middle;
            e[center-i] = left ? plane[a+(i-1)*pitch-1] : middle;
        }
        if (n < 16)
        {
            for (int i = 1; i <= n; i++)
                e[center+n+i] = extra && top ? plane[a-pitch+n+i-1] : e[center+n];
            if (n == 8)
            {
                int corner = e[center];
                for (int dir = -1; dir <= 1; dir += 2)
                {
                    int end = dir == 1 ? 16 : 8;
                    int last = top && left ? corner : e[center+dir];
                    for (int i = 1; i <= end; i++)
                    {
                        int j = center+dir*i, v = e[j], next = i == end ? v : e[j+dir];
                        if (i == 1 && top && left) e[center] += v;
                        e[j] = Smooth(last,v,next);
                        last = v;
                    }
                }
                if (top && left) e[center] = (e[center]+corner+2)>>2;
            }
            e[center+2*n+1] = e[center+2*n];
            for (int i = 1; i <= n+1; i++) e[center-n-i] = e[center-n];
        }
        int dc = middle, baseVal = 0, slopeX = 0, slopeY = 0;
        if (mode == 2 && (top || left))
        {
            int sum = 0, len = top && left ? 2*n : n;
            for (int i = 1; i <= n; i++) sum += (top ? e[center+i] : 0) + (left ? e[center-i] : 0);
            dc = (sum + len/2)/len;
        }
        if (mode == 3 && n == 16)
        {
            for (int i = 1; i <= 8; i++)
            {
                slopeX += i*(e[center+8+i]-e[center+8-i]);
                slopeY += i*(e[center-8-i]-e[center-8+i]);
            }
            slopeX = (5*slopeX + 32)>>6;
            slopeY = (5*slopeY + 32)>>6;
            baseVal = 16*(e[center+16]+e[center-16]+1) - 7*(slopeX+slopeY);
        }
        for (int y = 0; y < n; y++, a += pitch)
        {
            if (mode is 1 or 2)
            {
                plane.Fill(a,n,mode == 2 ? dc : e[center-1-y]);
                continue;
            }
            for (int x = 0; x < n; x++)
            {
                int v;
                if (mode == 0) v = e[center+1+x];
                else if (mode == 3 && n == 16) v = Clip((baseVal + x*slopeX + y*slopeY)>>5);
                else if (mode is 3 or 4)
                {
                    int j = center + (mode == 3 ? x+y+2 : x-y);
                    v = Smooth(e[j-1],e[j],e[j+1]);
                }
                else
                {
                    int dir = mode is 5 or 7 ? 1 : -1;
                    int u = dir == 1 ? x : y, w = dir == 1 ? y : x;
                    int z = mode <= 6 ? 2*u-w : 2*u+w+2;
                    if (z >= 0 && (z&1) == 0)
                    {
                        int j = center+dir*(z/2);
                        v = (e[j]+e[j+dir]+1)>>1;
                    }
                    else
                    {
                        int j = center+dir*(z < 0 ? z+1 : (z+1)/2);
                        v = Smooth(e[j-1],e[j],e[j+1]);
                    }
                }
                plane[a+x] = v;
            }
        }
    }
}
