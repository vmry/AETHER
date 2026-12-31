using System.Buffers.Binary;
using System.Numerics;

namespace AETHER.Engine;

// Vorbis I, mapping type 0, floor 1, residues 0/1/2. One instance per stream.
// The bitpacking order is little endian, but the Huffman tree is consumed
// from root to leaf, in setup order rather than sorted by codeword length.
public sealed class VorbisDecoder
{
    sealed class Bits(byte[] bytes,int start=0)
    {
        int p=start*8;
        public int U(int n)
        {
            if(n<0||n>32||p>(long)bytes.Length*8-n)throw new InvalidDataException("Vorbis packet");
            int s=p>>3,r=p&7;p+=n;
            ulong x=0;
            for(int i=0;i<r+n;i+=8)x|=(ulong)bytes[s++]<<i;
            return (int)((x>>r)&((1UL<<n)-1));
        }
        public bool Flag()=>U(1)!=0;
    }
    static void Check(bool valid){if(!valid)throw new InvalidDataException("Vorbis setup");}
    static int Log(int n)=>32-BitOperations.LeadingZeroCount((uint)n);
    static float VFloat(int v)=>MathF.ScaleB((v<0?-1:1)*(v&0x1fffff),((v>>21)&1023)-788);
    sealed class Book
    {
        public readonly int Dim;
        readonly int[] tree;
        readonly float[]? lookup;
        public Book(Bits b,ref int budget)
        {
            Check(b.U(24)==0x564342);
            Dim=b.U(16);int entries=b.U(24);
            Check(Dim is >0 and <=1024&&entries>0&&(budget-=entries*2)>0);
            byte[] lengths=new byte[entries];
            if(b.Flag())
            {
                for(int at=0,n=1+b.U(5);at<entries;n++)
                {
                    int run=b.U(Log(entries-at));Check(n<=32&&run<=entries-at);
                    Array.Fill(lengths,(byte)n,at,run);at+=run;
                }
            }
            else
            {
                bool sparse=b.Flag();
                for(int i=0;i<entries;i++)if(!sparse||b.Flag())lengths[i]=(byte)(1+b.U(5));
            }
            tree=new int[2*entries+66];
            // For each depth remember the unoccupied right child left by
            // the last descent. Fill the nearest free subtree first.
            Span<int> free=stackalloc int[33];free.Clear();free[0]=1;
            int next=2;
            for(int i=0;i<entries;i++)
            {
                int n=lengths[i];if(n==0)continue;
                int j=n;while(j>=0&&free[j]==0)j--;
                Check(j>=0);
                int ptr=free[j];free[j]=0;
                while(j<n)
                {
                    Check(next<tree.Length);
                    tree[ptr]=next;ptr=next;free[++j]=next+1;next+=2;
                }
                tree[ptr]=~i;
            }
            int type=b.U(4);
            if(type==0)return;
            Check(type<=2&&(long)Dim*entries<=budget);
            budget-=Dim*entries;
            float min=VFloat(b.U(32)),delta=VFloat(b.U(32));int bits=1+b.U(4);bool seq=b.Flag();
            int size=type==1?(int)Math.Pow(entries,1.0/Dim):Dim*entries;
            if(type==1)while(Math.Pow(size+1,Dim)<=entries)size++;
            int[] values=new int[size];for(int i=0;i<size;i++)values[i]=b.U(bits);
            lookup=new float[entries*Dim];
            for(int i=0;i<entries;i++)
            {
                float last=0;
                for(int j=0,id=i;j<Dim;j++,id/=size)
                {
                    int k=i*Dim+j;
                    float v=min+delta*values[type==1?id%size:k]+last;
                    Check(float.IsFinite(v)&&Math.Abs(v)<1e10);
                    lookup[k]=v;if(seq)last=v;
                }
            }
        }
        public int Scalar(Bits b)
        {
            int v=tree[1];
            while(v>0)v=tree[v+b.U(1)];
            if(v==0)throw new InvalidDataException("Vorbis codeword");
            return ~v;
        }
        public ReadOnlySpan<float> Vector(Bits b)=>(lookup??throw new InvalidDataException()).AsSpan(Scalar(b)*Dim,Dim);
    }

