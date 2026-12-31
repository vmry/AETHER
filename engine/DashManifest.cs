using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace AETHER.Engine;

/// <summary>A DASH initialization, fragment, or media resource. The consumer
/// publishes a private loopback route. Its only variable is an unsigned
/// segment number or media timestamp. The original URL stays in the relay.</summary>
public sealed class DashRequest
{
    readonly Uri basis;
    readonly string left, right, format;
    public string Selector { get; }
    public string Extension => Selector == "0" ? ".mp4" : ".m4s";
    public string ContentType { get; }
    public string Identity => string.Join('\n', basis.AbsoluteUri, left, right, format, Selector, ContentType);
    public Uri Resolve(ulong value) => new(basis, Selector == "0" ? left :
        left + value.ToString(format, CultureInfo.InvariantCulture) + right);

    internal DashRequest(Uri basis, string name, string kind, XElement representation, bool templated)
    {
        if (name.Length > 8192 || name.Contains('\\') || name.Any(char.IsControl))
            throw new InvalidDataException();
        this.basis = basis;
        Selector = "0";
        ContentType = kind + "/mp4";
        left = right = format = "";
        if (!templated) { left = name; return; }
        var part = new StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            if (name[i] != '$') { part.Append(name[i]); continue; }
            int end = name.IndexOf('$', i + 1);
            if (end < 0 || end - i > 40) throw new InvalidDataException();
            var field = name[(i+1)..end];
            i = end;
            if (field == "") { part.Append('$'); continue; }
            if (field == "RepresentationID")
            {
                string id = (string?)representation.Attribute("id") ?? "";
                if (id.Length is 0 or > 256 || id is "." or ".." ||
                    id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.' or '~')))
                    throw new InvalidDataException();
                part.Append(id);
                continue;
            }

            string numeric = "D";
            int spec = field.IndexOf('%');
            if (spec >= 0)
            {
                string f = field[spec..];
                if (!f.StartsWith("%0", StringComparison.Ordinal) || !f.EndsWith('d') || f.Length < 4 ||
                    !int.TryParse(f.AsSpan(2, f.Length - 3), NumberStyles.None, CultureInfo.InvariantCulture, out int width) ||
                    width is < 1 or > 20) throw new InvalidDataException();
                numeric += width.ToString(CultureInfo.InvariantCulture);
                field = field[..spec];
            }
            if (field == "Bandwidth")
            {
                if (!ulong.TryParse((string?)representation.Attribute("bandwidth"), NumberStyles.None,
                    CultureInfo.InvariantCulture, out ulong bw)) throw new InvalidDataException();
                part.Append(bw.ToString(numeric, CultureInfo.InvariantCulture));
            }
            else
            {
                if (Selector != "0" || field is not ("Time" or "Number")) throw new InvalidDataException();
                Selector = "$" + field + "$";
                left = part.ToString();
                format = numeric;
                part.Clear();
            }
        }
        if (Selector == "0") left = part.ToString();
        else right = part.ToString();
        if (left.Length + right.Length > 8192) throw new InvalidDataException();
    }
}

/// <summary>Builds a fresh, restricted MPEG-DASH document. The original
/// timescales, period boundaries, presentation offsets, live clock, and
/// timelines are retained. The XML never becomes a second network client.</summary>
public static class DashManifestReader
{
    static readonly XNamespace Ns = "urn:mpeg:dash:schema:mpd:2011";
    const string Common = "id bandwidth width height sar frameRate audioSamplingRate mimeType codecs startWithSAP scanType profiles qualityRanking";
    const string Timed = "timescale presentationTimeOffset duration startNumber endNumber indexRange indexRangeExact availabilityTimeOffset availabilityTimeComplete";
    static string? Attr(XElement x, string name) => (string?)x.Attribute(name);
    static IEnumerable<XElement> Children(XElement el, string tag) =>
        el.Elements().Where(x => x.Name.LocalName == tag && x.Name.Namespace == el.Name.Namespace);
    static XElement? One(XElement el, string tag) => Children(el,tag).FirstOrDefault();

    static XElement Copy(XElement source, string names)
    {
        XElement target = new(Ns + source.Name.LocalName);
        foreach (var key in names.Split(' '))
        {
            if (Attr(source,key) is not string v) continue;
            if (v.Length > 512 || v.Any(char.IsControl)) throw new InvalidDataException();
            target.SetAttributeValue(key,v);
        }
        return target;
    }
    static void Descriptors(XElement input, XElement output)
    {
        foreach (string tag in new[]{"AudioChannelConfiguration","Role","Accessibility"})
            foreach (var d in Children(input,tag))
                if (Attr(d,"schemeIdUri")?.StartsWith("urn:", StringComparison.Ordinal) == true)
                    output.Add(Copy(d,"schemeIdUri value"));
    }
    static Uri Base(Uri uri, XElement node)
    {
        if (One(node,"BaseURL") is not {} child) return uri;
        string value = child.Value.Trim();
        if (value.Length > 8192 || value.Any(char.IsControl) || value.Contains('\\')) throw new InvalidDataException();
        return new Uri(uri,value);
    }

