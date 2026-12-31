using System.Xml;

using System.IO.Compression;

namespace AETHER;

internal sealed partial class Importer(Library library, Network network, Settings settings)
{
    static readonly Regex Attribute = new(@"([a-zA-Z0-9_-]+)\s*=\s*""([^""]*)""", RegexOptions.NonBacktracking);
    static readonly Regex Episode = new(@"^(.*?)\s*[-. ]*S(\d{1,3})[ ._-]*E(\d{1,4})\b", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
    static int Number(string? s) => int.TryParse(s, out var n) ? n : 0;
    static string GuideIdentity(string id,string title)
    {
#if AETHER_CORE
        return id;
#else
        return id.Length==0?title:id;
#endif
    }
    internal static string Clean(string? value, int n = 350)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        string v = value.Trim();
        if (v.Contains("://", StringComparison.Ordinal) || v.Contains("password=", StringComparison.OrdinalIgnoreCase)) return "";
        return new string(v.Take(n).Where(c => !char.IsControl(c)).ToArray());
    }
    public static List<Item> Parse(Source s, byte[] buffer, out int invalid, out int duplicates, CancellationToken cancel, IProgress<int>? progress = null, Uri? location = null)
    {
        invalid = duplicates = 0;
        var list = new List<Item>();
        var ids = new HashSet<string>();
        var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var title = ""; var group = ""; var headers = "";
        bool remote = Uri.TryCreate(s.Address, UriKind.Absolute, out var root) && root.Scheme is "http" or "https";
        if (remote && location != null) root = Network.Url(location.AbsoluteUri, s.AllowLan);
        using var input = new StreamReader(new MemoryStream(buffer), Encoding.UTF8, true);
        string? text;
        while ((text = input.ReadLine()) != null)
        {
            cancel.ThrowIfCancellationRequested();
            string line = text.Trim();
            if (line.Length == 0) continue;
            if (line.Length > 32768) { invalid++; attrs.Clear(); title = headers = group = ""; continue; }
            if (line.StartsWith("#EXT-X-", StringComparison.OrdinalIgnoreCase))
            {
                if (!remote) throw new Fault("directOnly");
                return [new(Item.Key(s.Id, s.Address), s.Id, Kind.Live, s.Name, Number: 1, Media: new(s.Address))];
            }
            if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
            {
                title = headers = group = ""; attrs.Clear();
                bool quoted = false;
                for (int k = 8; k < line.Length; k++)
                {
                    if (line[k] == '"') quoted = !quoted;
                    if (!quoted && line[k] == ',') { title = Clean(line[(k + 1)..]); line = line[..k]; break; }
                }
                foreach (Match m in Attribute.Matches(line)) attrs[m.Groups[1].Value] = m.Groups[2].Value;
                continue;
            }
            if (line.StartsWith("#EXTGRP:", StringComparison.Ordinal)) { group = Clean(line[8..]); continue; }
            if (line.StartsWith("#EXTVLCOPT:http-user-agent=", StringComparison.Ordinal)) { headers += "User-Agent: " + line[(line.IndexOf('=', StringComparison.Ordinal) + 1)..] + "\n"; continue; }
            if (line.StartsWith("#EXTVLCOPT:http-referrer=", StringComparison.Ordinal)) { headers += "Referer: " + line[25..] + "\n"; continue; }
            if (line.StartsWith('#')) continue;
            string A(string name) => attrs.GetValueOrDefault(name, "");
            try
            {
                var parts = line.Split('|', 2);
                string link = parts[0];
                if (parts.Length == 2) foreach (string pair in parts[1].Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    var p = pair.Split('=', 2);
                    if (p.Length != 2) continue;
                    var name = Uri.UnescapeDataString(p[0]); var value = Uri.UnescapeDataString(p[1]);
                    if (name.Any(char.IsControl) || value.Any(char.IsControl)) throw new Fault("badHeader");
                    headers += name + ": " + value + "\n";
                }
                if (A("http-user-agent").Length != 0) headers += "User-Agent: " + A("http-user-agent") + "\n";
                if (A("http-referrer").Length != 0) headers += "Referer: " + A("http-referrer") + "\n";
                if (remote && !Uri.IsWellFormedUriString(link, UriKind.Absolute) && !link.Contains("://", StringComparison.Ordinal)) link = new Uri(root!, link).AbsoluteUri;
                var url = Network.Url(link, s.AllowLan, true);
                if (url.Scheme is "rtsp" or "rtmp" or "srt") throw new Fault("blocked");
                string key = Item.Key(s.Id, url.AbsoluteUri);
                if (!ids.Add(key)) { duplicates++; continue; }
                if (list.Count >= 250000) throw new Fault("tooLarge");
                Network.ParseHeaders(headers);
                if (title.Length == 0) title = Clean(A("tvg-name"));
                if (title.Length == 0) title = s.Name + " · " + (list.Count + 1);
                if (group.Length == 0) group = Clean(A("group-title"));
                string tvg = Clean(A("tvg-id"));
                var match = Episode.Match(title);
                bool film = A("type") is "movie" or "vod" || url.AbsolutePath.Contains("/movie/", StringComparison.Ordinal) || Regex.IsMatch(url.AbsolutePath, @"\.(mp4|mkv|avi|mov|webm|m4v)$", RegexOptions.IgnoreCase);
                Kind kind = match.Success ? Kind.Episode : film ? Kind.Film : Kind.Live;
                string parent = "";
                Media media = new(link, A("tvg-logo"), A("catchup-source"), headers, A("backdrop"));
                Info info = new(Clean(A("description"), 4000), Clean(A("year")), Clean(A("genre")), Clean(A("rating")), Clean(A("duration")),
                    Number(match.Groups[2].Value), Number(match.Groups[3].Value), Math.Clamp(Number(A("catchup-days")), 0, 365));
                if (kind == Kind.Episode)
                {
                    string show = match.Groups[1].Value.Trim();
                    if (show.Length == 0) show = group.Length == 0 ? s.Name : group;
                    parent = Item.Key(s.Id, "show:" + show);
                    if (ids.Add(parent)) list.Add(new(parent, s.Id, Kind.Series, show, group, Number: list.Count + 1, Details: info, Media: new("", media.Art)));
                }
                int rank = Number(A("tvg-chno"));
                list.Add(new(key, s.Id, kind, title, group, GuideIdentity(tvg,title), rank > 0 ? rank : list.Count + 1, parent, info, media));
                if (list.Count % 500 == 0) progress?.Report(list.Count);
            }
            catch (Exception e) when (e is Fault { Message: not "tooLarge" } or UriFormatException or RegexMatchTimeoutException) { invalid++; }
            finally { attrs.Clear(); title = headers = group = ""; }
        }
        return list;
    }

