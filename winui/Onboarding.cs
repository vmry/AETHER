using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace AETHER;

public sealed partial class MainWindow
{
    WelcomePage? welcome;
    bool pickingVideo;
    static bool LocalVideo(string path) => Path.IsPathFullyQualified(path)&&Network.Local(path)&&
        Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".m4v" or ".mov" or ".mkv" or ".mka" or ".dts" or ".flv" or ".oga" or ".webm" or ".ts" or ".m2ts" or ".mts" or ".avi" or ".wmv" or ".mp3" or ".flac" or ".opus" or ".aac" or ".wav" or ".m4a" or ".ogg" or ".mpg" or ".mpeg";
    void PlayFile(string path)
    {
        if(!LocalVideo(path)||closing||capture!=null)return;
        cfg.Setup=true;
        PlayItem(new Item(Item.Key("local",path),"local",Kind.Recording,Path.GetFileNameWithoutExtension(path),Media:new Media(path)));
    }
    async void OpenVideo()
    {
        if(pickingVideo||closing||welcome?.ImportBusy==true||capture!=null)return;
        pickingVideo=true;
        try
        {
            var picker=new FileOpenPicker();
            InitializeWithWindow.Initialize(picker,WindowNative.GetWindowHandle(this));
            foreach(string ext in new[]{".mp4",".m4v",".mov",".mkv",".mka",".dts",".flv",".oga",".webm",".ts",".m2ts",".mts",".avi",".wmv",".mp3",".flac",".opus",".aac",".wav",".m4a",".ogg",".mpg",".mpeg"})picker.FileTypeFilter.Add(ext);
            var file=await picker.PickSingleFileAsync();
            if(file!=null&&!closing)
            {
                if(LocalVideo(file.Path))PlayFile(file.Path);
                else Notice("AETHER",L("Wähle eine lokale Videodatei.","Choose a local video file."));
            }
        }
        catch(Exception ex) when(Fault.Recoverable(ex)){Notice("AETHER",Ui.Error(ex));}
        finally{pickingVideo=false;}
    }

    FrameworkElement CreateWelcome()
    {
        welcome?.Leave();
        welcome = new WelcomePage(this);
        return welcome.View;
    }

    internal void SetWelcomeFiles(string playlistPath, string? xmltvPath = null) =>
        (welcome ?? throw new InvalidOperationException()).SelectFiles(playlistPath, xmltvPath);

    internal Task<bool> SubmitWelcomeAsync() =>
        welcome?.SubmitAsync() ?? Task.FromResult(false);

    sealed partial class WelcomePage
    {
        readonly MainWindow host;
        readonly StackPanel inputs = new() { Spacing = 16 };
        readonly StackPanel choices = new() { Spacing = 6 };
        readonly StackPanel xtream = new() { Spacing = 10 };
        readonly StackPanel guideFields = new() { Spacing = 8, Visibility = Visibility.Collapsed };
        readonly RadioButton fileChoice;
        readonly PasswordBox link, server, user, password, guide;
        readonly TextBlock heading = Label("", 23, true);
        readonly TextBlock status = Label("", 14);
        readonly TextBlock picked = Label("", 13);
        readonly TextBlock pickedGuide = Label("", 13);
        readonly CheckBox withGuide, auto;
        readonly Button browse, browseGuide, clearGuide, submit, cancel;
        readonly StackPanel fileFields = new() { Spacing = 6 };
        readonly ProgressRing busy = new() { Width = 19, Height = 19, IsActive = false, Visibility = Visibility.Collapsed };
        readonly string sourceId = Guid.NewGuid().ToString("N");
        string playlist = "", xmltv = "";
        int mode;
        bool left, choosing;
        CancellationTokenSource? active;
        internal bool ImportBusy => active != null || choosing;
        internal FrameworkElement View { get; }

        string L(string de, string en) => host.L(de, en);

