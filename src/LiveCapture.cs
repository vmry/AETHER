namespace AETHER;

// An instant recording attaches to the selected segment ring. After explicit
// playback stop, it owns the existing upstream lease until the file closes.
internal sealed class LiveCapture
{
    readonly Library db;
    readonly EngineSession player;
    readonly Relay.FeedRecording feed;
    Session? lease;
    internal void Retain(Session session)
    {
        if (closed || lease != null || session.Player != player) throw new InvalidOperationException();
        lease = session;
    }
    public Job Job { get; private set; }
    bool closed;
    long motion = Clock.Now;

    LiveCapture(Library library, EngineSession engine, Job job, Relay.FeedRecording feed)
    {
        db = library; player = engine; Job = job; this.feed = feed;
    }
    internal static async Task<LiveCapture> StartAsync(Library db, EngineSession player, Item item, string folder, Session? detached = null)
    {
        Recorder.CheckSpace(Recorder.Free(folder));
        Directory.CreateDirectory(folder);
        var job = new Job { Title = item.Title, Source = item.Source, ItemId = item.Id, Start = Clock.Now, End = Clock.Now + 48 * 3600, State = "running" };
        var path = Path.Combine(folder, $"TV_{Clock.Local(job.Start):yyyyMMdd_HHmmss}_{job.Id}_0.partial.ts");
        if (File.Exists(path) || (!player.Loaded && detached?.Player != player)) throw new Fault("unsupported");
        job = job with { Path = path };
        var recording = player.InputRelay?.Record(path) ?? throw new Fault("unsupported");
        try { db.Save(job); }
        catch { await recording.DisposeAsync().ConfigureAwait(false); throw; }
        return new(db, player, job, recording);
    }

    internal string? Poll()
    {
        if (closed) return null;
        if (feed.Completion.IsCompleted) return "interrupted";
        if (lease == null && !player.Loaded) return "interrupted";
        if (Clock.Now >= Job.End) return "done";
        try
        {
            Recorder.CheckSpace(Recorder.Free(Path.GetDirectoryName(Job.Path)!));
            if (File.Exists(Job.Path))
            {
                var size = feed.Bytes;
                if (size > Job.Bytes)
                {
                    if (Clock.Now - motion >= 4) { Job = Job with { Bytes = size }; db.Save(Job); motion = Clock.Now; }
                }
            }
            if (Clock.Now - motion > 60) return "interrupted";
        }
        catch (Exception problem) when (Fault.Recoverable(problem)) { return "failed"; }
        return null;
    }
    internal async Task End(string state = "done")
    {
        if (closed) return;
        closed = true;
        try
        {
            await feed.DisposeAsync().ConfigureAwait(false);
            var file = new FileInfo(Job.Path);
            if (!file.Exists || file.Length < 1024) state = "failed";
            else
            {
                Job = Job with { Bytes = file.Length };
                if (state == "done")
                {
                    string final = Recorder.CompletedPath(Job.Path);
                    File.Move(Job.Path, final); Job = Job with { Path = final };
                }
            }
        }
        catch (Exception problem) when (Fault.Recoverable(problem)) { state = "interrupted"; }
        finally
        {
            if (lease != null)
            {
                await lease.DisposeAsync().ConfigureAwait(false);
                lease = null;
            }
        }
        Job = Job with { State = state, End = Clock.Now };
        db.Save(Job);
    }
}
