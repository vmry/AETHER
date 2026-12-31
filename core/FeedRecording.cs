using System.Threading.Channels;

namespace AETHER;

internal sealed partial class Relay
{
    // Coupled to one existing ring. Recording never issues provider requests.
    internal FeedRecording Record(string path)
    {
        if (liveWindow == null) throw new Fault("unsupported");
        return new(path, liveWindow.Attach, liveWindow.Detach);
    }

    internal sealed class FeedRecording : IAsyncDisposable
    {
        readonly Channel<byte[]> queue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(3)
            { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait });
        readonly Action<ChannelWriter<byte[]>> detach;
        long stored;
        internal long Bytes => Interlocked.Read(ref stored);
        public Task Completion { get; }

        internal FeedRecording(string path, Action<ChannelWriter<byte[]>> attach, Action<ChannelWriter<byte[]>> detach)
        {
            if (!Network.Local(path) || !path.EndsWith(".partial.ts",StringComparison.OrdinalIgnoreCase)) throw new Fault("folderError");
            this.detach = detach;
            attach(queue.Writer);
            try
            {
                var file = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read,65536,
                    FileOptions.Asynchronous|FileOptions.SequentialScan);
                Completion = Drain(file);
            }
            catch { detach(queue.Writer); throw; }
        }

        async Task Drain(FileStream file)
        {
            await using (file.ConfigureAwait(false))
            {
                await foreach (var bytes in queue.Reader.ReadAllAsync().ConfigureAwait(false))
                {
                    await file.WriteAsync(bytes).ConfigureAwait(false);
                    await file.FlushAsync().ConfigureAwait(false);
                    Interlocked.Add(ref stored,bytes.Length);
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            detach(queue.Writer);
            await Completion.ConfigureAwait(false);
        }
    }

    internal Task Drained => Task.WhenAll(serving,liveWindow?.Completion ?? Task.CompletedTask);
}

internal sealed partial class Sessions
{
    // Timer recordings do not start a player. They reserve the same slot and
    // use exactly the same account/transport rules as an interactive session.
    internal async Task RecordFeedAsync(Source provider, Media media, string path, long end, Action<long> progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var slot = new object();
        lock (used)
        {
            if (!provider.Enabled) throw new Fault("unavailable");
            if (Used(provider.Id) >= provider.Connections) throw new Fault("limit");
            if (!used.TryGetValue(provider.Id, out var slots)) used[provider.Id] = slots = [];
            slots.Add(slot);
        }
        int Position() { lock (used) return used.GetValueOrDefault(provider.Id)?.IndexOf(slot) is >= 0 and int i ? i + 1 : int.MaxValue; }
        Relay? input = null;
        try
        {
            input = new Relay(network,provider,media,ticket:provider.Type == SourceType.Xtream ? new AccountTicket(provider,Position) : null);
            await input.WindowsAddressAsync(true,ct).ConfigureAwait(false);
            await using var writer = input.Record(path);
            long last = Clock.Now;
            while (Clock.Now < end && !ct.IsCancellationRequested)
            {
                if (writer.Completion.IsCompleted)
                {
                    await writer.Completion.ConfigureAwait(false);
                    throw new Fault(input.Failure ?? "serverEnd");
                }
                if (Clock.Now-last >= 5)
                {
                    progress(writer.Bytes);
                    last = Clock.Now;
                }
                await Task.WhenAny(Task.Delay(400,ct),writer.Completion).ConfigureAwait(false);
            }
        }
        finally
        {
            try
            {
                if (input != null)
                {
                    input.Dispose();
                    await input.Drained.ConfigureAwait(false);
                }
            }
            finally
            {
                lock (used) { var slots = used[provider.Id]; slots.Remove(slot); if (slots.Count == 0) used.Remove(provider.Id); }
            }
        }
    }
}
