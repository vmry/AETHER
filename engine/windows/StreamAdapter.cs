using AETHER.Engine;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using System.Runtime.InteropServices.WindowsRuntime;

namespace AETHER;

// Demux and codec state live here, inside the worker. A single Windows media
// clock requests samples for both tracks, including during seeks and switches.
internal sealed class StreamAdapter : IDisposable
{
    readonly CancellationToken cancel;
    readonly object gate=new();
    readonly Stream file;
    readonly StudioVideo? studio;
    readonly PacketTrack? video;
    AvcRgbDecoder? rgb;
    double target;
    readonly List<Sound> sounds=[];
    readonly MediaStreamSource mss;
    readonly Action<int> failure;
    int frame;
    double fps;
    bool closed;
    public string VideoName=>studio?.Codec??(video?.High444==true?rgb?.ColorName??"AVC 4:4:4":video?.Codec switch
    {
        "V_MPEG4/ISO/AVC"=>"H264","V_MPEGH/ISO/HEVC"=>"HEVC","V_VP9"=>"VP9","V_VP8"=>"VP8",_=>""
    });
    public string AudioName(int i)=>(uint)i<sounds.Count?sounds[i].Name:"";
    public int Channels(int i)=>(uint)i<sounds.Count?sounds[i].Track.Channels:0;
    public bool IsPcm(int i)=>(uint)i<sounds.Count&&sounds[i].Decoder!=null;
    public MediaSource Create()=>MediaSource.CreateFromMediaStreamSource(mss);
    sealed class Sound
    {
        public required PacketTrack Track;
        public required AudioStreamDescriptor Descriptor;
        public EngineAudio? Decoder;
        public int Index;
        public string Name=>Decoder?.Name??Track.Codec switch{"A_PCM/INT/LIT"=>"PCM "+Track.Depth,"A_AAC"=>"AAC","A_AC3"=>"AC-3","A_EAC3"=>"E-AC-3","A_MPEG/L3"=>"MP3",_=>Track.Codec};
    }

