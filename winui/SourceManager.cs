using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;

namespace AETHER;

public sealed partial class MainWindow
{
    bool manageExisting;
    string? settingsSourceOrigin;
    (int Index,double Scroll)? addingSource;

    bool BackFromSourceManager()
    {
        if(area!="setup"||settingsSourceOrigin==null)return false;
        if(welcome?.ImportBusy==true)return true;
        if(addingSource is {} saved)
        {
            ManageSources();
            addingSource=null;
            if(welcome?.View is ScrollViewer scroll)
                scroll.Loaded+=(_,_)=>scroll.ChangeView(null,saved.Scroll,null,true);
            return true;
        }
        string target=settingsSourceOrigin;
        settingsSourceOrigin=null;
        Area(target=="watch"&&current==null?"shelf":target);
        Sources19();
        return true;
    }

    void ManageSources()
    {
        if(studio||closing)return;
        if(area!="setup")
        {
            settingsSourceOrigin=SettingsActive?area:null;
            addingSource=null;
        }
        // A pending detail request must not race a user-initiated source edit.
        mediaPage?.Stop();shelf=null;guide=null;
        manageExisting=true;
        try{Area("setup");}finally{manageExisting=false;}
    }

    sealed partial class WelcomePage
    {
        Source? editing;
        bool loadingSource;
        readonly ComboBox sourcePicker = new() { HorizontalAlignment=HorizontalAlignment.Stretch };
        readonly TextBlock lastSync=Label("",13);
        readonly ToggleSwitch enabled=new();
        readonly TextBox alias=new() { MaxLength=100 };
        readonly CheckBox localNetwork=new();
        readonly ComboBox parallel=new(){MinWidth=114,HorizontalAlignment=HorizontalAlignment.Left};
        readonly StackPanel extraGuides=new(){Spacing=8};
        readonly List<PasswordBox> extraLinks=[];
        Button? done;
        RadioButton? linkChoice, accountChoice;

