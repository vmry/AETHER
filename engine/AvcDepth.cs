namespace AETHER.Engine;

public sealed partial class AvcRgbDecoder
{
    // Do not inflate the ordinary 8-bit path to 16-bit. Higher precision samples
    // are retained across prediction and reconstruction until the BGRA sink.
    private sealed class Plane
    {
        public readonly byte[]? Bytes;
        public readonly ushort[]? Words;
        public Plane(int length, bool high)
        {
            if (high) Words = new ushort[length];
            else Bytes = new byte[length];
        }
        public int this[int index]
        {
            get => Bytes != null ? Bytes[index] : Words![index];
            set
            {
                if (Bytes != null) Bytes[index] = (byte)value;
                else Words![index] = (ushort)value;
            }
        }
        internal void CopyTo(int source, Plane target, int offset, int n)
        {
            if (Bytes != null) Bytes.AsSpan(source,n).CopyTo(target.Bytes.AsSpan(offset,n));
            else Words.AsSpan(source,n).CopyTo(target.Words.AsSpan(offset,n));
        }
        internal void Fill(int start, int n, int value)
        {
            if (Bytes != null) Bytes.AsSpan(start,n).Fill((byte)value);
            else Words.AsSpan(start,n).Fill((ushort)value);
        }
    }

    private const int ReferenceLimit = 4;
    private Plane[] target = [];
    private readonly Plane[][] history = new Plane[ReferenceLimit][];
    private readonly int[] list = new int[ReferenceLimit];
    private int depth, maxSample, qpAdjust, refCount, kept, ppsRefs, active;
    public int BitDepth => ready ? depth : 0;

    private Plane[] AllocatePicture()
    {
        int n = pitch * rows * 16;
        return [new Plane(n,depth>8),new Plane(n,depth>8),new Plane(n,depth>8)];
    }

    private void Format(int bits, int references)
    {
        Need(bits is 8 or 10 or 12 && references <= ReferenceLimit);
        references = Math.Max(1, references);
        Need((long)pitch * rows * 16 * 3 * (bits == 8 ? 1 : 2) * (references+1) <= 144L*1024*1024);
        if (depth == bits && refCount == references) return;
        Array.Clear(history);
        kept = 0;
        depth = bits;
        qpAdjust = 6 * (depth-8);
        maxSample = (1 << depth)-1;
        refCount = references;
        target = AllocatePicture();
    }

    private void RetainPicture()
    {
        var next = history[refCount-1] ?? AllocatePicture();
        for (int j = refCount-1; j > 0; j--) history[j] = history[j-1];
        history[0] = target;
        kept = Math.Min(kept+1, refCount);
        target = next;
    }

    // Export one component of the most recently reconstructed frame with its
    // original precision. The caller owns the destination and no sample aliases
    // the reference list. Plane indices are G, B, R or Y, Cb, Cr in bitstream order.
    public void CopyComponent(int index, Span<ushort> output)
    {
        if (!ready || (uint)index >= 3 || output.Length != width*height)
            throw new InvalidOperationException("AVC component unavailable");
        var src = history[0][index];
        for (int y = 0; y < height; y++)
        {
            var row = output.Slice(y*width,width);
            if (src.Words != null) src.Words.AsSpan(y*pitch,width).CopyTo(row);
            else for (int x = 0; x < row.Length; x++) row[x] = src.Bytes![y*pitch+x];
        }
    }

    private int matrix, lift, bias, yScale, rV, gU, gV, bU;
    public string ColorName => depth == 0 ? "AVC 4:4:4" : matrix == 0 && depth == 8 ? "AVC RGB 4:4:4" :
        $"AVC {(matrix == 0 ? "RGB" : matrix == 1 ? "BT.709" : "BT.601")} 4:4:4 · {depth}-bit";

