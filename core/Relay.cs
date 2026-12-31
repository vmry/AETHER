using System.Net;
using System.Net.Sockets;
using System.Collections.Concurrent;

namespace AETHER;

// The decoder receives opaque loopback URLs. Every media request, including
// playlists and fragments, passes through the same address/redirect policy.
internal sealed partial class Relay : IDisposable
{
    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly CancellationTokenSource stop = new();
    // A recorder can keep the upstream after the last decoder has left.
    // The local HTTP listener and in-flight viewer requests end separately.
    readonly CancellationTokenSource viewer = new();
    readonly Task serving;
    int disposed;
    readonly Network web;
    readonly Source source;
    readonly Uri first;
    readonly string headers;
    readonly string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(18));
    readonly ConcurrentDictionary<string, Uri> routes = new();
    readonly ConcurrentQueue<string> queue = new();
    readonly string origin;
    public string Address { get; }
    public Delivery Transport { get; } = new();
    public string? Failure => Transport.Error;
    readonly bool alternate;
    readonly Lazy<Task<Uri>> selected;
    internal AccountTicket? Ticket { get; }
    public bool CanAlternate { get; private set; }
    async Task<Uri> Select(CancellationToken ct)
    {
        if (source.Type != SourceType.Xtream) return first;
        var account = await Ticket!.Resolve(web, source, ct).ConfigureAwait(false);
        Transport.Trace.Add($"xtream.ts={account.Ts} hls={account.Hls} used={account.Active} max={account.Max}");
        Uri chosen = account.Choose(source, first, alternate);
        CanAlternate = chosen != account.Choose(source, first, !alternate);
        return chosen;
    }
    public Relay(Network web, Source s, Media media, bool alternate = false, AccountTicket? ticket = null)
    {
        this.web = web; source = s; this.alternate = alternate;
        if (s.Type == SourceType.Xtream) Ticket = ticket ?? new(s);
        var tokenStop = stop.Token;
        selected = new(() => Select(tokenStop));
        first = Network.Url(media.Url, s.AllowLan);
        headers = media.Headers;
        if (Uri.TryCreate(s.Address, UriKind.Absolute, out var home) && Network.Same(home, first))
            headers = s.Headers + "\n" + headers;
        Network.ParseHeaders(headers);
        listener.Start(10);
        origin = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port;
        Address = Register(first);
        // Limit relay work to eight connections, with a bounded OS backlog.
        serving = Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Serve(viewer.Token)));
    }
    string Register(Uri uri, string? extension = null)
    {
        Network.Url(uri.AbsoluteUri, source.AllowLan);
        string ext = Path.GetExtension(uri.AbsolutePath);
        string kind = ext.ToUpperInvariant();
        if (!Regex.IsMatch(kind, @"^\.[A-Z0-9]{1,6}$") || kind is ".PHP" or ".ASPX" or ".CGI") ext = ".ts";
        if (kind is ".M4S" or ".CMFV" or ".CMFA") ext = ".mp4";
        var id = "/" + token + "/" + Item.Key(token, uri.AbsoluteUri) + (extension ?? ext);
        if (routes.TryAdd(id, uri)) queue.Enqueue(id);
        while (queue.Count > 12000 && queue.TryDequeue(out var old))
            if (origin + old != Address && origin + old != preparedRoute) routes.TryRemove(old, out _);
        return origin + id;
    }
    async Task Serve(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                using var socket = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                await Respond(socket, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (SocketException) when (ct.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (ct.IsCancellationRequested) { }
    }
    internal string Manifest(Uri address, string content)
    {
        StringBuilder output = new();
        foreach (string raw in content.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length > 16384) throw new Fault("tooLarge");
            if (line.Length == 0) continue;
            if (line.Any(c=>c is '\r' or '\0' or '\u0085' or '\u2028' or '\u2029')) throw new Fault("unsupported");
            if (!line.StartsWith('#')) line = Register(new Uri(address, line));
            else
            {
                if (windowsInput)
                {
                    // Do not hand URL templates, steering instructions, custom
                    // ad callbacks, comments or provider titles to the OS.
                    string tag = line.Split(':',2)[0];
                    if (tag is "#EXT-X-DEFINE" or "#EXT-X-CONTENT-STEERING" or "#EXT-X-SESSION-KEY")
                        throw new Fault("unsupported");
                    if (tag is not ("#EXTM3U" or "#EXTINF" or "#EXT-X-VERSION" or "#EXT-X-TARGETDURATION" or
                        "#EXT-X-MEDIA-SEQUENCE" or "#EXT-X-DISCONTINUITY-SEQUENCE" or "#EXT-X-DISCONTINUITY" or
                        "#EXT-X-PLAYLIST-TYPE" or "#EXT-X-ENDLIST" or "#EXT-X-INDEPENDENT-SEGMENTS" or
                        "#EXT-X-PROGRAM-DATE-TIME" or "#EXT-X-BYTERANGE" or "#EXT-X-GAP" or "#EXT-X-KEY" or
                        "#EXT-X-I-FRAMES-ONLY" or "#EXT-X-I-FRAME-STREAM-INF" or "#EXT-X-MAP" or "#EXT-X-MEDIA" or
                        "#EXT-X-STREAM-INF" or "#EXT-X-START")) continue;
                    if (tag == "#EXTINF") line = line.Split(',',2)[0]+",";
                    if (Regex.IsMatch(line, @"URI\s+=|URI\s*=\s*""""", RegexOptions.IgnoreCase)) throw new Fault("unsupported");
                }
                if (line.StartsWith("#EXT-X-KEY", StringComparison.Ordinal) && !Regex.IsMatch(line,@"[:,]METHOD=(?:NONE|AES-128)(?:,|$)")) throw new Fault("unsupported");
                if (line.Contains("URI=", StringComparison.OrdinalIgnoreCase))
                {
                    if (Regex.IsMatch(line, @"URI=(?!"")", RegexOptions.IgnoreCase)) throw new Fault("unsupported");
                    line = Regex.Replace(line, @"URI=""([^""]+)""", m => "URI=\"" + Register(new Uri(address, m.Groups[1].Value)) + "\"", RegexOptions.IgnoreCase);
                }
            }
            output.Append(line).Append('\n');
            if (output.Length > 8 * 1024 * 1024) throw new Fault("tooLarge");
        }
        return output.ToString();
    }

    async Task Respond(TcpClient socket, CancellationToken cancel)
    {
        bool sending = false, committed = false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(10000);
            var ct = timeout.Token;
            var stream = socket.GetStream();
            byte[] buf = new byte[65536];
            int len = 0;
            while (len < 16384)
            {
                int read = await stream.ReadAsync(buf.AsMemory(len, 16384 - len), ct).ConfigureAwait(false);
                if (read == 0) return;
                len += read;
                if (buf.AsSpan(0, len).IndexOf("\r\n\r\n"u8) >= 0) break;
            }
            var lines = Encoding.ASCII.GetString(buf, 0, len).Split("\r\n");
            var parts = lines[0].Split(' ');
            if (buf.AsSpan(0, len).IndexOf("\r\n\r\n"u8) != len-4 || lines.Length < 3 || !lines.Any(line => line.Equals("Host: " + origin[7..], StringComparison.OrdinalIgnoreCase))) return;
            if (parts.Length != 3 || parts[0] is not ("GET" or "HEAD") || lines.Count(s=>s.StartsWith("Host:",StringComparison.OrdinalIgnoreCase)) != 1) return;
            if (lines.Count(s=>s.StartsWith("Range:",StringComparison.OrdinalIgnoreCase))>1) return;
            string range = lines.FirstOrDefault(x => x.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))?[6..].Trim() ?? "";
            if (range.Length != 0 && !Regex.IsMatch(range, @"^bytes=\d{1,20}-\d{0,20}$")) return;
            if(onDemand is {} movie && movie.Owns(parts[1]))
            {
                timeout.CancelAfter(30000);
                await movie.Send(stream,parts[1],range,parts[0]=="HEAD",ct).ConfigureAwait(false);
                return;
            }
            if (liveWindow is {} live && live.Owns(parts[1]))
            {
                timeout.CancelAfter(25000);
                sending = true;
                await live.Send(stream,parts[1],range,parts[0]=="HEAD",ct).ConfigureAwait(false);
                return;
            }
            string? dashType = null;
            if (!routes.TryGetValue(parts[1], out var url) &&
                !TryDashResource(parts[1], out url, out dashType)) return;
            timeout.CancelAfter(Timeout.Infinite);
            using var res = await ProviderResponse(url, parts[1], range, ct).ConfigureAwait(false);
            url = res.RequestMessage!.RequestUri!;
            var input = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            timeout.CancelAfter(30000);
            int size = await input.ReadAtLeastAsync(buf, 12, false, ct).ConfigureAwait(false);
            string type = res.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";
            if (size == 0) throw new Fault("noData");
            // Only the bounded engine reader may receive Ogg/Vorbis on the
            // original VOD route. Never delegate it to a Windows URL handler.
            bool bounded=origin+parts[1]==preparedRoute&&res.Content.Headers.ContentLength is >0 and <=16777216;
            if((type.EndsWith("/ogg",StringComparison.OrdinalIgnoreCase)||buf.AsSpan(0,size).StartsWith("OggS"u8))&&
               !(bounded&&InputKind=="ogg"))
                throw new Fault("unsupported");
            if(buf.AsSpan(0,size).StartsWith(new byte[]{0x1a,0x45,0xdf,0xa3}))
            {
                if(size<buf.Length)size+=await input.ReadAtLeastAsync(buf.AsMemory(size),buf.Length-size,false,ct).ConfigureAwait(false);
                if((buf.AsSpan(0,size).IndexOf("A_VORBIS"u8)>=0&&!(bounded&&InputKind is ("mkv" or "webm")))||
                    buf.AsSpan(0,size).IndexOf("V_THEORA"u8)>=0)
                    throw new Fault("unsupported");
            }
            bool dash = url.AbsolutePath.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase) || type.Contains("dash+xml", StringComparison.OrdinalIgnoreCase) || buf.AsSpan(0, size).StartsWith("<MPD"u8);
            bool manifest = dash || buf.AsSpan(0, size).StartsWith("\uFEFF#EXTM3U"u8) || buf.AsSpan(0, size).StartsWith("#EXTM3U"u8) || url.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) || type.Contains("mpegurl", StringComparison.OrdinalIgnoreCase);
            if (manifest && dashType != null) throw new Fault("unsupported");
            if (manifest)
            {
                using var ms = new MemoryStream(); await ms.WriteAsync(buf.AsMemory(0, size), ct).ConfigureAwait(false);
                ms.Write(await Network.Limit(input, 2 * 1024 * 1024, ct).ConfigureAwait(false));
                string data = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length).TrimStart('\uFEFF');
                string rewritten;
                if (dash)
                {
                    Transport.Protocol = "DASH";
                    rewritten = DashManifest(url, data);
                }
                else
                {
                    if (!data.StartsWith("#EXTM3U", StringComparison.Ordinal) || !data.Contains("#EXT-X-", StringComparison.Ordinal)) throw new Fault("unsupported");
                    Transport.Protocol = "HLS";
                    rewritten = Manifest(res.RequestMessage!.RequestUri!, data);
                }
                byte[] result = Encoding.UTF8.GetBytes(rewritten);
                sending = true;
                await SendBytes(stream,result,dash ? "application/dash+xml" : "application/vnd.apple.mpegurl","",parts[0]=="HEAD",ct).ConfigureAwait(false);
                return;
            }
            if (buf[0] != 0x47 && (type.Contains("html", StringComparison.OrdinalIgnoreCase) || type.Contains("json", StringComparison.OrdinalIgnoreCase) || type.Contains("xml", StringComparison.OrdinalIgnoreCase) ||
               buf.AsSpan(0, size).StartsWith("<?xml"u8) || buf.AsSpan(0, size).StartsWith("#EXT"u8))) throw new Fault("unsupported");
            if (Transport.Protocol.Length == 0) Transport.Protocol = buf[0] == 0x47 ? "MPEG-TS" : "HTTP";
            sending = true;
            string message = res.StatusCode == HttpStatusCode.PartialContent ? "206 Partial Content" : "200 OK";
            type = dashType ?? MediaType(type,url,buf.AsSpan(0,size),res.Content.Headers.ContentRange?.From is null or 0);
            string head = "HTTP/1.1 " + message + "\r\nConnection: close\r\nContent-Type: " + type + "\r\n";
            if (res.Content.Headers.ContentLength is long length) head += "Content-Length: " + length + "\r\n";
            if (res.Headers.AcceptRanges.Contains("bytes")) head += "Accept-Ranges: bytes\r\n";
            if (res.Content.Headers.ContentRange is { } contentRange) head += "Content-Range: " + contentRange + "\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head + "\r\n"), ct).ConfigureAwait(false);
            committed = true;
            if (parts[0] == "HEAD") return;
            while (size > 0)
            {
                timeout.CancelAfter(60000);
                await stream.WriteAsync(buf.AsMemory(0, size), ct).ConfigureAwait(false);
                Interlocked.Add(ref Transport.Received, size);
                sending = false;
                size = await input.ReadAsync(buf, ct).ConfigureAwait(false); sending = true;
            }
        }
        catch (Exception ex) when (Fault.Recoverable(ex))
        {
            if (!cancel.IsCancellationRequested && !sending)
            {
                Transport.Error = Delivery.Classify(ex);
                if (Transport.Error is "unauthorized" or "forbidden" or "rateLimit" or "limit" or "auth" or "accountExpired" or "accountDisabled") Ticket?.Invalidate();
                Transport.Trace.Add(Transport.Error);
                if (!committed)
                    try { await WriteError(socket.GetStream(),"502 Bad Gateway",cancel).ConfigureAwait(false); } catch (Exception problem) when (Fault.Recoverable(problem)) { }
            }
        }
    }
    void CloseViewer()
    {
        viewer.Cancel();
        listener.Dispose();
    }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stop.Cancel();
        Interlocked.Exchange(ref prepared, null)?.Dispose();
        CloseViewer();
        // Do not block the dispatcher while pending network operations finish.
        var closed = Drained;
        if (closed.IsCompletedSuccessfully) { viewer.Dispose(); stop.Dispose(); return; }
        _ = closed.ContinueWith(completed =>
        {
            if (completed.IsFaulted) { _ = completed.Exception; Transport.Trace.Add("relay.stopped"); }
            viewer.Dispose();
            stop.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
