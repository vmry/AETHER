namespace AETHER;

internal sealed record Section(string Provider, string Label, string Name, int Count, int Starred = 0)
{
    internal string Id => Provider + "\u001f" + Name;
}
internal sealed record GroupStyle(string Alias = "", int Rank = 1000, bool Pin = false, bool Star = false, bool Hidden = false);
internal sealed class GroupBook
{
    public Dictionary<string, GroupStyle> Styles { get; set; } = [];
    public Dictionary<string, HashSet<string>> Chosen { get; set; } = [];
    public HashSet<string> FavoritesOnly { get; set; } = [];
    // Persist filters by view and by the stable source/category pair.
    internal bool Reconcile(string view, IEnumerable<Section> sections)
    {
        var visible = sections.Where(s => !Style(view,s.Id).Hidden).Select(s => s.Id).ToHashSet();
        return Current(view).RemoveWhere(id => !visible.Contains(id)) != 0;
    }
    public HashSet<string> Folded { get; set; } = [];
    public List<string> Recent { get; set; } = [];
    public bool Counts { get; set; } = true;
    public bool BySource { get; set; } = true;
    public bool Panel { get; set; } = true;
    public bool KeepVisible { get; set; }
    public double Width { get; set; } = 194;
    public double StationWidth { get; set; } = 366;
    public bool PinStations { get; set; }
    public bool Dock { get; set; } = true;
    public bool Stations { get; set; } = true;
    internal static string Family(string view) => view == "guide" ? "live" : view;
    internal static bool Supports(string view) => view is "live" or "guide" or "films" or "series";
    internal GroupStyle Style(string view, string id) => Styles.GetValueOrDefault(Family(view) + "/" + id) ?? new();
    internal string Label(string view, Section s) => Style(view, s.Id).Alias is { Length: > 0 } a ? a : s.Name.Length > 0 ? s.Name : T("unfiled");
    internal HashSet<string> Current(string view)
    {
        view=Family(view);
        if (!Chosen.TryGetValue(view, out var set)) Chosen[view] = set = [];
        return set;
    }
    internal Query Filter(Query q)
    {
        if (!Supports(q.View)) return q;
        var prefix = Family(q.View) + "/";
        var hidden = Styles.Where(p => p.Key.StartsWith(prefix, StringComparison.Ordinal) && p.Value.Hidden).Select(p => p.Key[prefix.Length..]).ToHashSet();
        return q with { Include = Current(q.View).Except(hidden).ToArray(), Exclude = hidden.ToArray() };
    }
    internal void Update(string view, string id, GroupStyle style)
    {
        Styles[Family(view) + "/" + id] = style;
        if (style.Hidden) foreach (var choice in Chosen.Where(c => Family(c.Key) == Family(view))) choice.Value.Remove(id);
    }
    internal void Select(string view, string? id, bool multi)
    {
        var set = Current(view);
        if (!multi || id == null) set.Clear();
        if (id == null) return;
        if (!set.Add(id)) set.Remove(id);
        if (set.Contains(id))
        {
            Recent.Remove(id); Recent.Insert(0, id);
            if (Recent.Count > 10) Recent.RemoveAt(10);
        }
    }
}

internal sealed partial class Library
{
    public GroupBook Groups()
    {
        using var c = Open();
        return c.One("SELECT value FROM meta WHERE name='categories'") is byte[] data ? Reveal<GroupBook>(data, "categories") : new();
    }
    public void Save(GroupBook book)
    {
        using var c = Open();
        c.Run("INSERT OR REPLACE INTO meta VALUES('categories',@p0)", Seal(book, "categories"));
    }
    public List<Section> Sections(string view)
    {
        var providers = Sources().ToDictionary(s => s.Id, s => s.Name);
        int kind = view switch { "films" => 1, "series" => 2, _ => 0 };
        using var c = Open();
        return c.Read("SELECT src,coalesce(folder,cat),count(*),sum(case when fav<>'' then 1 else 0 end)" + Visible + "AND kind=@p0 AND hidden=0 GROUP BY src,coalesce(folder,cat)",
            r => new Section(r.GetString(0), providers.GetValueOrDefault(r.GetString(0), ""), r.GetString(1), r.GetInt32(2),r.GetInt32(3)), kind);
    }
}
