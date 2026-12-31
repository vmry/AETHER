namespace AETHER;

internal sealed partial class Importer
{
    static JsonElement Prop(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) ? v : default;
    static string V(JsonElement e, string k)
    {
        var v = Prop(e, k);
        return v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().FirstOrDefault().ToString() : v.ToString();
    }
    static string Ext(string ext) => Regex.IsMatch(ext, "^[A-Za-z0-9]{2,6}$") ? ext : "mp4";
    static Info Meta(JsonElement e, int season = 0, int number = 0) => new(
        Clean(V(e, "plot").Length == 0 ? V(e, "description") : V(e, "plot"), 4000), Clean(V(e, "year") + V(e, "releaseDate") + V(e, "releasedate"), 4),
        Clean(V(e, "genre")), Clean(V(e, "rating")), Clean(V(e, "duration")), season, number,
        Math.Clamp(Number(V(e, "tv_archive_duration")), 0, 365));

    async Task<JsonDocument> Api(Source s, string action, CancellationToken cancel)
        => JsonDocument.Parse(await network.Fetch(s.Api + (action.Length == 0 ? "" : "&action=" + action), s, cancel).ConfigureAwait(false), new JsonDocumentOptions { MaxDepth = 32 });
    async Task Authenticate(Source s, CancellationToken cancel)
    {
        await Account.Read(network, s, cancel).ConfigureAwait(false);
    }
    internal async Task<List<Item>> Xtream(Source s, CancellationToken ct, IProgress<int>? progress, Account? verified = null)
    {
        var account = verified ?? await Account.Read(network, s, ct).ConfigureAwait(false);
        List<Item> result = [];
        var keys = new HashSet<string>();
        foreach (var (kind, category, action, path) in new[] { (Kind.Live, "live", "live_streams", "live"), (Kind.Film, "vod", "vod_streams", "movie"), (Kind.Series, "series", "series", "series") })
        {
            Dictionary<string, string> groups = [];
            using var cats = await Api(s, "get_" + category + "_categories", ct).ConfigureAwait(false);
            if (cats.RootElement.ValueKind == JsonValueKind.Array)
                foreach (var c in cats.RootElement.EnumerateArray()) groups[V(c, "category_id")] = Clean(V(c, "category_name"));
            using var streams = await Api(s, "get_" + action, ct).ConfigureAwait(false);
            // An error object is not a successful empty category. A partial response
            // must never replace a previously complete catalog.
            if (streams.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidDataException();
            foreach (var e in streams.RootElement.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                string id = V(e, kind == Kind.Series ? "series_id" : "stream_id"), title = Clean(V(e, "name"));
                if (!long.TryParse(id, out _) || title.Length == 0 || !keys.Add(path + id)) continue;
                string group = groups.GetValueOrDefault(V(e, "category_id"), "");
                string ext = kind == Kind.Live ? (account.Hls && (!account.Ts || s.LiveFormat == 2) ? "m3u8" : "ts") : Ext(V(e, "container_extension"));
                string address = kind == Kind.Series ? id : s.Address.TrimEnd('/') + "/" + path + "/" + s.Base + "/" + id + "." + ext;
                var meta = Meta(e);
                var art = V(e, kind == Kind.Series ? "cover" : "stream_icon");
                string epg = Clean(V(e, "epg_channel_id"));
                string replay = kind == Kind.Live && meta.Days > 0 && V(e, "tv_archive") != "0" ? id : "";
                long added = long.TryParse(V(e, "added"), out var a) && a > 0 && a < 253402300800 ? a : Clock.Now;
                result.Add(new(Item.Key(s.Id, path + id), s.Id, kind, title, group, GuideIdentity(epg,title), result.Count + 1, "", meta,
                    new(address, art, replay, "", V(e, "backdrop_path")), Added: added));
                if (result.Count % 500 == 0) progress?.Report(result.Count);
                if (result.Count > 250000) throw new Fault("tooLarge");
            }
        }
        return result;
    }

    public async Task<(Info Info, Media Media)> Film(Source s, Item item, CancellationToken ct)
    {
        var m = library.Resolve(item.Id);
        if (s.Type != SourceType.Xtream) return (item.Details ?? new(), m);
        var id = Path.GetFileNameWithoutExtension(new Uri(m.Url).AbsolutePath);
        using var doc = await Api(s, "get_vod_info&vod_id=" + Uri.EscapeDataString(id), ct).ConfigureAwait(false);
        var row = Prop(doc.RootElement, "info");
        if (row.ValueKind != JsonValueKind.Object) return (item.Details ?? new(), m);
        var backdrop = V(row, "backdrop_path");
        return (Meta(row), m with { Backdrop = backdrop.Length == 0 ? m.Backdrop : backdrop });
    }

    public async Task Episodes(Source s, Item parent, CancellationToken ct)
    {
        var result = await FetchEpisodes(s, parent, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        // A delayed response must not re-enable or overwrite an edited source.
        if (library.Sources().FirstOrDefault(source => source.Id == s.Id) != s) throw new Fault("unavailable");
        library.Merge(s, result, null, ct, parent.Id);
    }

    internal async Task<List<Item>> FetchEpisodes(Source s, Item parent, CancellationToken ct)
    {
        var media = parent.Media ?? library.Resolve(parent.Id);
        using var doc = await Api(s, "get_series_info&series_id=" + Uri.EscapeDataString(media.Url), ct).ConfigureAwait(false);
        var seasons = Prop(doc.RootElement, "episodes");
        List<Item> result = [];
        void Read(JsonElement episodes, int season)
        {
            if (episodes.ValueKind != JsonValueKind.Array) return;
            foreach (var e in episodes.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                string id = V(e, "id");
                if (!long.TryParse(id, out _)) continue;
                int n = Number(V(e, "episode_num"));
                int which = Number(V(e, "season"));
                if (which == 0) which = season;
                var info = Prop(e, "info");
                string title = Clean(V(e, "title"));
                string url = s.Address.TrimEnd('/') + "/series/" + s.Base + "/" + id + "." + Ext(V(e, "container_extension"));
                result.Add(new(Item.Key(s.Id, "episode" + id), s.Id, Kind.Episode,
                    parent.Title + " · " + $"S{which:D2}E{n:D2} " + title, parent.Category, "", n, parent.Id, Meta(info, which, n), new(url, V(info, "movie_image"))));
            }
        }
        if (seasons.ValueKind == JsonValueKind.Object) foreach (var entry in seasons.EnumerateObject()) Read(entry.Value, Number(entry.Name));
        if (seasons.ValueKind == JsonValueKind.Array) { int season = 0; foreach (var e in seasons.EnumerateArray()) Read(e, season++); }
        return result;
    }

    public static string? Replay(Source s, Media m, Show show, int days)
    {
        if (show.Start >= Clock.Now || m.Replay.Length == 0 || (days > 0 && Clock.Now - show.Start > days * 86400L)) return null;
        var start = show.Start - s.Offset * 60L;
        var duration = Math.Max(1, Math.Min(Clock.Now, show.End) - show.Start);
        if (s.Type == SourceType.Xtream)
        {
            DateTime stamp = Clock.Local(start);
            if (s.ArchiveZone.Length != 0 && TimeZoneInfo.TryFindSystemTimeZoneById(s.ArchiveZone, out var zone))
                stamp = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(start), zone).DateTime;
            return s.Address.TrimEnd('/') + "/timeshift/" + s.Base + "/" + ((duration + 59) / 60) + "/" + stamp.ToString("yyyy-MM-dd:HH-mm", CultureInfo.InvariantCulture) + "/" + m.Replay + ".ts";
        }
        string pattern = m.Replay.Replace("$" + "{", "{", StringComparison.Ordinal).Replace("{utc}", start.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("{start}", start.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{duration}", duration.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("{end}", (start + duration).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{lutc}", Clock.Now.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("{offset}", (Clock.Now - start).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        if (pattern.Contains('{', StringComparison.Ordinal)) return null;
        if (pattern.StartsWith('&') || pattern.StartsWith('?')) return m.Url + pattern;
        return Uri.TryCreate(new Uri(m.Url), pattern, out var address) ? address.AbsoluteUri : null;
    }
}
