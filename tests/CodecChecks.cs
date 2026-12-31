using AETHER.Engine;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

internal static class CodecChecks
{
    static void Check(bool good,string name)
    {
        if(!good)throw new InvalidDataException(name);
        Console.WriteLine("OK "+name);
    }
    static void Reject(Action run,string label)
    {
        try{run();}
        catch(Exception ex) when(ex is InvalidDataException or IOException or NotSupportedException or OverflowException)
        {Console.WriteLine("OK rejected "+label);return;}
        throw new InvalidDataException(label);
    }
    // A reference is independently decoded, interleaved little-endian s32.
    // Test input is deliberately bounded to short, disposable fixtures.
    public static void FlacMovie(string movie,string referencePath)
    {
        using var stream=File.OpenRead(movie);
        if(new FileInfo(referencePath).Length is <=0 or >64*1024*1024)throw new InvalidDataException();
        var reference=File.ReadAllBytes(referencePath);
        var tracks=StudioVideo.TryFlacMovie(stream,default)??throw new InvalidDataException();
        var track=tracks.Single(t=>t.Codec=="A_FLAC");
        using var dec=new EngineAudio(stream,track);
        foreach(var position in new[]{0d,1.75,.031})
        {
            dec.Seek(position,default);
            int point=(int)Math.Round(position*dec.Rate)*dec.Channels*4;
            int first=point;
            for(;;)
            {
                var samples=dec.ReadNative(out var stamp);
                if(samples.Length==0)break;
                var data=MemoryMarshal.AsBytes(samples.AsSpan());
                if(Math.Abs(stamp*dec.Rate-point/(4*dec.Channels))>.51||
                    point>reference.Length-data.Length||!data.SequenceEqual(reference.AsSpan(point,data.Length)))
                    throw new InvalidDataException($"PCM mismatch at {point} / {stamp}");
                point+=data.Length;
            }
            Check(first<point&&point==reference.Length,$"ISO BMFF FLAC {dec.Depth} bit at {position}, {point-first} PCM bytes");
        }
        foreach(var v in tracks.Where(x=>x.Codec.StartsWith("V_")))
        {
            Check(v.Packets.Count>0&&v.Packets[0].Key&&v.Packets.All(p=>p.Time>=0&&FlashVideo.AnnexB(v,p,stream).Length>0),"ISO BMFF video and random access");
            Check(v.Packets.Select(p=>p.Time).Distinct().Count()==v.Packets.Count,"distinct picture timestamps");
        }
    }

    // Local fixtures are supplied separately. No test assets in source or setup.
    public static void Run(string root)
    {
        var path=Path.GetFullPath(root);
        if(new Uri(path).IsUnc)throw new ArgumentException();
        foreach(var name in new[]{"01-DTS-Core-51.mka","02-TrueHD-51.mka","03-FLAC-32bit-20.flac","04-Vorbis-20.ogg"})
        {
            using var f=File.OpenRead(Path.Combine(path,"Audio",name));
            var track=Path.GetExtension(name) switch{
                ".flac"=>new PacketTrack{Codec="A_FLAC"},
                ".ogg"=>PacketTrack.Ogg(f),
                _=>MatroskaIndex.Read(f).Streams.Values.Single()
            };
            using var audio=new EngineAudio(f,track);
            using var pcm=new MemoryStream();
            audio.Seek(0,default);
            while(true)
            {
                var chunk=audio.ReadNative(out var ts);
                if(chunk.Length==0)break;
                if(Math.Abs(ts*audio.Rate-pcm.Length/(audio.Channels*4))>1||pcm.Length>16777216)throw new InvalidDataException("Sample clock");
                pcm.Write(MemoryMarshal.AsBytes(chunk.AsSpan()));
            }
            int expected=name[1] switch{'1'=>312320,'2'=>312000,_=>120000};
            int channels=expected==120000?2:6;
            Check(audio.Channels==channels&&audio.Rate==48000&&pcm.Length==expected*4*channels,name+" length / layout");
            string digest=Convert.ToHexStringLower(SHA256.HashData(pcm.ToArray()));
            if(name[1]=='2')Check(digest=="9a0f511f0fd04fff6a655fedfad617b6b142189a7a5e0cc26962fee62234c2c8","TrueHD 5.1 s32le");
            if(name[1]=='3')Check(digest=="3c83024fa6254eaec0052b810dbe2037996ad3f5a793ab20cdb3e48cfa8bfad7","FLAC s32le");
            foreach(double target in new[]{.035,1.8,2.13})
            {
                audio.Seek(target,default);
                var actual=audio.ReadNative(out var at);
                int start=(int)Math.Round(target*48000);
                Check(at==target&&actual.Length>0&&MemoryMarshal.AsBytes(actual.AsSpan()).SequenceEqual(
                    pcm.GetBuffer().AsSpan(start*channels*4,actual.Length*4)),audio.Name+" seek "+target);
            }
            if(f.Length>1000000)throw new InvalidDataException();
            byte[] data=new byte[f.Length];f.Position=0;f.ReadExactly(data);
            using var damaged=new MemoryStream(data,0,data.Length-7,false);
            if(name[1]=='3')Reject(()=>{
                var decoder=new FlacDecoder(damaged);
                while(damaged.Position<damaged.Length)decoder.Decode(damaged);
            },"FLAC tail");
            else if(name[1]=='4')Reject(()=>PacketTrack.Ogg(damaged),"Ogg tail");
            else Reject(()=>MatroskaIndex.Read(damaged),name+" length");
        }
        foreach(string name in new[]{"01-ProRes-422.mov","02-QTRLE-RGB.mov","03-FLV1.flv"})
        {
            using var video=StudioVideo.Open(Path.Combine(path,"Video",name))??throw new InvalidDataException();
            Check(video.Count==100&&video.Width==640&&video.Height==360,name+" geometry");
            foreach(int i in new[]{0,99,45,2,58,77})
            {
                var pixels=video.Decode(i);
                int id=0;
                for(int bit=0;bit<7;bit++)id=id*2+(pixels[(282*640+55+30*bit)*4+1]>127?1:0);
                Check(id==i,name+" frame "+i);
            }
        }
        using var flv=File.OpenRead(Path.Combine(path,"Video","04-FLV-AVC.flv"));
        var tee=FlashVideo.Read(flv,default)!.First();
        Check(tee.Packets.Count==100&&tee.Width==640&&tee.Height==360,"AVC FLV");
        Reject(()=>FlashVideo.AnnexB(tee,new MediaPacket(flv.Length-2,2,0),flv),"short NAL");
        Reject(()=>new MediaPacket(0,int.MaxValue,0).Read(flv),"oversized packet");
        using var hdr=File.OpenRead(Path.Combine(path,"Video","05-HDR10-PQ.mp4"));
        Check(ColorProbe.Aperture(hdr)==(960,540)&&hdr.Position==0,"PQ visible picture, independent of surface alignment");
        var report=ColorProbe.Read(hdr);
        Check(report.Contains("PQ")&&report.Contains("1000")&&report.Contains("250")&&hdr.Position==0,"PQ source metadata");
    }
}
