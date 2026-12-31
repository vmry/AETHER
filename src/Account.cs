namespace AETHER;

internal sealed record Account(int Max, int Active, long Expires, bool Ts, bool Hls, bool Known, string Zone)
{
    internal static async Task<Account> Read(Network network, Source s, CancellationToken cancel)
    {
        using var root = JsonDocument.Parse(await network.Fetch(s.Api, s, cancel, 2 * 1024 * 1024).ConfigureAwait(false));
        if (!root.RootElement.TryGetProperty("user_info", out var u)) throw new Fault("auth");
        string V(string name) => u.TryGetProperty(name, out var v) ? v.ToString() : "";
        int N(string name) => int.TryParse(V(name), out var n) ? Math.Max(0, n) : 0;
        if (V("auth") is not ("1" or "True" or "true")) throw new Fault("auth");
        long expiry = long.TryParse(V("exp_date"), out var end) ? end : 0;
        if (expiry > 100000000000) expiry /= 1000;
        if (V("status").ToUpperInvariant() is "EXPIRED" || expiry > 0 && expiry <= Clock.Now) throw new Fault("accountExpired");
        if (V("status").ToUpperInvariant() is "DISABLED" or "BANNED" or "SUSPENDED") throw new Fault("accountDisabled");
        var formats = Regex.Split(V("allowed_output_formats").ToUpperInvariant(), "[^A-Z0-9]+").Where(x => x.Length != 0).ToArray();
        string zone = root.RootElement.TryGetProperty("server_info", out var info) && info.ValueKind == JsonValueKind.Object && info.TryGetProperty("timezone", out var tz) ? tz.ToString() : "";
        return new(N("max_connections"), N("active_cons"), expiry, formats.Any(v => v is "TS" or "MPEGTS"), formats.Any(v => v is "HLS" or "M3U8"), formats.Length > 0, zone);
    }
    internal Uri Choose(Source source, Uri original, bool alternate)
    {
        if (!original.AbsolutePath.StartsWith(new Uri(source.Address.TrimEnd('/') + "/live/").AbsolutePath, StringComparison.Ordinal) ||
            !Network.Same(original, new Uri(source.Address)) || !Regex.IsMatch(original.AbsolutePath, @"/[0-9]+\.(ts|m3u8)$")) return original;
        if (Known && !Hls && !Ts) throw new Fault("unsupported");
        bool hls = Known ? Hls && (!Ts || source.LiveFormat == 2) : source.LiveFormat == 2;
        if (alternate && Ts && Hls) hls = !hls;
        return new UriBuilder(original) { Path = Path.ChangeExtension(original.AbsolutePath, hls ? ".m3u8" : ".ts") }.Uri;
    }
}

// One ticket per reserved playback slot. Only replacements within that slot
// may reuse a successful admission. A second tile always asks the provider.
internal sealed class AccountTicket(Source owner, Func<int>? position = null, TimeProvider? clock = null)
{
    readonly TimeProvider time = clock ?? TimeProvider.System;
    readonly System.Threading.Lock gate = new();
    Account? approved;
    long checkedAt, epoch;

    internal void Invalidate() { lock (gate) { approved = null; epoch++; } }
    internal async Task<Account> Resolve(Network web, Source source, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (owner != source) throw new Fault("unavailable");
        long snapshot;
        lock (gate)
        {
            if (approved is { } hit && time.GetElapsedTime(checkedAt) < TimeSpan.FromSeconds(5) &&
                (hit.Expires == 0 || hit.Expires > Clock.Now)) return hit;
            approved = null;
            snapshot = ++epoch;
        }
        var result = await Account.Read(web, source, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (result.Max > 0 && (result.Active >= result.Max || (position?.Invoke() ?? 1) > result.Max)) throw new Fault("limit");
        lock (gate)
        {
            if (epoch == snapshot && !ct.IsCancellationRequested)
            {
                approved = result;
                checkedAt = time.GetTimestamp();
            }
        }
        return result;
    }
}
