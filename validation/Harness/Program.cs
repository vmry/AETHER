using AETHER;
using AETHER.Engine;
using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.IO.Compression;
using System.Security.Cryptography;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
WinRT.ComWrappersSupport.InitializeComWrappers();
if (args is ["--aether-media"])
{
    Preview.VerifyWorkerBoundary();
    MediaWorker.WindowsFactory = c => new WindowsDecoder(c);
    return await MediaWorker.RunAsync();
}

if (args is not [string directory] || !Directory.Exists(Path.Combine(directory,"MKV")))
{
    Console.Error.WriteLine("EngineHost: pass the local Pruefmedien directory.");
    return 2;
}

var fixtures = new[]
{
    ("01-CFR-24000-1001.mkv","EE708E9AFE834A2CDB79B16B65B57DAC95F80DD139218500DA44DBD9EAEB3000",new Cadence(24000/1001d,24000/1001d,192)),
    ("02-CFR-25.mkv","753888B7DCF700D1F2F06F573C24D060507C362DC37DE73F349BDB2A7EB5109E",new Cadence(25,25,200)),
    ("03-VFR-25-50.mkv","9A6F1C647D29E775CF54A4754D5AD928EC6DEE2159BBF87B645912A2054C281C",new Cadence(25,50,300))
};
var work = Directory.CreateTempSubdirectory("AetherHost-");
var captions = new List<string>();
try
{
    var mkv = Path.GetFullPath(Path.Combine(directory,"MKV"));
    Check(Network.Local(Path.Combine(mkv,fixtures[0].Item1)), "local input");
    var files = new List<string>();
    foreach (var (name, hash, cadence) in fixtures)
    {
        string path = Path.Combine(mkv,name);
        using var stream = File.OpenRead(path);
        if (Convert.ToHexString(SHA256.HashData(stream)) != hash)
            throw new InvalidDataException("Unknown test media.");
        stream.Position = 0;
        var index = MatroskaIndex.Read(stream);
        Check(index.Timing == cadence && index.Tracks.Count == 0,
            $"{name}: {index.Timing.Minimum:F6}..{index.Timing.Maximum:F6} fps, {index.Timing.Samples} PTS");
        files.Add(path);
    }

    var epoch = new Epoch();
    long initial = epoch.Advance();
    Check(epoch.Owns(initial) && epoch.Owns(epoch.Advance()) && !epoch.Owns(initial), "session ownership");
    var range = new PlaybackRange(8,24);
    Check(range.Resolve(7) == 8 && range.Resolve(16) == 16 && range.Resolve(25) == 23.92, "bounded seek");
    var text = new Dictionary<string,string>
    {
        ["srt"] = "1\n00:00:00,500 --> 00:00:04,500\n<i>A &amp; B</i>\n",
        ["vtt"] = "WEBVTT\n\n00:00.500 --> 00:04.500 align:start\nSecond\n",
        ["ass"] = @"Dialogue: 0,0:00:00.50,0:00:04.50,Default,,0,0,0,,{\i1}Third\Nline",
        ["ssa"] = @"Dialogue: Marked=0,0:00:00.50,0:00:04.50,Default,,0,0,0,,{\b1}Fourth"
    };
    var timeline = new PlaybackTimeline();
    foreach (var (format, value) in text)
    {
        string path = Path.Combine(work.FullName, "test." + format);
        captions.Add(path);
        File.WriteAllText(path, value);
        var track = CaptionStream.ExternalFile(path);
        Check(track is {Count:1,External:true} && track.At(.499) == null && track.At(.5)?.Text ==
            format switch {"srt"=>"A & B","vtt"=>"Second","ass"=>"Third\nline",_=>"Fourth"} &&
            track.At(4.5) == null && timeline.Insert(track) == captions.Count, format);
    }
    string sup = Path.Combine(work.FullName, "test.sup");
    captions.Add(sup);
    CreatePgs(sup);
    var bitmap = CaptionStream.ExternalFile(sup);
    string? image = bitmap.At(1)?.Image;
    Check(image != null && ValidPgs(image) && bitmap.At(3)?.Image == null && timeline.Insert(bitmap) == 5,
        "PGS object, palette, split payload, clear");
    Check(timeline.Resolve(1,0) == default && timeline.Select(new(1,2)) &&
        !timeline.Select(new(2,2)) && !timeline.Select(new(0,1)) &&
        timeline.Resolve(1,.6) == default &&
        timeline.Resolve(1,.5) is { Bottom.Text:"A & B", Top.Text:"Second" } &&
        timeline.Select(default) && timeline.Resolve(1,0) == default, "subtitle pair, delay and off");

    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
    var ct = timeout.Token;
    using var surface = new Hidden();
    var handle = await surface.Window.WaitAsync(TimeSpan.FromSeconds(5),ct);
    var settings = new Settings { Folder=work.FullName, SubtitleId="no", SecondarySubtitleId="no", Attempts=0, Timeout=8 };
    using var network = new Network(settings);
    var sessions = new Sessions(network,settings);
    foreach (var (file,i) in files.Select((file,i)=>(file,i)))
    {
        await using var playing = await sessions.StartAsync(null,new Media(file),handle,ct:ct);
        var p = playing.Player;
        async Task Wait(Func<bool> ok, string step)
        {
            var end = Environment.TickCount64 + 9000;
            while (!ok() && p.End == null && Environment.TickCount64 < end)
                await Task.Delay(30,ct);
            Check(ok() && p.NativeError == 0 && p.WorkerId is >0 && p.WorkerId != Environment.ProcessId,step);
        }
        var (name, _, cadence) = fixtures[i];
        await Wait(() => p.Started && p.SubtitlesOff && p.Number("aether-frames") >= 5 &&
            p.Number("aether-frames-read") == cadence.Samples &&
            p.Get("aether-vfr") == (cadence.Variable ? "yes":"no") &&
            Math.Abs(p.Number("container-fps") - cadence.Minimum) < .001 &&
            Math.Abs(p.Number("aether-fps-max") - cadence.Maximum) < .001, name+" worker");
        if (i != 1) continue;
        Check(await p.SetAsync("pause","yes",ct) &&
            await p.CommandAsync(ct,"seek","1","absolute","exact"), "pause / seek acknowledged");
        await Wait(() => p.Get("pause") == "yes" && Math.Abs(p.Number("time-pos") - 1) < .1, "paused seek");
        foreach (string path in captions)
            Check(await p.AddSubtitleAsync(path,ct), "attach " + Path.GetExtension(path));
        Check(await p.SetSubtitleAsync("1","2",ct), "primary and secondary accepted");
        await Wait(() => p.Get("aether-caption") == "A & B" && p.Get("aether-caption2") == "Second",
            "dual caption snapshot");
        Check(await p.SetSubtitleAsync("5",ct:ct), "PGS accepted");
        await Wait(() => p.Get("aether-caption") == "\u0001"+image && p.Get("aether-caption2") == "", "PGS snapshot");
        Check(await p.SetSubtitleAsync("no",ct:ct), "off accepted");
        await Wait(() => p.SubtitlesOff && p.Get("aether-caption") == "" && p.Get("aether-caption2") == "", "both captions off");
    }
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"FAIL {ex.GetType().Name} (0x{ex.HResult:X8})");
    return 1;
}
finally
{
    foreach (string path in captions) File.Delete(path);
    if (!work.EnumerateFileSystemInfos().Any()) work.Delete();
}