        static TextBlock Label(string value, double size, bool strong = false) => new()
        {
            Text = value, FontSize = size, FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
        };

        static T Identify<T>(T element, string key, string name) where T : FrameworkElement
        {
            AutomationProperties.SetAutomationId(element, "welcome." + key);
            AutomationProperties.SetName(element, name);
            return element;
        }

        static PasswordBox Secret(string key, string name, string hint = "") =>
            Identify(new PasswordBox { Header = name, MaxLength = 8192, PlaceholderText = hint,
                PasswordRevealMode = PasswordRevealMode.Peek }, key, name);

        static Button Command(string key, string title, string glyph = "")
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            if (glyph != "") content.Children.Add(new FontIcon { Glyph = glyph, FontSize = 16 });
            content.Children.Add(Label(title, 14, key == "import"));
            return Identify(new Button { Content = content, MinHeight = 38,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center }, key, title);
        }

        RadioButton Choice(int index, string id, string label, string description)
        {
            var details = new StackPanel { Spacing = 2, Margin = new Thickness(5, 6, 0, 6) };
            details.Children.Add(Label(label, 17, true));
            var text = Label(description, 13);
            text.Opacity = .8;
            details.Children.Add(text);
            var choice = Identify(new RadioButton { GroupName = "welcome-" + sourceId,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = details }, id, label);
            AutomationProperties.SetHelpText(choice, description);
            choice.Checked += (_, _) => Select(index);
            choices.Children.Add(choice);
            return choice;
        }