        void ConfigureSources(TextBlock title,TextBlock intro)
        {
            localNetwork.Content=Label(L("Lokale Netzwerkadressen zulassen","Allow local network addresses"),14);
            Identify(localNetwork,"lan",L("Lokales Netzwerk","Local network"));
            ToolTipService.SetToolTip(localNetwork,L("Nur für vertrauenswürdige Quellen im eigenen Netzwerk.",
                "Only enable for trusted sources on your home network."));
            inputs.Children.Add(localNetwork);
            var connectionLabel=L("Gleichzeitige Streams laut Anbieter","Streams allowed by provider");
            Identify(parallel,"streams",connectionLabel);
            parallel.Header=connectionLabel;
            foreach(int count in Enumerable.Range(1,8))parallel.Items.Add(count.ToString());
            parallel.SelectedIndex=0;
            ToolTipService.SetToolTip(parallel,L("Für MultiView und parallele Aufnahmen. Das Anbieterlimit bleibt verbindlich.",
                "For MultiView and parallel recordings. Provider limits still apply."));
            inputs.Children.Add(parallel);
            guideFields.Children.Add(extraGuides);
            var addGuide=Command("addGuide",L("Weitere XMLTV-Quelle","Add XMLTV source"),"\uE710");
            addGuide.Click+=(_,_)=>{if(extraLinks.Count<15)AddGuide("");};
            guideFields.Children.Add(addGuide);

            if(!host.manageExisting)return;
            var sources=host.db.Sources();
            if(sources.Count==0)return;
            title.Text=L("Quellen","Sources");
            intro.Text=L("Bearbeite deine Senderlisten und das Fernsehprogramm.",
                         "Manage your playlists and TV listings.");
            sourcePicker.Header=L("Quelle","Source");
            Identify(sourcePicker,"sources",sourcePicker.Header.ToString()!);
            foreach(var source in sources)
            {
                string name=Importer.Clean(source.Name,100);
                sourcePicker.Items.Add(new ComboBoxItem{Tag=source.Id,Content=name.Length>0?name:L("Quelle","Source")});
            }
            sourcePicker.SelectionChanged+=(_,_)=>{
                if(sourcePicker.SelectedItem is ComboBoxItem{Tag:string id}&&active==null&&!left)
                    Load(host.db.Sources().First(x=>x.Id==id));
            };
            enabled.OnContent=L("Aktiv","Enabled");
            enabled.OffContent=L("Deaktiviert","Disabled");
            Identify(enabled,"enabled",L("Quelle aktiv","Source enabled"));
            enabled.Toggled+=async (_,_)=>await ToggleSource();
            lastSync.Opacity=.8;
            lastSync.Margin=new Thickness(0,0,0,12);
            choices.Children.Insert(2,sourcePicker);
            choices.Children.Insert(3,enabled);
            choices.Children.Insert(4,lastSync);
            var findListings=Command("findListings",L("Programmdaten suchen","Find TV listings"),"\uE787");
            findListings.Click+=(_,_)=>{
                if(!left&&active==null&&editing!=null)host.OpenProgramData(editing.Id);
            };
            choices.Children.Insert(5,findListings);
            alias.Header=L("Name der Quelle","Source name");
            Identify(alias,"name",alias.Header.ToString()!);
            inputs.Children.Insert(1,alias);
            auto.Visibility=Visibility.Collapsed;
            var create=Command("add",L("Quelle hinzufügen","Add source"),"\uE710");
            create.Margin=new Thickness(0,12,0,0);
            create.Click+=(_,_)=>{
                if(host.settingsSourceOrigin!=null)
                    host.addingSource=(sourcePicker.SelectedIndex,(View as ScrollViewer)?.VerticalOffset??0);
                host.Area("setup");
            };
            choices.Children.Add(create);
            done=Command("done",L("Fertig","Done"),"\uE73E");
            done.Click+=(_,_)=>{if(!host.BackFromSourceManager())host.GoLive();};
            choices.Children.Add(done);
            submit.Content=L("Speichern und aktualisieren","Save and refresh");
            AutomationProperties.SetName(submit,submit.Content.ToString()!);
            sourcePicker.SelectedIndex=Math.Clamp(host.addingSource?.Index??0,0,sources.Count-1);
        }

