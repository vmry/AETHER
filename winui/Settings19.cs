using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
namespace AETHER;
public sealed partial class MainWindow
{
    Button Entry19(string key,string icon,string label,string summary,Action open)
    {
        var line=new Grid{ColumnSpacing=12};
        line.ColumnDefinitions.Add(new(){Width=new GridLength(23)});line.ColumnDefinitions.Add(new());
        line.ColumnDefinitions.Add(new(){Width=new GridLength(14)});
        line.Children.Add(new FontIcon{Glyph=icon,FontSize=17,Foreground=Paint17("Gold")});
        var text=new StackPanel{Spacing=2};
        text.Children.Add(new TextBlock{Text=label,FontWeight=Microsoft.UI.Text.FontWeights.SemiBold,FontSize=15,TextWrapping=TextWrapping.Wrap});
        if(summary.Length>0){var description=Hint17(summary);description.FontSize=13;text.Children.Add(description);}
        Grid.SetColumn(text,1);line.Children.Add(text);
        var arrow=new FontIcon{Glyph="\uE76C",Foreground=Paint17("Quiet"),FontSize=12};
        Grid.SetColumn(arrow,2);line.Children.Add(arrow);
        var b=Id17(new Button{Content=line,HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch,
            Padding=new(13,11,13,12),CornerRadius=new(8),BorderThickness=new(0)},"settings."+key,label);
        if(summary.Length>0)Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(b,summary);
        b.GotFocus+=(_,_)=>{if(SettingsActive)settingsPlaces[panelId]=(RailScroll.VerticalOffset,"settings."+key);};
        b.Click+=(_,_)=>open();Hover19(b);return b;
    }
    StackPanel Page19()=>new(){Spacing=11};
    void SettingsOverview()
    {
        var list=new StackPanel{Spacing=8};
        string hint=L("Einstellungen suchen","Search settings");
        var search=Id17(new TextBox{PlaceholderText=hint,Margin=new(0,0,0,8),IsSpellCheckEnabled=false,
            IsTextPredictionEnabled=false,MaxLength=128,Text=settingsFilter},"settings.find",hint);
        list.Children.Add(search);
        var topics=new List<(Button Button,string Id,string Terms)>();
        void Add(string id,string icon,string title,string sub,string tags)
        {
            var b=Entry19(id,icon,title,sub,()=>OpenSettingsCategory(id));
            topics.Add((b,id,title+" "+sub+" "+tags));list.Children.Add(b);
        }
        Add("general","\uE713",L("Allgemein","General"),L("Sprache, Uhr und Bedienung","Language, clock and controls"),"Datum Zeit date time motion shortcuts Bewegung Tastenkürzel Start Verlauf startup history Autoplay");
        Add("video","\uE768",L("Wiedergabe","Playback"),L("Bild, Decoder und Verlauf","Picture, decoder and history"),"Grafik Hardware Renderer HDR Direct3D Abspielen GPU CPU Zoom Video Automatik Bildformat Wiedergabe prüfen Datei öffnen file check retry timeout Lautstärke volume Verbindung Cover connection artwork");
        Add("sound","\uE767",L("Ton & Untertitel","Sound & subtitles"),L("Audioausgabe, Textgröße und Position","Output device, font size and position"),"Audio Gerät Schriftfarbe Schriftgröße speakers captions Farbe colour Verzögerung delay");
        Add("sources","\uE8B7",L("Quellen & Programm","Sources & guide"),L("Senderlisten und Programmdaten","Channels and TV listings"),"EPG TV Playlist M3U Xtream XMLTV Quelle hinzufügen verwalten manage");
        Add("recordings","\uE7C8",L("Aufnahmen","Recordings"),L("Speicherort, Zeitversatz und Puffer","Location, timeshift and buffer"),"cache record Ordner Latenz latency Vorlauf Nachlauf");
        if(!studio)Add("profile","\uE74E",L("Sicherung und Wiederherstellung","Backup and restore"),
            L("Profil und Einstellungen","Profile and settings"),"backup import export trbackup trconfig Profil sichern");
        Add("help","\uE897",L("Hilfe & Support","Help & support"),L("FAQ, Diagnose und Version","FAQ, diagnostics and version"),"Updates Discord GitHub Lizenz Datenschutz licence about contact privacy Kontakt Sicherheit security Fehlerbericht Log export troubleshooting");
        var empty=Hint17(L("Kein Treffer. Versuche „Bild“ oder „EPG“.","No results. Try “Picture” or “EPG”."));empty.Visibility=Visibility.Collapsed;
        list.Children.Add(empty);
        var quick=new StackPanel{Spacing=8,Margin=new(0,11,0,0)};
        if(current!=null)quick.Children.Add(Entry19("stop","\uE71A",L("Wiedergabe beenden","Stop playback"),"",()=>{CloseRail();StopPlayback();}));
        if(studio)quick.Children.Add(Entry19("leave","\uE8BB",L("Beispiele verlassen","Exit samples"),"",()=>SwapWindow(false)));
        list.Children.Add(quick);
        void Filter()
        {
            settingsFilter=search.Text;
            var terms=settingsFilter.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            foreach(var (button,_,tags) in topics)button.Visibility=Visible(terms.All(term=>tags.Contains(term,StringComparison.CurrentCultureIgnoreCase)));
            quick.Visibility=Visible(terms.Length==0);
            empty.Visibility=Visible(topics.All(t=>t.Button.Visibility!=Visibility.Visible));
        }
        Filter();
        search.TextChanged+=(_,_)=>{
            if(!ReferenceEquals(RailScroll.Content,list)||search.Text==settingsFilter)return;
            Filter();
            RailScroll.ChangeView(null,0,null,true);
        };
        search.KeyDown+=(_,e)=>{
            if(e.Key!=Windows.System.VirtualKey.Enter||e.KeyStatus.WasKeyDown)return;
            Filter();
            var first=topics.FirstOrDefault(t=>t.Button.Visibility==Visibility.Visible);
            if(first.Button==null)return;
            e.Handled=true;
            first.Button.Focus(FocusState.Programmatic);
            OpenSettingsCategory(first.Id);
        };
        OpenRail(L("Einstellungen","Settings"),list,"settings");
    }
    void SoundSettings()
    {
        var page=Page19();
        page.Children.Add(Entry19("output","\uE767",L("Audioausgabe","Output device"),L("Windows-Standard oder Wiedergabegerät","Windows default or a playback device"),()=>EditOptions(2,SoundFields.Device)));
        page.Children.Add(Entry19("captions","\uE7F0",L("Untertitel","Subtitles"),L("Standard, Schrift, Position und Verzögerung","Default, font, position and timing"),()=>EditOptions(2,SoundFields.Subtitles)));
        OpenRail(L("Ton & Untertitel","Sound & subtitles"),page,"sound");
    }
    void RecordingSettings()
    {
        var page=Page19();
        page.Children.Add(Entry19("files","\uE8B2",L("Meine Aufnahmen","My recordings"),L("Planen, abspielen und verwalten","Schedule, play and manage"),Recordings));
        page.Children.Add(Entry19("timeshift","\uE823",L("Zeitversatz und Aufnahme","Timeshift and recording"),L("Puffer, Vorlauf und Nachlauf","Buffer and recording margins"),()=>EditOptions(3)));
        OpenRail(L("Aufnahmen","Recordings"),page,"recordings");
    }
    void HelpSettings()
    {
        var page=Page19();
        page.Children.Add(Entry19("faq","\uE897",L("Hilfe und FAQ","Help and FAQ"),L("Anleitung, Support und Kontakt","Guide, support and contact"),Help17));
        page.Children.Add(Entry19("diagnosis","\uE9D9",L("Diagnosecenter","Diagnostics"),L("Probleme untersuchen und privat teilen","Investigate a problem and share privately"),DiagnosticCenter));
        page.Children.Add(Entry19("updates","\uE895",L("Version und Updates","Version and updates"),"",ShowUpdates));
        page.Children.Add(Entry19("about","\uE946",L("Über AETHER","About AETHER"),L("Lizenz und Datenschutz","Licence and privacy"),AboutPlayer));
        OpenRail(L("Hilfe & Support","Help & support"),page,"help");
    }
    void General19()
    {
        var body=Page19();
        var clock=Id17(new ComboBox{Header=L("Uhr in der Fensterleiste","Clock in title bar"),HorizontalAlignment=HorizontalAlignment.Stretch},"settings.clock",L("Uhr","Clock"));
        clock.Items.Add(L("Datum und Uhrzeit","Date and time"));clock.Items.Add(L("Nur Uhrzeit","Time only"));clock.Items.Add(L("Aus","Off"));
        clock.SelectedIndex=Math.Clamp(state.ClockStyle,0,2);
        clock.SelectionChanged+=(_,_)=>{state.ClockStyle=clock.SelectedIndex;SaveState();Layout();RefreshClock(DateTime.Now,true);};
        body.Children.Add(clock);
        body.Children.Add(Entry19("language","\uE775",L("Sprache und Bedienung","Language and controls"),L("Bewegung und Tastenkürzel","Motion and keyboard shortcuts"),()=>EditOptions(4)));
        body.Children.Add(Entry19("history","\uE823",L("Start und Verlauf","Startup and history"),L("Lautstärke, Cover und Verbindung","Volume, artwork and connection"),()=>EditOptions(0)));
        body.Children.Add(Hint17(L("Strg+1 bis 5   Bereiche wechseln\nStrg+,   Einstellungen\nStrg+K   Suchen\nStrg+G   Live-Kategorien\nStrg+Eingabe   Zur Wiedergabe\nStrg+S   Wiedergabe beenden\nI   Wiedergabeinfo\nAlt+Links oder Esc   Zurück in den Einstellungen",
            "Ctrl+1 to 5   Switch sections\nCtrl+,   Settings\nCtrl+K   Search\nCtrl+G   Live categories\nCtrl+Enter   Return to player\nCtrl+S   Stop playback\nI   Playback info\nAlt+Left or Esc   Back in settings")));
        OpenRail(L("Allgemein","General"),body,"general");
    }
    void Sources19()
    {
        var page=Page19();
        if(studio)
        {
            page.Children.Add(Hint17(L("Die Beispiele verwenden lokale Programmdaten. Verlasse die Beispiele, um eine eigene Quelle zu verbinden.","Samples use local listings. Leave samples to connect your own source.")));
            page.Children.Add(Entry19("connect","\uE8B7",L("Beispiele verlassen","Exit samples"),"",()=>SwapWindow(false)));
        }
        else
        {
            page.Children.Add(Entry19("epg","\uE787",L("Programmdaten suchen","Find TV listings"),"EPG · XMLTV",()=>OpenProgramData()));
            page.Children.Add(Entry19("manage","\uE8B7",L("Quellen verwalten","Manage sources"),"M3U · Xtream",ManageSources));
        }
        OpenRail(L("Quellen & Programm","Sources & guide"),page,"sources");
    }
}
