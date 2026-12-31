// SPDX-License-Identifier: GPL-3.0-or-later
using System.Buffers.Text;
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json.Serialization;

namespace AETHER;

// Nothing from a request, exception message, playlist, title, caption or device
// name is a log field. The disk format also has no free-text fields on re-read.
[JsonConverter(typeof(JsonStringEnumConverter<DiagnosticKind>))]
internal enum DiagnosticKind
{
    Application, RecordingStarted, RecordingStopped, Connecting, Ready, Sample, Retry,
    UpdateInstalled, ImportCompleted, Response, WorkerStarted, WorkerReady,
    Failure, ImportFailed, InstallFailed, UpdateFailed, DecoderFailed, RendererFailed,
    AudioFailed, WorkerExited, WorkerTimeout, WorkerProtocol, QueueFull, StreamInvalid,
    Timeout, Disconnected, DnsFailed, Refused, TlsFailed, Unauthorized, HttpFailed,
    ApplicationCrash, WindowsHang, WindowsRuntime, EngineFailed
}
internal sealed record DiagnosticFrame(Guid Module, int MethodToken, int Offset);
internal sealed record DiagnosticEvent(DateTimeOffset Utc, Guid Session, Guid Event, Guid Correlation, Guid Build,
    DiagnosticKind Kind, int? Code, long? Ms, int? Attempt, int? HResult, DiagnosticFrame[] Stack,
    int? Width=null, int? Height=null, long? Frames=null, int? Channels=null, double? Buffer=null,
    double? Rate=null, long? WorkingSetMiB=null, long? CpuMs=null, long? WorkerMiB=null, long? WorkerCpuMs=null,
    int[]? Release=null)
{
    internal static DiagnosticFrame[] FramesOf(Exception? error)
    {
        if(error==null)return [];
        var result=new List<DiagnosticFrame>();
        try
        {
            for(int i=0;error!=null&&i<4;i++,error=error.InnerException)
            foreach(var frame in new StackTrace(error,false).GetFrames().Take(32))
            {
                if(frame.GetMethod() is not {} method||!method.HasMetadataToken())continue;
                result.Add(new(method.Module.ModuleVersionId,method.MetadataToken,frame.GetILOffset()));
                if(result.Count==16)return result.ToArray();
            }
        }
        catch(Exception) { /* Never interpolate the error itself. */ }
        return result.ToArray();
    }
}

