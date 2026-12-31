using AETHER;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;

internal static partial class Checks
{
    // Test-only PKI. Nothing is imported into a Windows certificate store.
    sealed class Site : IAsyncDisposable
    {
        readonly TcpListener server = new(IPAddress.Loopback, 0);
        readonly CancellationTokenSource stop = new();
        readonly Task run;
        internal readonly string Base;
        internal Func<string, bool, (string? Redirect, string Body)> Respond = (_, _) => (null, "ok");
        internal Site(X509Certificate2? leaf = null, bool localName = false)
        {
            server.Start();
            Base = (leaf == null ? "http://" : "https://") + (localName ? "localhost" : IPAddress.Loopback.ToString()) + ":" + ((IPEndPoint)server.LocalEndpoint).Port;
            run = Serve(leaf, stop.Token);
        }
        async Task Serve(X509Certificate2? leaf, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var socket = await server.AcceptTcpClientAsync(token);
                    using var network = socket.GetStream();
                    using var tls = leaf == null ? null : new SslStream(network);
                    if (tls != null) await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = leaf }, token);
                    Stream stream = tls ?? (Stream)network;
                    using var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, true);
                    if (await reader.ReadLineAsync(token) is not { } line) continue;
                    bool credentials = false;
                    while (await reader.ReadLineAsync(token) is { Length: > 0 } h)
                        credentials |= h.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase) || h.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase) || h.StartsWith("X-Private:", StringComparison.OrdinalIgnoreCase);
                    var reply = Respond(line.Split(' ')[1], credentials);
                    string prefix = reply.Redirect == null ? "200 OK" : "302 Found\r\nLocation: " + reply.Redirect;
                    string payload = $"HTTP/1.1 {prefix}\r\nConnection: close\r\nSet-Cookie: local=test; Path=/\r\nContent-Length: {Encoding.ASCII.GetByteCount(reply.Body)}\r\n\r\n{reply.Body}";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(payload), token);
                }
                catch (Exception ex) when (token.IsCancellationRequested && ex is OperationCanceledException or SocketException or ObjectDisposedException) { return; }
                catch (Exception ex) when (ex is IOException or AuthenticationException) { Console.WriteLine($"TLS fixture ended {ex.GetType().Name} {ex.InnerException?.HResult:X8}"); }
            }
        }
        public async ValueTask DisposeAsync()
        {
            stop.Cancel(); server.Stop();
            try { await run; } finally { stop.Dispose(); }
        }
    }

    sealed class TestTicks : TimeProvider
    {
        long now;
        public override long GetTimestamp() => now;
        internal void Advance() => now += TimestampFrequency * 6;
    }
    internal static async Task TransportRegression()
    {
        var now = DateTimeOffset.UtcNow;
        using var caKey = RSA.Create(2048);
        var ca = new CertificateRequest("CN=AETHER ephemeral test CA", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        ca.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var cert = ca.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
        using var leafKey = RSA.Create(2048);
        var request = new CertificateRequest("CN=fixture.invalid", leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder(); san.AddIpAddress(IPAddress.Loopback); san.AddDnsName("fixture.invalid"); request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
        using var signed = request.Create(cert, now.AddMinutes(-2), now.AddMinutes(40), RandomNumberGenerator.GetBytes(16));
        // Schannel needs a usable provider key for its TLS server context.
        using var transient = signed.CopyWithPrivateKey(leafKey);
        byte[] temporary = transient.Export(X509ContentType.Pkcs12);
        X509Certificate2 LoadLeaf()
        {
            try { return X509CertificateLoader.LoadPkcs12(temporary, null, X509KeyStorageFlags.DefaultKeySet); }
            finally { CryptographicOperations.ZeroMemory(temporary); }
        }
        using var leaf = LoadLeaf();
        await using var secure = new Site(leaf);
        await using var first = new Site();
        await using var second = new Site(localName: true);
        int sequence = 0, secrets = 0, segmentCount = 0;
        secure.Respond = (path, credentials) => path switch
        {
            "/origin" when credentials => (null, "authenticated"),
            "/move" when credentials => ((Interlocked.Increment(ref sequence) == 1 ? first : second).Base + "/edge", ""),
            "/playlist.m3u8" when credentials => (null, "#EXTM3U\n#EXTINF:2,\n" + first.Base + "/a.ts\n#EXTINF:2,\n" + second.Base + "/b.ts\n#EXT-X-ENDLIST\n"),
            _ => (null, "none")
        };
        (string?, string) Edge(string name, string path, bool credentials)
        {
            if (credentials) Interlocked.Increment(ref secrets);
            if (path.EndsWith(".ts", StringComparison.Ordinal)) Interlocked.Increment(ref segmentCount);
            return path switch
            {
                "/loop" => ("/loop", ""),
                "/local" => ("file:///invalid", ""),
                "/up" => (secure.Base + "/hello", ""),
                "/bounce" => (second.Base + "/edge", ""),
                _ => (null, name)
            };
        }
        first.Respond = (path, h) => Edge("first", path, h);
        second.Respond = (path, h) => Edge("second", path, h);
        var cfg = new Settings { Attempts = 0, Timeout = 10, Proxy = false };
        using var web = new Network(cfg, cert);
        const string headers = "Authorization: Basic Zml4dHVyZQ==\nCookie: demo=source\nX-Private: only-origin";
        async Task<string> Read(string url, string fields = "")
        {
            using var r = await web.Send(new Uri(url), true, fields, default, delivery: new Delivery());
            return await r.Content.ReadAsStringAsync();
        }
        async Task Failure(Func<Task> action, string fault, string label)
        {
            try { await action(); throw new Exception("Expected rejection: " + label); }
            catch (Fault x) when (x.Message == fault) { Assert(true, label); }
        }
        Assert(await Read(first.Base + "/start") == "first", "direct HTTP without prompt");
        Assert(await Read(secure.Base + "/origin", headers) == "authenticated", "authenticated HTTPS through validated local chain");
        Assert(await Read(first.Base + "/up") == "none", "HTTP to HTTPS redirect");
        Assert(await Read(secure.Base + "/move", headers) == "first" && await Read(secure.Base + "/move", headers) == "second", "HTTPS to HTTP with changing delivery origin");
        Assert(await Read(first.Base + "/bounce", headers) == "second" && secrets == 1, "headers and cookies restricted to exact origin");
        await Failure(() => Read(first.Base + "/loop"), "redirectLoop", "stop circular redirects");
        await Failure(() => Read(first.Base + "/local"), "urlError", "reject file redirect");
        await Failure(() => Read(secure.Base.Replace(IPAddress.Loopback.ToString(), "localhost", StringComparison.Ordinal) + "/origin"), "tlsFail", "reject wrong TLS host");
        using var normal = new Network(cfg);
        await Failure(() => normal.Send(new Uri(secure.Base), true, "", default), "tlsFail", "system does not trust private test root");
        await Failure(() => normal.Send(new Uri(first.Base), false, "", default), "blocked", "no implicit LAN access");
        await Failure(() => normal.Send(new Uri("http://github.com/x/y"), false, "", default, github: true), "origin", "update transport always requires HTTPS");
        var source = new Source { Address = secure.Base + "/playlist.m3u8", Type = SourceType.Direct, AllowLan = true, Headers = headers };
        using var relay = new Relay(web, source, new Media(source.Address));
        using var browser = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(14) };
        var body = await browser.GetStringAsync(relay.Address);
        var items = body.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(x => !x.StartsWith('#')).ToList();
        Assert(items.Count == 2 && items.All(x => Network.Same(new Uri(x), new Uri(relay.Address))), "HLS maps both origins to local relay");
        var segments = await Task.WhenAll(items.Select(x => browser.GetStringAsync(x)));
        Assert(segments.SequenceEqual(new[] { "first", "second" }) && segmentCount == 2 && secrets == 1, "HLS reads two hosts without header or cookie transfer");
        Assert(!relay.Transport.Trace.ToString().Contains("only-origin", StringComparison.Ordinal), "trace excludes credentials");

        await using var catalog = new Site();
        int reads = 0, accounts = 0;
        bool full = false;
        catalog.Respond = (path, secret) =>
        {
            if (path.StartsWith("/player_api.php", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref accounts);
                return (null, "{\"user_info\":{\"auth\":1,\"max_connections\":1,\"active_cons\":" + (full ? "1" : "0") + "}}");
            }
            Interlocked.Increment(ref reads);
            if (secret) Interlocked.Increment(ref secrets);
            return (null, "#EXTM3U\n#EXTINF:-1,One\n../live/a.ts\n#EXTINF:-1,Two\nfilms/movie.mp4\n#EXTINF:-1,Three S01E02\n/series/e.mp4\n");
        };
        secure.Respond = (_, _) => (catalog.Base + "/cdn/lists/index.m3u", "");
        var feed = source with { Address = secure.Base + "/input" };
        using var reserved = new Socket(SocketType.Stream, ProtocolType.Tcp);
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        using var refused = new Network(cfg, cert, ((IPEndPoint)reserved.LocalEndPoint!).Port);
        var doc = await refused.Document(feed.Address, feed, default);
        var parsed = Importer.Parse(feed, doc.Data, out _, out _, default, location: doc.Location);
        Assert(parsed.Any(i => i.Kind == Kind.Live && i.Media?.Url == catalog.Base + "/cdn/live/a.ts") &&
            parsed.Any(i => i.Kind == Kind.Film && i.Media?.Url == catalog.Base + "/cdn/lists/films/movie.mp4") &&
            parsed.Any(i => i.Kind == Kind.Episode && i.Media?.Url == catalog.Base + "/series/e.mp4") && reads == 1 && secrets == 1,
            "refused upgrade uses final M3U base for live, movie and episode without forwarding private headers");
        using var slow = new Network(cfg, cert, 443, ct => Task.Delay(Timeout.Infinite, ct));
        using (var response = await slow.Send(new Uri(feed.Address), true, headers, default))
            Assert(response.RequestMessage!.RequestUri == doc.Location && reads == 2, "TCP deadline resumes original HTTP destination");
        using (var cancel = new CancellationTokenSource(150))
        {
            try { using var unexpected = await slow.Send(new Uri(feed.Address), true, headers, cancel.Token); throw new Exception("cancel ignored"); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { Assert(reads == 2, "cancellation cannot downgrade"); }
        }
        using var untrustedKey = RSA.Create(2048);
        var otherRoot = new CertificateRequest("CN=other ephemeral CA", untrustedKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var other = otherRoot.CreateSelfSigned(now.AddMinutes(-1), now.AddMinutes(10));
        using var mismatch = new Network(cfg, other, new Uri(secure.Base).Port);
        await Failure(() => mismatch.Send(new Uri(catalog.Base + "/edge"), true, "", default, secureParent: true), "tlsFail", "invalid certificate on upgrade stops before HTTP");
        Assert(reads == 2, "no HTTP request after TLS failure");

        var accountSource = new Source { Address = catalog.Base, Type = SourceType.Xtream, AllowLan = true };
        var ticks = new TestTicks();
        var ticket = new AccountTicket(accountSource, clock: ticks);
        await ticket.Resolve(web, accountSource, default);
        await ticket.Resolve(web, accountSource, default);
        Assert(accounts == 1, "same reserved source reuses a positive account for a short switch");
        await Failure(() => ticket.Resolve(web, accountSource with { Address = first.Base }, default), "unavailable", "source change invalidates ticket eligibility");
        await Failure(() => new AccountTicket(accountSource, () => 2).Resolve(web, accountSource, default), "limit", "local slot rank enforces provider maximum");
        full = true;
        await Failure(() => new AccountTicket(accountSource).Resolve(web, accountSource, default), "limit", "another slot always checks active connections");
        ticks.Advance();
        await Failure(() => ticket.Resolve(web, accountSource, default), "limit", "expired cache refreshes provider capacity");
        full = false;
        await ticket.Resolve(web, accountSource, default);
        ticket.Invalidate();
        await ticket.Resolve(web, accountSource, default);
        Assert(accounts == 6, "denials and invalidated grants are never reused");
    }
}
