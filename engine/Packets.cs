using System.Buffers.Binary;

namespace AETHER.Engine;

public readonly record struct MediaPacket(long Offset,int Size,double Time,bool Key=true,double? Dts=null,byte[]? Split=null)
{
    internal Func<Stream,byte[]>? Gather {get;init;}
    public byte[] Read(Stream source)
    {
        if(Gather!=null)return Gather(source);
        if(Split!=null)return Split;
        if(Size is <1 or >33554432||Offset<0||Offset>source.Length-Size)throw new InvalidDataException("Packet");
        source.Position=Offset;
        byte[] bytes=new byte[Size];source.ReadExactly(bytes);return bytes;
    }
}

public sealed class PacketTrack
{
    public string Codec="",Language="";
    public byte[] Private=[];
    public int Channels,Rate,Width,Height,Depth;
    public bool High444 => Codec=="V_MPEG4/ISO/AVC" && Private.Length>=7 && Private[0]==1 && Private[1]==244;
    public double Frame,Duration;
    public readonly List<MediaPacket> Packets=[];
    public int Locate(double second)
    {
        int lo=0,hi=Packets.Count;
        while(lo<hi)
        {
            int m=(lo+hi)/2;
            if(Packets[m].Time<=second)lo=m+1;else hi=m;
        }
        int p=Math.Max(0,lo-1);
        while(p>0&&(!Packets[p].Key||Packets[p].Time>second))p--;
        return p;
    }
    public VorbisDecoder Vorbis()
    {
        if(Private.Length<3||Private[0]!=2)throw new InvalidDataException("Vorbis headers");
        int pos=1;
        int Size()
        {
            int n=0,v;do{if(pos>=Private.Length)throw new InvalidDataException();v=Private[pos++];n+=v;}while(v==255);
            return n;
        }
        int first=Size(),second=Size();
        if(first<=0||pos+first+second>=Private.Length)throw new InvalidDataException();
        return new(Private[pos..(pos+first)],Private[(pos+first+second)..]);
    }

    static readonly uint[] crc=Enumerable.Range(0,256).Select(v=>{
        uint value=(uint)v<<24;
        for(int i=0;i<8;i++)value=(value<<1)^((value>>31)*0x04c11db7u);
        return value;
    }).ToArray();
    public static PacketTrack Ogg(Stream file,CancellationToken cancel=default)
    {
        var track=new PacketTrack{Codec="A_VORBIS"};
        var tmp=new MemoryStream();
        var page=new byte[65307];
        byte[]? id=null;
        VorbisDecoder? decoder=null;
        long samples=0,last=0;
        int headers=0,prior=0,serial=0,retained=0,sequence=0;
        bool end=false;
        while(file.Position<file.Length&&!end)
        {
            cancel.ThrowIfCancellationRequested();
            long start=file.Position;file.ReadExactly(page,0,27);
            if(!page.AsSpan(0,5).SequenceEqual("OggS\0"u8))throw new InvalidDataException("Ogg header");
            int count=page[26],len=27+count,off=len;
            file.ReadExactly(page,27,count);
            for(int i=27;i<off;i++)len+=page[i];
            file.ReadExactly(page,off,len-off);
            uint sum=BinaryPrimitives.ReadUInt32LittleEndian(page.AsSpan(22));Array.Clear(page,22,4);
            uint state=0;for(int i=0;i<len;i++)state=(state<<8)^crc[(state>>24)^page[i]];
            int stream=BinaryPrimitives.ReadInt32LittleEndian(page.AsSpan(14));
            if(start==0)serial=stream;
            if(sum!=state||serial!=stream||BinaryPrimitives.ReadInt32LittleEndian(page.AsSpan(18))!=sequence++||
                ((page[5]&1)!=0)!=(tmp.Length!=0))throw new InvalidDataException("Ogg page");
            end=(page[5]&4)!=0;
            last=BinaryPrimitives.ReadInt64LittleEndian(page.AsSpan(6));
            for(int i=27;i<27+count;)
            {
                int n=0,v;do{n+=v=page[i++];}while(v==255&&i<27+count);
                int at=off;off+=n;
                byte[]? split=null;
                if(tmp.Length>0||v==255)
                {
                    if((retained+=n)>16777216)throw new InvalidDataException();
                    tmp.Write(page,at,n);if(v==255)break;
                    split=tmp.ToArray();tmp.SetLength(0);n=split.Length;
                }
                if(n<=0)throw new InvalidDataException();
                var packet=new MediaPacket(start+at,n,0,Split:split);
                if(headers<3)
                {
                    byte[] data=split??page[at..off];
                    if(headers==0)id=data;
                    if(headers==2)
                    {
                        if(id!.Length!=30)throw new InvalidDataException();
                        decoder=new VorbisDecoder(id,data);
                        track.Private=[2,30,0,..id,..data];track.Channels=decoder.Channels;track.Rate=decoder.SampleRate;
                    }
                    headers++;continue;
                }
                if(track.Packets.Count>=1500000)throw new InvalidDataException();
                int size=decoder!.Size(split?[0]??page[at]);
                track.Packets.Add(packet with {Time=(double)samples/decoder.SampleRate});
                if(prior!=0)samples+=(prior+size)/4;
                prior=size;
            }
        }
        if(!end||track.Packets.Count<2||last<0||last>samples||file.Position!=file.Length)throw new InvalidDataException("Ogg end");
        track.Duration=(double)last/track.Rate;
        return track;
    }
}