internal sealed class DiagnosticJournal
{
    readonly string folder;
    readonly object gate=new();
    readonly List<DiagnosticEvent> events=[];
    readonly Guid session=Guid.NewGuid();
    static readonly Guid build=(Assembly.GetEntryAssembly()??typeof(Diagnosis).Assembly).ManifestModule.ModuleVersionId;
    static int[] Release
    {
        get
        {
            var value=BuildNumber.Current;
            return [value.Core.Major,value.Core.Minor,value.Core.Build,value.Train,value.Sequence];
        }
    }
    Guid correlation;
    readonly Task loading;
    Task writer=Task.CompletedTask;
    bool pending,running;
    int options=1;
    internal bool StorageFailed {get; private set;}
    internal int Options=>Volatile.Read(ref options);
    internal int Days=>Options switch{0=>1,1=>7,_=>14};
    internal int Bytes=>Options switch{0=>64*1024,1=>256*1024,_=>1024*1024};
    internal Guid Session=>session;
    internal Guid Correlation {get{lock(gate)return correlation;}}
    volatile bool recording;
    internal bool Recording=>recording;
    internal DiagnosticJournal(string root)
    {
        folder=Path.Combine(root,"Diagnostics");
        correlation=session;
        loading=Task.Run(Load);
    }
    string Disk(string leaf)=>Path.Combine(folder,leaf);
    static bool Regular(string path)=>!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
    void Check()
    {
        if(!Regular(Path.GetDirectoryName(folder)!))throw new IOException();
        Directory.CreateDirectory(folder);
        if(!Regular(folder))throw new IOException();
    }
    void Load()
    {
        try
        {
            Check();
            var path=Disk("limits");
            if(File.Exists(path)&&Regular(path)&&new FileInfo(path).Length==1&&File.ReadAllBytes(path)[0] is var mode&&mode<=2)
                Interlocked.CompareExchange(ref options,mode,1);
            path=Disk("timeline.jsonl");
            if(!File.Exists(path)||!Regular(path)||new FileInfo(path).Length>1024*1024)return;
            var prior=new List<DiagnosticEvent>();
            foreach(var line in File.ReadLines(path).Take(3500))
            {
                if(line.Length>4096)continue;
                try
                {
                    if(JsonSerializer.Deserialize<DiagnosticEvent>(line) is {Stack.Length:<=16} entry&&
                        entry.Release is null or {Length:5}&&Enum.IsDefined(entry.Kind)&&entry.Utc<=DateTimeOffset.UtcNow&&entry.Utc>=DateTimeOffset.UtcNow.AddDays(-Days)&&
                        entry.Stack.All(x=>x!=null))prior.Add(entry);
                }
                catch(JsonException){}
            }
            lock(gate)events.InsertRange(0,prior);
        }
        catch(Exception) { StorageFailed=true; }
    }
    internal void Retention(int index)
    {
        if(index is <0 or >2)return;
        lock(gate){options=index;Queue();}
    }
    internal void BeginPlayback(){ lock(gate)correlation=Guid.NewGuid(); }
    internal void SetRecording(bool on)
    {
        lock(gate)
        {
            if(Recording==on)return;
            recording=on;
            Add(on?DiagnosticKind.RecordingStarted:DiagnosticKind.RecordingStopped);
        }
    }
    internal void Add(DiagnosticKind kind,Exception? error=null,int? code=null,long? ms=null,int? attempt=null,
        Func<string,string>? get=null,int? worker=null,Guid? operation=null)
    {
        static (long?,long?) Usage(int id)
        {
            try{using var p=Process.GetProcessById(id);return(p.WorkingSet64>>20,(long)p.TotalProcessorTime.TotalMilliseconds);}
            catch(Exception){return(null,null);}
        }
        int? Read(string key)=>int.TryParse(get?.Invoke(key),NumberStyles.None,CultureInfo.InvariantCulture,out int x)?x:null;
        double? Value(string key)=>double.TryParse(get?.Invoke(key),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out double n)&&
            double.IsFinite(n)&&n>=0&&n<=1e7?Math.Round(n,3):null;
        var (ram,cpu)=kind==DiagnosticKind.Sample?Usage(Environment.ProcessId):(null,null);
        var (media,mediaCpu)=worker is >0?Usage(worker.Value):(null,null);
        var stack=DiagnosticEvent.FramesOf(error);
        lock(gate)
        {
            events.Add(new(DateTimeOffset.UtcNow,session,Guid.NewGuid(),operation??correlation,build,kind,code,ms,attempt,
                error?.HResult,stack,Read("width"),Read("height"),Read("aether-frames"),Read("audio-params/channel-count"),
                Value("demuxer-cache-duration"),Value("aether-rate"),ram,cpu,media,mediaCpu,
                kind is DiagnosticKind.UpdateInstalled or DiagnosticKind.Application?Release:null));
            if(events.Count>3500)events.RemoveRange(0,events.Count-3500);
            Queue();
        }
    }
    void Queue()
    {
        pending=true;
        if(running)return;
        running=true;
        writer=Task.Run(async()=>{
            await loading.ConfigureAwait(false);
            while(true)
            {
                DiagnosticEvent[] batch;
                lock(gate)
                {
                    if(!pending){running=false;return;}
                    pending=false;
                    batch=Recent();
                }
                try
                {
                    Check();
                    using var data=new MemoryStream();
                    var lines=new Stack<byte[]>();
                    int used=0;
                    foreach(var item in batch.Reverse())
                    {
                        byte[] line=JsonSerializer.SerializeToUtf8Bytes(item);
                        if((used+=line.Length+1)>Bytes)break;
                        lines.Push(line);
                    }
                    foreach(var line in lines){data.Write(line);data.WriteByte(10);}
                    Replace("timeline.jsonl",data.ToArray());
                    Replace("limits",[(byte)Options]);
                    StorageFailed=false;
                }
                catch(Exception){StorageFailed=true;}
                lock(gate){if(!pending){running=false;return;}}
                await Task.Delay(200).ConfigureAwait(false);
            }
        });
    }
    void Replace(string name,byte[] content)
    {
        string tmp=Disk(Guid.NewGuid().ToString("N")+".tmp");
        using(var file=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))file.Write(content);
        try{File.Move(tmp,Disk(name),true);}
        finally{File.Delete(tmp);}
    }
    internal DiagnosticEvent[] Recent()
    {
        lock(gate)
        {
            events.RemoveAll(x=>x.Utc<DateTimeOffset.UtcNow.AddDays(-Days));
            return events.ToArray();
        }
    }
    internal async Task Flush(){await loading.ConfigureAwait(false);Task job;lock(gate)job=writer;await job.ConfigureAwait(false);}
}

