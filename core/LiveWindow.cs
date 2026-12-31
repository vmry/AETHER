using AETHER.Engine;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;

namespace AETHER;

internal sealed partial class Relay
{
    // One writer per live station. Playback, seeking and instant recording
    // use exactly the same bytes. Provider URLs never enter this manifest.
    LiveWindow? liveWindow;
    internal void KeepRecordingOnly()
    {
        liveWindow?.KeepRecordingOnly();
        CloseViewer();
    }
    readonly record struct LivePart(long Sequence, Uri Address, double Seconds, bool Reset, long Section, long Start);
    sealed record PlainPlaylist(List<LivePart> Parts, int Target, bool Final);

    PlainPlaylist? PlainLive(Uri address, string body)
    {
        if (!body.StartsWith("#EXTM3U", StringComparison.Ordinal))
            return null;
        var list = new List<LivePart>();
        long next = 0, section = 0, ticks = 0;
        bool final = false;
        int target = 0;
        bool reset = false;
        double duration = 0;
        foreach (var raw in body.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.Length > 16384) throw new Fault("tooLarge");
            if (line.StartsWith("#EXT-X-MEDIA-SEQUENCE:", StringComparison.Ordinal))
            {
                if (!long.TryParse(line.AsSpan(22), NumberStyles.None, CultureInfo.InvariantCulture, out next) || next > long.MaxValue-8192) throw new Fault("unsupported");
            }
            else if (line.StartsWith("#EXT-X-TARGETDURATION:", StringComparison.Ordinal))
            {
                if (!int.TryParse(line.AsSpan(22), NumberStyles.None, CultureInfo.InvariantCulture, out target) || target is < 1 or > 40) return null;
            }
            else if (line.StartsWith("#EXTINF:", StringComparison.Ordinal))
            {
                if (!double.TryParse(line.AsSpan(8).ToString().Split(',')[0], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out duration) ||
                    !double.IsFinite(duration) || duration is <= 0 or > 40) return null;
            }
            else if (line.StartsWith("#EXT-X-DISCONTINUITY-SEQUENCE:",StringComparison.Ordinal))
            {
                if (list.Count!=0 || reset || !long.TryParse(line.AsSpan("#EXT-X-DISCONTINUITY-SEQUENCE:".Length),
                    NumberStyles.None,CultureInfo.InvariantCulture,out section)||section>=long.MaxValue-8192) return null;
            }
            else if (line == "#EXT-X-DISCONTINUITY")
            {
                if(reset)return null;
                reset=true;section++;
            }
            else if (line == "#EXT-X-ENDLIST") final=true;
            else if (line is "#EXT-X-PLAYLIST-TYPE:VOD" or "#EXT-X-PLAYLIST-TYPE:EVENT") continue;
            else if (line.StartsWith('#'))
            {
                // A rendition, key, initialization map, byte-range, LL-HLS or
                // other nontrivial playlist stays on the adaptive path.
                if (line.StartsWith("#EXT-X-", StringComparison.Ordinal) &&
                    line is not "#EXT-X-INDEPENDENT-SEGMENTS" &&
                    !line.StartsWith("#EXT-X-VERSION:", StringComparison.Ordinal) &&
                    !line.StartsWith("#EXT-X-PROGRAM-DATE-TIME:", StringComparison.Ordinal) &&
                    !line.StartsWith("#EXT-X-DISCONTINUITY-SEQUENCE:", StringComparison.Ordinal)) return null;
            }
            else
            {
                if (duration <= 0 || list.Count >= 4096) return null;
                var uri = Network.Url(new Uri(address, line).AbsoluteUri, source.AllowLan);
                if (KindOf(uri) != "ts") return null;
                list.Add(new(next++, uri, duration, reset, section,ticks));
                ticks+=Math.Max(1L,(long)Math.Round(duration*TsTimeline.Scale));
                duration = 0;
                reset = false;
            }
        }
        return target == 0 || list.Count == 0 ? null : new(list, target, final);
    }

    async Task<PlainPlaylist?> ReadLivePlaylist(Uri original, bool firstRequest, CancellationToken ct)
    {
        var res = await ProviderResponse(original, preparedRoute![origin.Length..], "", ct).ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var input = await res.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            byte[] data = await Network.Limit(input, 2 * 1024 * 1024, timeout.Token).ConfigureAwait(false);
            var parsed = PlainLive(res.RequestMessage!.RequestUri!, Encoding.UTF8.GetString(data).TrimStart('\uFEFF'));
            if (firstRequest && parsed == null)
            {
                // Keep the original result for the adaptive path. Avoid a
                // redundant authenticated request on VOD and master playlists.
                var clone = new HttpResponseMessage(res.StatusCode) { RequestMessage = res.RequestMessage, Content = new ByteArrayContent(data) };
                clone.Content.Headers.ContentType = res.Content.Headers.ContentType;
                prepared = clone;
            }
            return parsed;
        }
        finally { res.Dispose(); }
    }

    async Task<string?> LiveInputAsync(CancellationToken ct)
    {
        if (liveWindow != null) return liveWindow.Address;
        var chosen = await selected.Value.WaitAsync(ct).ConfigureAwait(false);
        if (InputKind == "ts")
        {
            Transport.Protocol = "MPEG-TS";
            // While the next GOP is being written it is not yet a playable
            // segment. Keep one full GOP in reserve for manifest refreshes.
            var direct = new LiveWindow(this,2);
            liveWindow = direct;
            direct.Start(token => PumpTransport(direct, chosen, token));
        }
        else if (InputKind == "hls")
        {
            var initial = await ReadLivePlaylist(chosen, true, ct).ConfigureAwait(false);
            if (initial == null) return null;
            Transport.Protocol = "HLS";
            if(initial.Final)
            {
                onDemand = new(this,initial);
                return onDemand.Address;
            }
            var hls = new LiveWindow(this, Math.Min(initial.Parts.Count,3));
            liveWindow = hls;
            hls.Start(token => PumpHls(hls, chosen, initial, token));
        }
        return liveWindow?.Address;
    }

    async Task PumpHls(LiveWindow window, Uri original, PlainPlaylist playlist, CancellationToken ct)
    {
        // Start near the live edge rather than replaying an entire provider DVR.
        long next = playlist.Parts[Math.Max(0, playlist.Parts.Count - 4)].Sequence;
        long alreadyPublished = playlist.Parts[^1].Sequence;
        long last = Environment.TickCount64;
        bool gap = false;
        long? publishedSection=null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var part in playlist.Parts)
            {
                if (part.Sequence < next) continue;
                if (part.Sequence != next) gap = true;
                next = part.Sequence+1;
                byte[] data;
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(playlist.Target*3, 10, 55)));
                    using var res = await OpenProvider(part.Address,"",timeout.Token).ConfigureAwait(false);
                    var stream = await res.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                    data = await Network.Limit(stream, LiveWindow.MaxPart, timeout.Token).ConfigureAwait(false);
                }
                catch (Fault f) when (f.Message is "missingStream" or "expiredLink")
                {
                    // A missing segment is a timeline gap. Do not retry an
                    // expired live URL or reauthenticate a second connection.
                    Transport.Trace.Add("hls.missing");
                    gap = true;
                    continue;
                }
                if (!ValidTransport(data)) throw new Fault("unsupported");
                // Pre-roll is needed by the adaptive decoder. A scheduled
                // recording starts at the next completed live segment.
                window.Publish(data, part.Seconds, part.Reset || publishedSection!=part.Section, playlist.Target,
                    part.Sequence > alreadyPublished, part.Sequence, part.Section, gap);
                publishedSection=part.Section;
                gap = false;
                last = Environment.TickCount64;
            }
            if(playlist.Final)return;
            if (Environment.TickCount64-last > Math.Clamp(playlist.Target*4000, 18000, 90000)) throw new Fault("timedOut");
            await Task.Delay(Math.Clamp(playlist.Target*430,350,4000),ct).ConfigureAwait(false);
            var refresh = await ReadLivePlaylist(original, false, ct).ConfigureAwait(false) ?? throw new Fault("unsupported");
            // An encoder restart may reset the sequence counter. Ignore stale
            // overlapping windows. Accept a new in-band discontinuity epoch.
            // A short-lived encoder can reset before the first window has
            // advanced from zero. Require a *newer* discontinuity sequence,
            // even when the new and previous windows both start at zero.
            if(publishedSection!=null && refresh.Parts[0].Section>publishedSection &&
                refresh.Parts[0].Sequence<next && (refresh.Parts[^1].Sequence<next ||
                refresh.Parts[0].Sequence<=playlist.Parts[0].Sequence))
            {
                next=refresh.Parts[0].Sequence;gap=true;alreadyPublished=next-1;
            }
            playlist=refresh;
        }
    }

    static bool ValidTransport(ReadOnlySpan<byte> data)
    {
        if (data.Length < 376 || data.Length % 188 != 0) return false;
        for (int i = 0; i < data.Length; i += 188)
            if (data[i] != 0x47 || (data[i+3] & 0xC0) != 0) return false;
        return true;
    }

    sealed class LiveWindow(Relay owner, int startup = 1)
    {
        internal const int MaxPart = 16 * 1024 * 1024;
        readonly int capacity = owner.web.HistoryMiB * 1024 * 1024;
        sealed record Segment(long Id, byte[] Data, double Duration, bool Reset, TsSegment Position);
        readonly TsTimeline clock=new();
        long epoch;
        readonly Queue<Segment> parts = new();
        readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly string prefix = "/"+owner.token+"/window/";
        internal string Address => owner.origin + prefix + "live.m3u8";
        internal bool Owns(string path) => path.StartsWith(prefix,StringComparison.Ordinal);
        internal Task Completion { get; private set; } = Task.CompletedTask;
        long counter, changes;
        int size, target;
        double seconds;
        bool ended;
        bool recordingOnly;
        ChannelWriter<byte[]>? writer;
        internal void KeepRecordingOnly()
        {
            lock (parts)
            {
                recordingOnly = true;
                parts.Clear();
                size = 0;
                seconds = 0;
            }
        }
        internal void Start(Func<CancellationToken,Task> pump)
        {
            var ct = owner.stop.Token;
            Completion = Task.Run(async () => {
                try { await pump(ct).ConfigureAwait(false); }
                catch (Exception ex) when (Fault.Recoverable(ex))
                {
                    if (!ct.IsCancellationRequested)
                    {
                        owner.Transport.Error = Delivery.Classify(ex);
                        if (owner.Transport.Error is "unauthorized" or "forbidden" or "rateLimit" or "limit" or "auth" or "accountExpired" or "accountDisabled")
                            owner.Ticket?.Invalidate();
                        owner.Transport.Trace.Add(owner.Transport.Error);
                    }
                }
                finally
                {
                    lock (parts)
                    {
                        ended = true;
                        writer?.TryComplete(owner.Transport.Error == null ? null : new Fault(owner.Transport.Error));
                        ready.TrySetResult();
                    }
                }
            });
        }
        internal void Publish(byte[] data, double duration, bool reset, int suggestedTarget, bool record = true,
            long? sequence=null,long? section=null,bool missing=false)
        {
            if (data.Length > Math.Min(capacity,MaxPart)) throw new Fault("tooLarge");
            if(section==null&&reset)epoch++;
            var pos=clock.Publish(data,sequence??counter,section??epoch,Math.Max(1L,(long)Math.Round(duration*TsTimeline.Scale)),missing);
            // The mux clock may add AAC encoder lead-in on a section change.
            // Keep the advertised duration and DVR index on that same clock.
            duration=pos.Duration/(double)TsTimeline.Scale;
            // The input section number remains in the index. The local decoder
            // only sees a discontinuity when its decoding format must change.
            reset=pos.Boundary is TsBoundary.FormatChange or TsBoundary.Missing;
            lock (parts)
            {
                Interlocked.Add(ref owner.Transport.Received,data.Length);
                if (record && writer != null && !writer.TryWrite(data))
                {
                    writer.TryComplete(new Fault("space"));
                    writer = null;
                }
                // This lease cannot be switched back to a viewing session.
                // Keep feeding the writer without retaining a timeshift ring.
                if (recordingOnly) return;
                // EXTINF is rounded to the closest second for TARGETDURATION.
                // A short lead-in must not change a two-second manifest to 3.
                target = Math.Max(target,Math.Max(suggestedTarget,(int)Math.Round(duration,MidpointRounding.AwayFromZero)));
                while (parts.Count > 0 && (size+data.Length > capacity || seconds+duration > 90 || parts.Count >= 128))
                {
                    var first = parts.Dequeue();
                    if (first.Reset) changes++;
                    seconds -= first.Duration; size -= first.Data.Length;
                }
                parts.Enqueue(new(counter++,data,duration,reset,pos));
                seconds += duration; size += data.Length;
                owner.Indexed(pos,size,seconds);
                if (parts.Count >= startup || size > capacity/2) ready.TrySetResult();
            }
        }
        string Timeline(long minimum=0)
        {
            var first=parts.First(p=>p.Position.Start>=minimum).Position;
            var last=parts.Last().Position;
            return FormattableString.Invariant($"{first.Start}/{last.Start+last.Duration}");
        }
        byte[] Index(bool snapshot,long minimum)
        {
            var first = parts.First(p=>p.Position.Start>=minimum);
            var text = new StringBuilder("#EXTM3U\n#EXT-X-VERSION:3\n")
                .Append("#AETHER-DVR:").Append(Timeline(minimum)).Append('\n')
                .Append(snapshot?"#EXT-X-PLAYLIST-TYPE:VOD\n":"")
                .Append("#EXT-X-TARGETDURATION:").Append(target).Append('\n')
                .Append("#EXT-X-MEDIA-SEQUENCE:").Append(first.Id).Append('\n')
                .Append("#EXT-X-DISCONTINUITY-SEQUENCE:").Append(changes+parts.Count(e=>e.Position.Start<minimum&&e.Reset)).Append('\n');
            foreach (var entry in parts)
            {
                if (entry.Position.Start<minimum)continue;
                if (entry.Reset) text.Append("#EXT-X-DISCONTINUITY\n");
                text.Append("#EXTINF:").Append(entry.Duration.ToString("0.000###",CultureInfo.InvariantCulture))
                    .Append(",\n").Append(owner.origin).Append(prefix).Append(entry.Id).Append(".ts\n");
            }
            if (ended||snapshot) text.Append("#EXT-X-ENDLIST\n");
            return Encoding.ASCII.GetBytes(text.ToString());
        }
        internal async Task Send(NetworkStream stream, string route, string range, bool head, CancellationToken ct)
        {
            await ready.Task.WaitAsync(ct).ConfigureAwait(false);
            byte[]? body;
            bool snapshot=route==prefix+"snapshot.m3u8";
            bool edge=route==prefix+"edge";
            bool status=edge||route==prefix+"bounds";
            long minimum=0;
            const string ext=".m3u8";
            string pattern=prefix+"resume-";
            bool resume=route.StartsWith(pattern,StringComparison.Ordinal)&&route.Length>pattern.Length+ext.Length&&route.EndsWith(ext,StringComparison.Ordinal)&&
                long.TryParse(route.AsSpan(pattern.Length,route.Length-pattern.Length-ext.Length),NumberStyles.None,CultureInfo.InvariantCulture,out minimum);
            bool list = resume || snapshot || route == prefix+"live.m3u8";
            lock (parts)
            {
                if (parts.Count == 0) throw new Fault(owner.Transport.Error??"noData");
                if (resume&&minimum>parts.Last().Position.Start)body=null;
                else if (list) body=Index(snapshot,minimum);
                else if(status)
                {
                    if(edge)minimum=parts.ElementAt(Math.Max(0,parts.Count-3)).Position.Start;
                    body=Encoding.ASCII.GetBytes(Timeline(minimum));
                }
                else
                {
                    var item=parts.FirstOrDefault(e=>route==prefix+e.Id+".ts");
                    body=item?.Data;
                    if(item!=null)owner.Transport.Trace.Add($"ts.send n={item.Position.Sequence} t={item.Position.Start} key={item.Position.RandomAccess.Count}");
                    else owner.Transport.Trace.Add("ts.expired");
                }
            }
            if (body == null) { await WriteError(stream, "404 Not Found",ct).ConfigureAwait(false); return; }
            await SendBytes(stream,body,status?"text/plain":list?"application/vnd.apple.mpegurl":"video/mp2t",list||status?"":range,head,ct).ConfigureAwait(false);
        }
        internal void Attach(ChannelWriter<byte[]> next)
        {
            lock(parts)
            {
                if (ended || writer != null) throw new Fault("unavailable");
                writer = next;
            }
        }
        internal void Detach(ChannelWriter<byte[]> next)
        {
            lock(parts)
            {
                if (writer == next) writer = null;
                next.TryComplete();
            }
        }
    }
}
