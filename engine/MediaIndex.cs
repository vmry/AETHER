using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AETHER.Engine;

public readonly record struct Cadence(double Minimum,double Maximum,int Samples)
{
    public bool Variable => Maximum > Minimum * 1.025;
    // Container timecodes are integers. Check accumulated residuals against
    // a rational clock instead of treating alternating 41/42 ms as VFR.
    public static Cadence Measure(IEnumerable<double> points)
    {
        double[] stamps=points.Where(double.IsFinite).Distinct().Order().ToArray();
        if(stamps.Length<10)return default;
        double mean=(stamps[^1]-stamps[0])/(stamps.Length-1);
        if(mean<=0)return default;
        double[] standard=[24000/1001d,24,25,30000/1001d,30,48,50,60000/1001d,60,100,120000/1001d,120];
        double best=standard.MinBy(v=>Math.Abs(1000/v-mean));
        if(stamps.Select((p,i)=>Math.Abs(p-stamps[0]-i*1000/best)).Max()<=1.05)
            return new(best,best,stamps.Length);
        // Use persistent eight-frame windows. Ignore single timestamp outliers.
        var rates=new List<double>();
        for(int i=8;i<stamps.Length;i+=8)
        {
            double span=stamps[i]-stamps[i-8];
            if(span is >16 and <4000)rates.Add(8000/span);
        }
        if(rates.Count==0)return default;
        rates.Sort();
        double Canon(double v)
        {
            double nearest=standard.MinBy(r=>Math.Abs(v-r));
            return Math.Abs(1/v-1/nearest)<.00015?nearest:Math.Round(v,3);
        }
        double low=Canon(rates[rates.Count/16]),high=Canon(rates[^(rates.Count/16+1)]);
        if(high<=low*1.025)low=high=Canon(1000/mean);
        return new(low,high,stamps.Length);
    }
}
public sealed record Cue(double Begin,double End,string Text,string? Image=null);
public sealed class CaptionStream(string language,string codec,bool preferred=false,bool forced=false,bool external=false)
{
    public string Language {get;}=language;
    public string Codec {get;}=codec;
    public bool Preferred {get;}=preferred;
    public bool Forced {get;}=forced;
    public bool External {get;}=external;
    readonly List<Cue> cues=[];
    public int Count=>cues.Count;
    public void Add(Cue cue)
    {
        if(cues.Count<60000&&cue.Begin>=0&&cue.Begin<cue.End&&cue.Text.Length<=4096)cues.Add(cue);
    }
    public void Finish()=>cues.Sort((a,b)=>a.Begin.CompareTo(b.Begin));
    public Cue? At(double second)
    {
        int a=0,b=cues.Count;
        while(a<b){int m=(a+b)/2;if(cues[m].Begin<=second)a=m+1;else b=m;}
        for(int i=a-1;i>=Math.Max(0,a-12);i--)if(cues[i].End>second)return cues[i];
        return null;
    }
    public static string TextOnly(string value)
    {
        if(value.Length>8192)return "";
        string text=Regex.Replace(value,@"\{\\[^}]*\}|<[^>]{0,160}>","",RegexOptions.NonBacktracking);
        return System.Net.WebUtility.HtmlDecode(text.Replace(@"\N","\n").Replace(@"\n","\n").Replace(@"\h"," ")).Trim();
    }
    public static CaptionStream ExternalFile(string file)
    {
        var ext=Path.GetExtension(file).ToLowerInvariant();
        if(ext is not (".srt" or ".vtt" or ".ass" or ".ssa" or ".sup")||!Path.IsPathFullyQualified(file)||
           !new Uri(file).IsFile||new Uri(file).IsUnc||new FileInfo(file).Length>12*1024*1024)throw new InvalidDataException();
        using var stream=File.OpenRead(file);
        CaptionStream result=new("",ext[1..],external:true);
        if(ext==".sup"){new PgsReader().ReadFile(stream,result);result.Finish();return result;}
        using var reader=new StreamReader(stream,Encoding.UTF8,true);
        static double Timestamp(string s)
        {
            var a=s.Trim().Split(' ')[0].Replace(',','.').Split(':');
            if(a.Length==2)a=["0",..a];
            return a.Length==3&&int.TryParse(a[0],out int h)&&int.TryParse(a[1],out int m)&&
                double.TryParse(a[2],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out double t)
                &&h>=0&&m is >=0 and <60&&t is >=0 and <60 ? h*3600d+m*60+t:-1;
        }
        while(reader.ReadLine() is {} line)
        {
            if(line.StartsWith("Dialogue:",StringComparison.OrdinalIgnoreCase)&&ext is ".ass" or ".ssa")
            {
                var a=line.Split(',',10);
                if(a.Length==10)result.Add(new(Timestamp(a[1]),Timestamp(a[2]),TextOnly(a[9])));
            }
            else if(line.Contains("-->")&&ext is ".srt" or ".vtt")
            {
                var a=line.Split("-->",2);
                var sb=new StringBuilder();
                while(reader.ReadLine() is {Length:>0} v)if(sb.Length<=4096)sb.AppendLine(v);
                result.Add(new(Timestamp(a[0]),Timestamp(a[1]),TextOnly(sb.ToString())));
            }
        }
        result.Finish();
        return result;
    }
}

