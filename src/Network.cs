using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

namespace AETHER;

internal sealed class Network : IDisposable
{
    readonly Dictionary<(bool, bool), HttpClient> clients = [];
    readonly Settings cfg;
    bool disposed;
    public Network(Settings cfg) => this.cfg = cfg;
    internal int HistoryMiB => Math.Clamp(cfg.Cache,8,48);

    // An isolated TLS fixture may trust an ephemeral CA for loopback only.
    // No OS certificate store changes, proxy, remote destination or update traffic.
    readonly X509Certificate2? fixtureRoot;
    readonly int? fixturePort;
    readonly Func<CancellationToken, Task>? fixtureConnect;
    internal Network(Settings cfg, X509Certificate2 loopbackRoot, int? probePort = null, Func<CancellationToken, Task>? tcpDelay = null) : this(cfg)
    { fixtureRoot = loopbackRoot; fixturePort = probePort; fixtureConnect = tcpDelay; }

    static readonly HttpRequestOptionsKey<bool> Upgrade = new("Aether.SpeculativeHttps");
    sealed class Unreachable : IOException
    {
        public Unreachable() { }
        public Unreachable(string reason) : base(reason) { }
        public Unreachable(string reason, Exception error) : base(reason, error) { }
    }
    bool ProbeAllowed(Uri target) => target.IsDefaultPort || fixturePort.HasValue && target.IsLoopback;
    Uri Probe(Uri target) => fixturePort is int port && target.IsLoopback ? new UriBuilder(target) { Scheme = "https", Port = port }.Uri : Secure(target);

    public static bool Public(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return false;
        var b = ip.GetAddressBytes();
        if (b.Length == 16)
            return (b[0] & 0xe0) == 0x20 && !(b[0] == 0x20 && (b[1] == 2 || b[1] == 1 && (b[2] == 0 && b[3] < 2 || b[2] == 13 && b[3] == 184)))
                && !(b[0] == 0x3f && b[1] == 0xff && b[2] < 0x10);
        return b[0] switch
        {
            0 or 10 or 127 or >= 224 => false,
            100 when b[1] is >= 64 and <= 127 => false,
            169 when b[1] == 254 => false,
            172 when b[1] is >= 16 and <= 31 => false,
            192 when b[1] == 168 || b[1] == 0 && b[2] is 0 or 2 || b[1] == 88 && b[2] == 99 => false,
            198 when b[1] is 18 or 19 || b[1] == 51 && b[2] == 100 => false,
            203 when b[1] == 0 && b[2] == 113 => false,
            _ => true
        };
    }

