using Microsoft.Data.Sqlite;

namespace AETHER;

internal sealed partial class Library
{
    const string Fields = """
        i.id,src,kind,coalesce(alias,title),coalesce(folder,cat),coalesce(mapping,epg),coalesce(rank,num),
        parent,info,fav,hidden,pos,len,seen,last,added
        """;
    const string Visible = " FROM items i JOIN sources s ON s.id=i.src WHERE s.enabled=1 AND active=1 ";
    static Item Row(SqliteDataReader r) => new(r.GetString(0), r.GetString(1), (Kind)r.GetInt32(2), r.GetString(3),
        r.GetString(4), r.GetString(5), r.GetInt32(6), r.GetString(7), JsonSerializer.Deserialize<Info>(r.GetString(8)), null,
        r.GetString(9), r.GetBoolean(10), r.GetDouble(11), r.GetDouble(12), r.GetBoolean(13), r.GetInt64(14), r.GetInt64(15));
    public Item? Find(string id)
    { using var db = Open(); return db.Read("SELECT " + Fields + Visible + " AND i.id=@p0", Row, id).FirstOrDefault(); }
    // Clear just this bookmark. Keep recency, favourites, overrides and watched state.
    public void RemoveBookmark(string id)
    {
        using var db = Open();
        db.Run("UPDATE items SET pos=0 WHERE id=@p0 AND kind IN (1,3) AND pos>0 AND seen=0", id);
    }
    public Media Resolve(string id)
    {
        using var db = Open();
        return db.One("SELECT data FROM items WHERE id=@p0", id) is byte[] b ? Reveal<Media>(b, "url" + id) : throw new Fault("unavailable");
    }
    public int Count(string source)
    { using var db = Open(); return Convert.ToInt32(db.One("SELECT count(*) FROM items WHERE src=@p0 AND active=1", source), CultureInfo.InvariantCulture); }
    public IEnumerable<string> Categories(bool stars = false)
    {
        using var db = Open();
        var rows = db.Read("SELECT DISTINCT " + (stars ? "fav" : "coalesce(folder,cat)") + Visible + " AND hidden=0 ORDER BY 1 COLLATE NOCASE", r => r.GetString(0));
        return rows.Where(x => x.Length != 0).SelectMany(x => stars ? x.Split('|') : [x]).Distinct();
    }
    public List<string> Channels(string src)
    { using var db = Open(); return db.Read("SELECT DISTINCT channel FROM guide WHERE src=@p0 ORDER BY channel", r => r.GetString(0), src); }
    public List<int> Seasons(string parent)
    { using var db = Open(); return db.Read("SELECT DISTINCT season FROM items WHERE parent=@p0 AND active=1 ORDER BY season", r => r.GetInt32(0), parent); }
    public Item? Step(Item i, bool forward, Query? categories = null)
    {
        using var db = Open();
        bool episode = i.Kind == Kind.Episode;
        // Only the direction and fixed sort expressions are selected here.
        // Channel and season values are always bound as parameters.
        var cmp = forward ? ">" : "<";
        var sort = forward ? " ASC" : " DESC";
        var key = episode ? "season,episode" : "coalesce(rank,num)";
        var scope = episode ? " AND kind=3 AND parent=@p0" : " AND kind=0";
        if (!episode) scope += SectionConstraint(categories);
        object[] args = [i.Parent, i.Id, JsonSerializer.Serialize(categories?.Include), JsonSerializer.Serialize(categories?.Exclude)];
        var tuple = "(" + key + ",i.rowid)";
        var order = " ORDER BY " + (episode ? "season" + sort + ",episode" : key) + sort + ",i.rowid" + sort + " LIMIT 1";
        var sql = "SELECT " + Fields + Visible + " AND hidden=0" + scope;
        var hit = db.Read(sql + " AND " + tuple + cmp + "(SELECT " + key + ",rowid FROM items WHERE id=@p1)" + order, Row, args);
        return hit.FirstOrDefault() ?? db.Read(sql + order, Row, args).FirstOrDefault();
    }
    public Item? Preceding(Item i)
    {
        using var db = Open();
        return db.Read("SELECT " + Fields + Visible + " AND parent=@p0 AND hidden=0 AND (season,episode)<(@p1,@p2) ORDER BY season DESC,episode DESC LIMIT 1", Row, i.Parent, i.Details?.Season, i.Details?.Episode).FirstOrDefault();
    }
    public Item? Following(Item i)
    {
        using var db = Open();
        return db.Read("SELECT " + Fields + Visible + " AND parent=@p0 AND hidden=0 AND (season,episode)>(@p1,@p2) ORDER BY season,episode LIMIT 1", Row, i.Parent, i.Details?.Season, i.Details?.Episode).FirstOrDefault();
    }
    public static bool Near(string text, string token)
    {
        if (token.Length < 3 || token.Length > 60 || Math.Abs(text.Length - token.Length) > 1) return false;
        int a = 0, b = 0, d = 0;
        while (a < text.Length && b < token.Length)
        {
            if (text[a] == token[b]) { a++; b++; continue; }
            if (++d > 1) return false;
            if (text.Length >= token.Length) a++;
            if (text.Length <= token.Length) b++;
        }
        return d + text.Length - a + token.Length - b <= 1;
    }