// Read only EBML element headers, timecodes and requested text/bitmap blocks.
// Video payloads are skipped. The read budget protects the process against
// untrusted nested or oversized inputs and large remote libraries.
public sealed class MatroskaIndex
{
    public bool NeedsExternalDecoder {get;private set;}
    public Cadence Timing {get;private set;}
    public List<CaptionStream> Tracks {get;}=[];
    public List<(double Time,string Name)> Chapters {get;}=[];
    readonly Dictionary<long,CaptionStream> text=[];
    readonly List<double> frames=[];
    readonly Dictionary<long,PgsReader> pgs=[];
    readonly Stream source;
    readonly CancellationToken token;
    public bool EnginePackets {get;private set;}
    public bool Theora {get;private set;}
    public Dictionary<long,PacketTrack> Streams {get;}=[];
    int packetsLeft=2000000;
    long video=-1,bytesLeft=24*1024*1024;
    int elements=500000;
    double scale=1;
    MatroskaIndex(Stream input,CancellationToken cancel)=>(source,token)=(input,cancel);
    public static MatroskaIndex Read(Stream input,CancellationToken cancel=default)
    {
        var idx=new MatroskaIndex(input,cancel);
        idx.Scan(0,input.Length);
        idx.Timing=Cadence.Measure(idx.frames);
        foreach(var track in idx.text.Values){track.Finish();if(track.Count>0)idx.Tracks.Add(track);}
        return idx;
    }
    long Integer(int n)
    {
        if(n is <1 or >8)throw new InvalidDataException();
        long value=0;
        for(int i=0;i<n;i++){int b=source.ReadByte();if(b<0)throw new EndOfStreamException();value=checked(value*256+b);}
        return value;
    }
    long Vint(bool id=false)
    {
        int first=source.ReadByte();if(first<=0)throw new InvalidDataException();
        int n=1,bit=128;
        while((first&bit)==0){n++;bit>>=1;}
        if(n>(id?4:8))throw new InvalidDataException();
        long value=id?first:first-bit;
        for(int i=1;i<n;i++)value=value*256+Integer(1);
        return !id&&value==((1L<<(n*7))-1)?long.MaxValue:value;
    }
    readonly record struct Node(long Id,long Start,long End)
    {
        internal long Size=>End-Start;
    }
    IEnumerable<Node> Children(long start,long end)
    {
        while(start<end)
        {
            token.ThrowIfCancellationRequested();
            if(--elements<=0){if(EnginePackets)throw new InvalidDataException("Index budget");yield break;}
            source.Position=start;
            long id=Vint(true),len=Vint();
            long body=source.Position;if(body>end||len>end-body&&len!=long.MaxValue)throw new InvalidDataException();
            start=len==long.MaxValue?end:body+len;
            yield return new(id,body,start);
        }
    }
    byte[] Data(int n)
    {
        if((bytesLeft-=n)<0||n<0||n>1024*1024)throw new InvalidDataException();
        var result=new byte[n];source.ReadExactly(result);return result;
    }
    string Value(Node n)=>n.Size<=256?Encoding.UTF8.GetString(Data((int)n.Size)):"";
    void Scan(long from,long to)
    {
        var segment=Children(from,to).FirstOrDefault(n=>n.Id==0x18538067);
        foreach(var n in Children(segment.Start,segment.End))
        {
            if(n.Id==0x1549A966)
            {
                foreach(var p in Children(n.Start,n.End))if(p.Id==0x2AD7B1)scale=Integer((int)p.Size)/1e6;
            }
            if(n.Id==0x1654AE6B)
            {
                foreach(var entry in Children(n.Start,n.End))if(entry.Id==0xAE)Track(entry);
                if(EnginePackets)elements=4200000;
            }
            if(n.Id==0x1043A770)ReadChapters(n,0);
            if(n.Id==0x1F43B675)
            {
                long time=0;
                foreach(var p in Children(n.Start,n.End))
                {
                    if(p.Id==0xE7)time=Integer((int)p.Size);
                    if(p.Id==0xA3)Block(p,time,0);
                    if(p.Id==0xA0)
                    {
                        Node block=default;long length=0;
                        foreach(var b in Children(p.Start,p.End))
                        {if(b.Id==0xA1)block=b;else if(b.Id==0x9B)length=Integer((int)b.Size);}
                        if(block.Size>0)Block(block,time,length);
                    }
                }
                if(!EnginePackets&&frames.Count>=1800&&text.Count==0)break;
            }
        }
    }
    void ReadChapters(Node n,int depth)
    {
        if(depth>4||Chapters.Count>=256)return;
        long ns=-1;string name="";
        foreach(var p in Children(n.Start,n.End))
        {
            if(p.Id==0x91)ns=Integer((int)p.Size);
            if(p.Id==0x80)foreach(var v in Children(p.Start,p.End))if(v.Id==0x85)name=Value(v);
            if(p.Id is 0x45B9 or 0xB6)ReadChapters(p,depth+1);
        }
        if(ns>=0)Chapters.Add((ns/1e9,name));
    }
    void Track(Node n)
    {
        var stream=new PacketTrack();string codec="",lang="";long num=-1,type=0;bool preferred=true,forced=false;
        foreach(var p in Children(n.Start,n.End))switch(p.Id)
        {
            case 0x63A2:if(p.Size<=1048576)stream.Private=Data((int)p.Size);break;
            case 0x23E383:stream.Frame=Integer((int)p.Size)/1e9;break;
            case 0xE0:case 0xE1:
                foreach(var prop in Children(p.Start,p.End))switch(prop.Id)
                {
                    case 0xB0:stream.Width=checked((int)Integer((int)prop.Size));break;
                    case 0xBA:stream.Height=checked((int)Integer((int)prop.Size));break;
                    case 0x9F:stream.Channels=checked((int)Integer((int)prop.Size));break;
                    case 0x6264:stream.Depth=checked((int)Integer((int)prop.Size));break;
                    case 0xB5:
                        double rate=prop.Size switch{4=>BinaryPrimitives.ReadSingleBigEndian(Data(4)),8=>BinaryPrimitives.ReadDoubleBigEndian(Data(8)),_=>0};
                        if(rate is >0 and <=768000)stream.Rate=(int)rate;break;
                }
                break;
            case 0xD7:num=Integer((int)p.Size);break;
            case 0x83:type=Integer((int)p.Size);break;
            case 0x86:codec=Value(p);break;
            case 0x22B59C:lang=Value(p);break;
            case 0x88:preferred=Integer((int)p.Size)!=0;break;
            case 0x55AA:forced=Integer((int)p.Size)!=0;break;
        }
        if(codec is "A_VORBIS" or "V_THEORA")NeedsExternalDecoder=true;
        if(codec=="V_THEORA")Theora=true;
        if(codec is "A_DTS" or "A_TRUEHD" or "A_VORBIS" or "A_FLAC" or "V_PRORES")EnginePackets=true;
        if(type is 1 or 2&&Streams.Count<48){stream.Codec=codec;stream.Language=lang;Streams[num]=stream;}
        if(type==1&&video<0)video=num;
        if(type==17&&text.Count<32&&codec is "S_TEXT/UTF8" or "S_TEXT/WEBVTT" or "S_TEXT/ASS" or "S_TEXT/SSA" or "S_HDMV/PGS")
        {
            text[num]=new(lang,codec,preferred,forced);
            if(codec=="S_HDMV/PGS"&&pgs.Count<4)pgs[num]=new();
        }
    }
    void Block(Node n,long cluster,long duration)
    {
        if(n.Size<4)return;
        source.Position=n.Start;
        long track=Vint();if(source.Position+3>n.End)return;
        short offset=unchecked((short)Integer(2));
        int flags=(int)Integer(1);
        double ms=(cluster+(double)offset)*scale;
        if(EnginePackets&&Streams.TryGetValue(track,out var s))
        {
            int lace=(flags>>1)&3,count=lace==0?1:1+(int)Integer(1);
            if((packetsLeft-=count)<0)throw new InvalidDataException("Packet budget");
            Span<int> lengths=stackalloc int[count];
            long total=0;
            for(int i=0;i<count-1;i++)
            {
                long len;
                if(lace==1)
                {
                    int part;len=0;
                    do{if(source.Position>=n.End)throw new InvalidDataException();len+=part=(int)Integer(1);}while(part==255&&len<=33554432);
                }
                else if(lace==2)len=(n.End-source.Position)/count;
                else
                {
                    long start=source.Position;len=Vint();
                    if(i!=0)len=checked(lengths[i-1]+len-((1L<<(7*(int)(source.Position-start)-1))-1));
                }
                if(len is <=0 or >33554432)throw new InvalidDataException("Lace");
                lengths[i]=(int)len;total+=len;
            }
            lengths[^1]=checked((int)(n.End-source.Position-total));
            long pos=source.Position;
            for(int i=0;i<count;i++)
            {
                if(lengths[i] is <=0 or >33554432)throw new InvalidDataException();
                s.Packets.Add(new(pos,lengths[i],Math.Max(0,ms/1000+i*s.Frame),track!=video||(flags&128)!=0||s.Packets.Count==0));
                pos+=lengths[i];
            }
        }
        if((flags&6)!=0)return;
        if(track==video&&frames.Count<1800)frames.Add(ms);
        if(!text.TryGetValue(track,out var sub)||n.End-source.Position>Math.Min(bytesLeft,1048576))return;
        byte[] raw=Data((int)(n.End-source.Position));
        if(pgs.TryGetValue(track,out var image)){image.ReadPacket(raw,ms/1000,duration*scale/1000,sub);return;}
        if(sub.Codec=="S_HDMV/PGS"||raw.Length>8192)return;
        string value=Encoding.UTF8.GetString(raw);
        if(sub.Codec is "S_TEXT/ASS" or "S_TEXT/SSA")value=value.Split(',',9).Last();
        sub.Add(new(ms/1000,ms/1000+(duration>0?duration*scale/1000:3),CaptionStream.TextOnly(value)));
    }
}
