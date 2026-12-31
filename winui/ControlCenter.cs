using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Windowing;
using Windows.System;
using System.Globalization;
namespace AETHER;
public sealed partial class MainWindow
{
    bool dialogActive;
    static T Id17<T>(T element,string id,string label) where T:FrameworkElement
    {
        AutomationProperties.SetAutomationId(element,id);
        AutomationProperties.SetName(element,label);
        return element;
    }
    StackPanel DialogBody()=>new(){Spacing=13,Padding=new(0,2,14,10),MinWidth=Math.Min(375,Math.Max(128,Root.ActualWidth-128))};
    TextBlock Hint17(string text,bool strong=false)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,FontSize=strong?17:14,
        FontWeight=strong?Microsoft.UI.Text.FontWeights.SemiBold:Microsoft.UI.Text.FontWeights.Normal,
        Foreground=strong?Paint17("Gold"):Paint17("Quiet")};
    async Task<bool> Sheet17(string title,Panel content,string apply="")
    {
        if(dialogActive||closing)return false;
        // A ScrollContentPresenter can be the visual parent. Keep the actual
        // owner and detach its child before showing a corrected form again.
        var viewport=new ScrollViewer{Content=content,MaxHeight=Math.Max(130,Root.ActualHeight-242),VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        var dialog=new ContentDialog{Title=title,CloseButtonText=apply==""?L("Schließen","Close"):L("Abbrechen","Cancel"),
            PrimaryButtonText=apply,XamlRoot=Root.XamlRoot,Content=viewport};
        var origin=SettingsActive?RailScroll.Content:null;
        var originFocus=origin!=null?Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(Root.XamlRoot) as Control:null;
        double originOffset=origin==null?0:RailScroll.VerticalOffset;
        if(SettingsActive)
        {
            WireAltBack(dialog,()=>{if(currentSheet!=dialog)return false;dialog.Hide();return true;});
            dialog.AddHandler(UIElement.PointerPressedEvent,new Microsoft.UI.Xaml.Input.PointerEventHandler((_,e)=>{
                if(currentSheet!=dialog||e.GetCurrentPoint(dialog).Properties.PointerUpdateKind!=Microsoft.UI.Input.PointerUpdateKind.XButton1Pressed)return;
                e.Handled=true;
                dialog.Hide();
            }),true);
        }
        dialogActive=true;currentSheet=dialog;Clip();
        try{return await dialog.ShowAsync()==ContentDialogResult.Primary;}
        finally
        {
            dialogActive=false;currentSheet=null;viewport.Content=null;dialog.Content=null;
            if(!closing&&origin!=null&&SettingsActive&&ReferenceEquals(origin,RailScroll.Content))
            {
                if(originFocus is {IsLoaded:true,IsEnabled:true})originFocus.Focus(FocusState.Programmatic);
                RailScroll.ChangeView(null,Math.Min(originOffset,RailScroll.ScrollableHeight),null,true);
            }
            Clip();ShowControls();
        }
    }
    enum SoundFields { All, Device, Subtitles }
    async void EditOptions(int section,SoundFields sound=SoundFields.All)
    {
        if(section==1){VideoSettings19();return;}
        var box=DialogBody();var save=new List<Action>();
        void Number(string label,int value,int low,int high,Action<int> update)
        {
            var n=Id17(new NumberBox{Header=label,Minimum=low,Maximum=high,Value=value,
                SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Compact},"pref."+box.Children.Count,label);
            box.Children.Add(n);save.Add(()=>update(double.IsNaN(n.Value)?value:Math.Clamp((int)n.Value,low,high)));
        }
        void Pick(string label,int value,string[] choices,Action<int> update)
        {
            var c=Id17(new ComboBox{Header=label,HorizontalAlignment=HorizontalAlignment.Stretch,MaxWidth=426},"pref."+box.Children.Count,label);
            foreach(var text in choices)c.Items.Add(text);
            c.SelectedIndex=Math.Clamp(value,0,choices.Length-1);
            box.Children.Add(c);save.Add(()=>update(Math.Max(0,c.SelectedIndex)));
        }
        void Flag(string label,bool value,Action<bool> update)
        {
            var item=Id17(new CheckBox{Content=label,IsChecked=value},"pref."+box.Children.Count,label);
            box.Children.Add(item);save.Add(()=>update(item.IsChecked==true));
        }
        string[] titles=[L("Wiedergabe und Verlauf","Playback and history"),L("Bild und Hardware","Video and hardware"),
            L("Audio und Untertitel","Audio and subtitles"),L("Zeitversatz und Aufnahme","Timeshift and recording"),
            L("Sprache und Bedienung","Language and controls")];
        var keys=new Dictionary<string,ComboBox>();
        var draft=cfg with{Keys=new(cfg.Keys)};
        bool auto=state.Auto,subs=state.Subtitles;
        switch(section)
        {
            case 0:
                if(!studio)Flag(L("Letzten Sender beim Start einschalten","Play last channel at startup"),auto,b=>auto=b);
                Flag(L("Verlauf speichern","Save watch history"),draft.History,b=>draft.History=b);
                Flag(L("Nächste Folge automatisch starten","Autoplay next episode"),draft.Next,b=>draft.Next=b);
                Flag(L("Cover und Logos laden","Load artwork and logos"),draft.Artwork,b=>draft.Artwork=b);
                Number(L("Lautstärke in Prozent","Volume in percent"),draft.Volume,0,100,n=>draft.Volume=n);
                Number(L("Zeitlimit in Sekunden","Timeout in seconds"),draft.Timeout,3,180,n=>draft.Timeout=n);
                Number(L("Neue Verbindungsversuche","Connection retries"),draft.Attempts,0,3,n=>draft.Attempts=n);
                break;
            case 2:
                if(sound!=SoundFields.Subtitles)
                {
                    var ids=new List<string>{"auto"};
                    var names=new List<string>{L("Windows-Standard","Windows default")};
                    if(SelectedPlayer is {} player)
                        for(int i=0;i<Math.Min(200,player.Number("audio-device-list/count"));i++)
                        {
                            var id=player.Get($"audio-device-list/{i}/name");
                            if(id.Length==0||ids.Contains(id))continue;
                            string description=player.Get($"audio-device-list/{i}/description");
                            ids.Add(id);names.Add(description.Length>0?description:L("Ausgang ","Output ")+i);
                        }
                    if(!ids.Contains(draft.AudioDevice))
                    {
                        ids.Add(draft.AudioDevice);
                        names.Add(L("Gespeichertes Gerät","Saved device"));
                    }
                    Pick(L("Audioausgabe","Output device"),ids.IndexOf(draft.AudioDevice),names.ToArray(),i=>draft.AudioDevice=ids[i]);
                    box.Children.Add(Hint17(L("Die verfügbaren Ausgänge erscheinen während der Wiedergabe.","Available outputs appear during playback.")));
                }
                if(sound==SoundFields.Device){titles[2]=L("Audioausgabe","Output device");break;}
                if(sound==SoundFields.Subtitles)titles[2]=L("Untertitel","Subtitles");
                Flag(L("Untertitel standardmäßig anzeigen","Show subtitles by default"),subs,b=>subs=b);
                Number(L("Schriftgröße","Font size"),draft.SubSize,8,140,n=>draft.SubSize=n);
                Number(L("Position in Prozent","Position in percent"),draft.SubPos,0,100,n=>draft.SubPos=n);
                Number(L("Untertitelverzögerung in ms","Subtitle delay in ms"),draft.SubDelay,-60000,60000,n=>draft.SubDelay=n);
                string[] colors=["#FFFFFF","#FFDC64","#BCEAFF","#B2FFBB"];
                Pick(L("Schriftfarbe","Text colour"),Array.IndexOf(colors,draft.SubColor),[L("Weiß","White"),L("Gelb","Yellow"),L("Hellblau","Sky blue"),L("Grün","Green")],i=>draft.SubColor=colors[i]);
                break;
            case 3:
                Number(L("Vorlauf in Minuten","Minutes before"),draft.Before,0,120,n=>draft.Before=n);
                Number(L("Nachlauf in Minuten","Minutes after"),draft.After,0,120,n=>draft.After=n);
                Pick(L("Pufferprofil","Buffer profile"),draft.BufferMode,["Auto",L("Niedrige Latenz","Low latency"),L("Ausgewogen","Balanced"),L("Stabil","Stable"),L("Manuell","Manual")],i=>draft.BufferMode=i);
                var profile=(ComboBox)box.Children.Last();
                Number(L("Manueller Puffer in Sekunden","Manual buffer in seconds"),draft.Buffer,1,120,n=>draft.Buffer=n);
                var manualBuffer=(NumberBox)box.Children.Last();
                manualBuffer.IsEnabled=profile.SelectedIndex==4;
                profile.SelectionChanged+=(_,_)=>manualBuffer.IsEnabled=profile.SelectedIndex==4;
                box.Children.Add(Hint17(L("Windows regelt den Wiedergabepuffer automatisch. Profil und Sekundenwert werden gespeichert, wirken sich in dieser Vorschau aber nicht aus.",
                    "Windows manages playback buffering automatically. The profile and duration are saved but have no effect in this preview.")));
                Number(L("Zeitversatz in MiB","Timeshift cache in MiB"),draft.Cache,8,1024,n=>draft.Cache=n);
                box.Children.Add(Hint17(L("Für den Zeitversatz nutzt AETHER pro Stream höchstens 48 MiB. Änderungen gelten ab dem nächsten Stream.",
                    "AETHER uses up to 48 MiB per stream for timeshifting. Changes apply to the next stream.")));
                if(!studio)
                {
                    var path=new TextBox{Header=L("Ordner für Aufnahmen","Recording folder"),Text=draft.Folder};
                    box.Children.Add(path);save.Add(()=>draft.Folder=path.Text.Trim());
                }
                else box.Children.Add(Hint17(L("Beispielaufnahmen bleiben im separaten Beispielprofil.","Sample recordings stay in the separate sample profile.")));
                box.Children.Add(Hint17(L("Eine Sofortaufnahme nutzt die laufende Verbindung. Ein Senderwechsel beendet die Aufnahme.","Instant recording reuses the active connection. Changing the channel stops the recording.")));
                break;
            case 4:
                Pick(L("Sprache ab nächstem Start","Language on next start"),draft.Language=="de"?1:draft.Language=="en"?2:0,
                    ["Windows ("+DisplayLanguage.Windows().DisplayName+")","Deutsch","English"],i=>draft.Language=new[]{"system","de","en"}[i]);
                Flag(L("Bewegung reduzieren","Reduce motion"),draft.Motion!=0,b=>draft.Motion=b?2:0);
                box.Children.Add(Hint17(L("Tastenkürzel","Keyboard shortcuts"),true));
                var choices=new[]{"Space","Left","Right","PageUp","PageDown","F","M","J","K","R","T","U","V","X","Z"};
                foreach(var (id,name) in new (string,string)[]{("pause","Pause"),("back",L("Zurückspulen","Rewind")),("forward",L("Vorspulen","Forward")),
                    ("previous",L("Vorheriger Sender","Previous channel")),("next",L("Nächster Sender","Next channel")),("mute",L("Stumm","Mute")),("fullscreen",L("Vollbild","Fullscreen"))})
                {
                    var possible=choices.Append(cfg.Keys[id]).Distinct().ToArray();
                    Pick(name,Array.IndexOf(possible,cfg.Keys[id]),possible,i=>draft.Keys[id]=possible[i]);
                    keys[id]=(ComboBox)box.Children.Last();
                }
                break;
        }
        TextBlock? problem=null;
        void Feedback(string text)
        {
            if(problem==null){problem=Hint17(text,true);box.Children.Insert(0,problem);}
            else problem.Text=text;
        }
        while(await Sheet17(titles[section],box,L("Speichern","Save")))
        {
            foreach(var action in save)action();
            if(keys.Count!=0&&keys.Values.Select(c=>c.SelectedItem).Distinct().Count()!=keys.Count)
            {Feedback(L("Jede Taste nur einmal vergeben.","Choose a different key for each action."));continue;}
            if(section==3&&!studio&&(!Path.IsPathFullyQualified(draft.Folder)||!Network.Local(draft.Folder)))
            {Feedback(L("Vollständigen lokalen Pfad eingeben.","Enter a full local folder path."));continue;}
            try
            {
                bool outputChanged=cfg.AudioDevice!=draft.AudioDevice;
                db.Save(draft);
                foreach(var field in typeof(Settings).GetProperties().Where(x=>x.CanWrite))field.SetValue(cfg,field.GetValue(draft));
                bool changedSubs=state.Subtitles!=subs;
                if(changedSubs)state.ManualOff=false;
                state.Auto=auto;state.Subtitles=subs;
                SaveState();
                if(section==0){Volume.Value=cfg.Volume;RefreshHistory();}
                if(section==2&&SelectedPlayer is {} p)
                {
                    if(outputChanged)p.Set("audio-device",cfg.AudioDevice);
                    if(sound!=SoundFields.Device)
                    {
                        p.Set("sub-delay",cfg.SubDelay/1000d);
                        PositionTracks(p,FocusedTile?.Surface??plane);p.Set("sub-font-size",cfg.SubSize);p.Set("sub-color",cfg.SubColor);
                        if(changedSubs)Choose(p,DefaultSubtitles,true);
                    }
                }
            }
            catch(Exception e) when(Fault.Recoverable(e)){Notice("AETHER",Ui.Error(e));}
            return;
        }
    }

    void PlayerTools()
    {
        if(SelectedPlayer is not {} p)
        {
            // Keep the layout picker reachable when a secondary stream has failed.
            if(IsLive&&!mini)LayoutMenu(PlayerMenu);
            return;
        }
        var rows=new List<PlayerChoice>();
        void Link(string id,string name,string icon,Action run)=>rows.Add(new(id,name,false,run,true,icon));
        if(IsLive)
        {
            Group18(rows,L("Fernsehen","Television"));
            Link("programme",L("Als Nächstes   ·   G","Up next   ·   G"),"\uE787",ToggleQuick);
            Link("record",capture==null?L("Aufnahme starten","Record now"):L("Aufnahme beenden","Stop recording"),"\uE7C8",ToggleCapture);
            Link("record.plan",L("Aufnahme planen","Schedule recording"),"\uE823",()=>{if(SelectedChannel is {} item)PlanRecording(item);});
            Link("library.recordings",L("Aufnahmen","Recordings"),"\uE8B2",Recordings);
            if(!mini)Link("mosaic","MultiView","\uE80A",()=>LayoutMenu(PlayerMenu));
        }
        else
        {
            if(p.Number("chapter-list/count")>0)Link("chapters",L("Kapitel","Chapters"),"\uE8FD",()=>
            {
                var chapters=new List<PlayerChoice>();
                for(int i=0;i<Math.Min(256,p.Number("chapter-list/count"));i++)
                {
                    var prefix=$"chapter-list/{i}/";
                    double time=p.Number(prefix+"time");
                    Action18(chapters,"chapter."+i,Stamp(time)+"   "+p.Get(prefix+"title"),false,()=>SeekTo(time));
                }
                PresentOptions(chapters,PlayerMenu,L("Kapitel","Chapters"),p);
            });
            if(!mini&&PreviousEpisode.Visibility!=Visibility.Visible)
            {
                if(previousInSeries is {} prev)Link("episode.previous",L("Vorherige Folge","Previous episode"),"\uE892",()=>PlayItem(prev));
                if(nextInSeries is {} next)Link("episode.next",L("Nächste Folge","Next episode"),"\uE893",()=>PlayItem(next));
            }
        }
        Group18(rows,L("Wiedergabe","Playback"));
        if(!mini&&tiles.Count==0)Link("mini",L("Mini-Player   ·   P","Mini player   ·   P"),"\uEE40",ToggleMini);
        if(CaptionsButton.Visibility!=Visibility.Visible)
            Link("captions",L("Ton und Untertitel","Audio and subtitles"),"\uE7F0",()=>TracksMenu(PlayerMenu));
        Link("picture",L("Bildformat","Picture size")+"   ·   "+ModeLabel(p.Get("aether-framing")),"\uE9A6",()=>PictureMenu(PlayerMenu));
        Link("playback.info",L("Wiedergabeinformationen   ·   I","Playback information   ·   I"),"\uE946",PlaybackInfo);
        Group18(rows,L("Erweitert","Advanced"));
        Link("engine.options",L("Decoder und Videoausgabe","Decoder and video output"),"\uE7F4",()=>EditOptions(1));
        Link("playback.export",L("Wiedergabedaten speichern","Save playback statistics"),"\uE9D9",()=>{ExportStats();Notice("AETHER","Playback-Stats.json");});
        if(!IsLive)Link("library.recordings",L("Aufnahmen","Recordings"),"\uE8B2",Recordings);
        PresentOptions(rows,PlayerMenu,L("Weitere Optionen","More options"),p);
    }

    void TracksMenu(FrameworkElement anchor)
    {
        if(SelectedPlayer is not {} p)return;
        var rows=new List<PlayerChoice>();
        rows.Add(new("tracks.captions",L("Untertitel auswählen","Choose subtitles"),false,()=>CaptionMenu(anchor),true,"\uE7F0"));
        Group18(rows,L("Tonspur","Audio track"));
        string selected=p.Get("aid");
        void Add(string id,string name)=>Action18(rows,"audio."+id,name,selected==id,()=>
        {
            if(!p.Set("aid",id))Busy();
            else Notice(L("Tonspur","Audio track"),name);
        });
        int count=0;
        for(int j=0;j<Math.Min(256,p.Number("track-list/count"));j++)
        {
            string key="track-list/"+j+"/";
            if(p.Get(key+"type")!="audio")continue;
            var description=string.Join(" · ",new[]{"title","lang","codec"}.Select(field=>p.Get(key+field)).Where(v=>v.Length>0).Distinct());
            Add(p.Get(key+"id"),++count+"   "+description);
        }
        Add("auto",L("Automatisch","Automatic"));Add("no",L("Aus","Off"));
        PresentOptions(rows,anchor,L("Ton und Untertitel","Audio and subtitles"),p);
    }
    void Recordings()=>ShowRecordingLibrary();
    ContentDialog? currentSheet;
    static readonly Lazy<Dictionary<string,string>> WebLinks=new(()=>
    {
        using var stream=typeof(MainWindow).Assembly.GetManifestResourceStream("AETHER.links")!;
        return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,string>>(stream)!;
    });
    HyperlinkButton ProjectLink(string key, string title)=>Id17(
        new HyperlinkButton{Content=title,NavigateUri=new Uri(WebLinks.Value[key])},"project."+key,title);
    async void AboutPlayer()
    {
        var body=DialogBody();
        body.Children.Add(Hint17("AETHER BETA 1.0   ·   "+typeof(MainWindow).Assembly.GetCustomAttributes(false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().First().InformationalVersion.Split('+')[0],true));
        body.Children.Add(Hint17(L("Freier Mediaplayer für deine eigenen Quellen. AETHER enthält keine Sender oder Abonnements.",
            "A free media player for your sources. AETHER includes no channels or subscriptions.")));
        body.Children.Add(Hint17(L("Diese Beta hat keine Windows-Herausgebersignatur. AETHER prüft Update-Signaturen separat.","This beta has no Windows publisher signature. AETHER verifies update signatures separately.")));
        body.Children.Add(Hint17("Every channel. One place.   ·   © AETHER contributors"));
        body.Children.Add(Hint17("AETHER ENGINE   ·   "+BuildNumber.Current.Label+"   ·   GPL-3.0-or-later"));
        body.Children.Add(Hint17(L("Wiedergabe mit Windows Media Foundation. Lizenztexte im Programmordner unter LICENSE und THIRD_PARTY_NOTICES.md.","Windows Media Foundation playback. See LICENSE and THIRD_PARTY_NOTICES.md in the application folder.")));
        body.Children.Add(ProjectLink("repository", "GitHub   ·   GPL-3.0-or-later"));
        body.Children.Add(ProjectLink("downloads", L("Downloads und Quellcode","Downloads and source code")));
        body.Children.Add(ProjectLink("onlineNotes", L("Neuerungen","Release notes")));
        body.Children.Add(ProjectLink("privacy", L("Datenschutz","Privacy")));
        await Sheet17(L("Über AETHER","About AETHER"),body);
    }
    async void Help17()
    {
        var body=DialogBody();
        foreach(var (title,details) in new[]{
            (L("Lokale Dateien","Local files"),L("Strg+O öffnet eine Audio- oder Videodatei. A wechselt die Tonspur, I zeigt die Wiedergabedaten.","Press Ctrl+O to open audio or video, A for the next audio track and I for playback details.")),
            (L("Wie beende ich die Wiedergabe?","How do I stop playback?"),L("Beenden oder Strg+S schließt das Video. Aufnahmen laufen weiter. Das rote Symbol beendet den Sofortmitschnitt separat. Leertaste pausiert, F11 wechselt das Vollbild.","Stop or Ctrl+S closes playback. Recordings continue. Use the red button to finish the instant recording separately. Space pauses and F11 toggles full screen.")),
            (L("Wie komme ich zurück?","How do I return?"),L("„Zur Wiedergabe“ bringt dich zum Video. In den Einstellungen gehst du mit Alt+Links oder Esc einen Schritt zurück. „Übersicht“ zeigt alle Kategorien.","Choose Return to player to see your video. In settings, Alt+Left or Esc goes back one step. Overview shows all categories.")),
            (L("Kein Bild oder Ton?","No picture or sound?"),L("Prüfe die Tonspur unter „Ton und Untertitel“. In schmalen Fenstern findest du die Auswahl unter „Weitere Optionen“. Der Bildtest steht unter Einstellungen › Wiedergabe.","Check the track under Audio and subtitles. In narrow windows, look under More options. Run the video check under Settings › Playback.")),
            (L("Wo ist das Programm?","Where are the listings?"),L("Unter Quellen & Programm die Programmdaten suchen. Sender ohne eindeutige Kennung kannst du selbst zuordnen.","Find TV listings under Sources & guide. Link ambiguous channels manually.")),
            (L("Wie passe ich das Bild an?","How do I fit the picture?"),L("Strg+0 schaltet auf Automatik. Strg+Umschalt+1, 2 oder 3 wählt Einpassen, Ausfüllen oder Kino-Zoom.","Ctrl+0 selects automatic framing. Ctrl+Shift+1, 2 or 3 selects Fit, Fill or Cinema zoom.")),
            (L("Warum bleibt ein Bild leer?","Why is a tile empty?"),L("Jedes Bild benötigt eine freie Verbindung. Eine kleinere Ansicht wählen oder unter Quellen die Daten prüfen.","Each tile needs a free connection. Select fewer tiles or check the source.")),
            (L("Wie komme ich zurück zu Live?","How do I go live?"),L("Ende drücken. Der Puffer gilt für den laufenden Sender. Aufnahmen findest du unter Einstellungen.","Press End. The buffer belongs to this channel. Open Recordings from Settings."))})
        {body.Children.Add(Hint17(title,true));body.Children.Add(Hint17(details));}
        body.Children.Add(Hint17(L("Hilfe und Kontakt","Help and support"),true));
        body.Children.Add(Hint17(L("Bitte das AETHER-Team auf Discord zuerst um einen privaten Kontakt. Veröffentliche niemals Diagnoseberichte, Zugangsdaten oder Playlist-Links.",
            "Ask the AETHER team on Discord for a private contact first. Never post reports, credentials or playlist links in public.")));
        foreach(var (label,key) in new[]{
            (L("Erste Schritte","Getting started"),"onlineDocs"),("FAQ","onlineFaq"),("Roadmap","publicRoadmap"),
            (L("Fehler melden und Wünsche einreichen","Report a bug or suggest a feature"),"issues"),
            (L("Fragen und Antworten","Ask the community"),"discussions"),("Discord","discord"),
            (L("Sicherheitshinweise und vertrauliche Meldung","Security policy and private reports"),"security"),
            (L("Datenschutz","Privacy"),"privacy")})
            body.Children.Add(ProjectLink(key,label));
        await Sheet17(L("Hilfe und FAQ","Help and FAQ"),body);
    }
}
