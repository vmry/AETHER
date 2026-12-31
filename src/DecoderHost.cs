using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Threading.Channels;
using System.Text.Json;

namespace AETHER;

internal sealed partial class MediaWorker
{
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    static readonly string[] fast = ["time-pos", "audio-pts", "avsync", "pause", "duration", "aid", "vid", "sid",
        "current-ao", "vo-configured", "paused-for-cache", "volume", "mute", "demuxer-cache-duration",
        "cache-speed", "frame-drop-count", "playlist-count", "video-pts", "aether-status", "aether-frames", "aether-at-edge","aether-range-start", "aether-range-end", "aether-caption","aether-caption2","aether-fps","aether-nominal","aether-rate","aether-hidden","aether-late","aether-seeks","aether-fps-max","aether-vfr","aether-chapter","aether-frames-read","aether-packet","aether-color"];
    static readonly string[] properties = ["width", "height", "video-format", "audio-codec-name", "video-codec", "current-vo",
        "hwdec-current", "current-gpu-context", "video-params/colormatrix", "video-params/gamma", "video-params/primaries",
        "video-params/hw-pixelformat", "video-params/pixelformat", "video-params/max-cll", "video-params/scene-max-r",
        "current-tracks/video/codec-profile", "current-tracks/video/dolby-vision-profile", "video-target-params/gamma",
        "video-target-params/primaries", "video-target-params/colormatrix", "tone-mapping", "video-bitrate", "file-format",
        "container-fps", "audio-out-params/channel-count", "audio-params/samplerate", "audio-out-params/samplerate", "audio-out-params/format",
        "audio-params/hr-channels", "audio-out-params/hr-channels", "current-tracks/audio/lang", "current-tracks/video/codec",
        "video-params/rotate", "video-params/bits-per-component", "audio-params/channel-count", "decoder-frame-drop-count", "mistimed-frame-count", "demuxer-cache-state",
        "cache-buffering-state", "cache-pause-wait", "seekable", "speed", "video-zoom", "brightness", "contrast",
        "saturation", "gamma", "hue", "deinterlace", "video-aspect-override", "audio-device"];

    internal static Func<Start,IPlaybackBackend>? WindowsFactory;
    internal static readonly string[] SubtitleProperties =
        ["sid", "secondary-sid", "sub-visibility", "secondary-sub-visibility", "sub-auto", "track-list/count", "aether-caption","aether-caption2"];
    sealed class Statistics(IPlaybackBackend decoder)
    {
        readonly Dictionary<string, string> fields = new(StringComparer.Ordinal);
        long details, lists;
        bool started, loaded;
        void List(string key, int max, params string[] names)
        {
            string count = key + "/count";
            fields[count] = decoder.Get(count);
            if (!int.TryParse(fields[count], out int n)) return;
            for (int i = 0; i < Math.Min(n, max); i++)
                foreach (string field in names)
                {
                    string path = key + "/" + i + "/" + field;
                    var value = decoder.Get(path);
                    if (value.Length <= 256) fields[path] = value;
                }
        }
        internal State Capture(bool ok = true, bool tick = false, bool reset = false, bool update = false)
        {
            decoder.Pump();
            var now = Environment.TickCount64;
            if (reset || started != decoder.Started || loaded != decoder.Loaded || fields.Count == 0)
            {
                started = decoder.Started; loaded = decoder.Loaded;
                fields.Clear();
                lists = details = 0;
            }
#if AETHER_CORE
            fields["aether-framing"] = decoder.Get("aether-framing");
            decoder.FramingSample(fields, reset);
            decoder.ReconcileSubtitles();
            if (loaded && fields.GetValueOrDefault("track-list/count") != decoder.Get("track-list/count")) lists = 0;
            foreach (string key in SubtitleProperties)
                if (key is not ("sid" or "track-list/count")) fields[key] = decoder.Get(key);
#endif
            foreach (var key in fast) fields[key] = decoder.Get(key);
            if (loaded && (now >= details || update))
            {
                foreach (var key in properties)
                {
                    string value = decoder.Get(key);
                    fields[key] = value.Length <= (key == "demuxer-cache-state" ? 32768 : 512) ? value : "";
                }
                details = now + 950;
            }
            if (loaded && (now >= lists || update))
            {
                foreach (var key in fields.Keys.Where(k => k.StartsWith("track-list/", StringComparison.Ordinal) || k.StartsWith("audio-device-list/", StringComparison.Ordinal)).ToArray()) fields.Remove(key);
                List("track-list", 256, "type", "id", "lang", "title", "codec", "hls-bitrate",
                    "default", "forced", "external", "selected");
                List("chapter-list",256,"time","title");
                List("audio-device-list", 200, "name", "description");
                lists = now + 5000;
            }
            // Serialization finishes before the next capture mutates fields.
            return new(ok, tick, loaded, started, decoder.End, decoder.NativeError, decoder.Trace.Drain(), decoder.Trace.Fault, fields, reset);
        }
    }