static void Check(bool ok,string label)
{
    Console.WriteLine((ok ? "OK " : "FAIL ") + label);
    if (!ok) throw new InvalidDataException();
}

static void CreatePgs(string path)
{
    using var output = File.Create(path);
    void Packet(byte type,byte[] bytes,uint time=45000)
    {
        Span<byte> header = stackalloc byte[13];
        header.Clear();
        "PG"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32BigEndian(header[2..6], time);
        header[10]=type;
        BinaryPrimitives.WriteUInt16BigEndian(header[11..],checked((ushort)bytes.Length));
        output.Write(header);
        output.Write(bytes);
    }
    Packet(0x16,[5,0,2,208,0x30,0,0,0x80,0,0,1,0,1,0,0,0,80,0,80]);
    Packet(0x17,[1,0,0,80,0,80,0,2,0,1]);
    Packet(0x14,[0,0,1,235,128,128,255,2,16,128,128,0]);
    Packet(0x15,[0,1,0,0x80,0,0,8,0,2,0,1,1]);
    Packet(0x15,[0,1,0,0x40,2,0,0]);
    Packet(0x80,[]);
    Packet(0x16,[5,0,2,208,0x30,0,1,0,0,0,0],270000);
    Packet(0x80,[],270000);
}

static bool ValidPgs(string value)
{
    if (!value.StartsWith("2x1:",StringComparison.Ordinal)) return false;
    using var compressed = new MemoryStream(Convert.FromBase64String(value[4..]));
    using var z = new ZLibStream(compressed,CompressionMode.Decompress);
    Span<byte> pixels = stackalloc byte[8];
    z.ReadExactly(pixels);
    return z.ReadByte() == -1 && BinaryPrimitives.ReadUInt32LittleEndian(pixels) == uint.MaxValue &&
        BinaryPrimitives.ReadUInt32LittleEndian(pixels[4..]) == 0;
}

sealed class Hidden : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] struct Message { public nint Window; public uint Id; public nuint W; public nint L; public uint Time; public int X,Y,Private; }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern nint CreateWindowExW(uint ex,string cls,string title,uint flags,int x,int y,int w,int h,nint owner,nint menu,nint instance,nint arg);
    [DllImport("user32.dll")] static extern bool PeekMessageW(out Message msg,nint h,uint lo,uint hi,uint remove);
    [DllImport("user32.dll")] static extern nint DispatchMessageW(ref Message msg);
    [DllImport("user32.dll")] static extern bool DestroyWindow(nint hwnd);
    readonly TaskCompletionSource<nint> handle = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Thread worker;
    volatile bool end;
    public Hidden() { worker=new Thread(Pump){IsBackground=true}; worker.Start(); }
    public Task<nint> Window => handle.Task;
    void Pump()
    {
        // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW, WS_POPUP without WS_VISIBLE.
        var h=CreateWindowExW(0x08000080,"Static","",0x80000000,-3000,-3000,1280,720,0,0,0,0);
        if (h==0) { handle.TrySetException(new InvalidOperationException()); return; }
        handle.TrySetResult(h);
        while (!end)
        {
            while (PeekMessageW(out var msg,0,0,0,1)) DispatchMessageW(ref msg);
            Thread.Sleep(5);
        }
        DestroyWindow(h);
    }
    public void Dispose() { end=true; worker.Join(1000); }
}
