namespace AETHER.Engine;

// A generation belongs to exactly one surface, not a provider or process.
public sealed class Epoch
{
    long current;
    public long Advance()=>Interlocked.Increment(ref current);
    public bool Owns(long generation)=>Volatile.Read(ref current)==generation;
}

public sealed class ProgressWatch
{
    double lastClock,lastFrame,age;
    long checkedAt;
    public bool Stalled(long now,double clock,double frame,bool running,int timeout)
    {
        if(!running||checkedAt==0||frame!=lastFrame||clock<lastClock||clock-lastClock>3||now-checkedAt>3500)age=0;
        else if(clock>lastClock)age+=clock-lastClock;
        checkedAt=now;lastFrame=frame;lastClock=clock;
        return age>Math.Clamp(timeout,8,35);
    }
}

public static class Picture
{
    public static double Zoom(double aspect,double window,double active,string mode,int percent=100)
    {
        if(aspect<=0||window<=0)return 1;
        double scale=window/aspect,fit=Math.Min(1,scale);
        return Math.Clamp(mode switch
        {
            "auto"=>Math.Min(active,scale)/fit,
            "fill"=>Math.Max(active,scale)/fit,
            "cinema"=>Math.Min(Math.Max(1,2.39/aspect),scale)/fit,
            "fit"=>1,
            _=>percent/100d
        },1,6);
    }
    // BGRA. Negative is inconclusive, zero means actual picture at the border.
    public static int Border(ReadOnlySpan<byte> pixels,int width,int height,int stride)
    {
        if(width<256||width>int.MaxValue/4)return -1;
        return Measure(pixels,width,height,stride);
    }

    // One texel at each of the same 64 column centres as the full-surface reader.
    public static int BorderColumns(ReadOnlySpan<byte> pixels,int height,int stride)
        =>Measure(pixels,64,height,stride);
    static int Measure(ReadOnlySpan<byte> pixels,int width,int height,int stride)
    {
        if(height<160||stride<width*4||height>(long)pixels.Length/stride)return -1;
        static int Lit(ReadOnlySpan<byte> row,int width,int threshold)
        {
            int n=0;
            for(int i=0;i<64;i++)
            {
                int k=((2*i+1)*width/128)*4;
                if(Math.Max(row[k+2],Math.Max(row[k],row[k+1]))>=threshold)n++;
            }
            return n;
        }
        // Require near-black, horizontally uniform, matching margins. Never infer
        // a crop from a very dark frame, a fade, or a single illuminated object.
        int top=-1,bottom=-1;
        for(int i=0;i<height/4;i++)
        {
            if(top<0&&Lit(pixels.Slice(i*stride,stride),width,17)>=8)top=i;
            if(bottom<0&&Lit(pixels.Slice((height-1-i)*stride,stride),width,17)>=8)bottom=i;
            if(top>=0&&bottom>=0)break;
        }
        if(top<0||bottom<0)return -1;
        if(Math.Min(top,bottom)<height/50)return 0;
        if(Math.Abs(top-bottom)>Math.Max(3,height/280))return -1;
        int inset=Math.Min(top,bottom);
        for(int y=1;y<inset-2;y+=Math.Max(1,inset/22))
            if(Lit(pixels.Slice(y*stride,stride),width,14)>2||
               Lit(pixels.Slice((height-1-y)*stride,stride),width,14)>2)return -1;
        foreach(int row in new[]{top+1,top+4,height-bottom-2,height-bottom-5})
            if(Lit(pixels.Slice(row*stride,stride),width,23)<26)return -1;
        int lit=0,bright=0;
        for(int i=1;i<=9;i++)
        {
            var row=pixels.Slice((inset+(height-inset*2)*i/10)*stride,stride);
            if(Lit(row,width,25)>24)lit++;
            bright+=Lit(row,width,80);
        }
        return lit>=6&&bright>=4?inset:-1;
    }
}