    /// <summary>Keep every provider URI behind the supplied session router.
    /// Supports unencrypted ISO-BMFF representations only.</summary>
    public static string Rewrite(Uri finalManifestUri, string xml, Func<DashRequest,string> register)
    {
        using var rdr = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 2097152
        });
        var root = XElement.Load(rdr);
        if (root.Name.LocalName != "MPD" ||
            (root.Name.Namespace != Ns && root.Name.Namespace != XNamespace.None) ||
            root.Descendants().Any(n => n.Name.LocalName == "ContentProtection")) throw new InvalidDataException();
        XElement doc = Copy(root,"id profiles type availabilityStartTime availabilityEndTime publishTime mediaPresentationDuration minimumUpdatePeriod minBufferTime timeShiftBufferDepth suggestedPresentationDelay maxSegmentDuration maxSubsegmentDuration");
        if (Attr(root,"type") is not (null or "dynamic" or "static")) throw new InvalidDataException();

        int tracks = 0, periods = 0, points = 0, resources = 0;
        var home = Base(finalManifestUri,root);
        foreach (var p in Children(root,"Period"))
        {
            if (++periods > 128) throw new InvalidDataException();
            XElement period = Copy(p,"id start duration bitstreamSwitching");
            var periodBase = Base(home,p);
            foreach (var a in Children(p,"AdaptationSet"))
            {
                XElement adaptation = Copy(a,Common+" group lang contentType par minBandwidth maxBandwidth minWidth maxWidth minHeight maxHeight minFrameRate maxFrameRate segmentAlignment subsegmentAlignment bitstreamSwitching");
                Descriptors(a,adaptation);
                var groupBase = Base(periodBase,a);
                bool present = false;
                foreach (var rep in Children(a,"Representation"))
                {
                    string mime = Attr(rep,"mimeType") ?? Attr(a,"mimeType") ?? "";
                    string kind = (mime.Length > 0 ? mime.Split('/')[0] : Attr(a,"contentType")) ?? "";
                    if (kind is not ("video" or "audio" or "application") ||
                        mime is not ("" or "video/mp4" or "audio/mp4" or "application/mp4")) continue;
                    if (++tracks > 512) throw new InvalidDataException();
                    var dest = Copy(rep,Common);
                    var path = Base(groupBase,rep);
                    string Route(string resource, bool template = false)
                    {
                        if (++resources > 8000) throw new InvalidDataException();
                        return register(new DashRequest(path,resource,kind,rep,template));
                    }

                    // Resolve inherited segment information separately for each representation.
                    var candidates = new[]{rep,a,p}.SelectMany(n => n.Elements().Where(x =>
                        x.Name.Namespace == root.Name.Namespace && x.Name.LocalName is
                            "SegmentTemplate" or "SegmentList" or "SegmentBase")).ToArray();
                    var method = candidates.FirstOrDefault()?.Name.LocalName;
                    var layers = candidates.Where(x => x.Name.LocalName == method).ToArray();
                    string? Inherited(string key) => layers.Select(l => Attr(l,key)).FirstOrDefault(v => v != null);
                    XElement? Child(string tag) => layers.Select(l => One(l,tag)).FirstOrDefault(v => v != null);
                    if (method is null or "SegmentBase" || method=="SegmentList" &&
                        layers.Any(l => Children(l,"SegmentURL").Any(t => Attr(t,"media") == null)))
                    {
                        if (path == finalManifestUri) throw new InvalidDataException();
                        dest.Add(new XElement(Ns+"BaseURL",Route("")));
                    }
                    Descriptors(rep,dest);
                    if (method != null)
                    {
                        XElement segment = new(Ns+method);
                        foreach (var k in Timed.Split(' '))
                            if (Inherited(k) is string value)
                            {
                                if (value.Length > 64 || value.Any(char.IsControl)) throw new InvalidDataException();
                                segment.SetAttributeValue(k,value);
                            }
                        if (method == "SegmentTemplate")
                        {
                            string pattern = Inherited("media") ?? throw new InvalidDataException();
                            segment.SetAttributeValue("media",Route(pattern,true));
                            if (Inherited("initialization") is string initPattern)
                                segment.SetAttributeValue("initialization",Route(initPattern,true));
                        }
                        if (Child("Initialization") is {} init)
                        {
                            var target = Copy(init,"range");
                            if (Attr(init,"sourceURL") is string url) target.SetAttributeValue("sourceURL",Route(url));
                            segment.Add(target);
                        }
                        if (Child("SegmentTimeline") is {} timeline)
                        {
                            XElement times = new(Ns+"SegmentTimeline");
                            foreach (var s in Children(timeline,"S"))
                            {
                                if (++points > 64000 || !ulong.TryParse(Attr(s,"d"),NumberStyles.None,CultureInfo.InvariantCulture,out ulong d) || d==0)
                                    throw new InvalidDataException();
                                times.Add(Copy(s,"t d r n"));
                            }
                            segment.Add(times);
                        }
                        if (method=="SegmentList")
                        {
                            var source = layers.FirstOrDefault(l=>Children(l,"SegmentURL").Any()) ?? throw new InvalidDataException();
                            foreach (var seg in Children(source,"SegmentURL"))
                            {
                                if (++points > 64000) throw new InvalidDataException();
                                var fragment = Copy(seg,"mediaRange indexRange");
                                if (Attr(seg,"media") is string name) fragment.SetAttributeValue("media",Route(name));
                                if (Attr(seg,"index") is string index) fragment.SetAttributeValue("index",Route(index));
                                segment.Add(fragment);
                            }
                        }
                        dest.Add(segment);
                    }
                    adaptation.Add(dest);
                    present = true;
                }
                if (present) period.Add(adaptation);
            }
            if (!period.Elements(Ns+"AdaptationSet").Any()) throw new InvalidDataException();
            doc.Add(period);
        }
        if (tracks==0) throw new InvalidDataException();
        string result = doc.ToString(SaveOptions.DisableFormatting);
        if (result.Length > 8*1024*1024) throw new InvalidDataException();
        return result;
    }
}
