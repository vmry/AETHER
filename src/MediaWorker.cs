using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Channels;

namespace AETHER;

internal sealed partial class MediaWorker : IAsyncDisposable
{
    internal const int Lost = -10001;
    const PipeOptions AsyncUser = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    static string PipeName(Guid id) => "AETHER-media-" + id.ToString("N");

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint pid);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);
    internal enum Loss { None, Exited, Deadline, Cancelled, BrokenPipe, InvalidFrame }

    // A single acknowledged operation owns both selectors and visibilities.
    // In particular, "no" is a policy, not just a one-time track change.
    internal sealed record SubtitleTracks(string Primary, string Secondary)
    {
        static bool Track(string value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int id)
            && id > 0 && value == id.ToString(CultureInfo.InvariantCulture);
        internal bool Valid => Primary is "auto" or "no" ? Secondary == "no" :
            Track(Primary) && (Secondary == "no" || Track(Secondary) && Primary != Secondary);
#if AETHER_CORE
        internal static SubtitleTracks From(Settings? cfg)
        {
            var pair = new SubtitleTracks(cfg?.SubtitleId ?? "auto", cfg?.SecondarySubtitleId ?? "no");
            return pair.Valid ? pair : new("no", "no");
        }
#endif
    }

    internal sealed record Start(int Parent, long Window, bool Headless, int Cache, int Buffer, bool Hardware,
        string? Recording, bool Passthrough, string Transport, int BufferMode, int Timeout, int Decoder,
        int Renderer, int Hdr, bool Exclusive, int Layout, SubtitleTracks? Subtitles = null, bool Windows = false, bool Live = false);
    // The first open carries only presentation settings, in one acknowledged
    // request. Later retunes retain the active user's track adjustments.
    internal sealed record Presentation(int FontSize, int Position, string Colour, int SubtitleMs, int AudioMs, string? Device)
    {
        internal void Apply(IPlaybackBackend client)
        {
#if AETHER_CORE
            // WinUI unmutes only after the active surface has been selected.
            client.Set("mute","yes");
#endif
            client.Set("sub-font-size", FontSize);
            client.Set("sub-pos", Position);
            client.Set("sub-color", Colour);
            client.Set("sub-delay", SubtitleMs / 1000d);
            client.Set("audio-delay", AudioMs / 1000d);
            if (Device != null) client.Set("audio-device", Device);
        }
    }
    internal sealed record Request(string Op, string[] Args, Presentation? Initial = null, SubtitleTracks? Subtitles = null);
    internal sealed record State(bool Ok = false, bool Event = false, bool Loaded = false, bool Started = false,
        string? End = null, int Error = 0, string[]? Log = null, string? Fault = null, Dictionary<string, string>? Sample = null, bool Reset = false, Loss Reason = Loss.None, int? ExitCode = null)
    {
        internal bool RejectedControl { get; init; }
        public bool Delta { get; init; }
    }

    // One instance per ordered pipe, with no cross-session baseline. Command
    // replies, resets, schema changes and end states always carry a full snapshot.
    internal sealed class SnapshotStream
    {
        Dictionary<string,string>? previous;
        public State Encode(State state)
        {
            var fields=state.Sample;
            var basis=previous;
            if(state.Event && state.Ok && !state.Reset && state.End==null && basis!=null && fields?.Count==basis.Count)
            {
                var changes=new Dictionary<string,string>(StringComparer.Ordinal);
                foreach(var (key,value) in fields)
                {
                    if(!basis.TryGetValue(key,out var old))return Full(fields,state);
                    if(value!=old)changes.Add(key,value);
                }
                foreach(var (key,value) in changes)basis[key]=value;
                return state with{Sample=changes,Delta=true};
            }
            return Full(fields,state);
        }
        State Full(Dictionary<string,string>? fields,State state)
        {
            // Statistics.Capture reuses its dictionary after every write.
            previous=fields==null?null:new(fields,StringComparer.Ordinal);
            return state;
        }
        public State Decode(State state)
        {
            if(!state.Delta){previous=state.Sample;return state;}
            if(!state.Event||!state.Ok||state.Reset||state.End!=null||state.Sample==null||previous==null)
                throw new InvalidDataException();
            if(state.Sample.Count!=0)
            {
                var complete=new Dictionary<string,string>(previous,StringComparer.Ordinal);
                foreach(var (key,value) in state.Sample)
                {
                    if(!complete.ContainsKey(key)||value==null)throw new InvalidDataException();
                    complete[key]=value;
                }
                previous=complete;
            }
            return state with{Sample=previous,Delta=false};
        }
    }

    const int Limit = 2 * 1024 * 1024;
    readonly PlayerMailbox mailbox = new();
    readonly CancellationTokenSource lifetime = new();
    readonly TaskCompletionSource<bool> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task<bool> Ready => ready.Task;
    internal Task Completion { get; }
    internal int Id { get; private set; }

    internal MediaWorker(Start config, Action<State> publish)
    {
        Completion = Task.Run(() => Serve(config, publish));
    }
    internal bool Post(Request message) => mailbox.TryWrite(new(message, null, default));
    internal async Task<bool> SubmitAsync(Request message, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!mailbox.TryWrite(new(message, result, token))) return false;
        var accepted = await result.Task.WaitAsync(token).ConfigureAwait(false);
        // A linked deadline can finish the reader before WaitAsync's own
        // cancellation callback runs. Preserve the caller's cancellation.
        token.ThrowIfCancellationRequested();
        return accepted;
    }
    internal void Abort()
    {
        mailbox.Complete();
        try { lifetime.Cancel(); } catch (ObjectDisposedException) { }
    }
    public async ValueTask DisposeAsync()
    {
        if (mailbox.Complete())
        {
            // Let acknowledged file writes drain, but never let a stalled
            // worker hold the parent window open indefinitely.
            try { lifetime.CancelAfter(2200); } catch (ObjectDisposedException) { }
        }
        try { await Completion.ConfigureAwait(false); }
        finally { lifetime.Dispose(); }
    }

    static Process Launch()
    {
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("engine");
        var launch = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory
        };
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            launch.ArgumentList.Add(System.Reflection.Assembly.GetEntryAssembly()!.Location);
        launch.ArgumentList.Add("--aether-media");
        return Process.Start(launch) ?? throw new InvalidOperationException("engine");
    }

    // Keep diagnostic output private. These are discard-only streams. Media
    // frames use an overlapped pipe and never share this pool of OS handles.
    static void DiscardOutput(Stream stream)
    {
        var sink = new Thread(() =>
        {
            try { stream.CopyTo(Stream.Null, 4096); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        })
        { IsBackground = true, Name = "AETHER output drain" };
        sink.Start();
    }

    static async Task<T> Read<T>(Stream stream, CancellationToken token) where T : class
    {
        var size = new byte[4];
        await stream.ReadExactlyAsync(size, token).ConfigureAwait(false);
        int n = BinaryPrimitives.ReadInt32LittleEndian(size);
        if (n is <= 0 or > Limit) throw new InvalidDataException();
        var body = new byte[n];
        await stream.ReadExactlyAsync(body, token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(body) ?? throw new InvalidDataException();
    }

    // At most one read is outstanding even when a timer or the command
    // queue wins WhenAny. The next cycle consumes exactly that same frame.
    sealed class Inbox<T>(Stream stream, bool watchdog, CancellationToken stop) where T : class
    {
        Task<T>? pending;
        internal Task<T> Pending => pending ??= Receive();
        async Task<T> Receive()
        {
            var read = Read<T>(stream, stop);
            return watchdog
                ? await read.WaitAsync(TimeSpan.FromMilliseconds(3500), stop).ConfigureAwait(false)
                : await read.ConfigureAwait(false);
        }
        internal async Task<T> TakeAsync(CancellationToken ct)
        {
            var frame = await Pending.WaitAsync(ct).ConfigureAwait(false);
            pending = null;
            return frame;
        }
    }

    static async Task Write<T>(Stream stream, T value, CancellationToken token)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(value);
        if (body.Length > Limit) throw new InvalidDataException();
        var size = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(size, body.Length);
        await stream.WriteAsync(size, token).ConfigureAwait(false);
        await stream.WriteAsync(body, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    // One writer and one outstanding request. Unsolicited samples can arrive
    // before any reply. Neither a stream of samples nor a saturated queue can
    // extend the deadline for the command at the head of the queue.
    async Task Serve(Start config, Action<State> publish)
    {
        Process? process = null;
        Work? active = null;
        var stop = lifetime.Token;
        try
        {
            var id = Guid.NewGuid();
            using var pipe = new NamedPipeServerStream(PipeName(id), PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                AsyncUser | PipeOptions.FirstPipeInstance, 65536, 65536);
            process = Launch();
            Id = process.Id;
            // Worker lifetime is independent of pipe EOF and heartbeats.
            process.Exited += (_, _) => Abort();
            process.EnableRaisingEvents = true;
            DiscardOutput(process.StandardOutput.BaseStream);
            DiscardOutput(process.StandardError.BaseStream);
            using (var boot = CancellationTokenSource.CreateLinkedTokenSource(stop))
            {
                boot.CancelAfter(12000);
                // Only the random rendezvous ID travels over inherited stdin.
                // Authenticate the peer before sending the media configuration.
                await process.StandardInput.BaseStream.WriteAsync(id.ToByteArray(), boot.Token).ConfigureAwait(false);
                await pipe.WaitForConnectionAsync(boot.Token).ConfigureAwait(false);
                if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint peer) || peer != process.Id)
                    throw new InvalidDataException();
                await Write(pipe, config, boot.Token).ConfigureAwait(false);
                var hello = await Read<State>(pipe, boot.Token).ConfigureAwait(false);
                if (!hello.Ok || hello.Event) throw new InvalidDataException();
                publish(hello);
                ready.TrySetResult(true);
            }

            var snapshots = new SnapshotStream();
            var inbox = new Inbox<State>(pipe, true, stop);
            var pending = mailbox.WaitAsync(stop);
            while (true)
            {
                var signaled = await Task.WhenAny(pending, inbox.Pending).ConfigureAwait(false);
                if (signaled != pending)
                {
                    var tick = await inbox.TakeAsync(stop).ConfigureAwait(false);
                    if (!tick.Event) throw new InvalidDataException();
                    publish(snapshots.Decode(tick));
                    continue;
                }
                bool closing = !await pending.ConfigureAwait(false);
                if (closing) active = new(new("close", []), null, default);
                else if (!mailbox.TryTake(out active))
                {
                    // Two pending toggles may have cancelled the last item.
                    pending = mailbox.WaitAsync(stop);
                    continue;
                }
                if (active.Token.IsCancellationRequested)
                {
                    active.Reply?.TrySetCanceled(active.Token);
                }
                else
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop, active.Token);
                    deadline.CancelAfter(3500);
                    var token = deadline.Token;
                    await Write(pipe, active.Command, token).WaitAsync(token).ConfigureAwait(false);
                    while (true)
                    {
                        var reply = snapshots.Decode(await inbox.TakeAsync(token).ConfigureAwait(false));
                        if (!closing) publish(!reply.Event && !reply.Ok && active.Control != null
                            ? reply with { RejectedControl = true } : reply);
                        if (!reply.Event)
                        {
                            active.Reply?.TrySetResult(reply.Ok);
                            if (closing)
                            {
                                await process.WaitForExitAsync(token).ConfigureAwait(false);
                                return;
                            }
                        }
                        if (!reply.Event) break;
                    }
                }
                active = null;
                pending = mailbox.WaitAsync(stop);
            }
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or JsonException or InvalidDataException or
            InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception or ChannelClosedException or UnauthorizedAccessException)
        {
            int? exit = process?.HasExited == true ? process.ExitCode : null;
            var reason = ex switch
            {
                _ when exit != null => Loss.Exited,
                OperationCanceledException when active?.Token.IsCancellationRequested == true || stop.IsCancellationRequested => Loss.Cancelled,
                TimeoutException or OperationCanceledException => Loss.Deadline,
                IOException => Loss.BrokenPipe,
                _ => Loss.InvalidFrame
            };
            publish(new(End: "error", Error: Lost, Reason: reason, ExitCode: exit));
        }
        finally
        {
            mailbox.Complete();
            ready.TrySetResult(false);
            static void Fail(Work item)
            {
                if (item.Token.IsCancellationRequested) item.Reply?.TrySetCanceled(item.Token);
                else item.Reply?.TrySetResult(false);
            }
            if (active != null) Fail(active);
            while (mailbox.TryTake(out var skipped)) Fail(skipped);
            if (process != null)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill();
                        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMilliseconds(1200)).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException) { }
                finally { process.Dispose(); }
            }
        }
    }
}
