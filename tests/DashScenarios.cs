using AETHER.Engine;
using System.Xml.Linq;

internal static partial class Checks
{
    internal static void DashTest()
    {
        const string input = """
            <MPD xmlns="urn:mpeg:dash:schema:mpd:2011" type="dynamic"
                 availabilityStartTime="2026-01-01T00:00:00Z" minimumUpdatePeriod="PT2S">
              <Location>https://unrelated.invalid/request</Location>
              <Period id="1" start="PT0S">
                <BaseURL>../files/</BaseURL>
                <AdaptationSet mimeType="video/mp4">
                  <SegmentTemplate timescale="12800" startNumber="3"
                    media="v-$RepresentationID$-$Number%05d$.m4s?segment=synthetic"
                    initialization="init-$Bandwidth$.mp4">
                    <SegmentTimeline><S t="51200" d="25600" r="3"/></SegmentTimeline>
                  </SegmentTemplate>
                  <Representation id="h" bandwidth="1024000" />
                </AdaptationSet>
                <AdaptationSet contentType="audio">
                  <Representation id="a" bandwidth="32000" mimeType="audio/mp4">
                    <SegmentTemplate timescale="48000" media="a-$Time$.m4s" initialization="a.mp4">
                      <SegmentTimeline><S t="192000" d="96256" r="2"/><S d="95232"/></SegmentTimeline>
                    </SegmentTemplate>
                  </Representation>
                </AdaptationSet>
              </Period>
              <Period id="2" start="PT20S">
                <AdaptationSet mimeType="video/mp4">
                  <Representation id="v" bandwidth="500000">
                    <SegmentList duration="2">
                      <Initialization sourceURL="single.mp4" range="0-899"/>
                      <SegmentURL media="single.mp4" mediaRange="900-1023" />
                    </SegmentList>
                  </Representation>
                </AdaptationSet>
              </Period>
            </MPD>
            """;
        List<DashRequest> routes = [];
        string Register(DashRequest request)
        {
            routes.Add(request);
            return $"http://127.0.0.1:1234/d/{routes.Count}/{request.Selector}{request.Extension}";
        }
        Uri site = new("https://cdn.invalid/stream/manifest.mpd");
        string result = DashManifestReader.Rewrite(site, input, Register);
        XNamespace ns = "urn:mpeg:dash:schema:mpd:2011";
        var m = XElement.Parse(result);
        var timelines = m.Descendants(ns + "SegmentTimeline").ToArray();
        void Test(bool ok, string description)
        {
            if (!ok) throw new InvalidDataException("DASH " + description);
            Console.WriteLine("OK DASH " + description);
        }
        Test(!result.Contains("synthetic") && !result.Contains(".invalid") && !result.Contains("Location") &&
            routes.Count == 6, "only loopback routes in sanitized MPD");
        Test(m.Elements(ns+"Period").Count()==2 && (string?)m.Attribute("type")=="dynamic" &&
            (string?)m.Attribute("minimumUpdatePeriod")=="PT2S", "preserve periods and refresh interval");
        Test(timelines.Length==2 && (string?)timelines[0].Parent?.Attribute("timescale")=="12800" &&
            (string?)timelines[1].Parent?.Attribute("timescale")=="48000" &&
            (string?)timelines[1].Elements().Last().Attribute("d")=="95232", "keep distinct audio/video clocks");
        Test(routes[0].Resolve(42).AbsoluteUri=="https://cdn.invalid/files/v-h-00042.m4s?segment=synthetic" &&
            routes[1].Resolve(0).AbsolutePath=="/files/init-1024000.mp4" &&
            routes[2].Resolve(192000).AbsolutePath=="/files/a-192000.m4s", "inherited URI templates and nested base");
        Test((string?)m.Descendants(ns+"Initialization").Single().Attribute("range")=="0-899" &&
            (string?)m.Descendants(ns+"SegmentURL").Single().Attribute("mediaRange")=="900-1023", "initialization and media ranges");
        bool refused=false;
        try { DashManifestReader.Rewrite(site, input.Replace("<Period id=\"1\"", "<ContentProtection/><Period id=\"1\""), Register); }
        catch(InvalidDataException) { refused=true; }
        Test(refused, "reject protected inputs");
    }
}