        internal WelcomePage(MainWindow host)
        {
            this.host = host;
            var title = Label(L("Quelle wählen", "Choose a source"), 38, true);
            AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
            var intro = Label(L("Verbinde deine eigene Senderliste oder dein Anbieterkonto.",
                "Connect your own playlist or sign in with your provider."), 16);
            intro.Opacity = .8;
            intro.Margin = new Thickness(0, 2, 0, 14);
            if (!host.cfg.Setup) choices.Children.Add(Label("Every channel. One place.", 15, true));
            choices.Children.Add(title);
            choices.Children.Add(intro);
            var openVideo=Command("video",L("Datei öffnen   ·   Strg+O","Open file   ·   Ctrl+O"),"\uE8B7");
            openVideo.Click+=(_,_)=>host.OpenVideo();
            choices.Children.Add(openVideo);
            fileChoice = Choice(0, "file", L("M3U-Datei", "M3U file"), L("Auf diesem PC oder einem USB-Laufwerk", "On this PC or a USB drive"));
            linkChoice = Choice(1, "link", L("M3U-Link", "M3U link"), L("Internetadresse deiner Senderliste", "The web address of your playlist"));
            accountChoice = Choice(2, "xtream", "Xtream Codes", L("Server und Zugangsdaten", "Server and account details"));
            if (!host.cfg.Setup && Studio.Available)
            {
                var caption = L("Mit Beispielvideo ausprobieren", "Try the sample video");
                var content = new Grid { ColumnSpacing = 10 };
                content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                content.ColumnDefinitions.Add(new ColumnDefinition());
                content.Children.Add(new FontIcon { Glyph = "\uE768", FontSize = 15 });
                var text = Label(caption, 14);
                Grid.SetColumn(text, 1);
                content.Children.Add(text);
                var sample = Identify(new Button
                {
                    Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
                    Content = content, MinHeight = 34, HorizontalAlignment = HorizontalAlignment.Left,
                    Padding = new Thickness(6, 5, 10, 5), Margin = new Thickness(0, 7, 0, 0)
                }, "sample", caption);
                sample.Click += (_, _) =>
                {
                    if (!left && !choosing && active == null && !host.cfg.Setup && Studio.Available) host.OpenStudio();
                };
                choices.Children.Add(sample);
            }

            browse = Command("pick", L("Datei auswählen", "Choose a file"), "\uE8B7");
            browse.Click += async (_, _) => await PickAsync(false);
            fileFields.Children.Add(browse);
            fileFields.Children.Add(picked);
            link = Secret("url", L("Adresse der Senderliste", "Playlist address"), "https://…");
            server = Secret("server", L("Serveradresse", "Server address"), "https://…");
            user = Secret("user", L("Benutzername", "Username"));
            password = Secret("password", L("Passwort", "Password"));
            xtream.Children.Add(server);
            xtream.Children.Add(user);
            xtream.Children.Add(password);
            string guideTitle=L("Programmdaten automatisch laden","Load TV listings automatically");
            withGuide=Identify(new CheckBox{Content=Label(guideTitle,14),IsChecked=true},"guide",guideTitle);
            guide = Secret("xmltv", L("Eigener XMLTV-Link · optional", "Your XMLTV link · optional"), "https://…");
            guide.PasswordRevealMode=PasswordRevealMode.Hidden;
            browseGuide = Command("pickGuide", L("XMLTV-Datei auswählen", "Choose an XMLTV file"), "\uE8B7");
            browseGuide.Click += async (_, _) => await PickAsync(true);
            clearGuide = Command("clearGuide", L("Link statt Datei verwenden", "Use a link instead"));
            clearGuide.Click += (_, _) => { SetGuide(""); guide.Focus(FocusState.Programmatic); };
            guideFields.Children.Add(guide);
            guideFields.Children.Add(pickedGuide);
            guideFields.Children.Add(browseGuide);
            guideFields.Children.Add(clearGuide);
            SetGuide("");

            var automatic = L("Beim Start automatisch verbinden", "Connect automatically at startup");
            auto = Identify(new CheckBox { Content = Label(automatic, 14), IsChecked = host.AutoConnect }, "auto", automatic);
            inputs.Children.Add(heading);
            inputs.Children.Add(fileFields);
            inputs.Children.Add(link);
            inputs.Children.Add(xtream);
            inputs.Children.Add(withGuide);
            var explain=Label(L("Wir suchen das Programm beim Anbieter oder in deiner Senderliste. Ein zusätzlicher Link ist nicht nötig.",
                "We check your provider or playlist for listings. No second link is needed."),13);
            explain.Opacity=.8;
            explain.Margin=new Thickness(0,-10,0,0);
            inputs.Children.Add(explain);
            guideFields.Visibility=Visibility.Visible;
            var manual=new Expander{Header=L("Eigene Programmquelle · optional","Custom TV guide · optional"),
                Content=guideFields,HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch};
            withGuide.Checked+=(_,_)=>manual.Visibility=Visibility.Visible;
            withGuide.Unchecked+=(_,_)=>manual.Visibility=Visibility.Collapsed;
            inputs.Children.Add(manual);
            GuideDrop(manual,path=>{
                if(active==null&&!choosing&&!left){SetGuide(path);manual.IsExpanded=true;}
            },()=>status.Text=L("Wähle eine XMLTV-, ZIP- oder GZ-Datei.","Choose an XMLTV, ZIP or GZ file."));
            inputs.Children.Add(auto);
            var form = new StackPanel { Spacing = 13, VerticalAlignment = VerticalAlignment.Center };
            form.Children.Add(inputs);
            submit = Command("import", L("Quelle verbinden", "Connect source"), "\uE72A");
            submit.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            submit.MinHeight = 42;
            submit.Click += async (_, _) => await SubmitAsync();
            form.Children.Add(submit);
            cancel = Command("cancel", L("Abbrechen", "Cancel"));
            cancel.Click += (_, _) => { active?.Cancel(); cancel.IsEnabled = false; };
            cancel.Visibility = Visibility.Collapsed;
            form.Children.Add(cancel);

            var feedback = new Grid { ColumnSpacing = 10 };
            feedback.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            feedback.ColumnDefinitions.Add(new ColumnDefinition());
            feedback.Children.Add(busy);
            AutomationProperties.SetAutomationId(status, "welcome.status");
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            Grid.SetColumn(status, 1);
            feedback.Children.Add(status);
            form.Children.Add(feedback);
            var privacy = Label(L("Zugangsdaten werden für dein Windows-Konto verschlüsselt gespeichert.",
                "Your sign-in details are encrypted for your Windows account."), 13);
            privacy.Opacity = .76;
            form.Children.Add(privacy);

            var stage = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 946, RowSpacing = 18, ColumnSpacing = 62, Padding = new Thickness(32, 24, 32, 24) };
            stage.ColumnDefinitions.Add(new ColumnDefinition());
            stage.ColumnDefinitions.Add(new ColumnDefinition());
            stage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            stage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            choices.VerticalAlignment = VerticalAlignment.Center;
            stage.Children.Add(choices);
            Grid.SetColumn(form, 1);
            stage.Children.Add(form);
            var scroll = new ScrollViewer { Content = stage, HorizontalScrollMode = ScrollMode.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            bool narrow = false;
            scroll.SizeChanged += (_, e) =>
            {
                stage.Width = Math.Clamp(e.NewSize.Width-16,1,e.NewSize.Width<752?512:946);
                if (narrow == (e.NewSize.Width < 752)) return;
                narrow = !narrow;
                stage.MaxWidth = narrow ? 512 : 946;
                stage.Padding = narrow ? new Thickness(20) : new Thickness(32, 24, 32, 24);
                title.FontSize = narrow ? 30 : 38;
                stage.ColumnSpacing = narrow ? 0 : 62;
                stage.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
                Grid.SetColumn(form, narrow ? 0 : 1);
                Grid.SetRow(form, narrow ? 1 : 0);
            };
            View = scroll;
            fileChoice.IsChecked = true;
            ConfigureSources(title,intro);
            scroll.Unloaded += (_, _) => Leave();
            host.Closed += Closed;
        }

