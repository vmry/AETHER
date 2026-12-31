using System.Xml;

namespace AETHER;

internal sealed partial class Importer
{
    // Bound a single programme as well as total XML size. Skipped nested
    // marketing, credits and images never form a DOM in the importer.
    static Dictionary<string, string> ReadFields(XmlReader parent, CancellationToken cancel)
    {
        var fields = new Dictionary<string, string>();
        using var r = parent.ReadSubtree();
        string field = "";
        int used = 0;
        while (r.Read())
        {
            cancel.ThrowIfCancellationRequested();
            if (r.Depth > 24 || r.AttributeCount > 128) throw new Fault("tooLarge");
            if (r.Depth == 1 && r.NodeType == XmlNodeType.Element)
                field = r.Name is "title" or "display-name" or "desc" or "category" ? r.Name : "";
            if (r.NodeType is not (XmlNodeType.Text or XmlNodeType.CDATA)) continue;
            if (r.Value.Length > 65536 || (used += r.Value.Length) > 262144) throw new Fault("tooLarge");
            if (r.Depth == 2 && field.Length != 0 && !fields.ContainsKey(field)) fields[field] = Clean(r.Value, field == "desc" ? 4096 : 350);
        }
        return fields;
    }
}
