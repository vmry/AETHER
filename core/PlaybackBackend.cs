using System.Threading.Channels;
namespace AETHER;

// Worker-side adapter. The transport vocabulary is deliberately shared with
// Beta.2. Unavailable observations return "", unsupported commands return false.
// No UI object crosses the worker or backend boundary.
internal interface IPlaybackBackend : IDisposable
{
    bool Loaded { get; }
    bool Started { get; }
    int NativeError { get; }
    string? End { get; }
    TraceLog Trace { get; }
    void OnEvents(ChannelWriter<bool> signal);
    void Open(string input);
    bool Replace(string input, MediaWorker.SubtitleTracks? selection);
    void Pump();
    string Get(string key);
    bool Set(string key, object value);
    bool Command(params string[] args);
    bool FramingMode(string value);
    void FramingSample(Dictionary<string,string> data, bool reset);
    bool SelectSubtitles(MediaWorker.SubtitleTracks tracks);
    bool SubtitlesSilent();
    bool AttachSubtitle(string path);
    void ReconcileSubtitles();
}
