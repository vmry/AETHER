using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
namespace AETHER;
public sealed partial class MainWindow
{
    async Task<(bool ok,string status)> ProbeRoute(Settings draft,string clip,CancellationToken cancel)
    {
        if(!File.Exists(clip))return(false,L("Lokales Beispiel fehlt.","Local sample is missing."));
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(9500);
        try
        {
            using var child=new VideoPlane(hwnd,VideoSlot);
            await using var test=new EngineSession(child.Handle,cacheMb:12,hardware:draft.Hardware,transport:"file",preferences:draft);
            await test.ReadyAsync(limit.Token);
            test.Set("mute","yes");
            await test.OpenAsync(clip,limit.Token);
            while(test.End==null)
            {
                await Task.Delay(90,limit.Token);
                if(!test.Started||test.Get("vo-configured")!="yes"||test.Number("time-pos")<.45||test.Get("current-vo")==""||test.Get("current-gpu-context")=="")continue;
                bool verified=test.Get("current-vo")=="DXGI"&&test.Get("current-gpu-context")=="Direct3D 11";
                return(verified,Join19(Device19(test),test.Get("current-vo"),Api19(test)));
            }
        }
        catch(OperationCanceledException){return(false,L("Abgebrochen oder Zeitlimit erreicht.","Cancelled or timed out."));}
        catch(Exception ex) when(Fault.Recoverable(ex)){}
        return(false,L("Keine bestätigte Bildausgabe.","Video output could not be verified."));
    }
    CancellationTokenSource? routeCheck;
    void VideoSettings19()
    {
        var body=Page19();
        body.Children.Add(Entry19("file","\uE8B7",L("Datei öffnen","Open file"),L("Lokale Datei   ·   Strg+O","Local file   ·   Ctrl+O"),OpenVideo));
        body.Children.Add(Hint17("AETHER ENGINE   ·   Direct3D 11",true));
        body.Children.Add(Hint17(L("AETHER wählt die verfügbaren Windows-Decoder automatisch. Mit I siehst du die Bild- und Toninformationen.","AETHER chooses available Windows decoders automatically. Press I for video and audio details.")));
        var status=Hint17("");
        body.Children.Add(Entry19("test","\uE768",L("Wiedergabe prüfen","Check playback"),L("Kurzer lokaler Bildtest ohne Ton","Short silent video check"),async ()=>{
            if(routeCheck!=null)return;
            using var job=CancellationTokenSource.CreateLinkedTokenSource(life.Token);routeCheck=job;
            try{
                status.Text=L("Bild wird geprüft …","Checking video…");
                var check=await ProbeRoute(cfg,Path.Combine(AppContext.BaseDirectory,"Studio","earth.mp4"),job.Token);
                if(!job.IsCancellationRequested)status.Text=(check.ok?L("Bild verfügbar · ","Video available · "):"")+check.status;
            }finally{if(routeCheck==job)routeCheck=null;}
        }));
        body.Children.Add(status);
        body.Children.Add(Entry19("sound","\uE767",L("Ton und Untertitel","Sound and subtitles"),L("Ausgabegerät, Textgröße und Position","Output device, font size and position"),()=>EditOptions(2)));
        Button? framing=null;
        framing=Entry19("framing","\uE9A6",L("Bildformat","Picture size"),L("Balkenerkennung und Vergrößerung","Bar detection and zoom"),()=>{
            if(SelectedPlayer!=null)
            {
                if(!Viewing){ReturnPlayer();VideoSettings19();}
                ShowControls();
                PictureMenu(framing is {IsLoaded:true}?framing:settingsBackButton);
            }
            else
            {
                var defaults=Page19();
                foreach(var mode in new[]{"auto","fit","fill"})
                    defaults.Children.Add(Entry19("frame."+mode,state.FrameMode==mode?"\uE73E":"\uE9A6",ModeLabel(mode),mode switch{
                        "auto"=>L("Erkennt Balken und erhält die Proportionen.","Detects bars and keeps proportions."),
                        "fit"=>L("Ganzes Bild mit möglichen Rändern.","Full frame with possible borders."),
                        _=>L("Nutzt die ganze Fläche und kann Ränder abschneiden.","Uses the full area. Edges may be cropped.")},
                        ()=>{state.FrameMode=mode;SaveState();VideoSettings19();}));
                OpenRail(L("Bildformat","Picture size"),defaults,"format");
            }
        });
        body.Children.Add(framing);
        body.Children.Add(Entry19("history","\uE823",L("Wiedergabe und Verlauf","Playback and history"),L("Verbindung, Cover, Lautstärke","Connection, artwork, volume"),()=>EditOptions(0)));
        OpenRail(L("Wiedergabe","Playback"),body,"video",470);
    }
}
