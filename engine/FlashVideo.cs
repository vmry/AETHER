using System.Buffers.Binary;

namespace AETHER.Engine;

// A Flash Video tag carries decode time and a signed 24-bit PTS offset.
// Parameter sets stay out of the media queue until a random access point.
public static class FlashVideo
{
    static int U24(ReadOnlySpan<byte> b)=>(b[0]<<16)|(b[1]<<8)|b[2];
    public static List<PacketTrack>? Read(Stream file,CancellationToken cancel)
    {
        file.Position=0;Span<byte> h=stackalloc byte[16];file.ReadExactly(h[..9]);
        if(!h[..4].SequenceEqual("FLV\x01"u8))return null;
        file.Position=BinaryPrimitives.ReadUInt32BigEndian(h[5..]);
        var video=new PacketTrack{Codec="V_MPEG4/ISO/AVC"};
        PacketTrack? sound=null;
        int prev=0,budget=1500000;
        while(file.Position<file.Length)
        {
            cancel.ThrowIfCancellationRequested();
            file.ReadExactly(h[..4]);
            if(--budget<=0||BinaryPrimitives.ReadInt32BigEndian(h)!=prev)throw new InvalidDataException("FLV length");
            if(file.Position==file.Length)break;
            file.ReadExactly(h[..11]);
            int size=U24(h[1..]),type=h[0];prev=11+size;
            double dts=(U24(h[4..])+((long)h[7]<<24))*.001;
            long end=file.Position+size;
            if(end>file.Length)throw new InvalidDataException("FLV tag");
            if(type is 8 or 9)
            {
                bool picture=type==9;
                int prefix=picture?5:2;
                if(size<prefix)throw new InvalidDataException();
                file.ReadExactly(h[..prefix]);
                if(picture&&(h[0]&15)!=7)return null;
                if(!picture&&file is FileStream local)
                {
                    if((h[0]>>4) is not (10 or 2 or 14))throw new NotSupportedException("FLV audio");
                    VideoSamples.FlashSound(local,ref sound,dts,h[0],file.Position-1,size-1);
                    file.Position=end;continue;
                }
                if(!picture&&(h[0]>>4)!=10)throw new NotSupportedException("FLV audio");
                var track=picture?video:(sound??=new PacketTrack{Codec="A_AAC"});
                if(h[1]==0)
                {
                    if(size-prefix is <2 or >65536)throw new InvalidDataException();
                    track.Private=new byte[size-prefix];file.ReadExactly(track.Private);
                    if(!picture)
                    {
                        int asc=BinaryPrimitives.ReadUInt16BigEndian(track.Private);
                        int[] rates=[96000,88200,64000,48000,44100,32000,24000,22050,16000,12000,11025,8000,7350];
                        int idx=(asc>>7)&15;
                        if(idx>=rates.Length)throw new NotSupportedException("AAC rate");
                        track.Rate=rates[idx];track.Channels=(asc>>3)&15;track.Frame=1024d/track.Rate;
                    }
                }
                else if(h[1]==1)
                {
                    double pts=picture?dts+((U24(h[2..])<<8)>>8)*.001:dts;
                    track.Packets.Add(new(file.Position,size-prefix,pts,!picture||(h[0]>>4)==1,dts));
                }
            }
            file.Position=end;
        }
        if(video.Packets.Count==0)return null;
        var audio=sound??new PacketTrack();
        var times=video.Packets.Take(200).Select(p=>p.Time).Order().ToArray();
        video.Frame=times.Length>1?(times[^1]-times[0])/(times.Length-1):.04;
        // FLV AVC often starts two presentation frames after decoder preroll.
        double origin=Math.Min(times[0],audio.Packets.FirstOrDefault().Time);
        if(audio.Packets.Count==0)origin=times[0];
        foreach(var t in new[]{audio,video})
        for(int i=0;i<t.Packets.Count;i++)
        {
            var p=t.Packets[i];t.Packets[i]=p with{Time=p.Time-origin,Dts=p.Dts-origin};
        }
        if(video.Private.Length<8)throw new InvalidDataException("AVC private");
        (video.Width,video.Height)=Dimensions(video.Private);
        return audio.Packets.Count>0?[video,audio]:[video];
    }

    internal static (int,int) Dimensions(byte[] avc)
    {
        int n=BinaryPrimitives.ReadUInt16BigEndian(avc.AsSpan(6));if(n<5||n+8>avc.Length)throw new InvalidDataException();
        var s=new List<byte>();
        for(int i=9;i<8+n;i++)if(i<11||avc[i]!=3||avc[i-1]!=0||avc[i-2]!=0)s.Add(avc[i]);
        int pos=0;
        int U(int b)
        {
            int v=0;
            while(b-->0){if(pos>=s.Count*8)throw new InvalidDataException();v=v*2+((s[pos>>3]>>(7-(pos&7)))&1);pos++;}
            return v;
        }
        int Exp()
        {
            int b=0;
            while(U(1)==0)if(++b>20)throw new InvalidDataException();
            return (1<<b)-1+U(b);
        }
        int profile=U(8);U(16);Exp();int chroma=1;
        if(profile is 100 or 110 or 122 or 244 or 44 or 83 or 86 or 118 or 128 or 138 or 139 or 134 or 135)
        {
            chroma=Exp();if(chroma==3)U(1);Exp();Exp();U(1);
            if(U(1)>0)for(int j=0;j<(chroma==3?12:8);j++)if(U(1)>0)
            {
                int next=8;
                for(int k=0;k<(j<6?16:64)&&next!=0;k++){int v=Exp();next=(next+((v&1)==0?-v/2:(v+1)/2))&255;}
            }
        }
        Exp();int pic=Exp();
        if(pic==0)Exp();
        if(pic==1){U(1);Exp();Exp();int cnt=Exp();if(cnt>255)throw new InvalidDataException();while(cnt-->0)Exp();}
        Exp();U(1);int w=(Exp()+1)*16,h=(Exp()+1)*16,m=2-U(1);
        if(m==2)U(1);U(1);
        if(U(1)>0){w-=(Exp()+Exp())*(chroma is 1 or 2?2:1);h-=(Exp()+Exp())*(chroma==1?2:1);}
        return (w,h*m);
    }

    public static byte[] AnnexB(PacketTrack track,MediaPacket p,Stream source)
    {
        var av=track.Private;
        var src=p.Read(source);
        if(av.Length==0)return src;
        bool hevc=track.Codec=="V_MPEGH/ISO/HEVC";
        int length=1+(av[hevc?21:4]&3);
        using var output=new MemoryStream(src.Length+av.Length+512);
        void Append(byte[] data,ref int i,int field)
        {
            int size=0;
            if(data.Length-i<field)throw new InvalidDataException();
            for(int j=0;j<field;j++)size=checked(size*256+data[i++]);
            if(size<=0||size>data.Length-i||output.Length+size>33554432)throw new InvalidDataException("NAL");
            output.Write("\0\0\0\x01"u8);output.Write(data,i,size);i+=size;
        }
        if(p.Key)
        {
            int ix=hevc?23:6;
            for(int group=0;group<(hevc?av[22]:2);group++)
            {
                int count;
                if(hevc){ix++;count=BinaryPrimitives.ReadUInt16BigEndian(av.AsSpan(ix));ix+=2;}
                else count=group==0?av[5]&31:av[ix++];
                for(int j=0;j<count;j++)Append(av,ref ix,2);
            }
        }
        int cursor=0;
        while(cursor<src.Length)Append(src,ref cursor,length);
        return output.ToArray();
    }
}
