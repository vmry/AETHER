// Test-only adapter for both UI processes. No playback APIs, background service or network.
// Signals go into a new handoff directory selected by the local comparison runner.
using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

internal sealed class Comparison
{
    readonly string folder;
    internal string Playlist => Path.Combine(folder, "channels.m3u");
    internal string Guide => Path.Combine(folder, "guide.xml");
    internal string English => Path.Combine(folder, "english.m3u");
    internal string Profile => Path.Combine(folder, "profile");
    internal int Width { get; }
    internal int Height { get; }
    internal bool Tour { get; }
    internal Comparison(string directory)
    {
        folder = Path.GetFullPath(directory);
        if (!Path.IsPathFullyQualified(directory) || folder.StartsWith(@"\\", StringComparison.Ordinal)
            || (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0
            || Directory.Exists(Profile) || !File.Exists(Playlist) || !File.Exists(Guide) || !File.Exists(English))
            throw new InvalidDataException("A fresh local test scenario is required.");
        using var settings = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "scenario.json")));
        var spec = settings.RootElement;
        Width = spec.GetProperty("width").GetInt32();
        Height = spec.GetProperty("height").GetInt32();
        Tour = spec.GetProperty("tour").GetBoolean();
        if (Width is < 860 or > 4096 || Height is < 540 or > 2160) throw new InvalidDataException("Window size");
    }

    void Publish(string name, object value)
    {
        string file = Path.Combine(folder, name);
        using (var stream = new FileStream(file + ".new", FileMode.CreateNew, FileAccess.Write, FileShare.None))
            JsonSerializer.Serialize(stream, value);
        File.Move(file + ".new", file);
    }

    internal void Ready(int workerId, nint hwnd)
    {
        if (workerId <= 0 || hwnd == 0) throw new InvalidOperationException("No visible session");
        Publish("ready.json", new { workerId, hwnd = hwnd.ToInt64() });
    }

    // A native directory notification runs outside the UI thread. No per-frame polling.
    async Task WaitAsync(string name, int seconds)
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watch = new FileSystemWatcher(folder, name) { NotifyFilter = NotifyFilters.FileName };
        watch.Created += (_, _) => gate.TrySetResult(true);
        watch.Renamed += (_, _) => gate.TrySetResult(true);
        watch.Error += (_, _) => gate.TrySetException(new IOException("Signal watcher"));
        watch.EnableRaisingEvents = true;
        if (!File.Exists(Path.Combine(folder, name)))
            await gate.Task.WaitAsync(TimeSpan.FromSeconds(seconds));
    }

    internal Task WaitForRecordAsync() => WaitAsync("record", 30);
    internal Task WaitForFinishAsync() => WaitAsync("finish", 60);
    internal async Task ShotAsync(string label, nint hwnd=0)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(label, @"\A[a-z][a-z0-9-]{0,40}\z"))
            throw new InvalidDataException("Invalid screenshot label");
        Publish("shot-"+label+".json", new { hwnd=hwnd.ToInt64() });
        await WaitAsync("shot-"+label+".ok",20);
    }
    internal void Done() => Publish("done", true);
    internal void End(int workerId, string? renderer, string? context, string? hwdec, double position,
        double drops, double decoderDrops, string? audio = null, double audioPosition = -1)
    {
        Publish("end.json", new { workerId, renderer, context, hwdec, position, drops, decoderDrops, audio, audioPosition });
    }
}
