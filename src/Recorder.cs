namespace AETHER;

internal sealed class Recorder(Library db, Sessions sessions, Settings settings)
{
    readonly Dictionary<string, (CancellationTokenSource Cancel, Task Task)> active = [];
    public event Action<Job>? Alert;
    // The sample library resolves only its own verified media. Provider jobs
    // always use Sessions and therefore share the live connection limits.
    internal Func<string, Media>? SampleMedia { get; init; }
    internal bool Completed => active.Values.Any(x => x.Task.IsCompleted);
    public bool Running => active.Count > 0;
    public static long Free(string folder)
    {
        if (!Network.Local(folder)) throw new Fault("folderError");
        return new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace;
    }
    public static void CheckSpace(long available) { if (available < 256L * 1024 * 1024) throw new Fault("space"); }
    internal static string CompletedPath(string path)
    {
        string extension = Path.GetExtension(path);
        if (extension is not (".mkv" or ".ts") || !path.EndsWith(".partial"+extension,StringComparison.Ordinal)) throw new Fault("folderError");
        return path[..^(".partial".Length+extension.Length)] + extension;
    }
    public void Schedule(Job job, Source source)
    {
        if (job.Source != source.Id || !source.Enabled) throw new Fault("unavailable");
        if (job.Repeat is not (0 or 1 or 7) || job.End <= Clock.Now || job.End <= job.Start || job.End - job.Start > 172800 || job.Repeat == 1 && job.End - job.Start > 86400) throw new Fault("invalidTime");
        if (!job.Reminder)
        {
            CheckSpace(Free(settings.Folder));
            var others = db.Jobs().Where(x => x.Id != job.Id && x.Source == source.Id && !x.Reminder && x.State is "queued" or "running" && x.Start < job.End && x.End > job.Start).ToList();
            int simultaneous = 0;
            foreach (var edge in others.SelectMany(x => new[] { (time: x.Start, delta: 1), (time: x.End, delta: -1) }).OrderBy(x => x.time).ThenBy(x => x.delta))
                if ((simultaneous += edge.delta) >= source.Connections) throw new Fault("conflict");
            if (job.Start <= Clock.Now && sessions.Used(source.Id) >= source.Connections) throw new Fault("limit");
        }
        db.Save(job);
    }
    public void Recover()
    {
        foreach (var job in db.Jobs().Where(j => j.State == "running")) Finish(job with { State = "interrupted" });
    }
    public void Tick()
    {
        foreach (string done in active.Where(x => x.Value.Task.IsCompleted).Select(x => x.Key).ToList())
        { active[done].Cancel.Dispose(); active.Remove(done); }
        foreach (var job in db.Jobs().Where(j => j.State == "queued" && j.Start <= Clock.Now && !active.ContainsKey(j.Id)))
        {
            if (job.End <= Clock.Now) { Finish(job with { State = "missed" }); continue; }
            if (job.Reminder) { Finish(job with { State = "done" }); Alert?.Invoke(job); continue; }
            var cts = new CancellationTokenSource();
            db.Save(job with { State = "running" });
            active[job.Id] = (cts, Task.Run(() => Record(job, cts.Token)));
        }
    }
    void Finish(Job j)
    {
        db.Save(j);
        if (j.Repeat is not (1 or 7)) return;
        DateTime time = Clock.Local(j.Start);
        // Skip a nonexistent local wall time during a spring DST transition.
        do
        {
            if (time.Date > DateTime.MaxValue.Date.AddDays(-j.Repeat)) return;
            time = time.AddDays(j.Repeat);
        } while (TimeZoneInfo.Local.IsInvalidTime(time) || Clock.Unix(time) <= Clock.Now);
        long start = Clock.Unix(time);
        db.Save(j with { Id = Guid.NewGuid().ToString("N"), State = "queued", Path = "", Bytes = 0, Start = start, End = start + j.End - j.Start });
    }
    public void Stop(string id)
    { if (active.TryGetValue(id, out var work)) work.Cancel.Cancel(); }
    public async Task Shutdown()
    {
        var jobs = active.Values.ToArray();
        active.Clear();
        try
        {
            await Task.WhenAll(jobs.Select(x => x.Cancel.CancelAsync())).ConfigureAwait(false);
            await Task.WhenAll(jobs.Select(x => x.Task)).ConfigureAwait(false);
        }
        finally { foreach (var job in jobs) job.Cancel.Dispose(); }
    }
    async Task Record(Job job, CancellationToken cancel)
    {
        string state = "failed";
        var current = job with { State = "running" };
        try
        {
            var s = db.Sources().First(x => x.Id == job.Source);
            if (!s.Enabled || db.Find(job.ItemId) is not { Kind: Kind.Live } station || station.Source != s.Id)
                throw new Fault("unavailable");
            Media media = SampleMedia == null ? db.Resolve(job.ItemId) : SampleMedia(job.ItemId);
            string folder = settings.Folder;
            CheckSpace(Free(folder));
            Directory.CreateDirectory(folder);
            if (job.Id.Length is 0 or >128 || job.Id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_')) throw new Fault("unavailable");

            for (int attempt = 0; Clock.Now < job.End; attempt++)
            {
                CheckSpace(Free(folder));
                string path = Path.Combine(folder, $"TV_{Clock.Local(job.Start):yyyyMMdd_HHmmss}_{job.Id}_{attempt}.partial." + "ts");
                if (File.Exists(path)) throw new IOException();
                current = current with { Path = path };
                db.Save(current);
                bool broken = false, permanent = false;
                {
                    try
                    {
                        void Progress(long bytes)
                        {
                            CheckSpace(Free(folder));
                            current = current with { Bytes = bytes };
                            db.Save(current);
                        }
                        if (SampleMedia != null)
                            await Engine.StudioRecording.WriteAsync(media.Url,path,job.End,Progress,cancel).ConfigureAwait(false);
                        else await sessions.RecordFeedAsync(s,media,path,job.End,Progress,cancel).ConfigureAwait(false);
                    }
                    catch (Exception problem) when (Fault.Recoverable(problem) && !cancel.IsCancellationRequested)
                    {
                        state = Delivery.Classify(problem);
                        broken = true;
                        permanent = !Delivery.Temporary(state);
                    }
                }
                var file = new FileInfo(path);
                if (file.Exists && file.Length > 1024)
                {
                    current = current with { Bytes = file.Length };
                    if (!broken)
                    {
                        var final = CompletedPath(path);
                        File.Move(path, final);
                        current = current with { Path = final };
                        state = cancel.IsCancellationRequested ? "stopped" : "done";
                        break;
                    }
                    state = "interrupted";
                }
                else if (cancel.IsCancellationRequested) state = "stopped";
                if (permanent || attempt >= settings.Attempts || Clock.Now >= job.End || cancel.IsCancellationRequested) break;
                if (current.Bytes > 0)
                {
                    db.Save(current with { Id = Guid.NewGuid().ToString("N"), State = "interrupted", Repeat = 0 });
                    current = current with { Bytes = 0, Path = "" };
                }
                await Task.Delay(800 * (1 << Math.Min(5, attempt)), cancel).ConfigureAwait(false);
            }
        }
        catch (Fault f) { state = f.Message; }
        catch (OperationCanceledException) { state = "stopped"; }
        catch (Exception problem) when (Fault.Recoverable(problem)) { state = "failed"; }
        finally { Finish(current with { State = state }); }
    }
}