    public List<Item> Browse(Query q, bool lookAhead = false, CancellationToken cancel = default) =>
        BrowseCore(q, lookAhead, cancel, null);

    // Reuse the same predicates, tie breaker and fuzzy fallback across pages.
    // Only IDs are read when moving through a station order.
    internal List<string> StationOrder(Query query, CancellationToken token)
    {
        List<string> ids = [];
        BrowseCore(query with { Page = 0, Limit = int.MaxValue }, false, token, ids);
        return ids;
    }
    // Finder pages use persistent identifiers even when an import rewrites
    // rowids. Apply favourites before LIMIT so sparse pages never disappear.
    internal List<Item> FinderPage(Query query, bool starred, CancellationToken token) =>
        BrowseCore(query, true, token, null, finder: true, starred: starred);
    List<Item> BrowseCore(Query q, bool lookAhead, CancellationToken cancel, List<string>? ids,
        bool finder = false, bool starred = false)
    {
        using var db = Open();
        string where = q.View switch
        {
            "live" or "guide" => "kind=0",
            "films" => "kind=1",
            "series" => "kind=2",
            "episodes" => "kind=3",
            "favorites" => "fav<>''",
            "history" => "last>0 AND kind<>2",
            "recent" => "last>0 AND kind=0",
            "started" => "last>0 AND kind=2",
            "resume" => "pos>0 AND seen=0 AND kind IN(1,3)",
            "new" => "kind IN(1,2)",
            "hidden" => "hidden=1",
            _ => "1"
        };
        if (q.View != "hidden") where += " AND hidden=0";
        if (starred) where += " AND fav<>''";
        if (q.Category.Length != 0) where += " AND coalesce(folder,cat)=@p0";
        if (q.Favorite.Length != 0) where += " AND instr('|'||fav||'|','|'||@p1||'|')>0";
        if (q.Parent.Length != 0) where += " AND parent=@p2";
        if (q.Provider.Length != 0) where += " AND src=@p3";
        if (q.Season != 0) where += " AND season=@p4";
        // Use the existing sections index for a single source/category pair.
        // Fall back to the JSON set operation for multi-selection and exclusions.
        string[] single = q.Include is [var selection] ? selection.Split('\u001f', 2) : [];
        bool direct = single.Length == 2 && q.View is "live" or "guide" or "films" or "series";
        if (direct) where += " AND src=@p10 AND coalesce(folder,cat)=@p11";
        where += SectionConstraint(direct ? q with { Include = null } : q, "@p8", "@p9");
        string sort = q.Sort switch
        {
            1 => "coalesce(alias,title) COLLATE NOCASE",
            2 => "added DESC",
            3 => "last DESC",
            _ when q.View is "recent" or "history" or "started" or "resume" => "last DESC",
            _ when q.View == "new" => "added DESC",
            _ when q.View == "episodes" => "season,episode",
            _ => "coalesce(rank,num)"
        };
        sort += finder ? ",i.id" : ",i.rowid";
        object[] args = [q.Category, q.Favorite, q.Parent, q.Provider, q.Season, q.Limit + (lookAhead ? 1 : 0), q.Page * q.Limit, q.Text.Trim().ToUpperInvariant(), JsonSerializer.Serialize(q.Include), JsonSerializer.Serialize(q.Exclude)];
        if (direct) args = [.. args, single[0], single[1]];
        var test = (string)args[7];
        if (test.StartsWith("STAFFEL ", StringComparison.Ordinal) || test.StartsWith("SEASON ", StringComparison.Ordinal))
        {
            if (int.TryParse(test.Split(' ')[^1], out var part)) args[7] = test = "S" + part.ToString("D2", CultureInfo.InvariantCulture);
        }
        List<Item> Fetch(string filter)
        {
            cancel.ThrowIfCancellationRequested();
            // An unrestricted substring lookup must scan the catalog. Keep it sequential.
            string from = direct ? " FROM items i INDEXED BY sections JOIN sources s ON s.id=i.src WHERE s.enabled=1 AND active=1 " :
                q.View == "all" && test.Length != 0 && q.Provider.Length == 0 && q.Parent.Length == 0 ?
                " FROM items i NOT INDEXED JOIN sources s ON s.id=i.src WHERE s.enabled=1 AND active=1 " : Visible;
            using var cmd = db.Cmd("SELECT " + (ids == null ? Fields : "i.id") + from + " AND " + where + filter + " ORDER BY " + sort + " LIMIT @p5 OFFSET @p6", args);
            // Cancel an expensive ORDER BY or catalogue scan even while no
            // rows are ready. The dedicated connection stays open until the
            // registration is disposed, before it can return to the pool.
            using var reg = finder
                ? cancel.Register(() => SQLitePCL.raw.sqlite3_interrupt(db.Handle!))
                : cancel.Register(cmd.Cancel);
            cancel.ThrowIfCancellationRequested();
            using var r = cmd.ExecuteReader();
            List<Item> rows = [];
            while (r.Read()) { cancel.ThrowIfCancellationRequested(); if (ids == null) rows.Add(Row(r)); else ids.Add(r.GetString(0)); }
            return rows;
        }
        if (test.Length == 0) return Fetch("");
        var hits = Fetch(" AND (instr(search,@p7)>0 OR (alias IS NOT NULL AND instr(upper(alias),@p7)>0) OR (folder IS NOT NULL AND instr(upper(folder),@p7)>0))");
        if (hits.Count != 0 || ids?.Count > 0 || test.Length is < 3 or > 60) return hits;
        if (q.Page > 0)
        {
            // Fuzzy results must not follow the last page of exact matches.
            args[5] = 1; args[6] = 0;
            var exact = Fetch(" AND (instr(search,@p7)>0 OR (alias IS NOT NULL AND instr(upper(alias),@p7)>0) OR (folder IS NOT NULL AND instr(upper(folder),@p7)>0))");
            if (exact.Count > 0) return hits;
            args[5] = q.Limit + (lookAhead ? 1 : 0); args[6] = q.Page * q.Limit;
        }
        db.CreateFunction("fuzzy", (string s) => s.Split(' ').Any(w => Near(w, test)));
        return Fetch(" AND fuzzy(search)");
    }

