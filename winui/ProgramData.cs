using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace AETHER;

public sealed partial class MainWindow
{
    static readonly string[] ListingTypes=[".xml",".xmltv",".gz",".zip"];
    static void GuideDrop(FrameworkElement target,Action<string> receive,Action rejected)
    {
        target.AllowDrop=true;
        target.DragOver+=(_,e)=>{
            e.AcceptedOperation=e.DataView.Contains(StandardDataFormats.StorageItems)?DataPackageOperation.Copy:DataPackageOperation.None;
            e.Handled=true;
        };
        target.Drop+=async (_,e)=>{
            e.Handled=true;
            var deferral=e.GetDeferral();
            try
            {
                if(e.DataView.Contains(StandardDataFormats.StorageItems)&&
                    await e.DataView.GetStorageItemsAsync() is [StorageFile file]&&Network.Local(file.Path)&&
                    ListingTypes.Contains(file.FileType,StringComparer.OrdinalIgnoreCase))receive(file.Path);
                else rejected();
            }
            catch(Exception ex)when(Fault.Recoverable(ex)){rejected();}
            finally{deferral.Complete();}
        };
    }

    readonly Dictionary<string,(long Attempt,string Reason)> guideRuns=new();
    ListingsRail? listings;
    bool updatesScheduled;
    bool ListingsBusy => guideRuns.Values.Any(run => run.Reason == "loading");
    async void StartProgramUpdates()
    {
        if(updatesScheduled||studio||closing)return;
        updatesScheduled=true;
        var ct=life.Token;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(15),ct);
            while(!ct.IsCancellationRequested)
            {
                if(cfg.Setup&&area!="setup")
                {
                    List<Source> all=[];
                    try{all=await Task.Run(db.Sources,ct);}
                    catch(Exception ex)when(Fault.Recoverable(ex)){ }
                    foreach(var s in all.OrderBy(x=>x.SharedGuide.Length>0))
                    {
                        if(ct.IsCancellationRequested||area=="setup")break;
                        if(!s.Enabled||!s.ListingsEnabled||s.GuideHours<=0||import.LoadingGuide(s.Id))continue;
                        long last=Math.Max(s.GuideUpdated,guideRuns.GetValueOrDefault(s.Id).Attempt);
                        if(Clock.Now-Math.Max(last,s.GuideUpdated==0?s.Updated:0)<s.GuideHours*3600L)continue;
                        await RunListings(s.Id,false);
                    }
                }
                await Task.Delay(TimeSpan.FromMinutes(1),ct);
            }
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){ }
    }

    string GuideIssue(string reason)=>reason switch{
        "guideNone"=>L("Die Senderliste enthält keinen Programmverweis. Wähle eine XMLTV-Datei oder einen eigenen Link.",
            "The playlist has no guide link. Choose an XMLTV file or enter your own link."),
        "guideBusy"=>L("Die Aktualisierung läuft bereits.","Already updating."),
        "guideEmpty"=>L("Keine aktuellen oder kommenden Sendungen gefunden. Vorhandene Daten bleiben erhalten.",
            "No current or upcoming programmes found. Existing listings are safe."),
        "guideMismatch"=>L("Keine passende Senderkennung gefunden. Der bisherige Stand bleibt erhalten.",
            "No matching channel found. Previous listings have been kept."),
        "guideChanged"=>L("Quelle geändert. Bitte versuche es erneut.","The source changed. Please try again."),
        "xml"=>L("Die Programmdatei ist beschädigt. Vorhandene Daten bleiben erhalten.","The guide file is damaged. Existing listings are safe."),
        "cancel"=>L("Abgebrochen. Vorhandene Daten bleiben erhalten.","Cancelled. Existing listings are safe."),
        _=>L("Programm nicht verfügbar. Prüfe die Quelle oder wähle eine Datei. Fernsehen bleibt möglich.",
            "Listings are unavailable. Check your source or choose a file. You can still watch TV.")
    };

    async Task RunListings(string id,bool discover,string? manual=null,string? reuse=null,CancellationToken cancel=default)
    {
        if(closing||studio||applyingUpdate||import.LoadingGuide(id)||guideRuns.GetValueOrDefault(id).Reason=="loading")return;
        using var operation=CancellationTokenSource.CreateLinkedTokenSource(life.Token,cancel);
        guideRuns[id]=(Clock.Now,"loading");
        listings?.Busy(id);
        string reason="";
        try
        {
            await Task.Run(()=>import.RefreshListings(id,operation.Token,discover,manual,reuse),operation.Token);
        }
        catch(Exception ex)when(Fault.Recoverable(ex))
        {
            reason=ex switch{Fault f=>f.Message,System.Xml.XmlException or InvalidDataException=>"xml",
                OperationCanceledException=>"cancel",_=>"failed"};
        }
        guideRuns[id]=(Clock.Now,reason);
        if(closing)return;
        if(reason.Length==0)
        {
            if(welcome!=null&&db.Sources().FirstOrDefault(s=>s.Id==id) is {} source)welcome.ListingsChanged(source);
            await RefreshStations("");
        }
        if(!closing&&listings?.Current==id)
            await listings.Load(id,reason==""?L("Programm aktualisiert","Guide updated"):GuideIssue(reason));
    }

    void OpenProgramData(string? sourceId=null,string? stationId=null)
    {
        if(closing)return;
        if(studio)
        {
            var demo=Page19();
            demo.Children.Add(Hint17(L("Die Beispiele nutzen einen lokalen Programmplan. Eigene Programmdaten lassen sich nach dem Verlassen der Beispiele verbinden.","Samples use local listings. Leave samples to set up your own guide.")));
            demo.Children.Add(Entry19("leaveDemo","\uE8B7",L("Beispiele verlassen","Exit samples"),"",()=>SwapWindow(false)));
            OpenRail(L("Programmdaten","TV listings"),demo,"listings");return;
        }
        var page=listings=new ListingsRail(this,stationId);
        OpenRail(L("Programmdaten","TV listings"),page.Body,"listings",482);
        _=page.Load(sourceId);
    }

    sealed class ListingsRail
    {
        readonly MainWindow host;
        string? selectedStation;
        internal string? Current{get;private set;}
        internal readonly StackPanel Body=new(){Spacing=15};
        readonly StackPanel actions=new(){Spacing=12};
        readonly TextBlock notice=new(){FontSize=14,TextWrapping=TextWrapping.Wrap};
        readonly StackPanel activity=new(){Spacing=7};
        readonly ProgressBar progress=new(){IsIndeterminate=true,Height=3};
        readonly Button cancel;
        CancellationTokenSource? active;
        int revision;
        bool Alive=>!host.closing&&host.listings==this&&host.railOpen&&host.panelId=="listings";
        string L(string de,string en)=>host.L(de,en);
        static TextBlock Text(string text,double size=14,bool strong=false)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,
            FontSize=size,FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal};
        static T Id<T>(T c,string id,string name) where T:FrameworkElement
        {
            AutomationProperties.SetAutomationId(c,"listings."+id);AutomationProperties.SetName(c,name);return c;
        }
        Button Button(string id,string label,Action action,bool primary=false)
        {
            var b=Id(new Button{Content=Text(label,14,primary),HorizontalAlignment=HorizontalAlignment.Stretch,MinHeight=38,
                HorizontalContentAlignment=HorizontalAlignment.Center},id,label);
            if(primary)b.Style=(Style)Application.Current.Resources["AccentButtonStyle"];
            b.Click+=(_,_)=>{if(Alive)action();};
            host.Hover19(b);return b;
        }
        internal ListingsRail(MainWindow host,string? station)
        {
            this.host=host;selectedStation=station;
            AutomationProperties.SetLiveSetting(notice,AutomationLiveSetting.Polite);
            AutomationProperties.SetAutomationId(notice,"listings.status");
            cancel=Button("cancel",L("Abbrechen","Cancel"),()=>active?.Cancel());
            activity.Children.Add(notice);
            activity.Children.Add(progress);
            activity.Children.Add(cancel);
            Body.Unloaded+=(_,_)=>{if(host.listings==this&&!host.railOpen)host.listings=null;};
            GuideDrop(Body,path=>{if(Alive&&Current!=null&&active==null&&!host.studio)_=Run(false,path);},BadFile);
        }
        void BadFile()
        {
            notice.Visibility=Visibility.Visible;
            notice.Text=L("Wähle genau eine XMLTV-, GZ- oder ZIP-Datei auf diesem PC.","Choose one local XMLTV, GZ or ZIP file.");
        }
        internal void Busy(string id)
        {
            if(id!=Current||!Alive)return;
            actions.IsHitTestVisible=false;
            notice.Visibility=progress.Visibility=Visibility.Visible;
            notice.Text=L("Programmdaten werden geladen …","Loading TV listings…");
            cancel.Visibility=Visible(active!=null);
            host.FadeIn19(activity,115);
        }
        async Task Run(bool search,string? path=null,string? reuse=null)
        {
            if(!Alive||Current==null||active!=null)return;
            using var op=active=new CancellationTokenSource();
            try{await host.RunListings(Current,search,path,reuse,op.Token);}
            finally{active=null;}
        }
        async Task Pick()
        {
            var id=Current;
            try
            {
                var picker=new FileOpenPicker();
                InitializeWithWindow.Initialize(picker,host.hwnd);
                foreach(var extension in ListingTypes)picker.FileTypeFilter.Add(extension);
                if(await picker.PickSingleFileAsync() is {} file&&Alive&&id==Current)
                {
                    if(!Network.Local(file.Path)){BadFile();return;}
                    await Run(false,file.Path);
                }
            }
            catch(Exception e)when(Fault.Recoverable(e)){BadFile();}
        }
        internal async Task Load(string? id,string feedback="")
        {
            if(!Alive)return;
            var version=++revision;
            try
            {
                var sources=await Task.Run(host.db.Sources,host.life.Token);
                if(!Alive||version!=revision)return;
                var source=sources.FirstOrDefault(x=>x.Id==id)??sources.FirstOrDefault(x=>x.Enabled)??sources.FirstOrDefault();
                if(source==null)
                {
                    Body.Children.Clear();
                    Body.Children.Add(Text(L("Verbinde zuerst eine Senderliste oder ein Konto.","Connect a playlist or an account first.")));
                    if(!host.studio)Body.Children.Add(Button("connect",L("Quelle hinzufügen","Add source"),host.ManageSources,true));
                    return;
                }
                Current=source.Id;
                var model=await Task.Run(()=>host.db.Coverage(source.Id),host.life.Token);
                if(!Alive||version!=revision)return;
                Body.Children.Clear();actions.Children.Clear();actions.IsHitTestVisible=true;
                var picker=Id(new ComboBox{HorizontalAlignment=HorizontalAlignment.Stretch},"source",L("Quelle","Source"));
                foreach(var s in sources)picker.Items.Add(new ComboBoxItem{Tag=s.Id,Content=Importer.Clean(s.Name,100)});
                picker.SelectedIndex=sources.IndexOf(source);
                picker.SelectionChanged+=(_,_)=>{
                    if(picker.SelectedItem is ComboBoxItem{Tag:string key}&&key!=Current){selectedStation=null;_=Load(key);}
                };
                if(sources.Count>1)Body.Children.Add(picker);
                var covered=model.Covered;
                int total=model.Lines.Count;
                string heading=L($"{covered:N0} von {total:N0} Sendern mit Programm",$"{covered:N0} of {total:N0} channels with listings");
                var coverage=Id(Text(heading,21,true),"coverage",heading);
                Body.Children.Add(coverage);
                if(total>0)Body.Children.Add(new ProgressBar{Maximum=total,Value=covered,Height=4,Foreground=host.Paint17("Gold"),Margin=new(0,-6,0,0)});
                var origin=source.Guides.Length>0?L("Eigene Quelle","Custom source"):source.SharedGuide.Length>0?L("Geteiltes Programm","Shared guide"):
                    source.Type==SourceType.Xtream?L("Vom Anbieter","From provider"):L("Aus der Senderliste","From playlist");
                var stamp=model.Updated>0?Clock.Local(model.Updated).ToString("g"):L("noch nie aktualisiert","never updated");
                var note=Text((sources.Count==1?Importer.Clean(source.Name,80)+"  ·  ":"")+origin+"  ·  "+stamp,13);
                note.Opacity=.78;Body.Children.Add(note);
                var reason=host.guideRuns.GetValueOrDefault(source.Id).Reason;
                if(feedback.Length==0&&reason is {Length:>0}&&reason!="loading")feedback=host.GuideIssue(reason);
                if(feedback.Length==0&&covered==0)
                    feedback=source.Type==SourceType.Playlist&&source.GuideHints.Length==0&&source.Guides.Length==0&&source.ListingsEnabled?
                        host.GuideIssue("guideNone"):L("Suche beim Anbieter oder lade eine eigene Programmdatei.","Check your provider or load your own TV guide.");
                notice.Text=feedback;notice.Visibility=Visible(feedback.Length>0);
                progress.Visibility=cancel.Visibility=Visibility.Collapsed;
                Body.Children.Add(activity);Body.Children.Add(actions);
                if(host.studio){actions.Children.Add(Text(L("Das Beispiel verwendet lokale Programmdaten.","The sample uses local listings.")));return;}
                if(model.Choices.Count!=0&&total!=0)Assign(model);
                bool missing=model.Choices.Count==0;
                actions.Children.Add(Button("refresh",missing?L("Programmdaten suchen","Find TV listings"):L("Jetzt aktualisieren","Refresh now"),()=>_=Run(missing),true));
                if(!missing)actions.Children.Add(Button("discover",L("Programmdaten suchen","Find TV listings"),()=>_=Run(true)));
                var interval=new ComboBox{Header=L("Automatische Aktualisierung","Automatic refresh"),HorizontalAlignment=HorizontalAlignment.Stretch};
                int[] hours=[0,1,3,6,12,24,48];
                foreach(int h in hours)interval.Items.Add(h==0?L("Nur manuell","Manual only"):h==1?L("Stündlich","Hourly"):L($"Alle {h} Stunden",$"Every {h} hours"));
                interval.SelectedIndex=source.ListingsEnabled?Array.IndexOf(hours,source.GuideHours):0;
                interval.SelectionChanged+=async (_,_)=>{
                    if(!Alive||interval.SelectedIndex<0)return;
                    var value=hours[interval.SelectedIndex];
                    try
                    {
                        await Task.Run(()=>host.db.GuideInterval(source.Id,value));
                        if(Alive)await Load(source.Id,L("Intervall gespeichert","Interval saved"));
                    }
                    catch(Exception ex)when(Fault.Recoverable(ex)){BadFile();}
                };
                actions.Children.Add(interval);
                if(!source.ListingsEnabled)actions.Children.Add(Text(L("Die Suche aktiviert Programmdaten für diese Quelle.","Finding listings enables them for this source."),13));
                Alternatives(source,sources,missing);
                if(reason=="loading")Busy(source.Id);
                else if(feedback.Length>0)host.FadeIn19(notice,130);
            }
            catch(Exception error)when(Fault.Recoverable(error))
            {
                if(Alive&&version==revision){Body.Children.Clear();Body.Children.Add(Text(host.GuideIssue("failed")));}
            }
        }

        void Alternatives(Source source,List<Source> sources,bool empty)
        {
            var options=new StackPanel{Spacing=10};
            var holder=new Expander{Header=L("Weitere Programmquellen","More guide sources"),Content=options,IsExpanded=empty,
                HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch};
            actions.Children.Add(holder);
            if(source.Guides.Length!=0||source.SharedGuide.Length!=0)
            {
                options.Children.Add(Text(L("Deine eigene Wahl hat Vorrang. Zurück zur Automatik, wenn wieder der Anbieter liefern soll.",
                    "Your selection takes priority. Switch back to automatic to use the provider again."),13));
                options.Children.Add(Button("automatic",L("Zurück zur Automatik","Use automatic source"),()=>_=Run(true,"")));
            }
            options.Children.Add(Text(L("XMLTV-Datei hier ablegen. Auch .gz und .zip sind möglich.","Drop an XMLTV file here. You can also use .gz and .zip."),13));
            options.Children.Add(Button("file",L("Datei auswählen","Choose file"),()=>_=Pick()));
            var link=Id(new PasswordBox{MaxLength=8192,PlaceholderText="https://…",Header=L("Eigener XMLTV-Link","Your XMLTV link"),
                PasswordRevealMode=PasswordRevealMode.Hidden},"link","XMLTV");
            options.Children.Add(link);
            options.Children.Add(Button("applyLink",L("Link verwenden","Use link"),()=>{
                try
                {
                    string value=Network.Url(link.Password.Trim(),source.AllowLan).AbsoluteUri;
                    link.Password="";_=Run(false,value);
                }
                catch(Exception e)when(Fault.Recoverable(e))
                {
                    notice.Visibility=Visibility.Visible;
                    notice.Text=L("Prüfe den XMLTV-Link.","Check the XMLTV link.");
                }
            }));
            foreach(var other in sources.Where(x=>x.Enabled&&x.Id!=source.Id&&x.SharedGuide.Length==0&&x.GuideUpdated>0))
            {
                string name=Importer.Clean(other.Name,60);
                options.Children.Add(Button("reuse",L($"Programm von „{name}“ nutzen",$"Reuse listings from “{name}”"),()=>_=Run(false,reuse:other.Id)));
            }
        }

        void Assign(GuideOverview model)
        {
            var stations=model.Lines.OrderBy(x=>x.Covered).ThenBy(x=>x.Title,StringComparer.CurrentCultureIgnoreCase).ToList();
            var missing=stations.Count(x=>!x.Covered);
            var activeStation=stations.FirstOrDefault(x=>x.Station==selectedStation)??stations[0];
            var panel=new StackPanel{Spacing=8};
            var header=missing>0?L($"{missing:N0} zuordnen",$"Match {missing:N0}"):L("Sender zuordnen","Match channels");
            var editor=Id(new Expander{Header=header,Content=panel,IsExpanded=selectedStation!=null,
                HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch},"match",header);
            actions.Children.Add(editor);
            var station=Id(new ComboBox{Header=L("Sender","Channel"),HorizontalAlignment=HorizontalAlignment.Stretch,
                ItemsSource=stations.Select(x=>x.Title).ToList()},"station",L("Sender","Channel"));
            station.SelectedIndex=stations.IndexOf(activeStation);
            panel.Children.Add(station);
            var match=Text("",13);match.Opacity=.8;panel.Children.Add(match);
            var search=new TextBox{PlaceholderText=L("Nach Name oder Kennung suchen","Search by name or ID"),MaxLength=120};
            panel.Children.Add(search);
            var entries=new StackPanel{Spacing=5};
            panel.Children.Add(entries);
            async Task Save(string? channel)
            {
                if(!Alive||Current==null)return;
                string source=Current,item=activeStation.Station;
                try
                {
                    await Task.Run(()=>host.db.AssignGuide(source,item,channel),host.life.Token);
                    if(host.closing)return;
                    await host.RefreshStations("");
                    if(!Alive||Current!=source)return;
                    selectedStation=null;
                    await Load(source,L("Zuordnung gespeichert","Channel match saved"));
                }
                catch(Exception ex)when(Fault.Recoverable(ex)){if(Alive)await Load(source,host.GuideIssue("guideChanged"));}
            }
            void Results()
            {
                string term=search.Text.Trim();
                entries.Children.Clear();
                var current=model.Choices.FirstOrDefault(x=>x.Channel==activeStation.Channel);
                match.Text=current!=null?L("Aktuell · ","Current · ")+current.Channel:L("Wähle die passende Variante.","Choose the correct variant.");
                static bool Has(string value,string term)=>value.Contains(term,StringComparison.OrdinalIgnoreCase);
                var choices=model.Choices.Where(x=>term.Length==0||Has(x.Label,term)||Has(x.Channel,term)||Has(x.Programme,term))
                    .OrderByDescending(x=>string.Equals(x.Label,activeStation.Title,StringComparison.OrdinalIgnoreCase))
                    .Take(7).ToList();
                foreach(var candidate in choices.Take(6))
                {
                    string title=(candidate.Label.Length==0?"":candidate.Label+" · ")+candidate.Channel;
                    var row=Button("assign",title,()=>_=Save(candidate.Channel));
                    row.HorizontalContentAlignment=HorizontalAlignment.Left;
                    var label=new StackPanel{Spacing=2};
                    var main=Text(title,14,true);
                    if(candidate.Channel==activeStation.Channel)main.Foreground=host.Paint17("Gold");
                    var example=Text(candidate.Programme,13);example.Opacity=.8;
                    label.Children.Add(main);label.Children.Add(example);
                    row.Content=label;entries.Children.Add(row);
                }
                if(choices.Count==0)entries.Children.Add(Text(L("Keine Treffer","No matches"),13));
                else if(choices.Count>6)entries.Children.Add(Text(L("Suche verfeinern, um weitere Treffer zu sehen.","Narrow your search for more results."),13));
                if(activeStation.Assigned)entries.Children.Add(Button("reset",L("Automatisch zuordnen","Restore automatic match"),()=>_=Save(null)));
            }
            station.SelectionChanged+=(_,_)=>{
                if(station.SelectedIndex<0)return;
                activeStation=stations[station.SelectedIndex];
                search.Text="";Results();
            };
            search.TextChanged+=(_,_)=>Results();
            Results();
        }
    }
}
