using System.Globalization;
using System.Text.Json;

namespace AETHER;

// Direct access is reserved for in-process codec probes. In the desktop
// process all getters are immutable snapshots. No property read opens a pipe.
internal sealed class EngineSession : IDisposable, IAsyncDisposable
{
    internal static bool Isolate { get; set; } = true;
    readonly IPlaybackBackend? local = null;
    internal bool IsWindows { get; }
    internal Relay? InputRelay;
#if AETHER_CORE
    internal Guid? DiagnosticOperation { get; set; }=Diagnosis.CurrentOperation;
#endif
    internal string PathReason { get; set; } = "";
    readonly TaskCompletionSource<bool> opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task<bool> WaitForMedia(CancellationToken token) => opened.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
    internal readonly Engine.ProgressWatch Watch = new();
    readonly MediaWorker? worker;
    int disposed;
    int rejected;
    internal bool TakeRejection() => Interlocked.Exchange(ref rejected, 0) != 0;
    volatile MediaWorker.State state = new();
    volatile TraceLog remoteTrace = new();
    internal event Action? Changed;
    public TraceLog Trace => local?.Trace ?? remoteTrace;
    public bool Loaded => local?.Loaded ?? state.Loaded;
    public bool Started => local?.Started ?? state.Started;
    public string? End => local?.End ?? state.End;
    public int NativeError => local?.NativeError ?? state.Error;
    internal bool DecoderExited => state is { Error: MediaWorker.Lost, Reason: MediaWorker.Loss.Exited or MediaWorker.Loss.BrokenPipe };
    internal bool Closed => Volatile.Read(ref disposed) != 0;
    internal int? WorkerId => worker?.Id;
    internal Task Shutdown => worker?.Completion ?? Task.CompletedTask;

    public EngineSession(IntPtr window, bool headless = false, int cacheMb = 128, int bufferSec = 3, bool hardware = true, string? record = null, bool passthrough = false, Settings? preferences = null, string transport = "", bool windows = true)
    {
        IsWindows = windows;
        if (!windows) throw new Fault("unsupported");
        var cfg = preferences ?? new Settings { BufferMode = 4 };
        // Do not serialize Settings. The worker needs no profile, update keys,
        // playlist, cookies, device list, account or source-specific headers.
        var start = new MediaWorker.Start(Environment.ProcessId, window.ToInt64(), headless, cacheMb, bufferSec,
            hardware, record, passthrough, transport, cfg.BufferMode, cfg.Timeout, cfg.Decoder, cfg.Renderer,
            cfg.Hdr, cfg.Exclusive, cfg.Layout, Windows:windows, Live:cfg.LiveInput);
#if AETHER_CORE
        start = start with { Subtitles = MediaWorker.SubtitleTracks.From(cfg) };
#endif
        worker = new MediaWorker(start, Receive);
    }

    internal async Task ReadyAsync(CancellationToken ct = default)
    {
        if (worker == null) return;
        try
        {
            if (!await worker.Ready.WaitAsync(ct).ConfigureAwait(false)) throw new InvalidOperationException("engine");
        }
        catch (OperationCanceledException) { worker.Abort(); throw; }
    }
    void Receive(MediaWorker.State next)
    {
        if (Closed) return;
        var before = state;
#if AETHER_CORE
        if(next.Error==MediaWorker.Lost&&before.Error!=next.Error)
            Diagnosis.Note(next.Reason switch{
                MediaWorker.Loss.Deadline=>DiagnosticKind.WorkerTimeout,
                MediaWorker.Loss.InvalidFrame=>DiagnosticKind.WorkerProtocol,
                _=>DiagnosticKind.WorkerExited},code:next.ExitCode,operation:DiagnosticOperation);
        else if(next.Error!=0&&next.Error!=before.Error)
            Diagnosis.Note(DiagnosticKind.EngineFailed,code:next.Error,operation:DiagnosticOperation);
        if(next.RejectedControl&&!before.RejectedControl)Diagnosis.Note(DiagnosticKind.QueueFull,operation:DiagnosticOperation);
#endif
        if (next.Reset) remoteTrace = new();
        if (next.Error == MediaWorker.Lost) remoteTrace.Add($"worker.exit {next.Reason} {next.ExitCode:X8}");
        else if (next.Log != null) remoteTrace.Accept(next.Log, next.Fault);
        if (next.RejectedControl) Interlocked.Exchange(ref rejected, 1);
        state = next;
        if (next.End != null || next.Error != 0) opened.TrySetResult(false);
        else if (next.Started) opened.TrySetResult(true);
        if (next.RejectedControl || before.Loaded != next.Loaded || before.Started != next.Started || before.End != next.End ||
            before.Error != next.Error || before.Sample?.GetValueOrDefault("pause") != next.Sample?.GetValueOrDefault("pause")
#if AETHER_CORE
            || SubtitleChanged(before.Sample, next.Sample)
#endif
            )
            Changed?.Invoke();
    }

#if AETHER_CORE
    static bool SubtitleChanged(Dictionary<string,string>? a, Dictionary<string,string>? b)
    {
        foreach (var key in MediaWorker.SubtitleProperties)
            if (a?.GetValueOrDefault(key) != b?.GetValueOrDefault(key)) return true;
        return false;
    }

