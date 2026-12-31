using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.Streaming.Adaptive;

namespace AETHER;

// Media Foundation clamps HLS LIVE seeks to the moving start offset on some
// systems, even inside GetSeekableRanges(). For replay we present a finite
// snapshot of the *same* local ring. No extra connection to the provider.
// Clock conversion, discontinuity repair and eviction are owned by the relay.
internal sealed partial class WindowsDecoder
{
    readonly record struct DvrSpan(double From,double To)
    {
        public static DvrSpan Parse(string text)
        {
            var fields=text.Split('/');
            if(fields.Length!=2||!long.TryParse(fields[0],NumberStyles.None,CultureInfo.InvariantCulture,out long from)
                ||!long.TryParse(fields[1],NumberStyles.None,CultureInfo.InvariantCulture,out long to)||to<=from)
                throw new InvalidDataException("bounds");
            return new(from/90000d,to/90000d);
        }
    }

    sealed record WindowSource(AdaptiveMediaSource Input,DvrSpan Span,bool Edge);
    Uri? dvr;
    DvrSpan segmentRange;
    double clockBase;
    long nextBounds;
    volatile bool replay,changing,replayFinished;
    Task<WindowSource>? preparing;
    Task<DvrSpan>? checking;
    double? requested;
    bool requestEdge,entering;
    long openingDeadline;
    int restoreAudio;
    static HttpClient LocalWindowClient()=>new(new SocketsHttpHandler{UseProxy=false,UseCookies=false,AllowAutoRedirect=false})
        {Timeout=TimeSpan.FromSeconds(4),MaxResponseContentBufferSize=131072};

