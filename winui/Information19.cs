using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Windowing;
using Windows.ApplicationModel.DataTransfer;

namespace AETHER;
public sealed partial class MainWindow
{
    long refreshInfoAt;
    TextBlock infoHeading=new(),cinemaNote=new();
    readonly Dictionary<string,TextBlock> infoFields=[];
    string redactedReport="";
    void PlaybackInfo()
    {
        if(SelectedPlayer==null||!Viewing)return;
        var body=new StackPanel{Spacing=15};
        infoHeading=Hint17("",true);infoHeading.MaxLines=2;infoHeading.TextTrimming=TextTrimming.CharacterEllipsis;
        body.Children.Add(infoHeading);
        infoFields.Clear();
        void Line(StackPanel into,string key,string title)
        {
            var row=new Grid{ColumnSpacing=11};
            row.ColumnDefinitions.Add(new(){Width=new GridLength(110)});row.ColumnDefinitions.Add(new());
            var label=Hint17(title);label.FontSize=13;label.Margin=new(0,2,0,0);
            var value=new TextBlock{FontSize=14,TextWrapping=TextWrapping.Wrap};
            row.Children.Add(label);Grid.SetColumn(value,1);row.Children.Add(value);
            Id17(value,"info."+key,title);infoFields[key]=value;into.Children.Add(row);
        }
        Line(body,"source",L("Bildquelle","Source"));
        Line(body,"video","Video");
        Line(body,"display",L("Bildausgabe","Output"));
        Line(body,"audio",L("Ton","Sound"));
        Line(body,"captions",L("Untertitel","Subtitles"));
        Line(body,"play",L("Wiedergabe","Playback"));
        cinemaNote=Hint17(L("Kinofilme sind breiter als 16:9. Bei gleicher Breite benötigen sie weniger Zeilen. Die Ausgabegröße ist berechnet. HDR-Metadaten belegen keine HDR-Monitorausgabe.",
            "Cinema is wider than 16:9, so it needs fewer rows at the same width. Output size is estimated. HDR metadata does not prove HDR display output."));
        cinemaNote.FontSize=12;body.Children.Add(cinemaNote);
        var detail=new StackPanel{Spacing=11};
        Line(detail,"engine","Engine");
        Line(detail,"reason",L("Quelle","Input"));
        Line(detail,"timing",L("Spurangabe","Track rate"));
        Line(detail,"present",L("Präsentationen","Submissions"));
        Line(detail,"interval",L("Lange Abstände","Long intervals"));
        Line(detail,"hidden",L("Übersprungen","Skipped"));
        Line(detail,"output",L("Tonausgabe","Audio output"));
        Line(detail,"content",L("Bildinhalt ≈","Content ≈"));
        Line(detail,"surface",L("Videofläche","Video area"));
        Line(detail,"screen",L("Monitor","Display"));
        Line(detail,"format",L("Bildformat","Framing"));
        Line(detail,"profile",L("Profil / Tiefe","Profile / depth"));
        Line(detail,"space",L("Farbraum","Colour space"));
        Line(detail,"target",L("Renderziel","Render target"));
        Line(detail,"hw","Decoder");Line(detail,"vo","Renderer / API");
        Line(detail,"rate",L("Videobitrate","Video bitrate"));
        Line(detail,"speed",L("Datenzufluss","Data input"));
        Line(detail,"cache",L("Puffer","Buffer"));
        Line(detail,"av",L("A/V-Versatz","A/V offset"));
        Line(detail,"drops",L("Verluste","Drops"));
        Line(detail,"sid",L("Textspuren","Text tracks"));
        var advanced=Id17(new Expander{Header=L("Technische Details","Technical details"),Content=detail,HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch},"info.more",L("Technische Details","Technical details"));
        advanced.Expanding+=(_,_)=>{FadeIn19(detail,132);};
        body.Children.Add(advanced);
        var copy=Id17(new Button{Content=L("Diagnose kopieren","Copy diagnostics")},"info.copy",L("Diagnose kopieren","Copy diagnostics"));
        copy.Click+=(_,_)=>{
            try
            {
                var clip=new DataPackage();clip.SetText(redactedReport);Clipboard.SetContent(clip);
                copy.Content=L("Ohne Titel und Pfade kopiert","Copied without titles or paths");
            }
            catch(Exception ex) when(Fault.Recoverable(ex)){copy.Content=L("Kopieren fehlgeschlagen","Copy failed");}
        };
        body.Children.Add(copy);
        body.Children.Add(Entry19("playbackDiagnostic","\uE9D9",L("Diagnosecenter","Diagnostics"),L("Fehler prüfen oder aufzeichnen","Inspect or record a problem"),DiagnosticCenter));
        OpenRail(L("Wiedergabeinfo","Playback info"),body,"info",475);
        RefreshPlaybackInfo();
    }
    static string Join19(params string[] fields)=>string.Join(" · ",fields.Where(x=>!string.IsNullOrWhiteSpace(x)));
    string Device19(EngineSession p)=>p.Get("hwdec-current") switch{
        "no" or "none"=>L("Prozessor","CPU"),""=>L("Unbekannt","Unknown"),var hw=>L("Grafikkarte","GPU")+" · "+hw.ToUpperInvariant()};
    static string Api19(EngineSession p)=>p.Get("current-gpu-context") switch{"d3d11"=>"Direct3D 11",""=>"—",var s=>s};
    void RefreshPlaybackInfo()
    {
        refreshInfoAt=Now+1000;
        if(!railOpen||panelId!="info")return;
        if(!Viewing||SelectedPlayer is not {} p){CloseRail();return;}
        string heading=(tiles.Count==0?"":L("Kachel ","Tile ")+(FocusedTile==null?1:tiles.IndexOf(FocusedTile)+2)+"   ·   ")+SelectedChannel?.Title;
        if(infoHeading.Text!=heading)infoHeading.Text=heading;
        void Set(string key,string value)
        {
            var field=infoFields[key];if(value.Length==0)value=L("Unbekannt","Unknown");
            if(field.Text!=value)field.Text=value;
        }
        string Value(string key,double scale,string units,string format="0.##")=>
            p.Get(key)==""?"":(p.Number(key)*scale).ToString(format)+units;
        static string Size(double w,double h)=>w>0&&h>0?$"{Math.Round(w)} × {Math.Round(h)}":"";
        double w=p.Number("width"),h=p.Number("height"),sourceAspect=p.Number("aether-aspect",w/Math.Max(1,h));
        double visible=Math.Max(0,h-2*p.Number("aether-edge")),ratio=p.Number("aether-active-aspect",sourceAspect);
        var surface=(FocusedTile?.Surface??plane).Bounds;
        var screen=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Primary)?.OuterBounds;
        double zoom=p.Number("aether-zoom",1);
        double height=Math.Min(surface.Height,surface.Width/Math.Max(.01,sourceAspect))*zoom;
        string estimate=Size(Math.Min(surface.Width,height*sourceAspect),Math.Min(surface.Height,height*visible/Math.Max(1,h)));
        if(w==0||h==0||p.Number("video-params/rotate")%180!=0||p.Number("video-aspect-override")>0)estimate="";
        Set("source",Join19(Size(w,h),sourceAspect>0?sourceAspect.ToString("0.00")+":1":"",w is >=3840 and <=4096?L("4K-Breite","4K width"):""));
        string gamma=p.Get("video-params/gamma"),target=p.Get("video-target-params/gamma");
        int dv=(int)p.Number("current-tracks/video/dolby-vision-profile");
        string hdr=gamma switch{"pq"=>"HDR (PQ)","hlg"=>"HDR (HLG)","bt.1886" or "srgb"=>"SDR",_=>""};
        string video=p.Get("current-tracks/video/codec");if(video=="")video=p.Get("video-format");
        var culture=System.Globalization.CultureInfo.GetCultureInfo(L("de-DE","en-US"));
        string Fps(string key)=>p.Number(key)>0?p.Number(key).ToString("0.###",culture):"";
        var cadence=Fps("container-fps");
        if(p.Get("aether-vfr")=="yes")cadence=L("Variabel · ","Variable · ")+cadence+"–"+Fps("aether-fps-max");
        Set("timing",Fps("aether-nominal") is {Length:>0} label?label+" fps":"");
        Set("present",Value("aether-rate",1,L(" pro Sekunde"," per second"),"0.0"));
        Set("interval",Value("aether-late",1,""));
        Set("hidden",L("Minimiert ","Minimized ")+p.Get("aether-hidden")+L(" · Sprung "," · Seek ")+p.Get("aether-seek-skip"));
        string metadata=p.Get("aether-color");
        Set("video",Join19(video.ToUpperInvariant(),cadence.Length>0?cadence+" fps":"",metadata.Length>0?metadata:hdr,dv>0?"Dolby Vision P"+dv:""));
        Set("display",Join19(target.Length>0?"DXGI · "+target:"",estimate!=""?"≈ "+estimate:""));
        cinemaNote.Visibility=Visible(ratio>=2||dv>0||gamma is "pq" or "hlg");
        string Channels(string kind)=>p.Get(kind+"/hr-channels") switch{
            "stereo"=>"Stereo","mono"=>"Mono",""=>Value(kind+"/channel-count",1,L(" Kanäle"," channels")),var x=>x};
        string lang=p.Get("current-tracks/audio/lang") switch{"de" or "deu" or "ger"=>L("Deutsch","German"),"eng" or "en"=>L("Englisch","English"),"und"=>"",var l when l.Length<=3=>l,_=>""};
        string sound=p.Get("audio-codec-name") switch{"ac3"=>"Dolby Digital","eac3"=>"Dolby Digital Plus",var codec=>codec.ToUpperInvariant()};
        string output=p.Get("audio-out-params/format").StartsWith("spdif",StringComparison.OrdinalIgnoreCase)?"Passthrough":Channels("audio-out-params");
        Set("audio",Join19(lang,sound,Channels("audio-params"),UnconfirmedAudio(p)?L("Ausgabe nicht bestätigt","Output unconfirmed"):"")+(output.Length>0?" → "+output:""));
        Set("captions",p.SubtitlesOff||!p.SubtitlePending&&p.Number("sid")==0&&p.Number("secondary-sid")==0?L("Aus","Off"):SubtitleStatus(p));
        string Drops(string key)=>Value(key,1,"") is {Length:>0} n?n:"—";
        string a=Drops("decoder-frame-drop-count"),b=Drops("frame-drop-count");
        string path=p.Get("aether-packet")=="AETHER"?"AETHER · Media Foundation":"Media Foundation";
        Set("play",Join19(path,p.Get("paused-for-cache")=="yes"?L("Puffert","Buffering"):p.Get("pause")=="yes"?"Pause":
            p.Started?L("Aktiv","Playing"):L("Verbindet","Connecting")));
        Set("engine","AETHER ENGINE "+BuildNumber.Current.Label+" · "+path);
        Set("reason",p.PathReason.ToUpperInvariant());
        Set("output",Join19(p.Get("current-ao"),p.Get("audio-device")=="auto"?L("Standardgerät","Default device"):L("Geräteauswahl","Selected device")));
        Set("content",Join19(Size(w,visible),ratio>0?ratio.ToString("0.00")+":1":""));
        Set("surface",Size(surface.Width,surface.Height));Set("screen",screen is {} d?Size(d.Width,d.Height):"");
        Set("format",Join19(ModeLabel(p.Get("aether-framing")),zoom.ToString("P0")));
        var pixels=p.Get("video-params/hw-pixelformat");if(pixels=="")pixels=p.Get("video-params/pixelformat");
        string bits=Value("video-params/bits-per-component",1," bit");
        if(bits=="")bits=pixels switch{"nv12" or "yuv420p"=>"8 bit","p010" or "p010le" or "yuv420p10le"=>"10 bit",_=>""};
        Set("profile",Join19(p.Get("current-tracks/video/codec-profile"),bits,pixels));
        Set("space",Join19(p.Get("video-params/primaries"),p.Get("video-params/primaries")==p.Get("video-params/colormatrix")?"":p.Get("video-params/colormatrix"),gamma));
        Set("target",p.Get("video-target-params/primaries") is {Length:>0} signal?signal:L("Monitor-HDR unbekannt","Display HDR unknown"));
        Set("hw",Join19(p.Get("video-codec"),Device19(p)));Set("vo",Join19(p.Get("current-vo"),Api19(p)));
        Set("rate",Value("video-bitrate",1e-6," Mbit/s"));Set("speed",Value("cache-speed",8e-6," Mbit/s"));
        Set("cache",Value("demuxer-cache-duration",1," s"));Set("av",Value("avsync",1000," ms","0"));
        Set("drops","Decoder "+a+" · "+L("Ausgabe ","Output ")+b);
        Set("sid",SubtitleStatus(p));
        // Only numeric telemetry and fixed enum values may cross the clipboard boundary.
        var lines=new List<string>{"AETHER ENGINE "+BuildNumber.Current.Label+" · "+path};
        foreach(string key in new[]{"width","height","container-fps","aether-edge","aether-zoom","audio-params/channel-count","audio-out-params/channel-count","video-bitrate","cache-speed","demuxer-cache-duration","avsync","decoder-frame-drop-count","frame-drop-count"})
            if(p.Get(key)!="")lines.Add(key+" = "+p.Number(key).ToString("0.####",System.Globalization.CultureInfo.InvariantCulture));
        foreach(string key in new[]{"current-vo","current-gpu-context","hwdec-current","video-format","audio-codec-name","video-params/gamma"})
            if(p.Get(key) is "DXGI" or "Direct3D 11" or "h264" or "hevc" or "vp9" or "av1" or "aac" or "ac3" or "eac3" or "opus" or "pq" or "hlg" or "bt.1886" or "srgb")
                lines.Add(key+" = "+p.Get(key));
        redactedReport=string.Join(Environment.NewLine,lines);
    }
}
