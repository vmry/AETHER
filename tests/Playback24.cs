using AETHER.Engine;
using System.Security.Cryptography;
using System.Runtime.InteropServices;

internal static class Playback24
{
    static void Check(bool valid, string detail)
    {
        if (!valid) throw new InvalidDataException(detail);
    }
    static void Reject(Action run)
    {
        try { run(); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException or OverflowException) { return; }
        throw new InvalidOperationException("Accepted incomplete packet");
    }

    public static void Run(string root, string original)
    {
        string audioHash = "34e33bd6aeb685494a2a1c6e23106a90a587856518ac1997e001d9d5f9a4bec4";
        string rgbHash = "001374cb31f94564def62fa364f53940bf34e4da2351fcba6d4db18d421f1be9";
        var movies = Path.Combine(root,"RGB-ALAC");
        foreach (var name in new[] {"01-AVC-RGB444-ALAC24.mov","02-AVC-RGB444-AAC.mov","03-AVC-420-ALAC24.mov","04-ALAC24.m4a","RGB.mov"})
        {
            bool old = name=="RGB.mov";
            using var file = File.OpenRead(old ? original : Path.Combine(movies,name));
            var tracks = StudioVideo.TryFlacMovie(file, default) ?? throw new InvalidDataException(name);
            var audio = tracks.Single(t=>t.Codec.StartsWith("A_"));
            Check(audio.Codec==(name.StartsWith("02")?"A_AAC":"A_ALAC"),"audio configuration");
            if (audio.Codec=="A_ALAC")
            {
                var decoder = new AlacDecoder(audio.Private);
                var b = audio.Packets[0].Read(file);
                Reject(()=>decoder.Decode(b.AsSpan(0,b.Length/2)));
                Reject(()=>new AlacDecoder(audio.Private.AsSpan(0,23)));
                using var sound = new EngineAudio(file,audio);
                Check(sound.Rate==48000 && sound.Channels==2 && sound.Depth==(old?16:24),"rate or layout");
                sound.Seek(0,default);
                using var pcm = new MemoryStream();
                while (sound.ReadNative(out double stamp) is {Length:>0} block)
                {
                    Check(Math.Round(stamp*48000)*8==pcm.Length,"clock");
                    pcm.Write(MemoryMarshal.AsBytes(block.AsSpan()));
                }
                var bytes=pcm.ToArray();
                var hash=Convert.ToHexStringLower(SHA256.HashData(bytes));
                Check(hash==(old?"9cd37b623f46cba7c72947d0f6fcfbe46e1576139eee12a4e259b6188ee507c6":audioHash),name);
                foreach(int i in new[]{1,4095,4096,168019,bytes.Length/8-1,0})
                {
                    sound.Seek(i/48000d,default);
                    var sample=sound.ReadNative(out double when);
                    Check(sample.Length>0 && Math.Round(when*48000)==i &&
                        MemoryMarshal.AsBytes(sample.AsSpan()).SequenceEqual(bytes.AsSpan(i*8,sample.Length*4)),"sample seek");
                }
                Console.WriteLine($"OK {name} {sound.Depth}-bit s32le stereo {bytes.Length/8} frames {hash} seek 6/6");
            }
            if (name.EndsWith(".m4a")) continue;
            var video = tracks.Single(t=>t.Codec.StartsWith("V_"));
            Check(video.Packets.Count==(old?150:100) && video.High444!=name.StartsWith("03"),"video profile");
            if (!video.High444) continue;
            byte[] Packet(int n)=>FlashVideo.AnnexB(video,video.Packets[n],file);
            AvcRgbDecoder Create()=>new(video.Width,video.Height);
            var decoderRgb=Create();
            using var raw=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var pictures=new List<byte[]>();
            byte[] rgb=new byte[video.Width*video.Height*3];
            for(int i=0;i<video.Packets.Count;i++)
            {
                byte[] pixels=decoderRgb.Decode(Packet(i));
                Check(pixels.Length==video.Width*video.Height*4,"picture size");
                pictures.Add(SHA256.HashData(pixels));
                for(int p=0,j=0;p<pixels.Length;p+=4)
                {
                    rgb[j++]=pixels[p+2];rgb[j++]=pixels[p+1];rgb[j++]=pixels[p];
                }
                raw.AppendData(rgb);
            }
            string digest=Convert.ToHexStringLower(raw.GetHashAndReset());
            Check(digest==(old?"2eb8c86d393c6dcba92beec4f300a2fcc26768bd6c55d39f562e8f0253691bab":rgbHash),"GBR sequence");
            foreach(int goal in new[]{video.Packets.Count-1,33,0})
            {
                var again=Create();
                for(int i=video.Locate(video.Packets[goal].Time);i<=goal;i++)
                    Check(SHA256.HashData(again.Decode(Packet(i))).AsSpan().SequenceEqual(pictures[i]),"picture seek");
            }
            Reject(()=>Create().Decode(Packet(0).AsSpan(0,12)));
            Console.WriteLine($"OK {name} {pictures.Count} RGB24 {digest} seek 3/3");
        }
        foreach(string name in new[]{"01-DTS-Core-20-44100.dts","03-DTS-Core-51-48000-1509.dts"})
        {
            using var file=File.OpenRead(Path.Combine(root,"AudioVarianten",name));
            var track=DtsStream.Read(file);
            using var audio=new EngineAudio(file,track);
            audio.Seek(0,default);
            int total=0;
            while(audio.ReadNative(out _) is {Length:>0} samples)total+=samples.Length/audio.Channels;
            Check(total==Math.Round(audio.Rate*track.Duration),"DTS duration");
            var first=track.Packets[0].Read(file);
            Reject(()=>DtsStream.Read(new MemoryStream(first[..^3])));
            Console.WriteLine($"OK {name} {audio.Rate} Hz {audio.Channels}ch {total} frames");
        }
    }
}