    static async Task<DvrSpan> ReadBounds(Uri uri,CancellationToken cancel,bool edge=false)
    {
        using var request=LocalWindowClient();
        return DvrSpan.Parse(await request.GetStringAsync(new Uri(uri,edge?"edge":"bounds"),cancel).ConfigureAwait(false));
    }
    static async Task<WindowSource> PrepareWindow(Uri uri,bool edge,CancellationToken cancel)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromSeconds(7));
        cancel=deadline.Token;
        AdaptiveMediaSourceCreationResult result;
        DvrSpan span;
        if(edge)
        {
            span=await ReadBounds(uri,cancel,true).ConfigureAwait(false);
            Uri resumed=new(uri,FormattableString.Invariant($"resume-{Math.Round(span.From*90000)}.m3u8"));
            result=await AdaptiveMediaSource.CreateFromUriAsync(resumed).AsTask(cancel).ConfigureAwait(false);
        }
        else
        {
            Uri movie=new(uri,"snapshot.m3u8");
            using var request=LocalWindowClient();
            var data=await request.GetByteArrayAsync(movie,cancel).ConfigureAwait(false);
            const string tag="#AETHER-DVR:";
            var descriptor=Encoding.ASCII.GetString(data).Split('\n').First(s=>s.StartsWith(tag,StringComparison.Ordinal));
            span=DvrSpan.Parse(descriptor[tag.Length..]);
            using var stream=new MemoryStream(data,false);
            using var input=stream.AsInputStream();
            result=await AdaptiveMediaSource.CreateFromStreamAsync(input,movie,"application/vnd.apple.mpegurl").AsTask(cancel).ConfigureAwait(false);
        }
        if(result.Status!=AdaptiveMediaSourceCreationStatus.Success)throw new IOException("ring");
        return new(result.MediaSource,span,edge);
    }

    void RequestWindow(double target,bool edge)
    {
        requested=target;requestEdge=edge;
        seekLimit=Environment.TickCount64+5000;
        seeking=true;
        if(changing)return; // Only the latest intent is applied when the async open completes.
        if(!edge&&replay&&target>=segmentRange.From&&target<segmentRange.To-.08)
        {
            SeekWithinSnapshot();
            return;
        }
        changing=true;
        restoreAudio=selected;
        player.IsMuted=true;
        player.Pause();
        StartPrepare(edge);
    }

    void StartPrepare(bool edge)
    {
        preparing=PrepareWindow(dvr!,edge,life.Token);
        _=preparing.ContinueWith(_=>events?.TryWrite(true),CancellationToken.None,
            TaskContinuationOptions.RunContinuationsAsynchronously,TaskScheduler.Default);
    }
    void ReleaseWindow()
    {
        if(preparing is {} pending)
            _=pending.ContinueWith(t=>
            {
                if(t.IsCompletedSuccessfully)t.Result.Input.Dispose();
                else _=t.Exception;
            },TaskScheduler.Default);
        if(checking is {} bounds)
            _=bounds.ContinueWith(t=>{_=t.Exception;},TaskScheduler.Default);
    }
    void SeekWithinSnapshot()
    {
        double absolute=Math.Clamp(requested!.Value,segmentRange.From,Math.Max(segmentRange.From,segmentRange.To-.08));
        requested=null;
        seeking=true;
        seekLimit=Environment.TickCount64+1600;
        replayFinished=false;
        session.Position=TimeSpan.FromSeconds(absolute-clockBase);
    }

    // Called only by the decoder control loop. Asynchronous operations never
    // assign the source from a continuation on a different thread.
    bool PumpWindow()
    {
        if(dvr==null)return false;
        long now=Environment.TickCount64;
        if(preparing is { } task)
        {
            if(!task.IsCompleted)return true;
            preparing=null;
            if(!task.IsCompletedSuccessfully)
            {
                _=task.Exception;changing=seeking=false;requested=null;
                ApplySound();
                if(!userPause)player.Play();
                return false;
            }
            var window=task.Result;
            if(window.Edge!=requestEdge)
            {
                window.Input.Dispose();
                StartPrepare(requestEdge);
                return true;
            }
            var previous=source;
            var old=adaptive;
            opened=false;entering=true;openingDeadline=now+8000;
            replayFinished=false;
            replay=!window.Edge;
            segmentRange=window.Span;
            seekFrom=clockBase=window.Span.From;
            seekTo=window.Span.To;
            adaptive=window.Input;
            source=MediaSource.CreateFromAdaptiveMediaSource(adaptive);
            item=new MediaPlaybackItem(source);
            item.TimedMetadataTracksChanged+=(_,_)=>ReconcileSubtitles();
            ReconcileSubtitles();
            player.Source=item;
            previous?.Dispose();old?.Dispose();
            metadata=0;
            return true;
        }
        if(entering)
        {
            if(!opened)
            {
                if(now>=openingDeadline)Fail(-13,unchecked((int)0x800705B4));
                return true;
            }
            entering=changing=false;
            if(requestEdge==replay)
            {
                RequestWindow(requested!.Value,requestEdge);return true;
            }
            ReconcileSubtitles();
            if(item!=null&&restoreAudio>=0&&restoreAudio<item.AudioTracks.Count)item.AudioTracks.SelectedIndex=restoreAudio;
            if(replay)SeekWithinSnapshot();
            else {seeking=false;requested=null;}
            ApplySound();
            if(!userPause)player.Play();
            else player.Pause();
        }
        if(!replay&&clockBase==0)return false;
        if(checking is { IsCompleted:true } check)
        {
            checking=null;
            if(check.IsCompletedSuccessfully){seekFrom=check.Result.From;seekTo=check.Result.To;}
            else _=check.Exception;
        }
        if(now>=nextBounds&&checking==null)
        {
            checking=ReadBounds(dvr,life.Token);nextBounds=now+800;
        }
        // A paused DVR can outlive its oldest segment. On resume reopen at
        // the oldest available keyframe. Never issue an expired upstream URL.
        if(replay&&!userPause&&!seeking&&position+.12<seekFrom)
        {
            RequestWindow(seekFrom,false);
            return true;
        }
        if(replayFinished&&!userPause&&seekTo>segmentRange.To)
        {
            replayFinished=false;
            RequestWindow(Math.Max(seekFrom,segmentRange.To),false);
            return true;
        }
        return false;
    }
}