    public StreamAdapter(Stream source,StudioVideo? raw,IEnumerable<PacketTrack> tracks,CancellationToken token,Action<int> fail)
    {
        file=source;studio=raw;cancel=token;failure=fail;
        var list=tracks.Where(t=>t.Packets.Count>0||t.Codec=="A_FLAC").ToList();
        video=list.FirstOrDefault(t=>t.Codec.StartsWith("V_"));
        VideoStreamDescriptor? picture=null;
        double length=studio?.Duration??0;
        if(studio!=null||video!=null)
        {
            var props=new VideoEncodingProperties();
            if(studio!=null)
            {
                props=VideoEncodingProperties.CreateUncompressed("RGB32",(uint)studio.Width,(uint)studio.Height);
                fps=studio.Fps;
            }
            else
            {
                if(video!.Width is <1 or >8192||video.Height is <1 or >8192||VideoName=="")throw new NotSupportedException("Engine video");
                if(video.High444)
                    props=VideoEncodingProperties.CreateUncompressed("RGB32",(uint)video.Width,(uint)video.Height);
                else {props.Subtype=VideoName;props.Width=(uint)video.Width;props.Height=(uint)video.Height;}
                double last=video.Packets.Max(p=>p.Time);
                fps=video.Frame>0?1/video.Frame:(video.Packets.Count-1)/Math.Max(last,.001);
                if(fps<=0||fps>240)fps=25;
                length=last+1/fps;
            }
            props.FrameRate.Numerator=(uint)Math.Round(fps*1000);props.FrameRate.Denominator=1000;
            props.PixelAspectRatio.Numerator=studio?.AspectNumerator??1;
            props.PixelAspectRatio.Denominator=studio?.AspectDenominator??1;
            picture=new VideoStreamDescriptor(props);
        }
        foreach(var t in list.Where(t=>t.Codec.StartsWith("A_")).Take(16))
        {
            EngineAudio? decoder=null;
            AudioEncodingProperties encoding;
            if(t.Codec is "A_DTS" or "A_TRUEHD" or "A_ALAC" or "A_FLAC" or "A_VORBIS")
            {
                decoder=new EngineAudio(file,t);
                encoding=AudioEncodingProperties.CreatePcm((uint)t.Rate,2,32);
                encoding.Subtype="Float";
            }
            else
            {
                if(t.Rate is <8000 or >384000||t.Channels is <1 or >8)continue;
                if(t.Codec=="A_AAC")
                {
                    encoding=AudioEncodingProperties.CreateAac((uint)t.Rate,(uint)t.Channels,128000);
                    if(t.Private.Length>=2)encoding.SetFormatUserData([0,0,254,0,0,0,0,0,0,0,0,0,..t.Private]);
                }
                else if(t.Codec=="A_PCM/INT/LIT"&&t.Depth is 8 or 16 or 24 or 32)
                    encoding=AudioEncodingProperties.CreatePcm((uint)t.Rate,(uint)t.Channels,(uint)t.Depth);
                else if(t.Codec=="A_MPEG/L3")encoding=AudioEncodingProperties.CreateMp3((uint)t.Rate,(uint)t.Channels,128000);
                else if(t.Codec is "A_AC3" or "A_EAC3")
                    encoding=new AudioEncodingProperties{Subtype=t.Codec=="A_AC3"?"AC3":"{A7FB87AF-2D02-42FB-A4D4-05CD93843BDD}",SampleRate=(uint)t.Rate,ChannelCount=(uint)t.Channels};
                else continue;
            }
            var descriptor=new AudioStreamDescriptor(encoding){Name=decoder?.Name??t.Codec[2..]};
            if(t.Language.Length is 2 or 3&&t.Language.All(char.IsAsciiLetter))descriptor.Language=t.Language;
            sounds.Add(new Sound{Track=t,Descriptor=descriptor,Decoder=decoder});
            double duration=t.Duration;
            if(duration<=0&&t.Packets.Count>0)
            {
                double step=t.Frame>0?t.Frame:t.Codec switch{"A_TRUEHD"=>1d/1200,"A_DTS"=>512d/t.Rate,"A_AAC"=>1024d/t.Rate,_=>.02};
                duration=t.Packets[^1].Time+step;
            }
            length=Math.Max(length,duration);
        }
        var descriptors=new List<IMediaStreamDescriptor>();
        if(picture!=null)descriptors.Add(picture);
        descriptors.AddRange(sounds.Select(a=>(IMediaStreamDescriptor)a.Descriptor));
        if(descriptors.Count==0||length>864000||!double.IsFinite(length))throw new NotSupportedException("Stream types");
        mss=descriptors.Count==1?new MediaStreamSource(descriptors[0]):new MediaStreamSource(descriptors[0],descriptors[1]);
        for(int i=2;i<descriptors.Count;i++)mss.AddStreamDescriptor(descriptors[i]);
        if(length>0){mss.Duration=TimeSpan.FromSeconds(length);mss.CanSeek=true;}
        mss.BufferTime=TimeSpan.Zero;
        mss.Starting+=Start;
        mss.SampleRequested+=Request;
        mss.SwitchStreamsRequested+=Switch;
    }

    void SeekAudio(Sound sound,double pos)
    {
        if(sound.Decoder!=null)sound.Decoder.Seek(pos,cancel);
        else sound.Index=sound.Track.Locate(pos);
    }
    void Switch(MediaStreamSource sender,MediaStreamSourceSwitchStreamsRequestedEventArgs args)
    {
        try
        {
            lock(gate)
            {
                if(closed)return;
                foreach(var sound in sounds)if(Equals(sound.Descriptor,args.Request.NewStreamDescriptor))
                    SeekAudio(sound,Math.Max(0,PlaybackPosition?.Invoke()??0));
            }
        }
        catch(Exception ex){if(!cancel.IsCancellationRequested)failure(ex.HResult);}
    }
    public Func<double>? PlaybackPosition {get;set;}
    bool ready;
    void Start(MediaStreamSource sender,MediaStreamSourceStartingEventArgs args)
    {
        try
        {
            lock(gate)
            {
                if(closed)return;
                var request=args.Request;
                if(ready&&request.StartPosition==null)return;
                var pos=Math.Max(0,request.StartPosition?.TotalSeconds??0);
                if(studio!=null)
                {
                    frame=Math.Clamp((int)(pos*fps),0,studio.Count-1);
                    while(frame>0&&studio.Time(frame)>pos)frame--;
                    while(frame+1<studio.Count&&studio.Time(frame+1)<=pos)frame++;
                    pos=studio.Time(frame);
                }
                if(video!=null)
                {
                    // Decode from the preceding keyframe, but keep the requested
                    // presentation time. MF discards preroll, including during
                    // audio-track changes which also raise Starting.
                    frame=video.Locate(pos);
                    if(video.High444)
                    {
                        target=pos;
                        rgb=new AvcRgbDecoder(video.Width,video.Height);
                    }
                }
                foreach(var sound in sounds)SeekAudio(sound,pos);
                request.SetActualStartPosition(TimeSpan.FromSeconds(pos));
                ready=true;
            }
        }
        catch(Exception ex){if(!cancel.IsCancellationRequested)failure(ex.HResult);}
    }

