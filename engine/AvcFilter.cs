namespace AETHER.Engine;

public sealed partial class AvcRgbDecoder
{
    // ITU-T H.264 (08/2021) 8.7.2, tables 8-16 and 8-17.
    // Indices 0..15 have zero thresholds, so they never pass the filter.
    private static ReadOnlySpan<byte> Alpha =>
        [4,4,5,6,7,8,9,10,12,13,15,17,20,22,25,28,32,36,40,45,50,56,63,71,80,90,101,113,127,144,162,182,203,226,255,255];
    private static ReadOnlySpan<byte> Beta =>
        [2,2,2,3,3,3,3,4,4,4,6,6,7,7,8,8,9,9,10,10,11,11,12,12,13,13,14,14,15,15,16,16,17,17,18,18];
    private static ReadOnlySpan<byte> Limits =>
    [
        0,0,0,0,0,0,0,1,1,1, 1,1,1,1,1,1,1,2,2,2,2,3,3,3,4,4,4,5,6,6,7,8,9,10,11,13,
        0,0,0,0,0,1,1,1,1,1, 1,1,1,1,1,2,2,2,2,3,3,3,4,4,5,5,6,7,8,8,10,11,12,13,15,17,
        0,1,1,1,1,1,1,1,1,1, 1,2,2,2,2,3,3,3,4,4,4,5,6,6,7,8,9,10,11,13,14,16,18,20,23,25
    ];

    private void Deblock(int alpha, int beta, CancellationToken cancel)
    {
        // Decode the entire picture before modifying neighbors used by
        // spatial prediction. Filter in raster order, vertical before horizontal.
        for (int y = 0; y < rows; y++)
        {
            cancel.ThrowIfCancellationRequested();
            for (int x = 0; x < columns; x++)
            {
                int m = (y+1)*(columns+1) + x+1;
                int k = (4*y+1)*grid + 4*x+1;
                int at = (y*pitch+x)*16;
                for (int direction=0; direction<2; direction++)
                {
                    bool vertical = direction == 0;
                    int jump = vertical ? 1 : pitch, along = vertical ? pitch : 1;
                    int cell = vertical ? 1 : grid, line = vertical ? grid : 1;
                    int first = (vertical ? x : y) == 0 ? 1 : 0;
                    for (int edge=first; edge<4; edge++)
                    {
                        if (macro[m].Wide && (edge&1) != 0) continue;
                        int other = edge == 0 ? m - (vertical ? 1 : columns+1) : m;
                        for (int section = 0; section < 4; section++)
                        {
                            int right = k + edge*cell + section*line;
                            int bs = Strength(right-cell,right,edge == 0,macro[other].Wide,macro[m].Wide);
                            if (bs == 0) continue;
                            int a = at + 4*(edge*jump + section*along);
                            for (int p = 0; p < 3; p++)
                            {
                                int q = macro[m].Qp, r = macro[other].Qp;
                                if (p != 0)
                                {
                                    q = PlaneQp(q+chromaOffset[p],qpAdjust);
                                    r = PlaneQp(r+chromaOffset[p],qpAdjust);
                                }
                                int avg = (q+r+1)>>1;
                                int ai = Math.Min(51,avg+alpha)-16, bi = Math.Min(51,avg+beta)-16;
                                if (ai < 0 || bi < 0) continue;
                                int shift = depth-8;
                                int tc = bs == 4 ? 0 : Limits[(bs-1)*36+ai] << shift;
                                for (int n = 0; n < 4; n++)
                                    Filter(target[p], a+n*along, jump, Alpha[ai]<<shift, Beta[bi]<<shift, bs == 4, tc);
                            }
                        }
                    }
                }
            }
        }
    }

    private bool Residual(int j, bool wide)
    {
        if (!wide || cabac) return count[j] != 0;
        j -= ((j-1)&1) + (((j/grid-1)&1)*grid);
        return (count[j]|count[j+1]|count[j+grid]|count[j+grid+1]) != 0;
    }

    private int Strength(int i, int j, bool boundary, bool wideI, bool wideJ)
    {
        var a = cells[i]; var b = cells[j];
        if (!a.Inter || !b.Inter) return boundary ? 4 : 3;
        if (Residual(i,wideI) || Residual(j,wideJ)) return 2;
        return list[a.Ref] != list[b.Ref] || Math.Abs(a.X-b.X) >= 4 || Math.Abs(a.Y-b.Y) >= 4 ? 1 : 0;
    }

    private void Filter(Plane src, int i, int step, int a, int b, bool strong, int limit)
    {
        int p0 = src[i-step], p1 = src[i-2*step], q0 = src[i], q1 = src[i+step];
        int dist = Math.Abs(p0-q0);
        if (dist >= a || Math.Abs(p1-p0) >= b || Math.Abs(q1-q0) >= b) return;
        int p2 = src[i-3*step], q2 = src[i+2*step];
        bool left = Math.Abs(p2-p0) < b, right = Math.Abs(q2-q0) < b;
        if (strong)
        {
            bool smooth = dist < (a>>2)+2;
            if (left && smooth)
            {
                src[i-step] = (p2+2*(p1+p0+q0)+q1+4)>>3;
                src[i-2*step] = (p2+p1+p0+q0+2)>>2;
                src[i-3*step] = (2*src[i-4*step]+3*p2+p1+p0+q0+4)>>3;
            }
            else src[i-step] = (2*p1+p0+q1+2)>>2;
            if (right && smooth)
            {
                src[i] = (q2+2*(q1+q0+p0)+p1+4)>>3;
                src[i+step] = (q2+q1+q0+p0+2)>>2;
                src[i+2*step] = (2*src[i+3*step]+3*q2+q1+q0+p0+4)>>3;
            }
            else src[i] = (2*q1+q0+p1+2)>>2;
        }
        else
        {
            int tc = limit + (left ? 1 : 0) + (right ? 1 : 0);
            int delta = Math.Clamp((4*(q0-p0)+p1-q1+4)>>3, -tc, tc);
            src[i-step] = Clip(p0+delta);
            src[i] = Clip(q0-delta);
            int avg = (p0+q0+1)>>1;
            if (left) src[i-2*step] = p1 + Math.Clamp(((p2+avg)>>1)-p1,-limit,limit);
            if (right) src[i+step] = q1 + Math.Clamp(((q2+avg)>>1)-q1,-limit,limit);
        }
    }
}
