namespace AETHER;

internal static class PlaybackSelection
{
    internal static Task<(Source? Source, Media Media)> Resolve(Library library, Item item, string? url, CancellationToken token)
    {
        if (item.Kind == Kind.Recording && item.Media is { } recording)
            return Task.FromResult<(Source?, Media)>((null, url == null ? recording : recording with { Url = url }));
        return Task.Run(() =>
        {
            var source = item.Kind == Kind.Recording ? null : library.Sources().First(x => x.Id == item.Source);
            token.ThrowIfCancellationRequested();
            var content = item.Media ?? library.Resolve(item.Id);
            return (source, url == null ? content : content with { Url = url });
        }, token);
    }
}

// A single UI-owned playback slot. Session transitions use the calling
// synchronization context, never a WPF object. One serialized chain per tile
// protects its native surface. Only the newest request may publish a session.
internal sealed class PlaybackSlot
{
    internal sealed record Input(Source? Owner, Media Media, nint Window, Settings Config, bool Alternate);
    internal Session? Current { get; private set; }
    internal bool Opening => operation != null;
    internal Task Settled { get; private set; } = Task.CompletedTask;
    CancellationTokenSource? operation;
    readonly Engine.Epoch epoch = new();

    internal void Switch(Sessions sessions, Network network, Input target, bool reuse, Action<Exception?> finished)
    {
        if (operation != null) _ = operation.CancelAsync();
        var generation = epoch.Advance();
        var request = new CancellationTokenSource();
        operation = request;
        var previous = Current;
        Current = null;
        Settled = Transition(Settled);

        async Task Transition(Task preceding)
        {
            await Task.Yield();
            Exception? failure = null;
            var ct = request.Token;
            Session? result = previous;
            try
            {
                await preceding.ConfigureAwait(true);
                ct.ThrowIfCancellationRequested();
                if (result == null || !reuse || !await result.ReplaceAsync(network, target.Owner, target.Media, ct, target.Config).ConfigureAwait(true))
                {
                    if (result != null) await result.DisposeAsync().ConfigureAwait(true);
                    ct.ThrowIfCancellationRequested();
                    result = await sessions.StartAsync(target.Owner, target.Media, target.Window,
                        alternate: target.Alternate, playback: target.Config, ct: ct).ConfigureAwait(true);
                }
                ct.ThrowIfCancellationRequested();
                if (!epoch.Owns(generation)) throw new OperationCanceledException(ct);
                Current = result;
                result = null;
            }
            catch (Exception e) when (Fault.Recoverable(e)) { failure = e; }
            finally
            {
                if (result != null) await result.DisposeAsync().ConfigureAwait(true);
                request.Dispose();
                if (operation == request)
                {
                    operation = null;
                    finished(failure);
                }
            }
        }
    }

    // Transfer only a fully opened session. The slot still serializes the
    // decoder shutdown before the native surface may be reused or destroyed.
    internal Session? TakeForRecording(EngineSession player)
    {
        if (Opening || Current is not { } held || held.Player != player || player.InputRelay == null)
            return null;
        epoch.Advance();
        Current = null;
        player.Dispose();
        Settled = player.Shutdown;
        player.InputRelay.KeepRecordingOnly();
        return held;
    }

    internal Task Stop()
    {
        if (operation != null) _ = operation.CancelAsync();
        epoch.Advance();
        operation = null;
        if (Current != null)
        {
            var active = Current;
            Current = null;
            Settled = active.DisposeAsync().AsTask();
        }
        return Settled;
    }
}