internal static class Diagnosis
{
    static DiagnosticJournal? journal;
    internal static DiagnosticJournal Journal=>journal!;
    internal static Guid? CurrentOperation=>journal?.Correlation;
    internal static bool Extended=>journal?.Recording==true;
    internal static void Open(string root)
    {
        journal=new(root);
        Note(DiagnosticKind.Application);
    }
    internal static void Note(DiagnosticKind kind,Exception? error=null,int? code=null,long? ms=null,int? attempt=null,
        Func<string,string>? get=null,int? worker=null,Guid? operation=null)=>
        journal?.Add(kind,error,code,ms,attempt,get,worker,operation);
    internal static DiagnosticKind Problem(string? key,Exception? error=null)
    {
        if(error is TimeoutException)return DiagnosticKind.Timeout;
        if(error!=null)
        {
            key=Delivery.Classify(error);
            if(key=="networkError"&&error is not (HttpRequestException or System.Net.Sockets.SocketException))
                return DiagnosticKind.Failure;
        }
        return key switch{
            "audioFail"=>DiagnosticKind.AudioFailed,"decodeFail"=>DiagnosticKind.DecoderFailed,
            "renderFail" or "dvRenderer"=>DiagnosticKind.RendererFailed,"workerLost"=>DiagnosticKind.WorkerExited,
            "unsupported" or "noData" or "empty" or "invalidData"=>DiagnosticKind.StreamInvalid,
            "serverEnd" or "disconnected" or "interrupted"=>DiagnosticKind.Disconnected,
            "dnsFail"=>DiagnosticKind.DnsFailed,"tlsFail"=>DiagnosticKind.TlsFailed,"refused"=>DiagnosticKind.Refused,
            "unauthorized" or "forbidden" or "auth"=>DiagnosticKind.Unauthorized,"timedOut"=>DiagnosticKind.Timeout,
            "networkError" or "serverFail" or "missingStream" or "rateLimit"=>DiagnosticKind.HttpFailed,
            _=>DiagnosticKind.Failure
        };
    }