    public List<Show> Shows(string src, string channel, long start, long end)
    {
        using var db = Open();
        return db.Read("SELECT * FROM guide WHERE src=@p0 AND channel=@p1 AND start BETWEEN @p2 AND @p3 AND end>@p4 ORDER BY start", ReadShow, src, channel, start - 172800, end - 1, start);
    }
    // A single prepared statement serves all visible channels. Do not fetch a day of
    // programmes for a two-line now/next preview.
    internal Dictionary<string, List<Show>> SchedulePage(List<Item> stations, long start, long end, int limit, CancellationToken token)
    {
        Dictionary<string, List<Show>> rows = [];
        if (stations.Count == 0) return rows;
        using var db = Open();
        using var query = db.Cmd("SELECT * FROM guide WHERE src=@p0 AND channel=@p1 AND start BETWEEN @p2 AND @p3 AND end>@p4 ORDER BY start LIMIT @p5", "", "", start - 172800, end - 1, start, limit);
        query.Prepare();
        foreach (var station in stations)
        {
            token.ThrowIfCancellationRequested();
            query.Parameters[0].Value = station.Source;
            query.Parameters[1].Value = station.Epg;
            using var reader = query.ExecuteReader();
            List<Show> events = [];
            while (reader.Read()) events.Add(ReadShow(reader));
            rows.Add(station.Id, events);
        }
        return rows;
    }
    static Show ReadShow(SqliteDataReader r) => new(r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3), r.GetString(4), r.GetString(5), r.GetString(6));
    static string SectionConstraint(Query? q, string inc = "@p2", string exc = "@p3")
    {
        const string expression = "src||char(31)||coalesce(folder,cat)";
        return (q?.Include?.Length > 0 ? " AND " + expression + " IN (SELECT value FROM json_each(" + inc + "))" : "") +
               (q?.Exclude?.Length > 0 ? " AND " + expression + " NOT IN (SELECT value FROM json_each(" + exc + "))" : "");
    }
    public List<(Item Item, Show Show)> SearchGuide(string query, long start = 0, long end = long.MaxValue, Query? categories = null)
    {
        using var db = Open();
        string scope = SectionConstraint(categories, "@p3", "@p4");
        string match = scope.Length == 0 ? "" : " AND EXISTS(SELECT 1 FROM items WHERE src=g.src AND coalesce(mapping,epg)=g.channel AND kind=0 AND active=1 AND hidden=0" + scope + ")";
        var results = db.Read("""
            SELECT g.* FROM guide g NOT INDEXED WHERE instr(upper(g.title),@p2)>0 AND g.end>@p0 AND g.start<@p1 AND src IN (SELECT id FROM sources WHERE enabled=1)
            """ + match + " ORDER BY g.start LIMIT 120", ReadShow, start, end, query.ToUpperInvariant(), JsonSerializer.Serialize(categories?.Include), JsonSerializer.Serialize(categories?.Exclude));
        List<(Item, Show)> list = [];
        using var station = db.Cmd("SELECT " + Fields + " FROM items i INDEXED BY station WHERE active=1 AND hidden=0 AND src=@p0 AND kind=0 AND coalesce(mapping,epg)=@p1" + SectionConstraint(categories) + " LIMIT 1", "", "", JsonSerializer.Serialize(categories?.Include), JsonSerializer.Serialize(categories?.Exclude));
        foreach (var show in results)
        {
            station.Parameters[0].Value = show.Source;
            station.Parameters[1].Value = show.Channel;
            using var found = station.ExecuteReader();
            if (found.Read()) list.Add((Row(found), show));
        }
        return list;
    }

    public void Merge(Source source, IEnumerable<Item> items, IEnumerable<Show>? shows, CancellationToken token, string? parent = null,
        Action<SqliteConnection>? beforeCommit = null)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        Save(source, db);
        if (parent == null) db.Run("UPDATE items SET active=0 WHERE src=@p0 AND kind<>3", source.Id);
        else db.Run("UPDATE items SET active=0 WHERE parent=@p0", parent);
        // Keep a single cipher for this sequential transaction. SealRecord generates a fresh nonce per row.
        using var cipher = new AesGcm(key, 16);
        using var insert = db.Cmd("""
          INSERT INTO items(id,src,kind,title,cat,epg,num,parent,info,data,added,season,episode,search)
          VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10,@p11,@p12,@p13)
          ON CONFLICT(id) DO UPDATE SET title=excluded.title,cat=excluded.cat,epg=excluded.epg,num=excluded.num,
            info=excluded.info,data=excluded.data,active=1,kind=excluded.kind,season=excluded.season,
            episode=excluded.episode,search=excluded.search,parent=excluded.parent
          """, new object?[14]);
        int count = 0;
        insert.Prepare();
        foreach (var i in items)
        {
            token.ThrowIfCancellationRequested();
            var d = i.Details ?? new();
            object[] fields = [i.Id,source.Id,(int)i.Kind,i.Title,i.Category,i.Epg,i.Number,i.Parent,JsonSerializer.Serialize(d),SealRecord(i.Media??new(),"url"+i.Id,cipher),
                i.Added>0?i.Added:Clock.Now,d.Season,d.Episode,($"{i.Title} {i.Category} {d.Genre} {d.Year} S{d.Season:D2}E{d.Episode:D2}").ToUpperInvariant()];
            for (int n = 0; n < fields.Length; n++) insert.Parameters[n].Value = fields[n];
            insert.ExecuteNonQuery(); count++;
        }
        if (count == 0) throw new Fault("empty");
        if (parent == null)
        {
            db.Run("UPDATE items SET active=0 WHERE src=@p0 AND kind=3 AND NOT EXISTS(SELECT 1 FROM items p WHERE p.id=items.parent AND p.active=1)", source.Id);
            db.Run("DELETE FROM items WHERE src=@p0 AND active=0 AND fav='' AND last=0 AND hidden=0 AND alias IS NULL", source.Id);
        }
        if (shows != null)
        {
            db.Run("DELETE FROM guide WHERE src=@p0", source.Id);
            using var g = db.Cmd("INSERT OR IGNORE INTO guide VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6)", new object?[7]);
            g.Prepare();
            foreach (var p in shows)
            {
                token.ThrowIfCancellationRequested();
                object[] values = [source.Id, p.Channel, p.Start, p.End, p.Name, p.Body, p.Genre];
                for (int n = 0; n < values.Length; n++) g.Parameters[n].Value = values[n];
                g.ExecuteNonQuery();
            }
        }
        beforeCommit?.Invoke(db);
        token.ThrowIfCancellationRequested();
        tx.Commit();
    }
}