    static DateTimeOffset? Date(string? str)
    {
        if (string.IsNullOrWhiteSpace(str)) return null;
        string v = str.Replace(" ", "", StringComparison.Ordinal).TrimEnd('Z');
        foreach (var fmt in new[] { "yyyyMMddHHmmss", "yyyyMMddHHmm" })
        {
            var value = v;
            if (v.Length == fmt.Length + 5) value = v.Insert(v.Length - 2, ":");
            if (DateTimeOffset.TryParseExact(value, value.Length == fmt.Length ? fmt : fmt + "zzz", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var stamp)) return stamp;
        }
        return null;
    }

    public static List<Show> Xml(Source s, byte[] buffer, int days, CancellationToken cancel, Dictionary<string, string>? mapping = null, IProgress<int>? progress = null, Action<string,string>? channelName = null)
    {
        using var raw = new MemoryStream(buffer);
        using var zip = buffer is [0x50, 0x4b, ..] ? new ZipArchive(raw, ZipArchiveMode.Read) : null;
        if (zip != null && (zip.Entries.Count > 32 || zip.Entries.Count == 0)) throw new InvalidDataException();
        var entry = zip?.Entries.FirstOrDefault(e => e.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || e.Name.EndsWith(".xmltv", StringComparison.OrdinalIgnoreCase));
        if (zip != null && (entry == null || entry.Length > 256L * 1024 * 1024)) throw new Fault("tooLarge");
        using Stream data = entry != null ? entry.Open() : buffer is [31, 139, ..] ? new GZipStream(raw, CompressionMode.Decompress) : raw;
        using var r = XmlReader.Create(data, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 192L * 1024 * 1024,
            MaxCharactersFromEntities = 2048,
            IgnoreComments = true,
            IgnoreWhitespace = true
        });
        List<Show> list = [];
        long floor = Clock.Now - 86400L * days;
        r.MoveToContent();
        if (r.LocalName != "tv") throw new InvalidDataException();
        while (r.Read())
        {
            cancel.ThrowIfCancellationRequested();
            if (r.Depth > 32) throw new InvalidDataException();
            if (r.NodeType != XmlNodeType.Element || r.Depth != 1 || r.Name is not ("programme" or "channel")) continue;
            if (r.Name == "channel")
            {
                string id = Clean(r.GetAttribute("id"));
                var names = ReadFields(r, cancel);
                if (id.Length != 0 && names.TryGetValue("display-name", out var display))
                {
                    mapping?.TryAdd(display, id);
                    channelName?.Invoke(id,display);
                }
                continue;
            }
            var begin = Date(r.GetAttribute("start"));
            var finish = Date(r.GetAttribute("stop"));
            var channel = Clean(r.GetAttribute("channel"));
            var fields = ReadFields(r, cancel);
            var name = fields.GetValueOrDefault("title", "");
            if (begin == null || finish == null || begin >= finish || name.Length == 0 || channel.Length == 0) continue;
            long a = begin.Value.ToUnixTimeSeconds() + s.Offset * 60L, b = finish.Value.ToUnixTimeSeconds() + s.Offset * 60L;
            if (b < floor || b - a > 172800) continue;
            list.Add(new(s.Id, channel, a, b, name, fields.GetValueOrDefault("desc", ""), fields.GetValueOrDefault("category", "")));
            if (list.Count > 750000) throw new Fault("tooLarge");
            if (list.Count % 1000 == 0) progress?.Report(list.Count);
        }
        return list;
    }

    public async Task Test(Source s, CancellationToken ct)
    {
        Network.ParseHeaders(s.Headers);
        if (s.Type == SourceType.Direct)
        {
            var u = Network.Url(s.Address, s.AllowLan, true);
            if (u.Scheme is not ("http" or "https")) throw new Fault("testUdp");
            using var response = await network.Send(u, s.AllowLan, s.Headers, ct).ConfigureAwait(false);
        }
        else if (s.Type == SourceType.Xtream) await Authenticate(s, ct).ConfigureAwait(false);
        else
        {
            var (data, location) = await network.Document(s.Address, s, ct, local: true).ConfigureAwait(false);
            if (Parse(s, data, out _, out _, ct, location: location).Count == 0) throw new Fault("empty");
        }
    }

    public async Task<Stats> Refresh(Source s, CancellationToken ct, IProgress<int>? progress = null, Action? validated = null)
    {
#if AETHER_CORE
        var operation=Guid.NewGuid();
        try
        {
            var result=await RefreshData(s,ct,progress,validated).ConfigureAwait(false);
            Diagnosis.Note(DiagnosticKind.ImportCompleted,operation:operation);
            return result;
        }
        catch(Exception error) when (!ct.IsCancellationRequested)
        {
            Diagnosis.Note(DiagnosticKind.ImportFailed,error,(int)Diagnosis.Problem(null,error),operation:operation);
            throw;
        }
#else
        return await RefreshData(s,ct,progress,validated).ConfigureAwait(false);
#endif
    }

    async Task<Stats> RefreshData(Source s, CancellationToken ct, IProgress<int>? progress, Action? validated)
    {
#if AETHER_CORE
        using var reservation = ReserveGuide(s.Id);
#endif
        List<Item> items;
        int invalid = 0, duplicates = 0;
        Network.ParseHeaders(s.Headers);
        if (s.Type == SourceType.Direct)
        {
            Network.Url(s.Address, s.AllowLan, true);
            items = [new(Item.Key(s.Id, "direct"), s.Id, Kind.Live, s.Name, Epg: s.Name, Number: 1, Media: new(s.Address))];
        }
        else if (s.Type == SourceType.Xtream)
        {
            var account = await Account.Read(network, s, ct).ConfigureAwait(false);
            validated?.Invoke(); s = s with { ArchiveZone = account.Zone };
            items = await Xtream(s, ct, progress, account).ConfigureAwait(false);
        }
        else
        {
            var (data, location) = await network.Document(s.Address, s, ct, local: true).ConfigureAwait(false);
            if (data.Length == 0) throw new Fault("empty");
            validated?.Invoke();
            items = Parse(s, data, out invalid, out duplicates, ct, progress, location);
#if AETHER_CORE
            s = s with { GuideHints = PlaylistGuide(s, data, location, ct) };
#endif
        }
        if (items.Count == 0) throw new Fault("empty");
#if AETHER_CORE
        return await ImportWithGuide(s, items, invalid, duplicates, ct, progress).ConfigureAwait(false);
#else
        var guides = (s.ListingsEnabled ? s.Guides : "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        if (guides.Count > 16) throw new Fault("tooLarge");
        List<Show> shows = [];
        var mapping = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in guides)
        {
            var data = await network.Fetch(path, s, ct, 80 * 1024 * 1024, true).ConfigureAwait(false);
            var listings = Xml(s, data, settings.Retention, ct, mapping, progress);
            if (listings.Count == 0) throw new Fault("guideEmpty");
            shows.AddRange(listings);
            if (shows.Count > 750000) throw new Fault("tooLarge");
        }
        for (int k = 0; k < items.Count; k++)
        {
            var i = items[k];
            if ((i.Epg == i.Title || i.Epg.Length == 0) && mapping.TryGetValue(i.Title, out var id)) items[k] = i with { Epg = id };
        }
        progress?.Report(-1);
        library.Merge(s with { Updated = Clock.Now }, items, shows, ct);
        return new(items.Count, duplicates, invalid, shows.Count);
#endif
    }
}