    sealed class Floor
    {
        readonly int[] parts,dim,sub,master,x,sort;
        readonly int[][] book;
        readonly int mult;
        public Floor(Bits b)
        {
            if(b.U(16)!=1)throw new NotSupportedException("Vorbis floor 0");
            parts=new int[b.U(5)];int classes=0;
            for(int i=0;i<parts.Length;i++)classes=Math.Max(classes,1+(parts[i]=b.U(4)));
            dim=new int[classes];sub=new int[classes];master=new int[classes];book=new int[classes][];
            for(int i=0;i<classes;i++)
            {
                dim[i]=1+b.U(3);sub[i]=b.U(2);if(sub[i]>0)master[i]=b.U(8);
                book[i]=new int[1<<sub[i]];
                for(int j=0;j<book[i].Length;j++)book[i][j]=b.U(8)-1;
            }
            mult=1+b.U(2);int bits=b.U(4);
            x=new int[2+parts.Sum(i=>dim[i])];x[1]=1<<bits;
            for(int i=2;i<x.Length;i++)x[i]=b.U(bits);
            Check(x.Length<=65&&x.Distinct().Count()==x.Length);
            sort=Enumerable.Range(0,x.Length).OrderBy(i=>x[i]).ToArray();
        }
        public float[]? Curve(Bits b,Book[] books,int count)
        {
            if(!b.Flag())return null;
            int range=mult switch{1=>256,2=>128,3=>86,_=>64};
            int[] y=new int[x.Length];bool[] on=new bool[x.Length];
            y[0]=b.U(Log(range-1));y[1]=b.U(Log(range-1));on[0]=on[1]=true;
            int off=2;
            foreach(int c in parts)
            {
                int packed=sub[c]==0?0:books[master[c]].Scalar(b);
                for(int j=0;j<dim[c];j++,packed>>=sub[c])
                {
                    int idx=book[c][packed&((1<<sub[c])-1)];
                    y[off++]=idx<0?0:books[idx].Scalar(b);
                }
            }
            for(int i=2;i<x.Length;i++)
            {
                int l=0,h=1;
                for(int j=2;j<i;j++)
                {
                    if(x[j]<x[i]&&x[j]>x[l])l=j;
                    if(x[j]>x[i]&&x[j]<x[h])h=j;
                }
                int mid=y[l]+(y[h]-y[l])*(x[i]-x[l])/(x[h]-x[l]);
                int upper=range-mid,room=2*Math.Min(upper,mid),v=y[i];
                if(v!=0)on[i]=on[l]=on[h]=true;
                y[i]=v>=room?(upper>mid?v:range-1-v):mid+((v&1)==1?-(v+1)/2:v/2);
                Check((uint)y[i]<range);
            }
            float[] amp=new float[count];int xa=0,ya=y[0]*mult;
            foreach(int i in sort)
            {
                if(i==0||!on[i])continue;
                int xb=x[i],yb=y[i]*mult;
                for(int k=xa;k<Math.Min(count,xb);k++)amp[k]=Level(ya+(yb-ya)*(k-xa)/(xb-xa));
                xa=xb;ya=yb;
            }
            if(xa<count)Array.Fill(amp,Level(ya),xa,count-xa);
            return amp;
        }
        static readonly float[] levels=Enumerable.Range(0,256).Select(v=>(float)Math.Exp((v-255)*(Math.Log(10)*7/256))).ToArray();
        static float Level(int db)=>levels[Math.Clamp(db,0,255)];
    }

