using System.Runtime.InteropServices;

namespace AETHER.Engine;

// Keeps decoder state and the native sample clock per audio stream. Timestamp
// rounding in Matroska (notably 40-sample TrueHD units) must not create holes.
public sealed class EngineAudio : IDisposable
{
    readonly Stream file;
    readonly PacketTrack track;
    readonly AlacDecoder? alac;
    uint layout;
    bool xbr;
    int xllDepth;
    readonly FlacDecoder? flac;
    readonly VorbisDecoder? vorbis;
    TrueHdDecoder? hd;
    DtsDecoder? dts;
    int packet;
    long clock,discard;
    bool end;
    public int Channels {get;private set;}
    public int Rate {get;private set;}
    public int Depth=>flac?.Bits??alac?.Bits??xllDepth;
    public string Name=>track.Codec switch{"A_ALAC"=>"ALAC "+Depth,"A_FLAC"=>"FLAC "+Depth,"A_DTS"=>xllDepth>0?"DTS-HD MA · XLL "+Depth:xbr?"DTS-HD XBR":"DTS Core","A_TRUEHD"=>"TrueHD","A_VORBIS"=>"Vorbis",_=>track.Codec};
    public EngineAudio(Stream source,PacketTrack input)
    {
        file=source;track=input;
        switch(track.Codec)
        {
            case "A_ALAC":
                alac=new AlacDecoder(track.Private);Rate=alac.Rate;Channels=alac.Channels;
                break;
            case "A_FLAC":
                if(track.Private.Length>0)flac=new FlacDecoder(new MemoryStream(track.Private,false));
                else{file.Position=0;flac=new FlacDecoder(file);}
                Rate=flac.SampleRate;Channels=flac.Channels;
                if(flac.Samples>0)track.Duration=(double)flac.Samples/Rate;
                break;
            case "A_VORBIS":
                vorbis=track.Vorbis();Rate=vorbis.SampleRate;Channels=vorbis.Channels;break;
            case "A_DTS":case "A_TRUEHD":
                using(var decoder=new EngineAudioProbe(track.Codec=="A_DTS"))
                {
                    foreach(var p in track.Packets.Take(64))
                    {
                        decoder.Probe(p.Read(file));if(decoder.Rate>0)break;
                    }
                    Rate=decoder.Rate;Channels=decoder.Channels;layout=decoder.Mask;xbr=decoder.Xbr;xllDepth=decoder.XllDepth;
                }
                break;
            default:throw new NotSupportedException();
        }
        if(Rate is <8000 or >384000||Channels is <1 or >8)throw new NotSupportedException("PCM layout");
        track.Rate=Rate;track.Channels=Channels;
    }
    sealed class EngineAudioProbe(bool core):IDisposable
    {
        readonly DtsDecoder? d=core?new():null;
        readonly TrueHdDecoder? t=core?null:new();
        public int Rate=>d?.SampleRate??t!.SampleRate;
        public int Channels=>d?.Channels??t!.Channels;
        public int XllDepth=>d?.XllDepth??0;
        public bool Xbr=>d?.XbrDecoded==true;
        public uint Mask=>d?.ChannelMask??t!.ChannelMask;
        public void Probe(byte[] b){_ = d?.Decode(b)??t!.Decode(b);}
        public void Dispose(){d?.Dispose();t?.Dispose();}
    }
    public void Seek(double time,CancellationToken cancel)
    {
        long target=(long)Math.Round(time*Rate);
        end=false;
        if(flac!=null&&track.Packets.Count==0)
        {
            flac.Seek(file,target,cancel);clock=flac.Position;
        }
        else
        {
            packet=track.Locate(Math.Max(0,time-(track.Codec=="A_TRUEHD"?.18:.08)));
            if(vorbis!=null&&packet>0)packet--;
            if(time==0)packet=0;
            // Vorbis starts with an overlap-only priming packet. The first
            // emitted sample is timestamped by the following packet.
            clock=Stamp(vorbis!=null&&packet>0?packet+1:packet);
            vorbis?.Reset();
            if(track.Codec=="A_TRUEHD"){hd?.Dispose();hd=new();}
            if(track.Codec=="A_DTS"){dts?.Dispose();dts=new();}
        }
        discard=target;
    }
    long Stamp(int i)
    {
        long tick=(long)Math.Round(track.Packets[i].Time*Rate);
        if(hd!=null||dts!=null||track.Codec is "A_TRUEHD" or "A_DTS")
        {
            long nominal=(long)Math.Round(track.Packets[0].Time*Rate)+i*(track.Codec=="A_TRUEHD"?40L*(Rate/(Rate%44100==0?44100:48000)):512L);
            if(Math.Abs(nominal-tick)<=Rate/1000)return nominal;
        }
        return tick;
    }
    int[] Next(CancellationToken token)
    {
        if(flac!=null&&track.Packets.Count==0)
        {
            if(file.Position<file.Length)return flac.Decode(file);
            if(flac.Samples>0&&clock!=flac.Samples)throw new InvalidDataException("Short FLAC");
        }
        else if(packet<track.Packets.Count)
        {
            var p=track.Packets[packet++];
            byte[] data=p.Read(file);
            if(flac!=null)return flac.Decode(new MemoryStream(data,false));
            if(vorbis!=null)return vorbis.Decode(data);
            if(alac!=null)return alac.Decode(data,token);
            if(p.Time*Rate>clock+Rate*.1)clock=(long)Math.Round(p.Time*Rate);
            if(dts!=null)
            {
                var samples=dts.Decode(data);
                if(samples.Length>0){xbr=dts.XbrDecoded;xllDepth=dts.XllDepth;}
                return samples;
            }
            if(hd!=null)
            {
                var samples=hd.Decode(data);
                if(samples.Length==0&&packet<track.Packets.Count)clock=Stamp(packet);
                return samples;
            }
        }
        end=true;return [];
    }
    public int[] ReadNative(out double time,CancellationToken token=default)
    {
        for(int i=0;i<8192&&!end;i++)
        {
            token.ThrowIfCancellationRequested();
            var data=Next(token);
            if(data.Length!=0 && (dts!=null||hd!=null) &&
               ((dts?.ChannelMask??hd!.ChannelMask)!=layout || (dts?.Channels??hd!.Channels)!=Channels ||
                (dts?.SampleRate??hd!.SampleRate)!=Rate || data.Length%Channels!=0))
                throw new InvalidDataException("PCM format changed");
            int skip=(int)Math.Clamp(discard-clock,0,data.Length/Channels);
            time=(double)(clock+skip)/Rate;
            int samples=data.Length/Channels;
            if(track.Duration>0)samples=(int)Math.Clamp(Math.Round(track.Duration*Rate)-clock,0,samples);
            clock+=data.Length/Channels;
            if(samples<=skip)continue;
            return skip==0&&samples*Channels==data.Length?data:data[(skip*Channels)..(samples*Channels)];
        }
        if(!end)throw new InvalidDataException("PCM sync");
        time=(double)clock/Rate;return [];
    }
    public byte[] Stereo(out double start,CancellationToken cancel)
    {
        start=0;
        using var buffer=new MemoryStream();
        while(buffer.Length<Math.Min(4096,Rate/50)*8)
        {
            var data=ReadNative(out double t,cancel);
            if(data.Length==0)break;
            if(buffer.Length==0)start=t;
            float[] stereo=new float[2*(data.Length/Channels)];
            Mix(data,Channels,stereo,layout);
            buffer.Write(MemoryMarshal.AsBytes(stereo.AsSpan()));
        }
        return buffer.ToArray();
    }
    // Interleaved WAVE order, simultaneous full-scale peaks stay in range.
    public static void Mix(ReadOnlySpan<int> input,int channels,Span<float> output,uint mask=0)
    {
        if(channels is <1 or >8||input.Length%channels!=0||output.Length<input.Length/channels*2)throw new ArgumentException();
        if(mask!=0&&channels>=2)
        {
            if(System.Numerics.BitOperations.PopCount(mask)!=channels)throw new InvalidDataException("Channel mask");
            Span<double> left=stackalloc double[8],right=stackalloc double[8];
            int channel=0;double maxL=0,maxR=0;
            while(mask!=0)
            {
                uint bit=mask&(~mask+1);mask-=bit;
                (double l,double r)=bit switch
                {
                    1=>(1,0),2=>(0,1),4=>(.70710678,.70710678),8 or 256 or 2048 or 8192=>(.5,.5),
                    16 or 64 or 512 or 4096=>(.70710678,0),32 or 128 or 1024 or 16384=>(0,.70710678),_=>throw new NotSupportedException()
                };
                maxL+=left[channel]=l;maxR+=right[channel]=r;channel++;
            }
            double scale=1/(2147483648d*Math.Max(1,Math.Max(maxL,maxR)));
            for(int i=0,k=0;i<input.Length;i+=channels)
            {
                double l=0,r=0;
                for(int c=0;c<channels;c++){l+=left[c]*input[i+c];r+=right[c]*input[i+c];}
                output[k++]=(float)(l*scale);output[k++]=(float)(r*scale);
            }
            return;
        }
        double gain=1/(2147483648d*(channels switch{3 or 4=>1.708,5=>2.415,6=>2.915,7=>3.415,8=>3.623,_=>1}));
        for(int i=0,k=0;i<input.Length;i+=channels)
        {
            var a=input[i..];double l=a[0],r=channels==1?l:a[1];
            if(channels==3||channels>=5){double c=a[2]*.70710678;l+=c;r+=c;}
            if(channels>=6){double sub=a[3]*.5;l+=sub;r+=sub;}
            if(channels>=4){l+=a[channels-2]*.70710678;r+=a[channels-1]*.70710678;}
            if(channels==7){l+=a[4]*.5;r+=a[4]*.5;}
            if(channels==8){l+=a[4]*.70710678;r+=a[5]*.70710678;}
            output[k++]=(float)(l*gain);output[k++]=(float)(r*gain);
        }
    }
    public void Dispose(){dts?.Dispose();hd?.Dispose();}
}