        void Closed(object sender, WindowEventArgs args) => Leave();

        internal void Leave()
        {
            if (left) return;
            left = true;
            host.Closed -= Closed;
            active?.Cancel();
            ClearExtra();
            editing=null;
            link.Password = server.Password = user.Password = password.Password = guide.Password = "";
            if (host.welcome == this) host.welcome = null;
        }

        void Select(int index)
        {
            mode = index;
            heading.Text = mode switch { 0 => L("Lokale Senderliste", "Local playlist"),
                1 => L("Online-Senderliste", "Online playlist"), _ => L("Anbieterkonto", "Provider account") };
            link.Visibility = mode == 1 ? Visibility.Visible : Visibility.Collapsed;
            xtream.Visibility = mode == 2 ? Visibility.Visible : Visibility.Collapsed;
            fileFields.Visibility = mode == 0 ? Visibility.Visible : Visibility.Collapsed;
            status.Text = "";
            ShowFiles();
        }

        void ShowFiles()
        {
            picked.Text = playlist == "" ? L("Unterstützt .m3u und .m3u8", "Supports .m3u and .m3u8") : Path.GetFileName(playlist);
            pickedGuide.Text = Path.GetFileName(xmltv);
        }

        void SetGuide(string path)
        {
            xmltv = path;
            guide.Visibility = xmltv == "" ? Visibility.Visible : Visibility.Collapsed;
            pickedGuide.Visibility = clearGuide.Visibility = xmltv != "" ? Visibility.Visible : Visibility.Collapsed;
            if (path != "") guide.Password = "";
            ShowFiles();
        }

        internal void SelectFiles(string path, string? guideFile)
        {
            if (left || choosing || active != null) throw new InvalidOperationException();
            playlist = path;
            fileChoice.IsChecked = true;
            withGuide.IsChecked = true;
            SetGuide(guideFile ?? "");
            status.Text = "";
        }