    sealed class Residue
    {
        readonly int type,begin,end,step,n,phrase;
        readonly int[,] books;
        public Residue(Bits b)
        {
            type=b.U(16);Check(type<=2);begin=b.U(24);end=b.U(24);step=1+b.U(24);
            n=1+b.U(6);phrase=b.U(8);
            int[] mask=new int[n];books=new int[n,8];
            for(int i=0;i<n;i++)mask[i]=b.U(3)|(b.Flag()?b.U(5)<<3:0);
            for(int i=0;i<n;i++)for(int j=0;j<8;j++)books[i,j]=(mask[i]&(1<<j))!=0?b.U(8):-1;
        }
        public void Add(Bits b,Book[] cb,float[][] buffer,bool[] active,int[] ch,int half)
        {
            if(!ch.Any(i=>active[i]))return;
            int stride=type==2?ch.Length:1,lanes=type==2?1:ch.Length;
            int total=(Math.Min(end,half*stride)-begin)/step;
            if(total<=0)return;
            int group=cb[phrase].Dim;
            int[,] cls=new int[lanes,total+group];
            for(int pass=0;pass<8;pass++)
            for(int p=0;p<total;p+=group)
            {
                if(pass==0)for(int c=0;c<lanes;c++)if(type==2||active[ch[c]])
                {
                    int v=cb[phrase].Scalar(b);
                    for(int i=group-1;i>=0;i--,v/=n)cls[c,p+i]=v%n;
                }
                for(int k=p;k<Math.Min(total,p+group);k++)
                for(int c=0;c<lanes;c++)
                {
                    if(type!=2&&!active[ch[c]])continue;
                    int idx=books[cls[c,k],pass];if(idx<0)continue;
                    var book=cb[idx];int start=begin+k*step;
                    if(type==0)
                    {
                        int rows=step/book.Dim;
                        for(int i=0;i<rows;i++)
                        {
                            var v=book.Vector(b);
                            for(int j=0;j<v.Length;j++)buffer[ch[c]][start+i+j*rows]+=v[j];
                        }
                    }
                    else for(int i=0;i<step;)
                    {
                        var v=book.Vector(b);
                        for(int j=0;j<v.Length&&i<step;j++,i++)
                        {
                            int pos=start+i;
                            buffer[ch[type==2?pos%stride:c]][pos/stride]+=v[j];
                        }
                    }
                }
            }
        }
    }
    sealed class Mapping
    {
        public readonly int[] Channel,Floor,Residue;
        public readonly (int mag,int angle)[] Couples;
        public Mapping(Bits b,int channels)
        {
            Check(b.U(16)==0);
            int maps=b.Flag()?1+b.U(4):1;
            Couples=new (int,int)[b.Flag()?1+b.U(8):0];
            for(int i=0;i<Couples.Length;i++)
            {
                int m=b.U(Log(channels-1)),a=b.U(Log(channels-1));
                Check(a!=m&&a<channels&&m<channels);Couples[i]=(m,a);
            }
            Check(b.U(2)==0);
            Channel=new int[channels];Floor=new int[maps];Residue=new int[maps];
            for(int i=0;i<channels;i++)if(maps>1)Check((Channel[i]=b.U(4))<maps);
            for(int i=0;i<maps;i++){b.U(8);Floor[i]=b.U(8);Residue[i]=b.U(8);}
        }
    }

    readonly Book[] books;
    readonly Floor[] floors;
    readonly Residue[] residues;
    readonly Mapping[] mappings;
    readonly (bool large,int map)[] modes;
    readonly int small,big;
    readonly Complex[] work;
    readonly float[][] last;
    int previous;
    public int Channels {get;}
    public int SampleRate {get;}

    static Bits Header(byte[] data,int type)
    {
        Check(data.Length>=7&&data[0]==type&&data.AsSpan(1,6).SequenceEqual("vorbis"u8));
        return new Bits(data,7);
    }
    public VorbisDecoder(byte[] id,byte[] setup)
    {
        var b=Header(id,1);Check(b.U(32)==0);
        Channels=b.U(8);SampleRate=b.U(32);
        Check(Channels is >=1 and <=8&&SampleRate is >=8000 and <=384000);
        for(int i=0;i<3;i++)b.U(32);
        small=1<<b.U(4);big=1<<b.U(4);
        Check(small>=64&&big>=small&&big<=8192&&b.Flag());
        work=new Complex[big];
        last=Enumerable.Range(0,Channels).Select(_=>new float[big/2]).ToArray();
        b=Header(setup,5);int budget=4_000_000;
        books=new Book[b.U(8)+1];for(int i=0;i<books.Length;i++)books[i]=new Book(b,ref budget);
        for(int i=b.U(6)+1;i>0;i--)Check(b.U(16)==0);
        floors=new Floor[b.U(6)+1];for(int i=0;i<floors.Length;i++)floors[i]=new Floor(b);
        residues=new Residue[b.U(6)+1];for(int i=0;i<residues.Length;i++)residues[i]=new Residue(b);
        mappings=new Mapping[b.U(6)+1];for(int i=0;i<mappings.Length;i++)mappings[i]=new Mapping(b,Channels);
        modes=new (bool,int)[b.U(6)+1];
        for(int i=0;i<modes.Length;i++)
        {
            bool large=b.Flag();Check(b.U(32)==0);
            modes[i]=(large,b.U(8));Check(modes[i].map<mappings.Length);
        }
        Check(b.Flag());
    }