    // Only classify URI scheme and a fixed list of format hints. Never save a
    // hostname, path, query, redirect location, HTTP header or exception text.
    internal static (string Scheme,string Hint) Input(string address)
    {
        if(!Uri.TryCreate(address,UriKind.Absolute,out var uri))return ("unknown","unknown");
        string scheme=uri.Scheme switch{"http"=>"HTTP","https"=>"HTTPS","file"=>"file","udp"=>"UDP","rtsp"=>"RTSP",_=>"unknown"};
        return(scheme,Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() switch{
            ".m3u8"=>"HLS",".mpd"=>"DASH",".ts" or ".m2ts"=>"MPEG-TS",".mp4" or ".m4v"=>"MP4",
            ".mkv"=>"Matroska",".webm"=>"WebM",".mov"=>"MOV",".flac"=>"FLAC",".wav"=>"WAV",".mp3"=>"MP3",
            ".aac"=>"AAC",".avi"=>"AVI",".ogg"=>"Ogg",_=>"unknown"});
    }
    internal static Dictionary<string,string> Playback(Func<string,string>? get)
    {
        Dictionary<string,string> result=[];
        if(get==null)return result;
        foreach(string key in new[]{"width","height","container-fps","aether-frames","aether-late","aether-rate","aether-hidden",
            "audio-params/channel-count","audio-params/samplerate","audio-out-params/channel-count","audio-out-params/samplerate",
            "video-bitrate","cache-speed","demuxer-cache-duration","avsync","decoder-frame-drop-count","frame-drop-count",
            "video-params/bits-per-component","video-params/max-cll","current-tracks/video/dolby-vision-profile"})
            result[key]=double.TryParse(get(key),NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var number)
                &&double.IsFinite(number)&&Math.Abs(number)<1e11?number.ToString("0.#####",CultureInfo.InvariantCulture):"—";
        foreach(string key in new[]{"current-vo","current-gpu-context","hwdec-current","video-format","audio-codec-name",
            "video-params/gamma","audio-out-params/format","aether-packet","video-target-params/gamma","sub-visibility",
            "secondary-sub-visibility","paused-for-cache","mute","vo-configured","current-tracks/video/codec-profile","file-format"})
        {
            string v=get(key);
            result[key]=v.Length<=32&&formats.Contains(v)?v:"—";
        }
        result["audio-device"]=get("audio-device") switch{""=>"—","auto"=>"default",_=>"selected"};
        result["aid"]=get("aid") switch {"no"=>"off",var n when int.TryParse(n,out var id)&&id>0=>"selected",_=>"—"};
        bool Match(string value,string pattern)=>value.Length<=256&&Regex.IsMatch(value,@"\A(?:"+pattern+@")\z",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
        string route=get("current-ao");
        result["output"]=Match(route,@"Windows Audio( · Mix [0-9]{1,2} ch / [0-9]{4,6} Hz · IEC HD (DTS-HD \+ MLP|DTS-HD|MLP|−|\?))?")?route:"—";
        string signal=get("video-target-params/primaries");
        result["monitor"]=Match(signal,@"(HDR PQ BT\.2020|SDR G22 BT\.709|DXGI [0-9]{1,3}) · [0-9]{1,2} bpc")?signal:"—";
        string metadata=get("aether-color");
        result["metadata"]=metadata.Length>600?"—":string.Join(" · ",metadata.Split(" · ").Where(part=>
            Match(part,@"Dolby Vision P[0-9]{1,2}|CCID [0-9]{1,2}|BL (HDR10|SDR|HLG|Blu-ray PQ|Dolby Vision)|HDR10\+ SEI|HLG( SEI)?|PQ( reshaped)?|HDR10 PQ|[0-9]{1,2}-bit|BT\.(2020|709)( NCL| CL| YUV)?|P3 D65|RGB|limited|full|Max(CLL|FALL) [0-9]{1,5}|Mastering [0-9.]{1,8}(–[0-9.]{1,8})? cd/m²")));
        return result;
    }
    // Whitelist canonical, non-identifying symptom terms. Treat pasted paths,
    // addresses, keys and headers as indivisible unknown words.
    internal static string Description(string input)
    {
        var terms=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var word in input[..Math.Min(220,input.Length)].Split(' ',StringSplitOptions.RemoveEmptyEntries))
            if(vocabulary.TryGetValue(word.Trim('.',',','!','?'),out var term))terms.Add(term);
        return string.Join(" ",terms.Take(24));
    }
    static readonly HashSet<string> vocabulary=new(StringComparer.OrdinalIgnoreCase){
        "bild","schwarz","flackert","hängt","ton","nach","pause","kein","keine","fehlt","bricht","ab","stockt","ruckelt",
        "verzögert","langsam","verbindung","stumm","untertitel","falsch","absturz","start","erneut","beim","beenden",
        "wechsel","vollbild","fernsehen","sender","wechseln","lautstärke","wiedergabe","quelle","laden","fehler","immer",
        "black","video","audio","sound","missing","after","freezes","flickers","stalls","slow","delayed","no","silent",
        "subtitle","subtitles","wrong","crash","on","launch","exit","fullscreen","switching","channels","playback","source",
        "loading","error","always","update","import","hdr","live","tv","buffering","disconnect","connection","lost"
    };
    static readonly HashSet<string> formats=new(StringComparer.OrdinalIgnoreCase){"DXGI","Direct3D 11","d3d11va","dxva2","none",
        "yes","no","h264","avc","avc1","h.264","h.265","hevc","h265","vp9","vp8","av1","mpeg2","mpeg-2","mpeg4","wmv3",
        "aac","mp4a","mp3","mp2","mpga","ac3","ac-3","eac3","e-ac-3","opus","flac","vorbis","dts","truehd","pcm","float","s16","s32",
        "pq","hlg","bt.1886","srgb","Windows","AETHER","SDR BGRA8","SDR BGRA8 (fallback)","scRGB FP16 · G10 P709",
        "main","high","main 10","baseline","mp4","mpegts","hls","dash","mkv","webm"};
}