    // Transport acknowledgements are ordered, UI continuations are not.
    // Never attribute the result of an older action to a newer selection.
    long subtitleOrder;
    long waitingForSubtitle;
    internal bool SubtitlePending => Volatile.Read(ref waitingForSubtitle) != 0;
    internal bool SubtitlesOff
    {
        get
        {
            if (Closed || SubtitlePending) return false;
            if (local != null) return local.Loaded && local.SubtitlesSilent();
            var sample = state;
            return sample.Loaded && sample.Sample is { } data &&
                data.GetValueOrDefault("sid") == "no" && data.GetValueOrDefault("secondary-sid") == "no" &&
                data.GetValueOrDefault("sub-visibility") == "no" && data.GetValueOrDefault("secondary-sub-visibility") == "no";
        }
    }
    internal async Task<bool> SetSubtitleAsync(string primary, string secondary = "no", CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var pair = new MediaWorker.SubtitleTracks(primary, secondary);
        if (Closed || !pair.Valid) return false;
        long request = Interlocked.Increment(ref subtitleOrder);
        Volatile.Write(ref waitingForSubtitle, request);
        try
        {
            bool ok = local != null ? local.SelectSubtitles(pair) :
                await worker!.SubmitAsync(new("subtitles", [], Subtitles: pair), ct).ConfigureAwait(false);
            return ok && !Closed && request == Volatile.Read(ref subtitleOrder);
        }
        finally { Interlocked.CompareExchange(ref waitingForSubtitle, 0, request); }
    }
    internal async Task<bool> AddSubtitleAsync(string path, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (Closed || string.IsNullOrEmpty(path) || path.Length > 32767) return false;
        long order = Volatile.Read(ref subtitleOrder);
        bool ok = local != null ? local.AttachSubtitle(path) :
            await worker!.SubmitAsync(new("attach-subtitle", [path]), ct).ConfigureAwait(false);
        return ok && !Closed && order == Volatile.Read(ref subtitleOrder);
    }
    void InvalidateSubtitleSelection()
    {
        Interlocked.Increment(ref subtitleOrder);
        Interlocked.Exchange(ref waitingForSubtitle, 0);
    }
#endif

    public string Get(string key) => Closed ? "" : local?.Get(key) ?? state.Sample?.GetValueOrDefault(key) ?? "";
    static MediaWorker.Request Property(string key, object value) => new("set", [key, Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""]);
    // Transient UI controls enqueue work. File writes, settings and lifecycle
    // transitions use the acknowledged versions below.
    public bool Set(string key, object value) => !Closed && (local?.Set(key, value) ?? worker!.Post(Property(key, value)));
    public bool Command(params string[] args) => !Closed && (local?.Command(args) ?? worker!.Post(new("command", args)));
    internal Task<bool> SetAsync(string key, object value, CancellationToken ct = default) =>
        local != null ? Task.FromResult(local.Set(key, value)) : worker!.SubmitAsync(Property(key, value), ct);
    internal Task<bool> CommandAsync(CancellationToken ct, params string[] args) =>
        local != null ? Task.FromResult(local.Command(args)) : worker!.SubmitAsync(new("command", args), ct);
    internal Task<bool> ReplaceAsync(string input, CancellationToken ct, Settings? playback = null)
    {
        ct.ThrowIfCancellationRequested();
        MediaWorker.SubtitleTracks? next = null;
#if AETHER_CORE
        InvalidateSubtitleSelection();
        if (playback != null) next = MediaWorker.SubtitleTracks.From(playback);
#endif
        return local != null ? Task.FromResult(local.Replace(input, next)) :
            worker!.SubmitAsync(new("replace", [input], playback == null ? null : new MediaWorker.Presentation(playback.SubSize,playback.SubPos,playback.SubColor,playback.SubDelay,playback.AudioDelay,playback.AudioDevice),next), ct);
    }
    internal async Task OpenAsync(string input, CancellationToken ct, MediaWorker.Presentation? initial = null)
    {
        ct.ThrowIfCancellationRequested();
#if AETHER_CORE
        InvalidateSubtitleSelection();
#endif
        if (local != null)
        {
            initial?.Apply(local);
            local.Open(input);
        }
        else if (!await worker!.SubmitAsync(new("open", [input], initial), ct).ConfigureAwait(false)) throw new IOException("load");
    }
    internal void Open(string input) => (local ?? throw new InvalidOperationException("Use OpenAsync")).Open(input);
    public void Pump() => local?.Pump();

    public double Number(string key, double fallback = 0) =>
        double.TryParse(Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && double.IsFinite(d) ? d : fallback;

    internal (double Start, double End)? History(double time) =>
        Number("aether-range-end")>0 ? (Number("aether-range-start"),Number("aether-range-end")) : null;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        Changed = null;
        if (worker != null) _ = worker.DisposeAsync().AsTask();
        local?.Dispose();
    }
    public ValueTask DisposeAsync() { Dispose(); return new(Shutdown); }
}