    static MediaStreamSample Sample(byte[] bytes,double pos,double duration,bool key=true,double? dts=null)
    {
        var item=MediaStreamSample.CreateFromBuffer(bytes.AsBuffer(),TimeSpan.FromSeconds(pos));
        if(duration>0)item.Duration=TimeSpan.FromSeconds(duration);
        if(dts>=0)item.DecodeTimestamp=TimeSpan.FromSeconds(dts.Value);
        item.KeyFrame=key;
        return item;
    }
    MediaStreamSample? Audio(Sound sound)
    {
        if(sound.Decoder is {} a)
        {
            byte[] pcm=a.Stereo(out double ts,cancel);
            return pcm.Length==0?null:Sample(pcm,ts,(double)pcm.Length/(8*a.Rate));
        }
        if(sound.Index>=sound.Track.Packets.Count)return null;
        var p=sound.Track.Packets[sound.Index++];
        double duration=sound.Track.Codec=="A_PCM/INT/LIT"?p.Size*8d/(sound.Track.Depth*sound.Track.Rate*sound.Track.Channels):sound.Track.Frame;
        return Sample(p.Read(file),p.Time,duration);
    }
    MediaStreamSample? Video()
    {
        if(studio!=null)
        {
            if(frame>=studio.Count)return null;
            int k=frame++;
            return Sample(studio.Decode(k,cancel),studio.Time(k),studio.Time(k+1)-studio.Time(k));
        }
        if(video==null||frame>=video.Packets.Count)return null;
        if(rgb!=null)
        {
            // Rebuild prediction from the sync sample. Only the image covering
            // the requested time and its successors enter the presentation queue.
            while(frame<video.Packets.Count)
            {
                cancel.ThrowIfCancellationRequested();
                var packet=video.Packets[frame++];
                byte[] pixels=rgb.Decode(FlashVideo.AnnexB(video,packet,file),cancel);
                double until=frame==video.Packets.Count?video.Duration:video.Packets[frame].Time;
                if(until<=packet.Time)throw new NotSupportedException("Reordered AVC 4:4:4");
                if(until>target)return Sample(pixels,packet.Time,until-packet.Time);
            }
            return null;
        }
        var p=video.Packets[frame++];
        var bytes=VideoName is "HEVC" or "H264"?FlashVideo.AnnexB(video,p,file):p.Read(file);
        return Sample(bytes,p.Time,1/fps,p.Key,p.Dts);
    }
    void Request(MediaStreamSource sender,MediaStreamSourceSampleRequestedEventArgs args)
    {
        try
        {
            var request=args.Request;
            lock(gate)
            {
                if(closed||cancel.IsCancellationRequested)return;
                request.Sample=request.StreamDescriptor is VideoStreamDescriptor?Video():
                    Audio(sounds.Count==1?sounds[0]:sounds.First(a=>Equals(a.Descriptor,request.StreamDescriptor)));
            }
        }
        catch(Exception ex){if(!cancel.IsCancellationRequested)failure(ex.HResult);}
    }
    public void Dispose()
    {
        lock(gate)
        {
            if(closed)return;
            closed=true;mss.Starting-=Start;mss.SampleRequested-=Request;mss.SwitchStreamsRequested-=Switch;
            foreach(var s in sounds)s.Decoder?.Dispose();
            file.Dispose();studio?.Dispose();
        }
    }
}