internal sealed record DiagnosticArchive(string Summary,string Json,string Timeline)
{
    internal static DiagnosticArchive Create(string summary,object facts,DiagnosticEvent[] events)=>
        new(summary,JsonSerializer.Serialize(new{Schema=1,Version=BuildNumber.Current.Label,
            Build=(Assembly.GetEntryAssembly()??typeof(Diagnosis).Assembly).ManifestModule.ModuleVersionId,
            Snapshot=facts,Events=events},new JsonSerializerOptions{WriteIndented=true,DefaultIgnoreCondition=JsonIgnoreCondition.WhenWritingNull}),
            string.Join('\n',events.Select(e=>JsonSerializer.Serialize(e))));
    internal byte[] Export(byte[]? key=null)
    {
        using var buffer=new MemoryStream();
        using(var zip=new ZipArchive(buffer,ZipArchiveMode.Create,true))
        {
            void Write(string name,string text)
            {
                using var stream=zip.CreateEntry(name).Open();
                stream.Write(Encoding.UTF8.GetBytes(text));
            }
            Write("Summary.txt",Summary);
            Write("Diagnosis.json",Json);
            Write("Timeline.jsonl",Timeline);
        }
        if(key==null)return buffer.ToArray();
        if(key.Length!=32)throw new ArgumentException(nameof(key));
        // RFC 7516 compact JWE, direct symmetric key, no password or KDF.
        // Authenticated header, fresh 256-bit key and 96-bit nonce per report.
        string header=Base64Url.EncodeToString("{\"alg\":\"dir\",\"enc\":\"A256GCM\",\"cty\":\"application/zip\"}"u8);
        byte[] iv=RandomNumberGenerator.GetBytes(12),cipher=new byte[buffer.Length],tag=new byte[16];
        using var aes=new AesGcm(key,16);
        aes.Encrypt(iv,buffer.GetBuffer().AsSpan(0,cipher.Length),cipher,tag,Encoding.ASCII.GetBytes(header));
        return Encoding.ASCII.GetBytes($"{header}..{Base64Url.EncodeToString(iv)}.{Base64Url.EncodeToString(cipher)}.{Base64Url.EncodeToString(tag)}");
    }
}
