// SPDX-License-Identifier: GPL-3.0-or-later
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Buffers.Text;
using System.Security.Cryptography;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace AETHER;

public sealed partial class MainWindow
{
    long nextDiagnosticSample;
    Dictionary<string,string> lastPlaybackSnapshot=[];
    (string Scheme,string Hint) diagnosticInput=("unknown","unknown");
    bool diagnosticBusy;
    void DiagnosticFailure(string reason,Exception? failure)
    {
        if(Player is {} p)
        {
            lastPlaybackSnapshot=Diagnosis.Playback(p.Get);
            Diagnosis.Note(Diagnosis.Problem(reason,failure),failure,p.NativeError,Now-openedAt,attempts,p.Get);
        }
        else Diagnosis.Note(Diagnosis.Problem(reason,failure),failure,ms:Now-openedAt,attempt:attempts);
    }
    Dictionary<string,string> DiagnosticPlayback()
    {
        var player=Player;
        var data=player!=null?Diagnosis.Playback(player.Get):new Dictionary<string,string>(lastPlaybackSnapshot);
        if(data.Count!=0)
        {
            data["decoder"]="Windows Media Foundation";
            data["session"]=player!=null?"primary":"last failure";
        }
        return data;
    }
    Dictionary<string,string> DiagnosticConnection()
    {
        var delivery=slot.Current?.Delivery;
        var received=delivery?.Received;
        long elapsed=delivery==null?0:Environment.TickCount64-delivery.Started;
        return new(){
            ["Transport"]=diagnosticInput.Scheme,["Format hint"]=diagnosticInput.Hint,
            ["Protocol"]=delivery?.Protocol is "MPEG-TS" or "DASH" or "HLS" or "HTTP"?delivery.Protocol:"—",
            ["HTTP"]=delivery?.Status is >=100 and <=599?delivery.Status.ToString():"—",
            ["Retries"]=attempts.ToString(),["Timeout"]=$"{cfg.Timeout} s",
            ["Data"]=received>0?$"{received/1024} KiB":"—",
            ["Mean input"]=elapsed>0&&received>0?$"{received*0.008/elapsed:0.##} Mbit/s":"—"
        };
    }
    static string DetailLines(Dictionary<string,string> data)=>string.Join("\n",data.Select(x=>x.Key+"    "+(x.Value==""?"—":x.Value)));
    string ExplainDiagnostic(DiagnosticKind reason)=>reason switch{
        DiagnosticKind.DecoderFailed=>L("Die Videospur lieferte kein Bild. Prüfe den Decoder und das Format.","The video track produced no picture. Check decoder and format."),
        DiagnosticKind.RendererFailed=>L("Bildausgabe fehlgeschlagen. Prüfe Grafiktreiber und Monitor.","Video output failed. Check the graphics driver and display."),
        DiagnosticKind.AudioFailed=>L("Tonausgabe fehlgeschlagen. Prüfe Ausgabegerät und Tonspur.","Audio output failed. Check the output device and track."),
        DiagnosticKind.WorkerExited or DiagnosticKind.WorkerProtocol or DiagnosticKind.WorkerTimeout=>L("Der Medienprozess hat sich beendet oder antwortet nicht.","The media process exited or stopped responding."),
        DiagnosticKind.DnsFailed or DiagnosticKind.Refused=>L("Der Anbieter war nicht erreichbar. Prüfe Netzwerk und Quelle.","The provider was unreachable. Check the network and source."),
        DiagnosticKind.TlsFailed=>L("Die sichere Verbindung schlug fehl. Prüfe die Adresse und die Systemzeit.","Secure connection failed. Check the address and system clock."),
        DiagnosticKind.Disconnected or DiagnosticKind.Timeout=>L("Die Verbindung wurde unterbrochen oder dauerte zu lange.","The connection dropped or timed out."),
        DiagnosticKind.StreamInvalid=>L("Keine verwertbaren Mediendaten. Prüfe Format und Quelle.","No usable media data. Check format and source."),
        DiagnosticKind.Unauthorized=>L("Der Zugriff wurde abgelehnt. Prüfe die Anmeldung beim Anbieter.","Access denied. Check your provider sign-in."),
        DiagnosticKind.HttpFailed=>L("Der Server meldete einen Fehler. Prüfe die Verbindung.","The server reported an error. Check the connection."),
        DiagnosticKind.UpdateFailed or DiagnosticKind.InstallFailed=>L("Installation oder Update fehlgeschlagen. Öffne Version und Updates.","An installation or update failed. Open Version and updates."),
        DiagnosticKind.ImportFailed=>L("Der Import scheiterte. Prüfe die Quelle und das Listenformat.","Import failed. Check the source and playlist format."),
        DiagnosticKind.QueueFull=>L("Ein Player-Befehl konnte nicht verarbeitet werden.","A playback command could not be processed."),
        DiagnosticKind.ApplicationCrash=>L("Anwendungsfehler. Prüfe die lokale Ereignisfolge.","Application error. Review the local timeline."),
        _=>L("Technischer Fehler. Die Ereignisfolge enthält weitere Hinweise.","Technical error. Review the timeline for further clues.")
    };
    void DiagnosticCenter()
    {
        var journal=Diagnosis.Journal;
        var page=Page19();
        var action=Id17(new Button{HorizontalAlignment=HorizontalAlignment.Stretch},"diagnosis.record",L("Aufzeichnung","Recording"));
        var status=Hint17("");
        var create=Id17(new Button{Content=L("Bericht erstellen und prüfen","Create and review report"),HorizontalAlignment=HorizontalAlignment.Stretch,
            Style=(Style)Application.Current.Resources["AccentButtonStyle"]},"diagnosis.create",L("Diagnosebericht erstellen","Create diagnostic report"));
        void Update()
        {
            var label=journal.Recording?L("Aufzeichnung beenden","Stop recording"):L("Erweiterte Aufzeichnung starten","Start extended recording");
            action.Content=label;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(action,label);
            status.Text=journal.Recording?L("Aufzeichnung läuft. Stelle das Problem nach und kehre hierher zurück. Alle zwei Sekunden werden Messwerte des Hauptplayers ergänzt.",
                "Recording. Reproduce the problem and return here. Main player metrics are captured every two seconds."):
                L("Stelle das Problem während der Aufzeichnung nach. Bild, Ton und Zugangsdaten bleiben außen vor.",
                  "Reproduce the problem while recording. Pictures, sound and credentials are excluded.");
            create.IsEnabled=!journal.Recording&&!diagnosticBusy;
        }
        action.Click+=(_,_)=>{journal.SetRecording(!journal.Recording);Update();};
        page.Children.Add(Hint17(L("Problem eingrenzen","Investigate a problem"),true));
        page.Children.Add(status);page.Children.Add(action);
        if(journal.StorageFailed)page.Children.Add(Hint17(L("Lokales Protokoll nicht verfügbar. Daten dieser Sitzung bleiben im Speicher.","Local log unavailable. This session remains in memory.")));
        void Section(string key,string label,Func<string> details)
        {
            var content=Hint17("");content.IsTextSelectionEnabled=true;
            var section=Id17(new Expander{Header=label,Content=content,HorizontalAlignment=HorizontalAlignment.Stretch,
                HorizontalContentAlignment=HorizontalAlignment.Stretch},"diagnosis."+key,label);
            section.Expanding+=(_,_)=>content.Text=details();
            page.Children.Add(section);
        }
        Section("playback",L("Wiedergabe","Playback"),()=>{
            var values=DiagnosticPlayback();
            return values.Count==0?L("Keine Wiedergabedaten vorhanden.","No playback metrics available."):
                L("Hauptplayer · Momentaufnahme. Ein Strich bedeutet, dass der Wert unbekannt ist. Die Grafik-API belegt keine Hardwaredecodierung.",
                    "Main player snapshot. A dash means unknown. The graphics API does not prove hardware decoding.")+"\n\n"+DetailLines(values);
        });
        Section("connection",L("Verbindung","Connection"),()=>L("Messwerte der laufenden Verbindung. Keine zusätzliche Anfrage an deinen Anbieter.",
            "Measurements from the current connection. No extra request to your provider.")+"\n\n"+DetailLines(DiagnosticConnection()));
        Section("errors",L("Letzte Fehler","Recent errors"),()=>{
            var issues=journal.Recent().Where(x=>x.Kind>=DiagnosticKind.Failure).TakeLast(8).Reverse();
            string lines=string.Join("\n\n",issues.Select(x=>$"{x.Utc.LocalDateTime:g}   ·   {x.Kind} {x.Code}\n"+ExplainDiagnostic(x.Kind)));
            return lines==""?L("Keine Fehler im Protokoll.","No errors logged."):lines;
        });
        page.Children.Add(Entry19("diagnosticSystem","\uE7F4",L("Systeminformationen","System information"),
            L("Windows, Bildschirme, Grafik und Ton","Windows, displays, graphics and sound"),async()=>{
                if(diagnosticBusy)return;
                diagnosticBusy=true;Update();
                try
                {
                    var screen=DiagnosticDisplay();
                    var info=await Task.Run(()=>DiagnosticProbe.Read(journal.Days,false,life.Token)).WaitAsync(TimeSpan.FromSeconds(6));
                    if(closing||!ReferenceEquals(page,RailScroll.Content))return;
                    var body=DialogBody();
                    var text=Hint17(screen+"\n"+DetailLines(info.Values));text.IsTextSelectionEnabled=true;body.Children.Add(text);
                    await Sheet17(L("Systeminformationen","System information"),body);
                }
                catch(Exception){if(!closing)status.Text=L("Systeminformationen konnten nicht gelesen werden.","Could not read system information.");}
                finally{diagnosticBusy=false;create.IsEnabled=!journal.Recording;}
            }));
        page.Children.Add(Hint17(L("Diagnosebericht","Diagnostic report"),true));
        page.Children.Add(Hint17(L("Du wählst aus, prüfst die Vorschau und speicherst lokal. AETHER versendet nichts.",
            "Choose details, review the preview and save locally. AETHER sends nothing.")));
        ComboBox Pick(string key,string title,params string[] items)
        {
            var field=Id17(new ComboBox{Header=title,HorizontalAlignment=HorizontalAlignment.Stretch},"diagnosis."+key,title);
            foreach(string item in items)field.Items.Add(item);
            field.SelectedIndex=0;
            page.Children.Add(field);return field;
        }
        var issue=Pick("issue",L("Was ist passiert?","What happened?"),
            L("Sonstiges","Other"),L("Ton ohne Bild","Sound without video"),L("Bild ohne Ton","Video without sound"),
            L("Anbieter nicht erreichbar","Provider unreachable"),L("Wiedergabe unterbrochen","Playback interrupted"),
            L("Stream startet nicht","Stream will not start"),L("Absturz","Crash"),L("Bildfehler","Display problem"),
            L("Update fehlgeschlagen","Update failed"),L("Import fehlgeschlagen","Import failed"));
        var context=Pick("context",L("Wann tritt es auf?","When does it happen?"),
            L("Unregelmäßig","Intermittently"),L("Beim Start","On startup"),L("Bei jedem Versuch","Every time"),
            L("Beim Senderwechsel","When changing channels"),L("Beim Spulen","When seeking"),L("Im Vollbild","In full screen"),
            L("Bei Live-TV","During live TV"),L("Bei Filmen oder Serien","During video on demand"),L("Nach einem Update","After an update"));
        var note=Id17(new TextBox{Header=L("Kurze Beschreibung · optional","Short description · optional"),MaxLength=220,
            IsSpellCheckEnabled=false,IsTextPredictionEnabled=false,TextWrapping=TextWrapping.Wrap,
            PlaceholderText=L("z. B. Bild schwarz nach Pause","e.g. black video after pause")},"diagnosis.note",L("Beschreibung","Description"));
        page.Children.Add(note);
        var retained=Hint17("");
        void Filter()
        {
            string safe=Diagnosis.Description(note.Text);
            retained.Text=L("Aus deinem Text gelangen nur bekannte Fehlerbegriffe in den Bericht. Übernommen wird ",
                "Only recognised symptom words from your text are included. Kept words ")+(safe==""?"—":safe);
        }
        note.TextChanged+=(_,_)=>Filter();Filter();page.Children.Add(retained);
        CheckBox Check(string key,string text,bool on)
        {
            var box=Id17(new CheckBox{Content=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap},IsChecked=on},"diagnosis."+key,text);
            page.Children.Add(box);return box;
        }
        var extended=Check("history",L("Gesamtes lokales Protokoll einbeziehen","Include full local history"),false);
        page.Children.Add(Hint17(L("Standardmäßig gilt die jüngste Aufzeichnung oder die aktuelle Sitzung. Der Bericht enthält bis zu 160 Ereignisse.",
            "Uses the latest recording or current session by default. Reports include up to 160 events.")));
        var system=Check("system",L("Hardware und Ausgabedaten hinzufügen","Include hardware and output details"),true);
        var windows=Check("events",L("Windows-Fehler zu AETHER hinzufügen","Include Windows errors for AETHER"),false);
        var warning=Hint17("");page.Children.Add(create);page.Children.Add(warning);
        create.Click+=async(_,_)=>{
            if(diagnosticBusy||journal.Recording)return;
            diagnosticBusy=true;Update();action.IsEnabled=false;
            warning.Text=L("Vorschau wird erstellt …","Preparing preview…");
            try
            {
                string description=Join19((string)issue.SelectedItem,(string)context.SelectedItem,Diagnosis.Description(note.Text));
                var report=await PrepareDiagnosticReport(description,extended.IsChecked==true,system.IsChecked==true,windows.IsChecked==true);
                if(!closing&&ReferenceEquals(page,RailScroll.Content)&&railOpen)
                {
                    warning.Text="";
                    await PreviewDiagnosticReport(report);
                }
            }
            catch(Exception){if(!closing)warning.Text=L("Bericht nicht gespeichert. Prüfe den Speicherort und versuche es erneut.","Report not saved. Check the folder and try again.");}
            finally{diagnosticBusy=false;Update();action.IsEnabled=true;}
        };
        page.Children.Add(Hint17(L("Vertraulicher Support","Confidential support"),true));
        page.Children.Add(Hint17(PrivacyWarning()));
        page.Children.Add(ProjectLink("discord",L("Offiziellen Discord öffnen","Open official Discord")));
        page.Children.Add(ProjectLink("security",L("Sicherheitslücke vertraulich melden","Report a vulnerability privately")));
        var limits=Pick("limits",L("Lokale Protokolle · Größe und Aufbewahrung","Local logs · size and retention"),
            L("64 KiB · 1 Tag","64 KiB · 1 day"),L("256 KiB · 7 Tage","256 KiB · 7 days"),L("1 MiB · 14 Tage","1 MiB · 14 days"));
        limits.SelectedIndex=journal.Options;
        limits.SelectionChanged+=(_,_)=>journal.Retention(limits.SelectedIndex);
        page.Children.Add(Hint17(L("AETHER entfernt die ältesten Einträge zuerst, während die App läuft und beim nächsten Start.",
            "AETHER removes older entries first while running and at the next launch.")));
        Update();OpenRail(L("Diagnosecenter","Diagnostics"),page,"diagnosis",500);
    }

    string PrivacyWarning()=>L("Teile Berichte niemals öffentlich auf GitHub oder Discord. Bitte die Moderation auf dem offiziellen Discord ohne Anhang um einen vertraulichen Weg. Prüfe den Empfänger vor dem Versand.",
        "Never post reports publicly on GitHub or Discord. Ask the official Discord moderators for a private channel without attaching anything. Verify the recipient before sending.");
    string DiagnosticDisplay()
    {
        var rect=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Primary).OuterBounds;
        return FormattableString.Invariant($"{rect.Width} × {rect.Height} · {rect.Width/(double)Math.Max(1,rect.Height):0.00}∶1 · {Root.XamlRoot.RasterizationScale*100:0} %");
    }
    async Task<DiagnosticArchive> PrepareDiagnosticReport(string description,bool history,bool hardware,bool windows)
    {
        var journal=Diagnosis.Journal;
        var playback=DiagnosticPlayback();var connection=DiagnosticConnection();
        var profile=new{cfg.AutoUpdates,cfg.BetaUpdates,cfg.Hardware,cfg.Decoder,cfg.Renderer,cfg.Hdr,cfg.BufferMode,
            cfg.Buffer,cfg.Timeout,cfg.Attempts,cfg.Cache,cfg.AudioDelay,cfg.SubDelay,LastCheckUtc=cfg.Checked is >0 and <253402300800?
                DateTimeOffset.FromUnixTimeSeconds(cfg.Checked).ToString("O"):null};
        var build=DiagnosticProbe.Build();
        var screen=hardware?DiagnosticDisplay():null;
        var entries=journal.Recent().Where(x=>history||x.Session==journal.Session).ToArray();
        int mark=Array.FindLastIndex(entries,x=>x.Kind==DiagnosticKind.RecordingStarted);
        if(mark>=0&&!history)
        {
            int end=Array.FindLastIndex(entries,x=>x.Kind==DiagnosticKind.RecordingStopped);
            if(end>mark)entries=entries[mark..(end+1)];
        }
        bool trimmed=entries.Length>160;
        if(trimmed)
        {
            // A long recording must not bury the actual fault under samples.
            var events=entries.Where(x=>x.Kind!=DiagnosticKind.Sample).TakeLast(110).ToArray();
            entries=events.Concat(entries.Where(x=>x.Kind==DiagnosticKind.Sample).TakeLast(160-events.Length))
                .OrderBy(x=>x.Utc).ToArray();
        }
        var last=entries.LastOrDefault(x=>x.Kind>=DiagnosticKind.Failure);
        var summary=string.Join("\n",new[]{"AETHER "+build["AETHER"]+" · "+build["Edition"],"Build "+build["Build"],"Commit "+build["Commit"],
            "",description,"",last==null?L("Kein Fehler protokolliert.","No error logged."):ExplainDiagnostic(last.Kind),
            last==null?"":$"{last.Utc:u} · {last.Kind} {last.Code}",
            L("Ereignisse","Events")+"   "+entries.Length+(entries.Length==0?"":$"   ·   {entries[0].Utc:u} – {entries[^1].Utc:u}"),
            trimmed?L("Auszug mit den jüngsten Ereignissen und Messwerten.","Excerpt with the most recent events and samples."):"",
            L("Verbindung","Connection")+"   "+Join19(connection["Transport"],connection["Format hint"],connection["Protocol"]),
            playback.Count==0?"":Join19(playback["video-format"],playback["width"]+" × "+playback["height"],playback["audio-codec-name"],playback["current-vo"]),
            "",L("Ein Strich bedeutet, dass kein Messwert vorliegt.","A dash means no measured value is available."),PrivacyWarning()});
        DiagnosticProbe.SystemInfo? system=null;
        if(hardware||windows)
        {
            system=await Task.Run(()=>DiagnosticProbe.Read(journal.Days,windows,life.Token,hardware)).WaitAsync(TimeSpan.FromSeconds(8));
        }
        var snapshot=new{Description=description,Build=build,Settings=profile,Display=screen,System=system,
            WindowsEventsRequested=windows,Playback=playback,Connection=connection,TimeUtc=DateTimeOffset.UtcNow};
        return await Task.Run(()=>DiagnosticArchive.Create(summary,snapshot,entries));
    }

    async Task PreviewDiagnosticReport(DiagnosticArchive report)
    {
        var page=DialogBody();
        page.Children.Add(Hint17(L("Alle drei Dateien prüfen","Review all three files"),true));
        var member=Id17(new ComboBox{HorizontalAlignment=HorizontalAlignment.Stretch},"diagnosis.preview",L("Vorschau","Preview"));
        foreach(var name in new[]{"Summary.txt","Diagnosis.json","Timeline.jsonl"})member.Items.Add(name);
        page.Children.Add(member);
        var text=Hint17("");text.IsTextSelectionEnabled=true;text.FontSize=13;
        var scroll=new ScrollViewer{Content=text,MaxHeight=Math.Clamp(Root.ActualHeight*.32,130,320),VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        page.Children.Add(scroll);
        var pages=new StackPanel{Spacing=10,Orientation=Orientation.Horizontal};
        var previous=Id17(new Button{Content="‹"},"diagnosis.previous",L("Vorige Seite","Previous page"));
        var next=Id17(new Button{Content="›"},"diagnosis.next",L("Nächste Seite","Next page"));
        var number=Hint17("");number.VerticalAlignment=VerticalAlignment.Center;
        pages.Children.Add(previous);pages.Children.Add(number);pages.Children.Add(next);page.Children.Add(pages);
        string body="";
        int index=0;
        const int length=4096;
        void Present()
        {
            int count=Math.Max(1,(body.Length+length-1)/length);
            index=Math.Clamp(index,0,count-1);
            text.Text=body[(index*length)..Math.Min(body.Length,(index+1)*length)];
            scroll.ChangeView(null,0,null,true);
            pages.Visibility=Visible(count>1);number.Text=$"{index+1} / {count}";
            previous.IsEnabled=index>0;next.IsEnabled=index<count-1;
        }
        previous.Click+=(_,_)=>{index--;Present();};
        next.Click+=(_,_)=>{index++;Present();};
        var confirm=Id17(new CheckBox{Content=new TextBlock{Text=L("Ich habe den Inhalt geprüft.","I have reviewed the contents."),TextWrapping=TextWrapping.Wrap}},
            "diagnosis.confirm",L("Inhalt geprüft","Contents reviewed"));
        var encrypt=Id17(new CheckBox{Content=L("Bericht verschlüsseln","Encrypt report"),IsChecked=true},"diagnosis.encrypt",L("Verschlüsseln","Encrypt"));
        page.Children.Add(confirm);page.Children.Add(encrypt);
        var mode=Hint17("");page.Children.Add(mode);
        var save=Id17(new Button{HorizontalAlignment=HorizontalAlignment.Stretch,IsEnabled=false,
            Style=(Style)Application.Current.Resources["AccentButtonStyle"]},"diagnosis.export",L("Bericht exportieren","Export report"));
        page.Children.Add(save);
        void Change()
        {
            bool secure=encrypt.IsChecked==true;
            mode.Text=secure?L("Ein einmaliger Schlüssel erscheint nach dem Speichern. Bewahre ihn getrennt auf und übermittle ihn über einen zweiten vertraulichen Weg.",
                "A one-time key appears after saving. Keep it separate and share it through a second private channel."):
                L("Die ZIP-Datei kann jeder lesen, der Zugriff darauf hat.","Anyone with access can read the ZIP file.");
            save.Content=secure?L("Verschlüsselt speichern (.jwe)","Save encrypted (.jwe)"):L("Als ZIP speichern","Save ZIP");
        }
        encrypt.Checked+=(_,_)=>Change();encrypt.Unchecked+=(_,_)=>Change();Change();
        confirm.Checked+=(_,_)=>save.IsEnabled=true;confirm.Unchecked+=(_,_)=>save.IsEnabled=false;
        member.SelectionChanged+=(_,_)=>{
            body=member.SelectedIndex switch{0=>report.Summary,1=>report.Json,_=>report.Timeline};
            index=0;Present();
        };
        member.SelectedIndex=0;
        bool requested=false;
        save.Click+=(_,_)=>{requested=true;currentSheet?.Hide();};
        await Sheet17(L("Bericht prüfen","Review report"),page);
        if(!requested||closing||confirm.IsChecked!=true)return;
        var picker=new FolderPicker();InitializeWithWindow.Initialize(picker,hwnd);picker.FileTypeFilter.Add("*");
        if(await picker.PickSingleFolderAsync() is not {} folder||closing)return;
        string directory=folder.Path;
        if(!Path.IsPathFullyQualified(directory)||directory.StartsWith(@"\\",StringComparison.Ordinal)||
            File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))throw new IOException();
        bool secure=encrypt.IsChecked==true;
        string filename="AETHER-"+BuildNumber.Current.Label+"-"+Guid.NewGuid().ToString("N")[..10]+(secure?".jwe":".zip");
        var done=DialogBody();
        byte[]? secret=secure?RandomNumberGenerator.GetBytes(32):null;
        try
        {
            await Task.Run(()=>{
                var data=report.Export(secret);
                using var output=new FileStream(Path.Combine(directory,filename),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                output.Write(data);output.Flush(true);
            });
            done.Children.Add(Hint17(filename,true));
            if(secret!=null)
            {
                done.Children.Add(Hint17(L("Speichere diesen Schlüssel jetzt getrennt und sicher. AETHER bewahrt keine Kopie auf.",
                    "Save this key separately in a secure place now. AETHER does not keep a copy.")));
                done.Children.Add(Id17(new TextBox{IsReadOnly=true,Text=Base64Url.EncodeToString(secret),TextWrapping=TextWrapping.Wrap},
                    "diagnosis.key",L("Einmaliger Schlüssel","One-time key")));
                done.Children.Add(Hint17(L("Nur über einen zweiten vertraulichen Kanal teilen.","Share through a second confidential channel only.")));
            }
        }
        finally{if(secret!=null)CryptographicOperations.ZeroMemory(secret);}
        done.Children.Add(Hint17(PrivacyWarning()));
        if(!closing)await Sheet17(L("Lokal gespeichert","Saved locally"),done);
    }
}