    static Complex Phase(double angle)=>new(Math.Cos(angle),Math.Sin(angle));
    // Factor the inverse MDCT into rotations and a positive-sign radix-2 FFT.
    void Transform(float[] block,int n)
    {
        int half=n/2;
        Complex p=Complex.One,step=Phase(Math.Tau/n*(n/4+.5));
        for(int k=0;k<half;k++,p*=step)work[k]=block[k]*p;
        Array.Clear(work,half,half);
        for(int i=1,j=0;i<n;i++)
        {
            int m=n>>1;while((j&m)!=0){j^=m;m>>=1;}j|=m;
            if(i<j)(work[i],work[j])=(work[j],work[i]);
        }
        for(int m=1;m<n;m*=2)
        {
            step=Phase(Math.PI/m);
            for(int i=0;i<n;i+=m*2)
            {
                p=Complex.One;
                for(int j=i;j<i+m;j++,p*=step)
                {
                    Complex v=work[j+m]*p;work[j+m]=work[j]-v;work[j]+=v;
                }
            }
        }
        p=Phase(Math.PI/n*(n/4+.5));step=Phase(Math.PI/n);
        for(int i=0;i<n;i++,p*=step)block[i]=(float)((work[i]*p).Real);
    }
    static void Edge(float[] data,int n,int length,bool right)
    {
        int start=(n-length)/4;
        for(int i=0;i<start;i++)data[right?n-1-i:i]=0;
        for(int i=0;i<length/2;i++)
        {
            double x=Math.Sin(Math.PI*(i+.5)/length);
            data[right?n-1-i-start:i+start]*=(float)Math.Sin(x*x*Math.PI/2);
        }
    }
    public void Reset()=>previous=0;
    public int Size(byte first)
    {
        int mode=(first>>1)&((1<<Log(modes.Length-1))-1);
        Check(mode<modes.Length&&(first&1)==0);
        return modes[mode].large?big:small;
    }
    public int[] Decode(byte[] packet)
    {
        var b=new Bits(packet);Check(!b.Flag());
        var mode=modes[b.U(Log(modes.Length-1))];
        int n=mode.large?big:small,half=n/2;
        int left=mode.large&&b.Flag()?big:small,right=mode.large&&b.Flag()?big:small;
        var map=mappings[mode.map];
        float[]?[] curves=new float[Channels][];
        bool[] active=new bool[Channels];float[][] pcm=new float[Channels][];
        for(int c=0;c<Channels;c++)
        {
            curves[c]=floors[map.Floor[map.Channel[c]]].Curve(b,books,half);
            active[c]=curves[c]!=null;pcm[c]=new float[n];
        }
        foreach(var (a,d) in map.Couples)if(active[a]||active[d])active[a]=active[d]=true;
        for(int i=0;i<map.Residue.Length;i++)
            residues[map.Residue[i]].Add(b,books,pcm,active,Enumerable.Range(0,Channels).Where(c=>map.Channel[c]==i).ToArray(),half);
        for(int j=map.Couples.Length-1;j>=0;j--)
        {
            var (m,a)=map.Couples[j];
            for(int i=0;i<half;i++)
            {
                float v=pcm[m][i],d=pcm[a][i],signed=v>0?d:-d;
                if(d>0)pcm[a][i]=v-signed;
                else{pcm[a][i]=v;pcm[m][i]=v+signed;}
            }
        }
        int count=previous==0?0:(previous+n)/4;
        int[] output=new int[count*Channels];
        int[] order=Channels switch{3=>[0,2,1],5=>[0,2,1,3,4],6=>[0,2,1,5,3,4],7=>[0,2,1,6,5,3,4],8=>[0,2,1,7,5,6,3,4],_=>[0,1,2,3]};
        for(int c=0;c<Channels;c++)
        {
            var block=pcm[order[c]];
            if(curves[order[c]] is {} amp)
            {
                for(int i=0;i<half;i++)block[i]*=amp[i];
                Transform(block,n);Edge(block,n,left,false);Edge(block,n,right,true);
            }
            else Array.Clear(block);
            for(int i=0;i<count;i++)
            {
                int pos=i+half-count;
                float mix=(i<previous/2?last[c][i]:0)+(pos>=0?block[pos]:0);
                output[i*Channels+c]=(int)Math.Clamp(mix*2147483648.0,int.MinValue,int.MaxValue);
            }
            Array.Copy(block,half,last[c],0,half);
        }
        previous=n;return output;
    }
}
