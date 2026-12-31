using System.Buffers.Binary;
using System.Diagnostics;

namespace AETHER.Engine;

// Offline demo only. The scheduler resolves a verified Studio asset, never a
// provider URI. Repacketise compressed samples on a real-time clock, including
// the gap between presentation and decode times. No capture of system output.
public static class StudioRecording
{
    public static async Task WriteAsync(string input, string target, long end, Action<long> progress, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(input) || !target.EndsWith(".partial.ts",StringComparison.Ordinal) ||
            !input.EndsWith(".mp4",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        using var source = File.OpenRead(input);
        var tracks = VideoSamples.IndexedMovie(source,token,true) ?? throw new InvalidDataException("Studio MP4");
        var v = tracks.FirstOrDefault(t=>t.Codec=="V_MPEG4/ISO/AVC");
        var a = tracks.FirstOrDefault(t=>t.Codec=="A_AAC");
        if(v==null || a==null || a.Private.Length<2 || a.Private[0]>>3!=2 || a.Channels>7 ||
            v.Packets.Count==0 || a.Packets.Count==0 || v.Duration<1)throw new NotSupportedException("Studio tracks");
        await using var sink = new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.Read,65536,true);
        var mux = new Transport(sink);
        double length = Math.Max(0,end-DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        int pic=0, sound=0;
        double epoch=0, report=0, table=-1;
        double lead=Math.Max(0,-(v.Packets[0].Dts??0));
        var clock=Stopwatch.StartNew();
        while(!token.IsCancellationRequested)
        {
            if(pic==v.Packets.Count&&sound==a.Packets.Count)
            {
                pic=sound=0;
                epoch+=Math.Max(v.Duration,a.Duration);
            }
            double dts=pic<v.Packets.Count?v.Packets[pic].Dts??v.Packets[pic].Time:double.PositiveInfinity;
            double audio=sound<a.Packets.Count?a.Packets[sound].Time:double.PositiveInfinity;
            bool image=dts<=audio;
            double now=epoch+Math.Min(dts,audio)+lead;
            if(now>=length)break;
            double remaining=now-clock.Elapsed.TotalSeconds;
            if(remaining>.02)
            {
                try{await Task.Delay(TimeSpan.FromSeconds(Math.Min(.2,remaining)),token).ConfigureAwait(false);}
                catch(OperationCanceledException) when(token.IsCancellationRequested){break;}
                continue;
            }
            if(now-table>=.2 || (image&&v.Packets[pic].Key)){mux.Tables();table=now;}
            long decode=90000+(long)Math.Round(now*90000);
            if(image)
            {
                var packet=v.Packets[pic++];
                long pts=90000+(long)Math.Round((epoch+packet.Time+lead)*90000);
                mux.Pes(true,FlashVideo.AnnexB(v,packet,source),pts,decode,packet.Key);
            }
            else
            {
                var bytes=a.Packets[sound++].Read(source);
                int n=bytes.Length+7;
                if(n>8191)throw new InvalidDataException("ADTS size");
                int code=(a.Private[0]&7)*2+(a.Private[1]>>7);
                byte[] frame=[255,241,(byte)(64|(code<<2)|(a.Channels>>2)),
                    (byte)((a.Channels<<6)|(n>>11)),(byte)(n>>3),(byte)((n<<5)|31),252,..bytes];
                mux.Pes(false,frame,decode,decode,false);
            }
            if(now>=report){progress(sink.Position);report=now+2;}
        }
        await sink.FlushAsync(CancellationToken.None).ConfigureAwait(false);
    }

    sealed class Transport(Stream output)
    {
        readonly byte[] counters=new byte[4];
        readonly byte[] ts=new byte[188];

        void Psi(int id,byte[] section)
        {
            uint crc=uint.MaxValue;
            foreach(byte x in section)
            {
                crc^=(uint)x<<24;
                for(int bit=0;bit<8;bit++)crc=(crc<<1)^((crc>>31)*0x04c11db7u);
            }
            Array.Fill(ts,(byte)255);
            ts[0]=71;ts[1]=(byte)(64|(id>>8));ts[2]=(byte)id;ts[3]=(byte)(16|(counters[id==0?0:1]++&15));
            ts[4]=0;section.CopyTo(ts,5);
            BinaryPrimitives.WriteUInt32BigEndian(ts.AsSpan(5+section.Length),crc);
            output.Write(ts);
        }
        public void Tables()
        {
            Psi(0,[0,176,13,0,1,193,0,0,0,1,225,0]);
            Psi(256,[2,176,23,0,1,193,0,0,225,1,240,0,27,225,1,240,0,15,225,2,240,0]);
        }
        static void Time(Span<byte> dest,int prefix,long value)
        {
            dest[0]=(byte)((prefix<<4)|((int)(value>>29)&14)|1);
            dest[1]=(byte)(value>>22);dest[2]=(byte)((value>>14)|1);
            dest[3]=(byte)(value>>7);dest[4]=(byte)((value<<1)|1);
        }
        public void Pes(bool picture,byte[] bytes,long pts,long dts,bool key)
        {
            int header=pts==dts?14:19;
            byte[] data=new byte[header+bytes.Length];
            data[2]=1;data[3]=(byte)(picture?224:192);
            if(!picture) BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(4),(ushort)(data.Length-6));
            data[6]=128;data[7]=(byte)(header==14?128:192);data[8]=(byte)(header-9);
            Time(data.AsSpan(9),header==14?2:3,pts);
            if(header==19)Time(data.AsSpan(14),1,dts);
            bytes.CopyTo(data,header);
            for(int i=0;i<data.Length;)
            {
                bool pcr=picture&&i==0;
                int n=Math.Min(pcr?176:184,data.Length-i);
                ts[0]=71;ts[1]=(byte)(i==0?65:1);ts[2]=(byte)(picture?1:2);
                ts[3]=(byte)((n==184?16:48)|(counters[picture?2:3]++&15));
                if(n<184)
                {
                    ts[4]=(byte)(183-n);
                    if(n<183)
                    {
                        ts[5]=(byte)(pcr?(key?80:16):0);
                        ts.AsSpan(6,182-n).Fill(255);
                        if(pcr)
                        {
                            long tick=dts-45000;
                            BinaryPrimitives.WriteUInt32BigEndian(ts.AsSpan(6),(uint)(tick>>1));
                            ts[10]=(byte)(((int)tick<<7)|126);ts[11]=0;
                        }
                    }
                }
                data.AsSpan(i,n).CopyTo(ts.AsSpan(188-n));
                output.Write(ts);
                i+=n;
            }
        }
    }
}