        async Task PickAsync(bool listings,PasswordBox? extra=null)
        {
            if (choosing || active != null || left) return;
            choosing = true;
            try
            {
                var picker = new FileOpenPicker();
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(host));
                string[] extensions = listings ? [".xml", ".xmltv", ".gz", ".zip"] : [".m3u", ".m3u8"];
                foreach (var ext in extensions) picker.FileTypeFilter.Add(ext);
                var result = await picker.PickSingleFileAsync();
                if (left || result == null) return;
                if(extra!=null)extra.Password=result.Path;
                else if (listings) SetGuide(result.Path);
                else { playlist = result.Path; ShowFiles(); }
                status.Text = "";
            }
            catch (Exception ex) when (Fault.Recoverable(ex))
            {
                if (!left) status.Text = L("Datei konnte nicht geöffnet werden.", "Could not open the file.");
            }
            finally { choosing = false; }
        }

        Source Read()
        {
            var remote = mode == 2 ? server.Password.Trim() : link.Password.Trim();
            var address = mode == 0 ? playlist : remote;
            if (mode == 0 && address == "") throw new Fault("pick");
            bool lan=localNetwork.IsChecked==true;
            var url = mode == 0 ? null : Network.Url(address,lan);
            if (mode == 2)
            {
                if (url!.Query != "" || url.Fragment != "") throw new Fault("urlError");
                if (string.IsNullOrWhiteSpace(user.Password) || password.Password == "") throw new Fault("auth");
            }
            bool listings=withGuide.IsChecked==true;
            string guideLocation=editing?.Guides??"";
            if(listings)
            {
                var links=new[]{xmltv.Length>0?xmltv:guide.Password.Trim()}
                    .Concat(extraLinks.Select(box=>box.Password.Trim())).Where(value=>value.Length>0)
                    .Distinct(StringComparer.Ordinal).ToArray();
                foreach(var value in links)
                {
                    if(value.Any(char.IsControl))throw new Fault("guide");
                    if(Path.IsPathFullyQualified(value))
                    {
                        if(!Network.Local(value))throw new Fault("guide");
                    }
                    else try{Network.Url(value,lan);}
                    catch(Exception ex)when(Fault.Recoverable(ex)){throw new Fault("guide");}
                }
                guideLocation=string.Join('\n',links);
            }
            string name=Importer.Clean(alias.Text,100);
            if(name.Length==0)name=Importer.Clean(url?.IdnHost??Path.GetFileNameWithoutExtension(playlist),100);
            var baseline=editing??new Source{Id=sourceId,Type=mode==2?SourceType.Xtream:SourceType.Playlist};
            return baseline with{Address=address,Name=name==""?"M3U":name,AllowLan=lan,Connections=Math.Clamp(parallel.SelectedIndex+1,1,8),
                Guides=guideLocation,ListingsEnabled=listings,SharedGuide=guideLocation.Length==0?baseline.SharedGuide:"",
                User=mode==2?user.Password.Trim():"",Password=mode==2?password.Password:""};
        }

        string Problem(Exception error) => (error as Fault)?.Message switch
        {
            "guideEmpty" => L("XMLTV enthält keine gültigen Sendungen. Prüfe Quelle und Zeitraum.","No valid programmes in XMLTV. Check the source and date range."),
            "timeout" => L("Zeitüberschreitung. Die Quelle hat nicht rechtzeitig geantwortet.","The source did not respond in time."),
            "accountExpired" => L("Das Anbieterkonto ist abgelaufen.","Your provider account has expired."),
            "accountDisabled" => L("Das Anbieterkonto wurde deaktiviert.","Your provider account is disabled."),
            _ when error is System.Xml.XmlException => L("Die XMLTV-Datei ist fehlerhaft.","The XMLTV file is malformed."),
            _ when error is System.Text.Json.JsonException => L("Ungültige Anbieterantwort.","Invalid provider response."),
            _ when error is InvalidDataException => L("Unvollständige oder ungültige Daten.","Incomplete or invalid data."),
            _ when error is UnauthorizedAccessException => L("Kein Zugriff auf die Datei.","Access to the file was denied."),
            "pick" => L("Wähle zuerst eine M3U-Datei aus.", "Choose an M3U file first."),
            "guide" => L("Wähle eine XMLTV-Datei oder gib einen gültigen Link ein.", "Choose an XMLTV file or enter a valid link."),
            "auth" => L("Prüfe Benutzername und Passwort.", "Check your username and password."),
            "blocked" or "urlError" => L("Prüfe die Adresse. Verwende einen öffentlichen HTTPS- oder HTTP-Link.",
                "Check the address. Use a public HTTPS or HTTP link."),
            "tooLarge" => L("Die Quelle ist zu groß.", "The source is too large."),
            "directOnly" => L("Gib für HLS die Adresse als M3U-Link ein.", "For HLS, enter the address as an M3U link."),
            "empty" => L("Keine abspielbaren Einträge gefunden.", "No playable entries found."),
            _ when error is FileNotFoundException => L("Prüfe, ob die Datei auf diesem PC verfügbar ist.", "Check that the file is available on this PC."),
            _ when withGuide.IsChecked == true => L("Prüfe die Quelle und die XMLTV-Daten oder versuche es ohne Programmdaten.",
                "Check the source and XMLTV data or try again without TV listings."),
            _ => L("Verbindung fehlgeschlagen. Prüfe deine Quelle und versuche es erneut.", "Could not connect. Check your source and try again.")
        };

        void SetBusy(bool value)
        {
            foreach (var group in new[] { choices, inputs, xtream, fileFields, guideFields })
                foreach (var child in group.Children)
                    if (child is Control control) control.IsEnabled = !value;
            extraGuides.IsHitTestVisible=!value;
            foreach(var field in extraLinks)field.IsEnabled=!value;
            submit.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            busy.Visibility = cancel.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            busy.IsActive = value;
            cancel.IsEnabled = true;
        }

        internal async Task<bool> SubmitAsync()
        {
            if (left || choosing || active != null) return false;
            using var run = active = new CancellationTokenSource();
            try
            {
                var source = Read();
                bool isFile=mode==0;
                var progress = new Progress<int>(count =>
                {
                    if (left || active != run || run.IsCancellationRequested) return;
                    status.Text = count < 0 ? L("Bibliothek speichern …", "Saving library…") :
                        L($"{count:N0} Einträge gelesen", $"{count:N0} entries read");
                });
                SetBusy(true);
                status.Text = L("Quelle einlesen …", "Reading source…");
                var stats=await Task.Run(async () =>
                {
                    if(isFile&&(!Network.Local(source.Address)||!File.Exists(source.Address)))throw new FileNotFoundException();
                    return await host.import.Refresh(source,run.Token,progress).ConfigureAwait(false);
                },run.Token);
                if (left) return false;
                cancel.IsEnabled = false;
                if(editing!=null){await Applied(source,stats);return true;}
                firstListings=stats.Warning;
                host.cfg.Setup = true;
                host.AutoConnect = auto.IsChecked == true;
                await Task.Run(() => host.db.Save(host.cfg));
            }
            catch (Exception ex) when (Fault.Recoverable(ex))
            {
                if (!left) status.Text = run.IsCancellationRequested ? L("Import abgebrochen.", "Import cancelled.") : Problem(ex);
                return false;
            }
            finally
            {
                active = null;
                if (!left) SetBusy(false);
            }
            if (left) return false;
            Leave();
            if(host.settingsSourceOrigin!=null)
            {
                try{await Changed();}
                catch(Exception ex) when(Fault.Recoverable(ex)){host.Notice("AETHER",Ui.Error(ex));}
                if(host.closing||host.area!="setup")return true;
                host.BackFromSourceManager();
            }
            else await host.LibraryReady();
            if(firstListings.Length>0&&!host.closing)host.OpenProgramData(sourceId);
            return true;
        }
        string firstListings="";
    }
}
