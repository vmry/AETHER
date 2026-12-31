using System.Buffers.Binary;
using System.Numerics;

namespace AETHER.Engine;

// RFC 9639 sections 8-9. All prediction and side samples are signed integers,
// including the extra bit in the stereo difference channel of 32 bit streams.
public sealed class FlacDecoder
{
    readonly Dictionary<long,long> seek = new();
    readonly int maximum;
    public int SampleRate {get;}
    public int Channels {get;}
    public int Bits {get;}
    public long Samples {get;}
    public long Position {get;private set;}
    public FlacDecoder(Stream file)
    {
        Span<byte> h=stackalloc byte[34];
        file.ReadExactly(h[..4]);
        if(!h[..4].SequenceEqual("fLaC"u8))throw new InvalidDataException();
        for(int i=0;i<4096;i++)
        {
            file.ReadExactly(h[..4]);
            int length=(h[1]<<16)|(h[2]<<8)|h[3],type=h[0]&127;
            bool last=h[0]>=128;
            if(type==127||length>file.Length-file.Position)throw new InvalidDataException();
            if(i==0)
            {
                if(type!=0||length!=34)throw new InvalidDataException();
                file.ReadExactly(h);
                maximum=BinaryPrimitives.ReadUInt16BigEndian(h[2..]);
                long info=BinaryPrimitives.ReadInt64BigEndian(h[10..]);
                Bits=1+(int)((info>>36)&31);Channels=1+(int)((info>>41)&7);
                SampleRate=(int)((info>>44)&0xFFFFF);Samples=info&0xFFFFFFFFF;
                if(maximum<16||Bits<4||SampleRate==0)throw new InvalidDataException();
            }
            else file.Position+=length;
            if(last){seek[0]=file.Position;return;}
        }
        throw new InvalidDataException();
    }

    public void Seek(Stream file,long sample,CancellationToken cancel)
    {
        var entry=seek.Where(p=>p.Key<=Math.Max(0,sample)).MaxBy(p=>p.Key);
        file.Position=entry.Value;Position=entry.Key;
        while(Position+maximum<=sample&&file.Position<file.Length)
        {
            cancel.ThrowIfCancellationRequested();
            _=Decode(file);
        }
    }