    public static Uri Url(string input, bool lan = false, bool datagram = false)
    {
        if (datagram && (input.StartsWith("udp://@", StringComparison.OrdinalIgnoreCase) || input.StartsWith("rtp://@", StringComparison.OrdinalIgnoreCase))) input = input.Remove(6, 1);
        if (input.Length > 8192 || input.Contains('\\', StringComparison.Ordinal) || input.Any(char.IsControl) || !Uri.TryCreate(input, UriKind.Absolute, out var uri) ||
           uri.UserInfo.Length != 0 || uri.Host.Length == 0 || uri.Port <= 0 && uri.Scheme is not ("rtsp" or "rtmp")) throw new Fault("urlError");
        if (datagram && lan && uri.Scheme is "rtsp" or "rtmp" or "srt" && !uri.Query.Contains("mode=listener", StringComparison.OrdinalIgnoreCase) && uri.Fragment.Length == 0 && (uri.Scheme != "srt" || uri.Query.Length == 0)) return uri;
        if (datagram && lan && uri.Scheme is "rtp" or "udp" && IPAddress.TryParse(uri.HostNameType == UriHostNameType.IPv6 ? uri.DnsSafeHost : uri.Host, out _)
            && uri.Query.Length == 0 && uri.AbsolutePath == "/") return uri;
        if (uri.Scheme is not ("http" or "https")) throw new Fault("urlError");
        if (!lan && (uri.IsLoopback || uri.DnsSafeHost.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            IPAddress.TryParse(uri.DnsSafeHost, out var ip) && !Public(ip))) throw new Fault("blocked");
        return uri;
    }
    public static bool Same(Uri a, Uri b) => a.Scheme == b.Scheme && a.IdnHost == b.IdnHost && a.Port == b.Port;
    public static Dictionary<string, string> ParseHeaders(string text)
    {
        if (text.Length > 16384) throw new Fault("badHeader");
        Dictionary<string, string> pairs = new(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = line.Split(':', 2, StringSplitOptions.TrimEntries);
            if (p.Length != 2 || !Regex.IsMatch(p[0], @"^[A-Za-z0-9-]{1,60}$") ||
                p[0].ToUpperInvariant() is "HOST" or "CONNECTION" or "CONTENT-LENGTH" or "TRANSFER-ENCODING" or "UPGRADE" or "RANGE" or "EXPECT" or "TE" or "TRAILER" or "ACCEPT-ENCODING" ||
                p[0].StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase) || p[1].Any(char.IsControl)) throw new Fault("badHeader");
            pairs[p[0]] = p[1];
        }
        return pairs;
    }
    async ValueTask<Stream> Connect(SocketsHttpConnectionContext context, bool lan, CancellationToken cancel)
    {
        var ep = context.DnsEndPoint;
        var ips = await Dns.GetHostAddressesAsync(ep.Host, cancel).ConfigureAwait(false);
        if (ips.Length == 0 || !lan && ips.Any(a => !Public(a))) throw new Fault("blocked");
        Socket? socket = null;
        try
        {
            socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            socket.NoDelay = true;
            // Only a speculative TCP dial can authorize the original provider URL.
            // Resolution, address policy, TLS negotiation and HTTP are outside this catch.
            if (context.InitialRequestMessage.Options.TryGetValue(Upgrade, out var probe) && probe)
            {
                using var dial = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                dial.CancelAfter(1250);
                try
                {
                    if (fixtureConnect != null) await fixtureConnect(dial.Token).ConfigureAwait(false);
                    await socket.ConnectAsync(ips, ep.Port, dial.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException ex) when (dial.IsCancellationRequested && !cancel.IsCancellationRequested)
                { throw new Unreachable("timeout", ex); }
                catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionRefused or SocketError.TimedOut or SocketError.HostUnreachable or SocketError.NetworkUnreachable)
                { throw new Unreachable(ex.SocketErrorCode == SocketError.ConnectionRefused ? "refused" : "unreachable", ex); }
            }
            else await socket.ConnectAsync(ips, ep.Port, cancel).ConfigureAwait(false);
            var stream = new NetworkStream(socket, true);
            socket = null;
            return stream;
        }
        finally { socket?.Dispose(); }
    }
    HttpClient Client(bool lan, bool proxy)
    {
        lock (clients)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (clients.TryGetValue((lan, proxy), out var client)) return client;
            SocketsHttpHandler? handler = null;
            HttpClient? candidate = null;
            try
            {
                handler = new SocketsHttpHandler();
                if (fixtureRoot != null)
                {
                    handler.SslOptions.CertificateChainPolicy = new X509ChainPolicy
                    {
                        TrustMode = X509ChainTrustMode.CustomRootTrust,
                        CustomTrustStore = { fixtureRoot },
                        RevocationMode = X509RevocationMode.NoCheck,
                        DisableCertificateDownloads = true
                    };
                }
                handler.UseCookies = false;
                handler.AllowAutoRedirect = false;
                handler.UseProxy = proxy;
                handler.MaxConnectionsPerServer = 6;
                handler.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                handler.MaxResponseHeadersLength = 64;
                handler.PooledConnectionLifetime = TimeSpan.FromMinutes(3);
                handler.ConnectCallback = (ctx, ct) => Connect(ctx, lan || proxy, ct);
                candidate = new HttpClient(handler, disposeHandler: true);
                handler = null;
                candidate.Timeout = Timeout.InfiniteTimeSpan;
                clients.Add((lan, proxy), candidate);
                client = candidate;
                candidate = null;
                return client;
            }
            finally { candidate?.Dispose(); handler?.Dispose(); }
        }
    }

    public async Task<HttpResponseMessage> Send(Uri address, bool lan, string headers, CancellationToken cancel, string range = "", bool github = false, Delivery? delivery = null, bool secureParent = false, Func<Uri,bool>? permit = null)
    {
        for (int attempt = 0; ; attempt++)
        {
            Uri? fallback = null;
            try
            {
                using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                timer.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(cfg.Timeout, 3, 180)));
                if (github && (lan || headers.Length != 0 || delivery != null || secureParent || fixtureRoot != null))
                    throw new Fault("origin");
                Uri current = address;
                var visited = new HashSet<string>(StringComparer.Ordinal);
                if (secureParent && current.Scheme == "http" && ProbeAllowed(current))
                {
                    fallback = current;
                    current = Probe(current);
                }
                for (int hop = 0; hop <= 4; hop++)
                {
                    Url(current.AbsoluteUri, lan);
                    if (permit != null && !permit(current)) throw new Fault("origin");
                    if (!visited.Add(current.GetLeftPart(UriPartial.Query))) throw new Fault("redirectLoop");
                    if (github && (current.Scheme != "https" || !current.IsDefaultPort || current.IdnHost is not ("api.github.com" or "github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))) throw new Fault("origin");
                    bool proxy = cfg.Proxy && !github;
                    if (fixtureRoot != null && (!lan || !current.IsLoopback || proxy)) throw new Fault("blocked");
                    if (proxy && !lan && (await Dns.GetHostAddressesAsync(current.IdnHost, timer.Token).ConfigureAwait(false)).Any(a => !Public(a))) throw new Fault("blocked");
                    HttpResponseMessage response;
                    try
                    {
                        response = await SendHop(current, address, lan, proxy, headers, range, delivery, fallback != null && !proxy && !github, timer.Token).ConfigureAwait(false);
                    }
                    catch (HttpRequestException e) when (fallback != null && e.InnerException is Unreachable dial && !timer.IsCancellationRequested)
                    {
                        current = fallback; fallback = null;
                        delivery?.Trace.Add("https." + dial.Message);
                        hop--;
                        continue;
                    }
                    bool wasUpgrade = fallback != null;
                    fallback = null;
                    delivery?.Response(response, hop);
                    if (response.IsSuccessStatusCode) return response;
                    using (response)
                    {
                        if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } to)
                        {
                            if (!Uri.TryCreate(current, to, out var target)) throw new Fault("origin");
                            if (target.Scheme == "http" && current.Scheme == "https")
                            {
                                if (github) throw new Fault("origin");
                                Url(target.AbsoluteUri, lan);
                                if (ProbeAllowed(target) && !wasUpgrade && !visited.Contains(Probe(target).GetLeftPart(UriPartial.Query)))
                                {
                                    fallback = target; target = Probe(target);
                                    delivery?.Trace.Add("redirect.https-first");
                                }
                            }
                            current = target; continue;
                        }
                        if (delivery != null) throw new Fault(Delivery.StatusCode((int)response.StatusCode));
                        if ((int)response.StatusCode is 401 or 403) throw new Fault("auth");
                        if ((int)response.StatusCode < 500 || (int)response.StatusCode == 501) throw new Fault(Delivery.StatusCode((int)response.StatusCode));
                        throw new HttpRequestException();
                    }
                }
                throw new Fault("redirectLoop");
            }
            catch (Exception e) when ((e is HttpRequestException or OperationCanceledException) && !cancel.IsCancellationRequested)
            {
                if (e.InnerException is Fault f) throw f;
                string key = Delivery.Classify(e);
                delivery?.Trace.Add(key);
                if (delivery != null) throw new Fault(key);
                if (attempt >= Math.Clamp(cfg.Attempts, 0, 5) || !Delivery.Temporary(key)) throw new Fault(key);
                await Task.Delay(TimeSpan.FromMilliseconds(400 * (1 << attempt)), cancel).ConfigureAwait(false);
            }
        }
    }

    async Task<HttpResponseMessage> SendHop(Uri current, Uri origin, bool lan, bool proxy, string headers, string range, Delivery? delivery, bool probe, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, current);
        if (probe) request.Options.Set(Upgrade, true);
        if (Same(origin, current))
            foreach (var header in ParseHeaders(headers))
                if (!request.Headers.TryAddWithoutValidation(header.Key, header.Value)) throw new Fault("badHeader");
        if (delivery != null && !request.Headers.Contains("Cookie") && delivery.Jar(current)?.GetCookieHeader(current) is { Length: > 0 } cookie)
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        if (!request.Headers.Contains("User-Agent")) request.Headers.UserAgent.ParseAdd("AETHER/1.0");
        if (range.Length != 0) request.Headers.Range = System.Net.Http.Headers.RangeHeaderValue.Parse(range);
        var client = Client(lan, proxy);
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
    }

    internal static Uri Secure(Uri target) => new UriBuilder(target) { Scheme = "https", Port = -1 }.Uri;
    public static bool Local(string path) => Path.IsPathFullyQualified(path) && path.Length > 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path.IndexOf(':', 2) < 0 && new DriveInfo(path[..3]).DriveType is DriveType.Fixed or DriveType.Removable;
    public async Task<byte[]> Fetch(string address, Source? s, CancellationToken cancel, int max = 64 * 1024 * 1024, bool local = false, bool github = false, bool artwork = false)
        => (await Document(address, s, cancel, max, local, github, artwork).ConfigureAwait(false)).Data;

    internal async Task<(byte[] Data, Uri? Location)> Document(string address, Source? s, CancellationToken cancel, int max = 64 * 1024 * 1024, bool local = false, bool github = false, bool artwork = false, Func<Uri,bool>? permit = null)
    {
        if (local && Local(address))
        {
            if (new FileInfo(address).Length > max) throw new Fault("tooLarge");
            using var file = File.OpenRead(address);
            return (await Limit(file, max, cancel).ConfigureAwait(false), null);
        }
        var uri = Url(address, s?.AllowLan ?? false);
        var headers = !artwork && s != null && Uri.TryCreate(s.Address, UriKind.Absolute, out var first) && Same(first, uri) ? s.Headers : "";
        using var r = await Send(uri, s?.AllowLan ?? false, headers, cancel, github: github, permit: permit).ConfigureAwait(false);
        if (r.Content.Headers.ContentLength > max) throw new Fault("tooLarge");
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timer.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(cfg.Timeout, 3, 180) * 4));
        return (await Limit(await r.Content.ReadAsStreamAsync(timer.Token).ConfigureAwait(false), max, timer.Token).ConfigureAwait(false), r.RequestMessage!.RequestUri);
    }
    public static async Task<byte[]> Limit(Stream input, int max, CancellationToken ct)
    {
        using var data = new MemoryStream();
        byte[] chunk = new byte[65536];
        int n;
        while ((n = await input.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            if (data.Length + n > max) throw new Fault("tooLarge");
            await data.WriteAsync(chunk.AsMemory(0, n), ct).ConfigureAwait(false);
        }
        return data.ToArray();
    }
    public void Dispose() { lock (clients) { disposed = true; foreach (var c in clients.Values) c.Dispose(); clients.Clear(); } }
}