        void AddGuide(string location)
        {
            var entry=Secret("extraGuide."+extraLinks.Count,L("XMLTV-Adresse","XMLTV address"),"https://…");
            entry.PasswordRevealMode=PasswordRevealMode.Hidden;
            entry.Password=location;
            extraLinks.Add(entry);
            var row=new StackPanel{Spacing=5};
            row.Children.Add(entry);
            var controls=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};
            var file=Command("extraFile",L("Datei","File"),"\uE8B7");
            var remove=Command("removeGuide",L("Entfernen","Remove"),"\uE711");
            file.Click+=async (_,_)=>await PickAsync(true,entry);
            remove.Click+=(_,_)=>{
                if(choosing||active!=null)return;
                entry.Password="";
                extraLinks.Remove(entry);
                extraGuides.Children.Remove(row);
            };
            controls.Children.Add(file);controls.Children.Add(remove);
            row.Children.Add(controls);
            extraGuides.Children.Add(row);
        }
        void ClearExtra()
        {
            foreach(var box in extraLinks)box.Password="";
            extraLinks.Clear();
            extraGuides.Children.Clear();
        }
        void SetUpdated(Source source)
        {
            string stamp=source.Updated>0?Clock.Local(source.Updated).ToString("g",System.Globalization.CultureInfo.CurrentCulture):
                L("noch nie","never");
            lastSync.Text=L("Zuletzt aktualisiert · ","Last updated · ")+stamp;
        }
        void Load(Source source)
        {
            loadingSource=true;
            try
            {
                editing=source;
                alias.Text=Importer.Clean(source.Name,100);
                localNetwork.IsChecked=source.AllowLan;
                parallel.SelectedIndex=Math.Clamp(source.Connections,1,8)-1;
                enabled.IsOn=source.Enabled;
                bool account=source.Type==SourceType.Xtream;
                bool file=source.Type==SourceType.Playlist&&Path.IsPathFullyQualified(source.Address);
                fileChoice.Visibility=Visible(source.Type==SourceType.Playlist);
                linkChoice!.Visibility=Visible(!account);
                accountChoice!.Visibility=Visible(account);
                (account?accountChoice:file?fileChoice:linkChoice).IsChecked=true;
                playlist=file?source.Address:"";
                server.Password=account?source.Address:"";
                user.Password=account?source.User:"";
                password.Password=account?source.Password:"";
                link.Password=!account&&!file?source.Address:"";
                var locations=source.Guides.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
                ClearExtra();
                string first=locations.FirstOrDefault()??"";
                bool local=Path.IsPathFullyQualified(first);
                SetGuide(local?first:"");
                guide.Password=local?"":first;
                foreach(string other in locations.Skip(1))AddGuide(other);
                withGuide.IsChecked=source.ListingsEnabled;
                SetUpdated(source);
                ShowFiles();
                status.Text="";
            }
            finally{loadingSource=false;}
        }
        async Task ToggleSource()
        {
            if(loadingSource||editing==null||left||active!=null)return;
            var updated=editing with{Enabled=enabled.IsOn};
            using var run=active=new CancellationTokenSource();
            SetBusy(true);
            try
            {
                await Task.Run(()=>host.db.Save(updated),run.Token);
                editing=updated;
                await Changed();
                if(!left)status.Text=updated.Enabled?L("Quelle aktiviert.","Source enabled."):
                    L("Quelle deaktiviert. Der lokale Bestand bleibt erhalten.","Source disabled. The local library has been kept.");
            }
            catch(Exception e)when(Fault.Recoverable(e))
            {
                if(!left){enabled.IsOn=editing.Enabled;status.Text=Problem(e);}
            }
            finally{active=null;if(!left)SetBusy(false);}
        }

        async Task Changed()
        {
            host.mediaPage?.Stop();
            host.shelf=host.guide=null;
            await host.RefreshStations("");
        }
        internal void ListingsChanged(Source source)
        {
            if(left||active!=null||editing?.Id!=source.Id)return;
            editing=source;
            var links=source.Guides.Split('\n',StringSplitOptions.RemoveEmptyEntries);
            ClearExtra();
            string first=links.FirstOrDefault()??"";
            bool local=Network.Local(first);
            SetGuide(local?first:"");
            guide.Password=local?"":first;
            foreach(var other in links.Skip(1))AddGuide(other);
            withGuide.IsChecked=source.ListingsEnabled;
        }
        async Task Applied(Source source,Stats stats)
        {
            editing=host.db.Sources().First(s=>s.Id==source.Id);
            SetUpdated(editing);
            if(sourcePicker.SelectedItem is ComboBoxItem row)
            {
                // WinUI caches the closed selection box separately from the popup.
                int selected=sourcePicker.SelectedIndex;
                sourcePicker.SelectedIndex=-1;
                row.Content=editing.Name;
                sourcePicker.SelectedIndex=selected;
            }
            await Changed();
            string items=stats.Count==1?L("1 Eintrag","1 entry"):L($"{stats.Count:N0} Einträge",$"{stats.Count:N0} entries");
            string shows=stats.Shows==1?L("1 Sendung","1 programme"):L($"{stats.Shows:N0} Sendungen",$"{stats.Shows:N0} programmes");
            if(!left)status.Text=L("Aktualisiert · ","Updated · ")+items+", "+shows+"."+
                (stats.Warning.Length>0?" "+host.GuideIssue(stats.Warning):"");
        }
    }
}