    // Full-resolution Cb/Cr. Derive a single fixed-point conversion from the
    // signalled matrix and legal/full range. Round once at the BGRA sink.
    private void SetMatrix(int bits, int code, bool full)
    {
        Need(code is 0 or 1 or 5 or 6 && (code != 0 || full));
        matrix = code;
        if (code == 0) return;
        double kr = code == 1 ? 0.2126 : 0.299;
        double kb = code == 1 ? 0.0722 : 0.114;
        double kg = 1-kr-kb;
        int scale = 1<<(bits-8), span = (1<<bits)-1;
        lift = full ? 0 : 16*scale;
        bias = 128*scale;
        const double unit = 255.0 * 65536;
        double cf = unit / (full ? span : 224*scale);
        yScale = (int)Math.Round(unit / (full ? span : 219*scale));
        rV = (int)Math.Round(2*(1-kr)*cf);
        bU = (int)Math.Round(2*(1-kb)*cf);
        gU = (int)Math.Round(-2*kb*(1-kb)/kg*cf);
        gV = (int)Math.Round(-2*kr*(1-kr)/kg*cf);
    }

    private void WriteRow(Span<byte> row, int a)
    {
        if (matrix != 0)
        {
            static byte Map(int sample) => (byte)Math.Clamp(sample>>16,0,255);
            for (int i=0; i<row.Length; i+=4,a++)
            {
                int y=(target[0][a]-lift)*yScale+32768;
                int u=target[1][a]-bias, v=target[2][a]-bias;
                row[i]=Map(y+u*bU);
                row[i+1]=Map(y+u*gU+v*gV);
                row[i+2]=Map(y+v*rV);
                row[i+3]=255;
            }
        }
        else if (depth == 8)
        {
            var blue = target[1].Bytes!;
            var green = target[0].Bytes!;
            var red = target[2].Bytes!;
            for (int i = 0; i < row.Length; i += 4, a++)
            {
                row[i] = blue[a]; row[i+1] = green[a]; row[i+2] = red[a]; row[i+3] = 255;
            }
        }
        else
        {
            var blue = target[1].Words!;
            var green = target[0].Words!;
            var red = target[2].Words!;
            int max = maxSample;
            byte Map(int sample) => (byte)((sample*255 + (max>>1))/max);
            for (int i = 0; i < row.Length; i += 4, a++)
            {
                row[i] = Map(blue[a]); row[i+1] = Map(green[a]); row[i+2] = Map(red[a]); row[i+3] = 255;
            }
        }
    }

    // ITU-T H.264 (08/2021) 8.5.9 and 8.5.13. Only flat scaling lists.
    private void Transform8(Span<int> b, int q)
    {
        ReadOnlySpan<byte> scale = [
            20,18,32,19,25,24, 22,19,35,21,28,26, 26,23,42,24,33,31,
            28,25,45,26,35,33, 32,28,51,30,40,38, 36,32,58,34,46,43
        ];
        ReadOnlySpan<byte> kind = [0,3,4,3, 3,1,5,1, 4,5,2,5, 3,1,5,1];
        int shift = q/6-2;
        for (int i = 0; i < 64; i++)
        {
            int v = b[i] * scale[q%6*6 + kind[(i&3)+((i>>1)&12)]];
            long scaled = shift >= 0 ? ((long)v << shift) : (v + (1<<(-shift-1)))>>-shift;
            Need(scaled >= -(1L<<(depth+7)) && scaled < (1L<<(depth+7)));
            b[i] = (int)scaled;
        }
        for (int step=1; step<=8; step*=8)
        for (int i=0; i<8; i++)
        {
            int p = step == 1 ? i*8 : i;
            int a=b[p], d=b[p+step], c=b[p+2*step], f=b[p+3*step];
            int e=b[p+4*step], h=b[p+5*step], g=b[p+6*step], j=b[p+7*step];
            int u=-f+h-j-(j>>1), v=d+j-f-(f>>1), w=-d+j+h+(h>>1), z=f+h+d+(d>>1);
            int even0=a+e+c+(g>>1), even2=a-e+(c>>1)-g, even4=a-e-(c>>1)+g, even6=a+e-c-(g>>1);
            int odd1=u+(z>>2), odd3=v+(w>>2), odd5=(v>>2)-w, odd7=z-(u>>2);
            b[p]        = even0+odd7; b[p+7*step] = even0-odd7;
            b[p+step]   = even2+odd5; b[p+6*step] = even2-odd5;
            b[p+2*step] = even4+odd3; b[p+5*step] = even4-odd3;
            b[p+3*step] = even6+odd1; b[p+4*step] = even6-odd1;
        }
    }
}