    // Each retune gets fresh MF objects. Old callbacks can only wake the
    // worker. A snapshot always belongs to the current decoder.
    sealed class ActiveDecoder(Start start):IDisposable
    {
        public IPlaybackBackend Current {get; private set;}=Create(start);
        static IPlaybackBackend Create(Start cfg)=>WindowsFactory?.Invoke(cfg)??throw new InvalidOperationException("No media adapter");
        public IPlaybackBackend Reset(SubtitleTracks? pair)
        {
            Current.Dispose();
            return Current=Create(start with{Subtitles=pair});
        }
        public void Dispose()=>Current.Dispose();
    }

    // Only the test executable supplies a suspension callback or requests a software display.
    internal static async Task<int> RunAsync(Func<string, Task>? before = null, bool softwareDisplay = false)
    {
        try
        {
            using var stdin = Console.OpenStandardInput();
            var id = new byte[16];
            await stdin.ReadExactlyAsync(id).ConfigureAwait(false);
            using var pipe = new NamedPipeClientStream(".", PipeName(new Guid(id)), PipeDirection.InOut, AsyncUser,
                System.Security.Principal.TokenImpersonationLevel.Identification);
            Start c;
            using (var boot = new CancellationTokenSource(12000))
            {
                await pipe.ConnectAsync(boot.Token).ConfigureAwait(false);
                c = await Read<Start>(pipe, boot.Token).ConfigureAwait(false);
                if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint ownerPid) || ownerPid != c.Parent) return 2;
            }
            using var parent = Process.GetProcessById(c.Parent);
            if (c.Parent == Environment.ProcessId || parent.HasExited ||
                !c.Headless && (GetWindowThreadProcessId((nint)c.Window, out uint windowOwner) == 0 || windowOwner != c.Parent)) return 2;
            parent.Exited += (_, _) => Environment.Exit(3);
            parent.EnableRaisingEvents = true;
            if (before != null) await before("init").ConfigureAwait(false);
            if(!c.Windows||c.Headless||c.Subtitles is {Valid:false})return 2;
            using var owner=new ActiveDecoder(c);
            var decoder=owner.Current;
            var stats = new Statistics(decoder);
            var snapshots = new SnapshotStream();
            await Write(pipe, stats.Capture(), default).ConfigureAwait(false);
            var changes = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { SingleReader = true, AllowSynchronousContinuations = false });
            decoder.OnEvents(changes.Writer);
            var events = changes.Reader.WaitToReadAsync().AsTask();
            long acceleratedUntil = 0;
            var idle = TimeSpan.FromMilliseconds(160);
            var starting = TimeSpan.FromMilliseconds(45);
            var captionInterval = TimeSpan.FromMilliseconds(35);
            using var ticker = new PeriodicTimer(idle);
            var pulse = ticker.WaitForNextTickAsync().AsTask();
            var inbox = new Inbox<Request>(pipe, false, default);
            while (true)
            {
                await Task.WhenAny(inbox.Pending, pulse, events).ConfigureAwait(false);
                if (!inbox.Pending.IsCompleted)
                {
                    bool changed = false;
                    if (events.IsCompleted)
                    {
                        if (!await events.ConfigureAwait(false)) return 0;
                        changes.Reader.TryRead(out _);
                        var previous = (decoder.Loaded, decoder.Started, decoder.End, decoder.NativeError);
                        decoder.Pump();
                        changed = decoder.Get("aether-caption")!="" || previous != (decoder.Loaded, decoder.Started, decoder.End, decoder.NativeError);
                        events = changes.Reader.WaitToReadAsync().AsTask();
                    }
                    if (pulse.IsCompleted)
                    {
                        if (!await pulse.ConfigureAwait(false)) return 0;
                        pulse = ticker.WaitForNextTickAsync().AsTask();
                        changed = true;
                    }
                    if (changed)
                    {
                        var next = stats.Capture(tick: true);
                        if (Environment.TickCount64 >= acceleratedUntil || next.End != null ||
                            next.Started && double.TryParse(next.Sample?.GetValueOrDefault("time-pos"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds) && seconds >= .08)
                        {
                            var target=next.Sample?.GetValueOrDefault("sid") is {Length:>0} sid && sid!="no" && next.Sample.GetValueOrDefault("pause")!="yes" ? captionInterval : idle;
                            if(ticker.Period!=target)ticker.Period=target;
                        }
                        await Write(pipe, snapshots.Encode(next), default).ConfigureAwait(false);
                    }
                    continue;
                }
                var r = await inbox.TakeAsync(default).ConfigureAwait(false);
                if (before != null) await before(r.Op).ConfigureAwait(false);
                var a = r.Args;
                bool ok = true;
                switch (r.Op)
                {
#if AETHER_CORE
                    case "set" when a is ["aether-framing", var mode]:
                        ok = decoder.FramingMode(mode); break;
                    case "subtitles" when a.Length == 0 && r.Subtitles != null:
                        ok = decoder.SelectSubtitles(r.Subtitles); break;
                    case "attach-subtitle" when a.Length == 1:
                        ok = decoder.AttachSubtitle(a[0]); break;
                    case "set" when a is ["sid", var primary]:
                        ok = decoder.SelectSubtitles(new(primary, "no")); break;
                    case "command" when a is ["sub-add", ..] or ["cycle", "sid" or "secondary-sid" or "sub-visibility" or "secondary-sub-visibility", ..]:
                        ok = false; break;
#endif
                    case "set" when a.Length == 2 && a[0] is "aid" or "audio-delay" or "audio-device" or "cache-pause-wait" or
                        "deinterlace" or "keep-open" or "loop-file" or "mute" or "pause" or "sid" or "speed" or "stream-record" or
                        "sub-color" or "sub-delay" or "sub-font-size" or "sub-pos" or "secondary-sub-pos" or "vid" or "video-aspect-override" or "video-zoom" or
                        "volume" or "brightness" or "contrast" or "saturation" or "gamma" or "hue":
                        ok = decoder.Set(a[0], a[1]); break;
                    case "open" when a.Length == 1:
                        r.Initial?.Apply(decoder);
                        decoder.Open(a[0]);
                        break;
                    case "replace" when a.Length==1 && c.Transport=="http" && c.Live && r.Subtitles is not {Valid:false}:
                        decoder=owner.Reset(r.Subtitles);
                        decoder.OnEvents(changes.Writer);
                        stats=new Statistics(decoder);
                        r.Initial?.Apply(decoder);
                        decoder.Open(a[0]);
                        break;
                    case "command" when a.Length is > 0 and <= 12 && a[0] is "cycle" or "seek" or "stop" or "sub-add" or "screenshot-to-file":
                        ok = decoder.Command(a); break;
                    case "close":
                        owner.Dispose();
                        await Write(pipe, new State(true), default).ConfigureAwait(false);
                        return 0;
                    default: ok = false; break;
                }
                if (ok && r.Op is "replace" or "open") { acceleratedUntil = Environment.TickCount64 + 2000; ticker.Period = starting; }
                var snapshot = stats.Capture(ok, reset: ok && r.Op is "replace" or "open",
                    update: r.Op is "subtitles" or "attach-subtitle" || a is ["sub-add", ..] || r.Op == "set" && a is not ["mute" or "volume", ..]);
                await Write(pipe, snapshots.Encode(snapshot), default).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or OperationCanceledException or TimeoutException or InvalidDataException or InvalidOperationException or
            ArgumentException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or System.ComponentModel.Win32Exception)
        { return 2; }
    }
}