    sealed class Reader(Stream input)
    {
        public int Check;
        public int Header;
        int left,count;
        ulong reg;
        public long Read(int n)
        {
            while(left<n)
            {
                int b=input.ReadByte();
                if(b<0||++count>16777216)throw new InvalidDataException("FLAC frame");
                reg=(reg<<8)|(uint)b;left+=8;
                Check=((Check<<8)^crc[((Check>>8)^b)&255])&65535;
                if(count<=20)Header=((Header<<8)^header[(Header^b)&255])&255;
            }
            left-=n;
            return (long)((reg>>left)&((1UL<<n)-1));
        }
        public void Align(){if(Read(left)!=0)throw new InvalidDataException();}
        public int U(int n)=>(int)Read(n);
        public long Signed(int n)=>n==0?0:((long)(Read(n)<<(64-n)))>>(64-n);
        public int Unary()
        {
            int value=0;
            while(value<16777216)
            {
                if(left==0){Read(1);left++;}
                int zeros=BitOperations.LeadingZeroCount(reg<<(64-left));
                if(zeros<left){left-=zeros+1;return value+zeros;}
                value+=left;left=0;
            }
            throw new InvalidDataException();
        }
        static readonly int[] crc=Table(0x8005,16),header=Table(7,8);
        static int[] Table(int poly,int bits)=>Enumerable.Range(0,256).Select(v=>{
            int b=v<<(bits-8);
            for(int i=0;i<8;i++)b=(b<<1)^(((b>>(bits-1))&1)*poly);
            return b;
        }).ToArray();
    }
    static readonly int[][] Fixed=[[],[1],[2,-1],[3,-3,1],[4,-6,4,-1]];
    static long[] Channel(Reader r,int length,int depth)
    {
        int kind=r.U(7),wasted=r.U(1)!=0?r.Unary()+1:0;
        depth-=wasted;
        if(depth<1||kind>63)throw new InvalidDataException();
        long[] y=new long[length];
        if(kind==0)Array.Fill(y,r.Signed(depth));
        else if(kind==1){for(int i=0;i<length;i++)y[i]=r.Signed(depth);}
        else
        {
            int order=kind>=32?kind-31:kind-8,shift=0;
            if(order<0||order>length||kind is >12 and <32)throw new InvalidDataException();
            for(int i=0;i<order;i++)y[i]=r.Signed(depth);
            int[] lpc;
            if(kind>=32)
            {
                int prec=r.U(4)+1;shift=(int)r.Signed(5);
                if(prec==16||shift<0)throw new InvalidDataException();
                lpc=new int[order];
                for(int i=0;i<order;i++)lpc[i]=(int)r.Signed(prec);
            }
            else lpc=Fixed[order];
            int kBits=4+r.U(2),parts=1<<r.U(4),size=length/parts;
            if(kBits>5||length%parts!=0||size<order)throw new InvalidDataException();
            int pos=order;
            for(int p=0;p<parts;p++)
            {
                int k=r.U(kBits),raw=k==(1<<kBits)-1?r.U(5):-1;
                for(;pos<(p+1)*size;pos++)
                {
                    long res;
                    if(raw>=0)res=r.Signed(raw);
                    else
                    {
                        long code=((long)r.Unary()<<k)|r.Read(k);
                        res=(code>>1)^-(code&1);
                    }
                    long sum=0;
                    for(int j=0;j<order;j++)sum+=y[pos-1-j]*lpc[j];
                    y[pos]=(sum>>shift)+res;
                    if(y[pos]<-(1L<<(depth-1))||y[pos]>=(1L<<(depth-1)))throw new InvalidDataException();
                }
            }
        }
        if(wasted!=0)for(int i=0;i<length;i++)y[i]<<=wasted;
        return y;
    }
    public int[] Decode(Stream file)
    {
        long offset=file.Position;
        var r=new Reader(file);
        if(r.U(15)!=0x7ffc)throw new InvalidDataException("FLAC sync");
        r.Read(1);
        int size=r.U(4),sr=r.U(4),a=r.U(4);
        int bits=r.U(3) switch{0=>Bits,1=>8,2=>12,4=>16,5=>20,6=>24,7=>32,_=>0};
        if(bits!=Bits||a>10||(a>=8?2:a+1)!=Channels||r.U(1)!=0)throw new InvalidDataException();
        int high=BitOperations.LeadingZeroCount(~((uint)r.U(8)<<24));
        if(high is 1 or 8)throw new InvalidDataException();
        for(int j=1;j<high;j++)if((r.U(8)&192)!=128)throw new InvalidDataException();
        int n=size switch{0=>0,1=>192,<=5=>576<<(size-2),6=>1+r.U(8),7=>1+r.U(16),_=>256<<(size-8)};
        int hz=sr switch{0=>SampleRate,1=>88200,2=>176400,3=>192000,4=>8000,5=>16000,6=>22050,7=>24000,8=>32000,9=>44100,10=>48000,11=>96000,12=>1000*r.U(8),13=>r.U(16),14=>10*r.U(16),_=>0};
        r.Read(8);
        if(r.Header!=0||hz!=SampleRate||n==0||n>maximum)throw new InvalidDataException("FLAC header");
        long[][] data=new long[Channels][];
        for(int c=0;c<Channels;c++)data[c]=Channel(r,n,Bits+((a==9?c==0:a>=8&&c==1)?1:0));
        r.Align();r.Read(16);
        if(r.Check!=0)throw new InvalidDataException("FLAC CRC");
        int[] output=new int[n*Channels];
        for(int i=0;i<n;i++)
        {
            if(a==8)data[1][i]=data[0][i]-data[1][i];
            if(a==9)data[0][i]+=data[1][i];
            if(a==10){long side=data[1][i];data[1][i]=data[0][i]-(side>>1);data[0][i]=data[1][i]+side;}
            for(int c=0;c<Channels;c++)output[i*Channels+c]=(int)(data[c][i]<<(32-Bits));
        }
        if(seek.Count<65536)seek.TryAdd(Position,offset);
        Position+=n;return output;
    }
}
