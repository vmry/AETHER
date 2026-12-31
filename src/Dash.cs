using AETHER.Engine;
using System.Collections.Concurrent;

namespace AETHER;

internal sealed partial class Relay
{
    // One session owns both the MPD and all fragment capabilities. Route IDs
    // are opaque and change with the origin, template or codec representation.
    readonly ConcurrentDictionary<string,DashRequest> dashObjects = new();
    readonly ConcurrentQueue<string> dashOrder = new();

    string DashManifest(Uri address, string xml)
    {
        try
        {
            return DashManifestReader.Rewrite(address, xml, request =>
            {
                Network.Url(request.Resolve(1).AbsoluteUri, source.AllowLan);
                string id = "/" + token + "/d/" + Item.Key(token, request.Identity);
                if (dashObjects.TryAdd(id, request)) dashOrder.Enqueue(id);
                while (dashOrder.Count > 8192 && dashOrder.TryDequeue(out var old))
                    dashObjects.TryRemove(old, out _);
                return origin + id + "/" + request.Selector + request.Extension;
            });
        }
        catch (InvalidDataException) { throw new Fault("unsupported"); }
        catch (System.Xml.XmlException) { throw new Fault("unsupported"); }
    }

    bool TryDashResource(string path, out Uri address, out string? type)
    {
        address = null!;
        type = null;
        int split = path.LastIndexOf('/');
        if (split <= 0 || !dashObjects.TryGetValue(path[..split], out var resource) ||
            !path.EndsWith(resource.Extension, StringComparison.Ordinal)) return false;
        int digits = path.Length - split - 1 - resource.Extension.Length;
        if (digits is < 1 or > 20 || !ulong.TryParse(path.AsSpan(split + 1,digits),
            NumberStyles.None, CultureInfo.InvariantCulture, out var n) ||
            resource.Selector == "0" && n != 0) return false;
        address = Network.Url(resource.Resolve(n).AbsoluteUri, source.AllowLan);
        type = resource.ContentType;
        return true;
    }
}
