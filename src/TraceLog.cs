using System.IO.MemoryMappedFiles;

namespace AETHER;

// A fast-fail bypasses managed exception handlers. Leave a seven-byte local
// marker on abnormal exit, without writing input, timestamps, URIs or dumps.
// The UI only changes a byte in memory when the window mode changes.
internal static class DesktopHealth
{
    internal enum Phase : byte { Open = 1, Dock, Window, Full, Mini, PlayerClosing }
    internal static Phase? Previous { get; private set; }
    static FileStream? stream;
    static MemoryMappedViewAccessor? view;
    internal const string Marker = "session.state";
    static ReadOnlySpan<byte> Magic => "AETH1:"u8;

    internal static void Begin(string root)
    {
        if (stream != null) return;
        Previous = null;
        try
        {
            string path = Path.Combine(root, Marker);
            if (File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint)) return;
            bool exists = File.Exists(path);
            if (exists && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return;
            stream = new FileStream(path, exists ? FileMode.Open : FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
            if (exists)
            {
                Span<byte> data = stackalloc byte[7];
                if (stream.Length != data.Length) { Release(); return; }
                stream.ReadExactly(data);
                if (!data[..6].SequenceEqual(Magic) || !Enum.IsDefined((Phase)data[6])) { Release(); return; }
                Previous = (Phase)data[6];
            }
            else
            {
                stream.Write(Magic);
                stream.WriteByte((byte)Phase.Open);
                stream.Flush();
            }
            using var map = MemoryMappedFile.CreateFromFile(stream, null, 7, MemoryMappedFileAccess.ReadWrite,
                HandleInheritability.None, leaveOpen: true);
            view = map.CreateViewAccessor(0, 7, MemoryMappedFileAccess.ReadWrite);
            Mark(Phase.Open);
        }
        catch (Exception ex) when (Fault.Recoverable(ex)) { Release(); }
    }

    internal static void Mark(Phase phase)
    {
        try { view?.Write(6, (byte)phase); }
        catch (Exception ex) when (Fault.Recoverable(ex)) { Release(); }
    }

    static void Release()
    {
        try { view?.Dispose(); }
        catch (Exception ex) when (Fault.Recoverable(ex)) { }
        try { stream?.Dispose(); }
        catch (Exception ex) when (Fault.Recoverable(ex)) { }
        view = null;
        stream = null;
    }

    internal static void Clean()
    {
        var path = stream?.Name;
        Release();
        if (path == null) return;
        try { File.Delete(path); }
        catch (Exception ex) when (Fault.Recoverable(ex)) { }
    }
}

// Only finite machine codes leave this layer. No native text, URIs, stream metadata or headers.
internal sealed class TraceLog
{
    readonly Queue<string> lines = [];
    readonly System.Diagnostics.Stopwatch time = System.Diagnostics.Stopwatch.StartNew();
    public void Add(string code)
    {
        lock (lines) { if (lines.Count >= 40) lines.Dequeue(); lines.Enqueue($"{time.ElapsedMilliseconds}ms {code}"); }
    }
    public string[]? Drain()
    {
        lock (lines)
        {
            if (lines.Count == 0) return null;
            var batch = lines.ToArray(); lines.Clear(); return batch;
        }
    }
    public void Accept(string[] batch, string? fault)
    {
        lock (lines)
        {
            if (fault is "renderFail" or "audioFail" or "decodeFail") Fault = fault;
            foreach (var code in batch.TakeLast(40))
            {
                if (!Regex.IsMatch(code, @"\A[0-9]{1,14}ms (?:file\.loaded|playback\.restart|events\.overflow|end reason=-?\d+ engine=-?\d+|(?:fatal|error|warn|info)  [a-z]+\.[a-zA-Z.]{1,22})\z")) continue;
                if (lines.Count == 40) lines.Dequeue();
                lines.Enqueue(code);
            }
        }
    }
    public override string ToString() { lock (lines) return string.Join("\n", lines); }
    public string? Fault { get; private set; }
    public void Native(string source, string text, int level)
    {
        string module = "engine";
        bool Has(string v) => text.Contains(v, StringComparison.OrdinalIgnoreCase);
        var code = Has("not on whitelist") || Has("not in whitelist") ? "whitelist" : Has("not a common multimedia extension") || Has("extension is not") ? "extension" :
            Has("Invalid data") ? "invalidData" : Has("could not find codec parameters") ? "probe" : Has("no video") ? "noVideo" : Has("no audio") ? "noAudio" :
            Has("failed to open segment") ? "segment" : Has("failed to open") ? "open" : Has("HTTP error") ? "http" : Has("timed out") ? "timeout" :
            Has("Using hardware decoding") ? "hardware" : Has("Using software decoding") ? "software" : Has("Falling back") ? "fallback" : Has("detected file format") ? "demuxed" :
            Has("connection refused") ? "refused" : Has("unrecognized") ? "unrecognized" : Has("not supported") ? "unsupported" : Has("invalid") ? "invalid" : Has("failed") ? "failed" : "event";
        if (level > 30 && code is "event" or "failed" or "open" or "invalid" or "unrecognized") return;
        if (code == "failed")
        {
            if (Has("vulkan")) code = "vulkan.init";
            else if (Has("d3d11")) code = "d3d11.init";
            else if (Has("device")) code = "device.init";
            else if (Has("codec")) code = "codec.init";
        }
        if (level <= 20 && module is "vo" or "vd" or "ao" or "ad") Fault = module switch { "vo" => "renderFail", "ao" => "audioFail", _ => "decodeFail" };
        string severity = level switch { <= 10 => "fatal", <= 20 => "error", <= 30 => "warn", _ => "info" };
        Add($"{severity}  {module}.{code}");
    }
}
