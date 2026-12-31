namespace AETHER;

internal sealed partial class Library
{
    // Use the same ordered, visible channel set as the station drawer. Rank by
    // distance within each time band so that repeated titles on many channels
    // cannot push all future or all past matches out of the first page.
    internal List<(Item Station, Show Programme)> SearchProgrammes(
        string term, IReadOnlyList<Item> stations, long now, CancellationToken token,
        int offset, int count)
    {
        token.ThrowIfCancellationRequested();
        if (stations.Count == 0 || string.IsNullOrWhiteSpace(term)) return [];
        using var db = Open();
        db.CreateFunction("programme_title", (string name, string text) =>
            !token.IsCancellationRequested && name.Contains(text, StringComparison.OrdinalIgnoreCase));
        // SQLite lacks cardinality estimates for json_each. Keep the small
        // channel index outermost and probe each keyed table exactly once.
        using var cmd = db.Cmd("""
            WITH matching AS (
                SELECT g.src, g.channel, g.start, g.end, a.key AS pos,
                    CASE WHEN g.end<=@p2 THEN 2 WHEN g.start>@p2 THEN 1 ELSE 0 END AS band
                FROM json_each(@p0) a
                CROSS JOIN items i ON i.id=a.value AND i.active=1 AND i.kind=0 AND i.hidden=0
                CROSS JOIN sources s ON s.id=i.src AND s.enabled=1
                CROSS JOIN guide g ON g.src=i.src AND g.channel=coalesce(i.mapping,i.epg)
                WHERE g.end>g.start AND programme_title(g.title,@p1)
            ), ranked AS (
                SELECT *, row_number() OVER (PARTITION BY band ORDER BY
                  CASE WHEN band=0 THEN 0 WHEN band=1 THEN start-@p2 ELSE @p2-end END,
                  pos, start, src, channel) AS sequence FROM matching
            ), top AS (
                SELECT * FROM ranked ORDER BY sequence, band LIMIT @p3 OFFSET @p4
            )
            SELECT g.*, t.pos FROM top t CROSS JOIN guide g
              ON g.src=t.src AND g.channel=t.channel AND g.start=t.start
            ORDER BY t.sequence, t.band
            """, JsonSerializer.Serialize(stations.Select(s => s.Id)), term.Trim(), now, count, offset);
        using var watch = token.Register(() => SQLitePCL.raw.sqlite3_interrupt(db.Handle!));
        token.ThrowIfCancellationRequested();
        using var rows = cmd.ExecuteReader();
        List<(Item Station, Show Programme)> results = [];
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            results.Add((stations[rows.GetInt32(7)], ReadShow(rows)));
        }
        token.ThrowIfCancellationRequested();
        return results;
    }
}
