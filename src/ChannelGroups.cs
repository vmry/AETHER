namespace AETHER;

// A projection of the saved preferences and the current search. It has no
// dependency on WPF controls and never changes the saved group selection.
internal sealed record ChannelGroups(int Total, int Count, List<(string Header, string Key, Section? Item)> Rows)
{
    internal static ChannelGroups Create(IReadOnlyList<Section> sections, GroupBook book, string view,
        string term, bool hidden, bool starred, string pinnedLabel, string recentLabel, string unnamed, string remaining)
    {
        int total = 0;
        var query = term.Trim();
        var visible = new List<(Section Section, GroupStyle Style, string Label)>();
        foreach (var section in sections)
        {
            var style = book.Style(view, section.Id);
            if (!style.Hidden) total += section.Count;
            if (style.Hidden && !hidden || starred && !style.Star) continue;
            var label = style.Alias.Length > 0 ? style.Alias : section.Name.Length > 0 ? section.Name : unnamed;
            if (query.Length > 0 && !label.Contains(query, StringComparison.CurrentCultureIgnoreCase) &&
                !section.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) &&
                !section.Label.Contains(query, StringComparison.CurrentCultureIgnoreCase)) continue;
            visible.Add((section, style, label));
        }
        List<(string Header, string Key, Section? Item)> rows = [];
        void Block(string name, string key, IEnumerable<Section> members)
        {
            var block = members.ToArray();
            if (block.Length == 0) return;
            if (name.Length != 0) rows.Add((name, key, null));
            if (name.Length == 0 || !book.Folded.Contains(key) || query.Length != 0)
                rows.AddRange(block.Select(m => ("", "", (Section?)m)));
        }
        var sorted = visible.OrderBy(v => v.Style.Rank).ThenBy(v => v.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
        Block(pinnedLabel, "pins", sorted.Where(v => v.Style.Pin).Select(v => v.Section));
        var regular = sorted.Where(v => !v.Style.Pin).OrderByDescending(v => v.Style.Star).Select(v => v.Section).ToList();
        if (regular.Count > 5 && query.Length == 0 && !starred)
            Block(recentLabel, "recent", regular.Where(s => book.Recent.Contains(s.Id)).OrderBy(s => book.Recent.IndexOf(s.Id)).Take(3));
        if (book.BySource && regular.Select(v => v.Provider).Distinct().Take(2).Count() > 1)
            foreach (var group in regular.GroupBy(s => s.Provider).OrderBy(g => g.First().Label)) Block(group.First().Label, group.Key, group);
        else Block(rows.Count > 0 ? remaining : "", "other", regular);
        return new(total, visible.Count, rows);
    }
}
