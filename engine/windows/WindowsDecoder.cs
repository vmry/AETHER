using System.Globalization;
using AETHER.Engine;
using System.Threading.Channels;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.Streaming.Adaptive;
using Windows.Storage;

namespace AETHER;

// Media Foundation owns demux, codecs, the presentation clock, audio device
// negotiation and frame pacing. One WindowsDecoder is bound to one generation.
// Only the isolated worker touches the player or an untrusted media bitstream.
internal sealed partial class WindowsDecoder : IPlaybackBackend
{
    static readonly double attenuation=Environment.GetEnvironmentVariable("AETHER_QA_QUIET")=="1"?1e-9:1;
    readonly MediaPlayer player;
    readonly MediaPlaybackSession session;
    readonly WindowsVideo video;
    readonly MediaWorker.Start start;
    readonly CancellationTokenSource life=new();
    StreamAdapter? custom;
    string color="";
    (int Width,int Height) aperture;
    MediaPlaybackItem? item;
    MediaSource? source;
    AdaptiveMediaSource? adaptive;
    ChannelWriter<bool>? events;
    int disposed,error,finished;
    volatile bool opened;
    volatile string status="opening";
    string audio="",codec="",channels="",rate="",fps="",language="";
    int audioCount,selected=-1;
    double position,duration,seekFrom,seekTo,buffer,level;
    bool userPause,silenced=true,audioOff;
    volatile bool silentTracks;
    void ApplySound()=>player.IsMuted=changing||silenced||audioOff||level==0;
    uint width,height;
    bool paused,waiting,playing,seekable;
    long metadata;
    public TraceLog Trace {get;}=new();
    public bool Loaded => opened || changing && Started;
    public bool Started {get;private set;}
    public int NativeError=>Volatile.Read(ref error);
    public string? End=>NativeError!=0?"error":Volatile.Read(ref finished)!=0?"eof":null;
    public void OnEvents(ChannelWriter<bool> signal)=>events=signal;
    static string N(double d)=>d.ToString("0.########",CultureInfo.InvariantCulture);
    static string Y(bool value)=>value?"yes":"no";
    void Fail(int code,int hr)
    {
        if(Interlocked.CompareExchange(ref error,code,0)!=0)return;
        status="MF "+hr.ToString("X8");
        events?.TryWrite(true);
    }
    public WindowsDecoder(MediaWorker.Start config)
    {
        start=config;
        player=new MediaPlayer {IsMuted=true,Volume=attenuation<1?attenuation:0,AutoPlay=false,IsVideoFrameServerEnabled=true};
        session=player.PlaybackSession;
        if(attenuation<1&&player.Volume>1e-8)throw new InvalidOperationException("Volume guard");
        player.CommandManager.IsEnabled=false;
        video=new((nint)config.Window,player,hr=>Fail(-15,hr));
        session.SeekCompleted+=(_,_)=>{if(!changing){seeking=false;video.Frame();}events?.TryWrite(true);};
        player.VideoFrameAvailable+=Frame;
        player.MediaFailed+=(_,args)=>Fail(args.Error switch
        {
            MediaPlayerError.NetworkError=>-13,
            MediaPlayerError.DecodingError=>-18,
            MediaPlayerError.SourceNotSupported=>-17,
            _=>-16
        },args.ExtendedErrorCode?.HResult??0);
        player.MediaEnded+=(_,_)=>{if(!changing){if(replay)replayFinished=true;else Interlocked.Exchange(ref finished,1);}events?.TryWrite(true);};
        player.MediaOpened+=(_,_)=>{opened=true;events?.TryWrite(true);};
        session.PlaybackStateChanged+=(_,_)=>events?.TryWrite(true);
        video.Start();
    }
    void Frame(MediaPlayer p,object e){if(changing||seeking&&Environment.TickCount64<seekLimit){video.Skip();return;}video.Frame();}
    public void Open(string input){var token=life.Token;_=Task.Run(()=>Load(input,token),token);}
    async Task Load(string input,CancellationToken cancel)
    {
        try
        {
            var uri=new Uri(input,UriKind.Absolute);
            extension=Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
            if(!uri.IsFile&&extension is (".ogv" or ".ogm" or ".oga" or ".ogx" or ".opus"))throw new ExternalCodec();
            WatchOutputs();_=Outputs(cancel);
            if(uri.IsFile&&start.Transport=="file"&&!uri.IsUnc)
            {
                var file=await StorageFile.GetFileFromPathAsync(Path.GetFullPath(input)).AsTask(cancel);

                Stream? stream=new FileStream(file.Path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,65536);
                StudioVideo? studio=null;
                try
                {
                    var prefix=new byte[(int)Math.Min(262144,stream.Length)];
                    stream.ReadExactly(prefix);stream.Position=0;
                    List<PacketTrack>? packets=null;
                    if(extension==".dts")packets=[DtsStream.Read(stream,cancel)];
                    else if(prefix.AsSpan().StartsWith("OggS"u8))packets=[PacketTrack.Ogg(stream,cancel)];
                    else if(prefix.AsSpan().StartsWith("fLaC"u8))packets=[new PacketTrack{Codec="A_FLAC"}];
                    else if(prefix.AsSpan().StartsWith(new byte[]{0x1a,0x45,0xdf,0xa3}))
                    {
                        Index(stream,cancel,true);
                        if(matroska?.EnginePackets==true)packets=matroska.Streams.Values.ToList();
                        else if(RequiresExtension(prefix))throw new ExternalCodec();
                    }
                    else if(RequiresExtension(prefix))throw new ExternalCodec();
                    else if(prefix.AsSpan().StartsWith("FLV"u8))packets=FlashVideo.Read(stream,cancel);
                    else if(extension is ".m2ts" or ".mts" or ".ts")packets=LocalTransport.Read(stream,cancel);
                    if(packets==null&&extension is (".mov" or ".mp4" or ".flv"))studio=StudioVideo.Open(file.Path);
                    // An available Windows FLAC transform can accept an MP4 track
                    // while emitting silence for 32-bit samples. Route indexed FLAC
                    // and its video through the same clock as Matroska.
                    if(studio==null&&packets==null&&extension is (".mp4" or ".m4a" or ".m4v" or ".mov"))
                        packets=StudioVideo.TryFlacMovie((FileStream)stream,cancel);
                    if(packets?.FirstOrDefault(t=>t.Codec=="V_PRORES") is {} proRes)
                    {
                        studio=StudioVideo.FromPackets(file.Path,proRes);
                        packets.Remove(proRes);
                    }
                    if(studio?.Audio.Count>0)packets=[..studio.Audio];
                    if(packets?.FirstOrDefault(t=>t.Codec.StartsWith("V_")) is {} images&&timing.Samples==0)
                        timing=Cadence.Measure(images.Packets.Take(1800).Select(p=>1000*p.Time));
                    if(extension is ".mp4" or ".mov" or ".mkv" or ".m4v")color=ColorProbe.Read(stream);
                    if(extension is ".mp4" or ".mov" or ".m4v")aperture=ColorProbe.Aperture(stream);
                    if(studio!=null||packets!=null)
                    {
                        custom=new StreamAdapter(stream,studio,packets??[],cancel,hr=>Fail(-18,hr)){PlaybackPosition=()=>position};
                        stream=null;studio=null;
                        source=custom.Create();
                    }
                    else if(extension==".mka")
                    {
                        stream.Position=0;random=stream.AsRandomAccessStream();stream=null;
                        source=MediaSource.CreateFromStream(random,"video/x-matroska");
                    }
                    else source=MediaSource.CreateFromStorageFile(file);
                }
                finally{stream?.Dispose();studio?.Dispose();}
            }
            else if(start.Transport=="http"&&uri.Scheme=="http"&&uri.Host=="127.0.0.1")
            {
                if(uri.AbsolutePath.EndsWith(".m3u8",StringComparison.OrdinalIgnoreCase)||uri.AbsolutePath.EndsWith(".mpd",StringComparison.OrdinalIgnoreCase))
                {
                    var result=await AdaptiveMediaSource.CreateFromUriAsync(uri).AsTask(cancel);
                    if(result.Status!=AdaptiveMediaSourceCreationStatus.Success)
                    {
                        Fail(-13,result.ExtendedError?.HResult??(int)result.Status);return;
                    }
                    adaptive=result.MediaSource;
                    if(start.Live&&uri.AbsolutePath.EndsWith("/window/live.m3u8",StringComparison.Ordinal))dvr=uri;
                    source=MediaSource.CreateFromAdaptiveMediaSource(adaptive);
                }
                else if(extension is ".mkv" or ".webm" or ".flac" or ".ogg" or ".flv" or ".dts")await OpenIndexedHttp(uri,cancel);
                else source=MediaSource.CreateFromUri(uri);
            }
            else {Fail(-13,0);return;}
            cancel.ThrowIfCancellationRequested();
            item=new MediaPlaybackItem(source);
            item.TimedMetadataTracksChanged+=(_,_)=>ReconcileSubtitles();
            ReconcileSubtitles();
            ApplyTracks();
            if(requestedDevice!="auto")
            {
                if(outputs.Length==0)await Outputs(cancel);
                try{Device(requestedDevice);}catch{activeDevice="auto";}
            }
            cancel.ThrowIfCancellationRequested();
            player.Source=item;
            player.Play();
        }
        catch(ExternalCodec){Fail(-17,0);}
        catch(Exception ex){
        if(!cancel.IsCancellationRequested)Fail(-16,ex.HResult);}
    }
    public bool Replace(string input,MediaWorker.SubtitleTracks? selection)=>false;
    public void ReconcileSubtitles()
    {
        try
        {
            if(item==null)return;
            var tracks=item.TimedMetadataTracks;
            for(uint i=0;i<tracks.Count;i++)
                if(tracks.GetPresentationMode(i)!=TimedMetadataTrackPresentationMode.Disabled)
                    tracks.SetPresentationMode(i,TimedMetadataTrackPresentationMode.Disabled);
            silentTracks=SubtitlesSilent();
        }
        catch(Exception ex){if(Volatile.Read(ref disposed)==0)Fail(-18,ex.HResult);}
    }
    public bool SubtitlesSilent()=>item!=null&&Enumerable.Range(0,item.TimedMetadataTracks.Count)
        .All(i=>item.TimedMetadataTracks.GetPresentationMode((uint)i)==TimedMetadataTrackPresentationMode.Disabled);
    public bool SelectSubtitles(MediaWorker.SubtitleTracks pair)
    {
        ReconcileSubtitles();
        return SubtitlesSilent()&&Choose(pair);
    }
    public bool AttachSubtitle(string path)=>AddExternal(path);
    public bool FramingMode(string value)
    {
        if(value is not ("fit" or "fill" or "auto" or "cinema")&&
            !(value.StartsWith("zoom-")&&int.TryParse(value.AsSpan(5),out int percent)&&percent is >=100 and <=225))return false;
        video.Mode=value;return true;
    }
    public void FramingSample(Dictionary<string,string> data,bool reset)
    {
        data["aether-aspect"]=N(video.Aspect);data["aether-par"]=height>0&&width>0?N(video.Aspect*height/width):"";
        data["aether-zoom"]=N(video.Zoom);data["aether-edge"]=N(video.Top);data["aether-screen"]=video.Screen;
        data["aether-probes"]=N(video.Probes);
        data["video-target-params/primaries"]=video.Signal;
        data["video-target-params/gamma"]=video.ColorTarget;
        if(video.Profile.Length!=0){data["aether-meter"]=video.Profile;data["aether-levels"]=video.Levels;}
        data["aether-active-aspect"]=N(video.Aspect*height/Math.Max(1,height-video.Top*2));
        data["aether-coalesced"]=N(video.Coalesced);data["aether-resets"]=N(video.Resets);
    }
    void Metadata()
    {
        if(item==null)return;
        int track=item.VideoTracks.SelectedIndex;
        if(track>=0)
        {
            var info=item.VideoTracks[track].GetEncodingProperties();
            codec=info.Subtype switch{"H264ES"=>"H264","HEVCES"=>"HEVC",_=>info.Subtype};
            if(custom!=null)codec=custom.VideoName;
            if(info.FrameRate.Denominator>0&&info.FrameRate.Numerator>0)nominal=N((double)info.FrameRate.Numerator/info.FrameRate.Denominator);
            // AdaptiveMediaSource can synthesize 30/1 for streams of a different cadence.
            fps=timing.Samples>0?N(timing.Minimum):adaptive==null?nominal:"";
            video.HdrSource=color.Contains("BT.2020")&&!color.Contains("reshaped")&&
                (color.Contains("PQ")||color.Contains("HLG")||color.Contains("BL HDR10"));
            video.ExpectedFps=timing.Variable?0:double.TryParse(fps,CultureInfo.InvariantCulture,out double f)?f:0;
            // The adaptive track can advertise a placeholder (e.g. 1920x1080)
            // where the active representation is 720p. Read its natural size.
            if(adaptive!=null&&session.NaturalVideoHeight>0)
            {width=session.NaturalVideoWidth;height=session.NaturalVideoHeight;}
            else if(info.Width>0&&info.Height>0)
            {
                width=info.Width;height=info.Height;
                // The MFT can expose an aligned decoder surface. Use the clean
                // video sample dimensions only for the matching local track.
                if(aperture.Width>0&&aperture.Height>0&&width-aperture.Width is >=0 and <64&&
                   height-aperture.Height is >=0 and <64)
                    (width,height)=((uint)aperture.Width,(uint)aperture.Height);
            }
            double ratio=info.PixelAspectRatio.Denominator>0&&info.PixelAspectRatio.Numerator>0?
                (double)info.PixelAspectRatio.Numerator/info.PixelAspectRatio.Denominator:1;
            if(height>0){video.SourceHeight=(int)height;video.Aspect=ratio*width/height;}
        }
        audioCount=item.AudioTracks.Count;selected=item.AudioTracks.SelectedIndex;
        if(selected>=0)
        {
            var t=item.AudioTracks[selected];
            var info=t.GetEncodingProperties();audio=info.Subtype.Trim('{','}').ToUpperInvariant() switch
            {
                "A2E58EB7-0FA9-48BB-A40C-FA0E156D0645"=>"DTS",
                "EB27CEC4-163E-4CA3-8B74-8E25F91B517E"=>"TrueHD",
                _=>info.Subtype
            };language=t.Language;
            if(custom!=null)audio=custom.AudioName(selected);
            channels=custom!=null?N(custom.Channels(selected)):N(info.ChannelCount);rate=N(info.SampleRate);
        }
        if(audioCount>0&&selected<0&&playing)Fail(-14,0);
        if(item.VideoTracks.Count>0&&track<0&&playing&&height==0)Fail(-17,0);
    }
    public void Pump()
    {
        if(End!=null||disposed!=0)return;
        try
        {
            RefreshRoute();
            if(PumpWindow()){waiting=true;status="Buffering";return;}
            var state=session.PlaybackState;
            waiting=state==MediaPlaybackState.Buffering;
            playing=state==MediaPlaybackState.Playing;
            paused=userPause&&!playing;
            status=state.ToString();
            if(!opened)return;
            if(seeking&&Environment.TickCount64>seekLimit)seeking=false;
            position=session.Position.TotalSeconds;duration=session.NaturalDuration.TotalSeconds;
            seekable=session.CanSeek;
            buffer=-1;
            try
            {
                var intervals=session.GetBufferedRanges();
                foreach(var region in intervals)
                    if(region.Start.TotalSeconds<=position+.04&&region.End.TotalSeconds>position)
                        {buffer=region.End.TotalSeconds-position;break;}
            }
            catch(Exception){ }
            // MF does not implement IMediaBufferingInfo on every adaptive source.
            if(waiting&&adaptive==null&&buffer<0)
            {
                try{buffer=session.BufferingProgress;}
                catch(Exception ex) when(ex.HResult==unchecked((int)0x80004002)){ }
            }
            if(session.NaturalVideoHeight>0&&(height==0||video.Aspect<=0))
            {
                height=session.NaturalVideoHeight;width=session.NaturalVideoWidth;
                video.SourceHeight=(int)height;video.Aspect=(double)width/height;
            }
            position+=clockBase;
            if(replay)duration=0;
            if(start.Live&&seekable&&!replay&&clockBase==0)
            {
                try{
                var ranges=session.GetSeekableRanges();
                if(ranges.Count>0){var r=ranges[ranges.Count-1];seekFrom=clockBase+r.Start.TotalSeconds;seekTo=clockBase+r.End.TotalSeconds;}
                }catch(Exception ex) when(ex.HResult==unchecked((int)0x80004002)){seekFrom=seekTo=0;}
            }
            if(Environment.TickCount64>=metadata){try{Metadata();}catch(Exception ex) when(ex.HResult==unchecked((int)0x80004002)){status="Windows · "+state;}metadata=Environment.TickCount64+800;}
            if(video.Frames>0||audioCount>0&&item?.VideoTracks.Count==0&&playing)Started=true;
        }
        catch(Exception ex){
        Fail(-16,ex.HResult);}
    }
    string Track(string key)
    {
        if(item==null)return "";
        var parts=key.Split('/');
        if(parts.Length!=3||!int.TryParse(parts[1],out int i)||i<0)return "";
        bool sound=i<audioCount;
        int caption=i-audioCount-(width>0?1:0);
        if(caption>=0)
        {
            if(caption>=timeline.Tracks.Count)return "";
            var text=timeline.Tracks[caption];
            var selection=timeline.Selection;
            return parts[2] switch
            {
                "id"=>N(caption+1),"type"=>"sub","lang"=>text.Language,"codec"=>text.Codec,
                "forced"=>Y(text.Forced),"default"=>Y(text.Preferred),"external"=>Y(text.External),
                "selected"=>Y(caption+1==selection.Primary||caption+1==selection.Secondary),
                _=>""
            };
        }
        if(!sound&&i!=audioCount)return "";
        return parts[2] switch
        {
            "id"=>N(sound?i+1:1),"type"=>sound?"audio":"video","codec"=>sound?custom?.AudioName(i)??audio:codec,
            "selected"=>Y(!sound||i==selected&&!audioOff),"lang" when sound&&i<item.AudioTracks.Count=>item.AudioTracks[i].Language,
            _=>""
        };
    }
    string Chapter(string key)
    {
        var a=key.Split('/');
        if(a.Length!=3||matroska==null||!int.TryParse(a[1],out var i)||i<0||i>=matroska.Chapters.Count)return "";
        var chapter=matroska.Chapters[i];return a[2]=="time"?N(chapter.Time):chapter.Name;
    }
    public string Get(string key)=>key switch
    {
        "video-target-params/primaries"=>video.Signal,"video-target-params/gamma"=>video.ColorTarget,
        "aether-color"=>color,"aether-packet"=>custom!=null?"AETHER":"Windows",
        "audio-out-params/channel-count" when custom?.IsPcm(selected)==true=>"2",
        "audio-out-params/format" when custom?.IsPcm(selected)==true=>"float",
        "audio-out-params/samplerate" when custom?.IsPcm(selected)==true=>rate,
        "time-pos"=>N(position),"duration"=>N(duration),"pause"=>Y(paused),"paused-for-cache"=>Y(waiting),
        "mute"=>Y(player.IsMuted),"volume"=>N(level),"speed"=>N(session.PlaybackRate),"seekable"=>Y(seekable),
        "aether-at-edge"=>Y(dvr!=null&&!replay&&!changing&&!seeking&&playing&&!userPause&&seekTo>0&&position>=seekTo-10),
        "aether-range-start"=>N(seekFrom),"aether-range-end"=>N(seekTo),"aether-framing"=>video.Mode,
        "aether-status"=>status,"aether-frames"=>N(video.Frames),
        "aid"=>selected<0||audioOff?"no":N(selected+1),"vid"=>width>0?"1":"no",
        "sid"=>silentTracks?Key(timeline.Selection.Primary):"","secondary-sid"=>silentTracks?Key(timeline.Selection.Secondary):"",
        "sub-auto"=>"no","sub-visibility"=>Y(silentTracks&&timeline.Selection.Primary>0),
        "secondary-sub-visibility"=>Y(silentTracks&&timeline.Selection.Secondary>0),
        "aether-caption"=>Caption(false),"aether-caption2"=>Caption(true),
        "aether-fps-max"=>timing.Samples>0?N(timing.Maximum):"","aether-fps"=>fps,
        "aether-nominal"=>nominal,"aether-vfr"=>Y(timing.Variable),
        "aether-frames-read"=>N(timing.Samples),"aether-rate"=>video.Rate>0?N(video.Rate):"",
        "aether-seeks"=>N(seeks),"aether-late"=>N(video.Late),"aether-hidden"=>N(video.Hidden),
        "aether-seek-skip"=>N(video.Skipped),"demuxer-cache-duration"=>buffer>=0?N(buffer):"",
        "chapter-list/count"=>N(matroska?.Chapters.Count??0),
        _ when key.StartsWith("chapter-list/")=>Chapter(key),
        _ when key.StartsWith("audio-device-list/")=>Endpoint(key),
        "current-ao"=>selected>=0?route.Description:"","audio-device"=>activeDevice,"audio-codec-name"=>audio,
        "audio-params/channel-count"=>channels,"current-tracks/audio/lang"=>language,"audio-params/samplerate"=>rate,
        "width"=>N(width),"height"=>N(height),"video-format" or "current-tracks/video/codec"=>codec,
        "container-fps"=>fps,"current-vo"=>video.Frames>0?"DXGI":"", "current-gpu-context"=>video.Frames>0?"Direct3D 11":"",
        "vo-configured"=>Y(video.Frames>0),"cache-buffering-state"=>waiting&&buffer>=0?N(100*buffer):"",
        "track-list/count"=>N(audioCount+(width>0?1:0)+timeline.Tracks.Count),
        _ when key.StartsWith("track-list/")=>Track(key),
        _=>""
    };
    public bool Set(string key,object value)
    {
        string v=Convert.ToString(value,CultureInfo.InvariantCulture)??"";
        double D()=>double.Parse(v,CultureInfo.InvariantCulture);
        try
        {
            switch(key)
            {
                case "pause":userPause=paused=v=="yes";if(changing)return true;if(paused)player.Pause();else player.Play();return true;
                case "mute":silenced=v=="yes";ApplySound();return true;
                case "volume":level=Math.Clamp(D(),0,100);player.Volume=attenuation*level*.01;ApplySound();return true;
                case "speed":session.PlaybackRate=Math.Clamp(D(),.5,2);return true;
                case "audio-device":requestedDevice=v;if(!opened||Device(v))return true;ChangedOutput();return true;
                case "sub-delay":delay=Math.Clamp(D(),-60,60);return true;
                case "sub-font-size" or "sub-color" or "sub-pos" or "secondary-sub-pos":return true;
                case "audio-delay":return D()==0;
                case "aid" when v is "no" or "auto":
                    audioOff=v=="no";ApplySound();return true;
                case "aid" when item!=null&&int.TryParse(v,out int id)&&id>0&&id<=item.AudioTracks.Count:
                    item.AudioTracks.SelectedIndex=id-1;audioOff=false;ApplySound();metadata=0;return true;
                default:return false;
            }
        }
        catch{return false;}
    }
    public bool Command(params string[] args)
    {
        try
        {
            if(args is ["cycle","pause"])return Set("pause",paused?"no":"yes");
            if(args is ["stop"]){player.Pause();finished=1;return true;}
            if(args is ["seek",var value,..]&&seekable&&double.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out double t))
            {
                if(!args.Any(a=>a.StartsWith("absolute",StringComparison.Ordinal)))t+=position;
                double max=seekTo>seekFrom?seekTo:duration;
                if(max<=seekFrom)return false;
                double target=new Engine.PlaybackRange(seekFrom,max).Resolve(t);
                seekLimit=Environment.TickCount64+1400;
                seeking=true;seeks++;
                if(dvr!=null){RequestWindow(target,args.Contains("aether-live"));return true;}
                session.Position=TimeSpan.FromSeconds(target);return true;
            }
        }
        catch{return false;}
        return false;
    }
    public void Dispose()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        life.Cancel();StopWatching();ReleaseWindow();player.VideoFrameAvailable-=Frame;
        video.Dispose();
        try { player.Source=null; }catch(Exception) { }
        player.Dispose();source?.Dispose();custom?.Dispose();adaptive?.Dispose();random?.Dispose();cached?.Dispose();life.Dispose();
    }
}
