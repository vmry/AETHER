using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Input;
using System.Text.Json;
using System.Runtime.InteropServices;
using Windows.Graphics;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using WinRT.Interop;
namespace AETHER;

public sealed partial class MainWindow : Window
{
    readonly nint hwnd;
    readonly bool studio;
    void OpenStudio()=>SwapWindow(true);
    async void SwapWindow(bool sample)
    {
        if(closing||applyingUpdate||dialogActive||welcome?.ImportBusy==true)return;
        var replacement=new MainWindow(sample);
        ((App)Application.Current).Display(replacement);
        await Shutdown();
    }
    async Task SampleProfile()
    {
        await Studio.Prepare(db,German,life.Token);
        if(closing)return;
        cfg.Setup=true;cfg.Artwork=true;
        muted=true;SoundGlyph.Glyph="\uE74F";
        await RefreshStations("");
        GoLive();
        if(stationRows.FirstOrDefault() is { } visible) PlayItem(visible.Station);
        else StationEmptyState();

    }
    readonly Library db;
    readonly Settings cfg;
    readonly GroupBook groups;
    readonly Network network;
    readonly Sessions sessions;
    readonly Importer import;
    readonly UISettings ui = new();
    readonly AccessibilitySettings accessibility = new();
    readonly CancellationTokenSource life = new();
    readonly DispatcherTimer pulse = new() { Interval = TimeSpan.FromMilliseconds(160) };
    readonly DispatcherTimer searching = new() { Interval = TimeSpan.FromMilliseconds(180) };
    readonly VideoPlane plane;
    readonly LocalState state;
    bool started, closing, finished, muted, full, mini, dragging, sizing, keyboard, inMenu;
    bool drawerOpen, guideOpen, hudOpen;
    string area = "live", previousArea = "";
    FrameworkElement? shelf, guide;
    Item? current, resumeItem;
    string L(string de,string en) => German ? de : en;
    bool German => Ui.German;
    bool AutoConnect { get => state.Auto; set { state.Auto = value; SaveState(); } }
    bool MotionAllowed => cfg.Motion == 0 && ui.AnimationsEnabled && !accessibility.HighContrast;
    bool Narrow => Arena.ActualWidth < 824;
    bool IsLive => current?.Kind == Kind.Live;
    bool Viewing => area is "live" or "watch";
    bool Docked => !mini && !Narrow && !full && (state.Pin || current == null) && area == "live" && drawerOpen;
    sealed class LocalState
    {
        public string Area { get; set; } = "live";
        public string Last { get; set; } = "";
        public double Width { get; set; } = 352;
        public double WideWidth { get; set; } = 390;
        public bool Auto { get; set; }
        public bool Pin { get; set; }
        public bool Mute { get; set; }
        public string FrameMode { get; set; }="auto";
        public bool ManualOff { get; set; }
        public Dictionary<string,Captions> Tracks { get; set; }=new();
        public string SettingsCategory { get; set; } = "";
        public int ClockStyle { get; set; }
        public bool Subtitles { get; set; }=true;
    }
    LocalState ReadState()
    {
        if(db.RestoredWindow() is {} data)
        {
            var restored=JsonSerializer.Deserialize<LocalState>(data)??new();
            var path=Path.Combine(db.Root,"window.json");
            string tmp=path+"."+Guid.NewGuid().ToString("N");
            try {File.WriteAllBytes(tmp,data);File.Move(tmp,path,true);db.RestoredWindow(clear:true);}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { }
            return restored;
        }
        try { return JsonSerializer.Deserialize<LocalState>(File.ReadAllText(Path.Combine(db.Root, "window.json"))) ?? new(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }
    void SaveState()
    {
        state.Mute = muted;
        var file = Path.Combine(db.Root, "window.json");
        try { File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(state)); File.Move(file + ".tmp", file, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Caption.Text = Ui.Error(ex); }
    }

    public MainWindow(bool sample=false)
    {
        studio=sample;
        InitializeComponent();
        var palette=new[]{"Quiet","Gold","CanvasColor","Surface"}
            .ToDictionary(key=>key,key=>((SolidColorBrush)Application.Current.Resources[key]).Color);
        void ApplyContrast()
        {
            if(closing)return;
            foreach(var (key,normal) in palette)
                if(Application.Current.Resources[key] is SolidColorBrush brush)
                    brush.Color=accessibility.HighContrast?
                        ui.GetColorValue(key is "Surface" or "CanvasColor" ? UIColorType.Background : UIColorType.Foreground):normal;
        }
        ApplyContrast();
        // HighContrastChanged requires a CoreWindow on some unpackaged desktops.
        // Observe the setting on the existing UI pulse without a WinRT event subscription.
        long contrastCheck=0;
        bool contrast=accessibility.HighContrast;
        pulse.Tick+=(_,_)=>{
            if(closing||Now<contrastCheck)return;
            contrastCheck=Now+1000;
            if(contrast==accessibility.HighContrast)return;
            contrast=!contrast;
            ApplyContrast();
            guide=null;
            if(area=="guide")Area("guide");
        };
        hwnd = WindowNative.GetWindowHandle(this);
        string root = Preview.Profile(studio);
#if LOCAL_TEST
        if (Program.Arguments is ["--compare" or "--tour" or "--verify", var folder])
        {
            qa = new Comparison(folder);
            root = qa.Profile;
        }
        if(Program.Arguments is ["--accept", "begin" or "restart" or "extra" or "english" or "daily" or "mosaic" or "stream" or "short" or "health" or "picture" or "preserved" or "submenus" or "paths" or "planner" or "rapid" or "episode" or "resume20" or "settings26" or "transport26"])
        {
            studio=true;
            string phase=Program.Arguments[1];
            root=Path.Combine(AppContext.BaseDirectory,"Acceptance19",phase=="resume20"?"episode":phase=="restart"?"begin":phase=="preserved"?"picture":phase);
            if(phase is "resume20" or "restart" or "preserved"?!Directory.Exists(root):Directory.Exists(root))throw new IOException("Invalid test folder");
        }
        else if(Program.Arguments is ["--accept", ..])throw new ArgumentException("Unknown acceptance scenario");
#endif
        db = new Library(root);
        Diagnosis.Open(root);
        cfg = db.Preferences();
#if !PUBLIC_BETA
        cfg.AutoUpdates = cfg.BetaUpdates = false;
#endif
        groups = db.Groups();
        #if LOCAL_TEST
        cfg.AutoUpdates = false;
        if(qa!=null)cfg.Language="de";
        if(Program.Arguments is ["--accept",var language])cfg.Language=language=="english"?"en":"de";
#endif
        DisplayLanguage.Apply(cfg.Language);
        network = new Network(cfg); sessions = new Sessions(network, cfg); import = new Importer(db, network, cfg);
        state = ReadState(); muted = state.Mute;
        plane = new VideoPlane(hwnd, VideoSlot);
        Title = "AETHER BETA 1.0";
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "AETHER.ico"));
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragArea);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonForegroundColor = Colors.White;
        AppWindow.TitleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(255,43,44,50);
        RectInt32 work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int w = Math.Min(1380, work.Width - 48), h = Math.Min(860, work.Height - 44);
#if LOCAL_TEST
        if (qa != null)
        {
            w = qa.Width; h = qa.Height;
            if(w>work.Width||h>work.Height)
                work=Screens().OrderByDescending(d=>d.Width).First();
        }
#endif
        AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - w)/2, work.Y + (work.Height - h)/2, w, h));
        AppWindow.Closing += (sender, e) =>
        {
            if (finished) return;
            e.Cancel = true;
            if (!closing) _ = RequestCloseAsync();
        };
        Root.Loaded += async (_, _) =>
        {
            if (started) return;
            started = true;
            Root.XamlRoot.Changed += (_, _) => Layout();
            try
            {
                Layout();
#if LOCAL_TEST
                if (qa != null) { await TestRun(); return; }
                if(Program.Arguments is ["--accept",var phase]){await Acceptance(phase);return;}
#endif
                if(!await ConfirmStartupAsync())return;
                if (studio)await SampleProfile();else {await StartProfile(); StartProgramUpdates();}
                StartUpdateChecks();
            }
            catch(Exception ex) { Program.Failure(ex); Notice("AETHER",Ui.Error(ex)); }
        };
        Arena.SizeChanged += (_, _) => Layout();
        foreach (var panel in new FrameworkElement[] { Drawer, ConsoleBar, Toast, Finder, VideoSlot })
            panel.SizeChanged += (_, _) => Clip();
        AppWindow.Changed += (_, e) =>
        {
            if (closing || !started || !e.DidPresenterChange) return;
            full = AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
            mini = AppWindow.Presenter.Kind == AppWindowPresenterKind.CompactOverlay;
            if (mini||full) { DismissOptions(false);CloseRail(false);StopMotion();drawerOpen = guideOpen = false; Drawer.Visibility = Quick.Visibility = Visibility.Collapsed; }
            else if (Viewing && state.Pin && IsLive){drawerOpen = true;Drawer.Visibility=Visibility.Visible;}
            FrameBar.Visibility = Visible(!full && !mini);
            FullGlyph.Glyph = full ? "\uE73F" : "\uE740";
            Label(Full,full?L("Vollbild verlassen · F11","Exit full screen · F11"):L("Vollbild · F11","Full screen · F11"));
            Label(Mini,mini?L("Zum Fenster zurück · P","Restore window · P"):L("Mini-Player · P","Mini player · P"));
            Layout(); ShowControls();
        };
        WireStations(); WirePlayer(); WireMosaic(); WireViewing(); WireNavigation(); WireDivider(); WireFinder();
        InstallOpenShortcut();
        Root.AddHandler(UIElement.PreviewKeyDownEvent,new KeyEventHandler(Keys),true);
        Root.AddHandler(UIElement.PointerMovedEvent,new PointerEventHandler((_,_)=>{keyboard=false;ShowControls();}),true);
        Root.AddHandler(UIElement.PointerPressedEvent,new PointerEventHandler((_,_)=>keyboard=false),true);
        VideoSlot.DoubleTapped += (_, _) => Fullscreen();
        VideoSlot.Tapped += (_, _) => { if (drawerOpen && !Docked) ToggleList(); else if (guideOpen) ToggleQuick(); else ShowControls(); };
        VideoSlot.PointerWheelChanged += (_,e)=>{Volume.Value += Math.Sign(e.GetCurrentPoint(VideoSlot).Properties.MouseWheelDelta)*4;e.Handled=true;};
        pulse.Tick += (_,_) => Tick();
        pulse.Start();
    }
    static new Visibility Visible(bool show) => show ? Visibility.Visible : Visibility.Collapsed;
    static void Label(FrameworkElement el,string title)
    {
        ToolTipService.SetToolTip(el,title);
        AutomationProperties.SetName(el,title);
    }
    async Task Shutdown()
    {
        closing = true; searching.Stop(); pulse.Stop(); StopMotion();
        try
        {
            life.Cancel(); pending?.Cancel(); findWork?.Cancel();
            await StopPlanner();
            await FinishCapture("done");CloseMosaic();await Task.WhenAll(retiring);
            SavePosition(); SaveState(); db.Save(cfg);
            await slot.Stop().WaitAsync(TimeSpan.FromSeconds(9));
            await Task.WhenAny(Diagnosis.Journal.Flush(),Task.Delay(500));
            await ApplyProfileOnExit();
        }
        catch (Exception ex) when (Fault.Recoverable(ex)) { Program.Failure(ex); }
        finally
        {
            plane.Dispose(); network.Dispose(); finished = true; Close();
        }
    }

    async Task StartProfile()
    {
        if(Program.Arguments is [var video]&&LocalVideo(video)){PlayFile(video);return;}
        // File associations select a local file only. The user must confirm import.
        if (Program.Arguments is [var path] && Path.IsPathFullyQualified(path)
            && !path.StartsWith(@"\\", StringComparison.Ordinal) && path.IndexOf(':',2)<0
            && Path.GetExtension(path).ToLowerInvariant() is ".m3u" or ".m3u8")
        {
            Area("setup");
            SetWelcomeFiles(path);
            return;
        }
        if (!cfg.Setup || db.Sources().Count == 0) { Area("setup"); return; }
        resumeItem = state.Last.Length > 0 ? await Task.Run(()=>db.Find(state.Last)) : null;
        if (resumeItem?.Kind != Kind.Live) resumeItem = null;
        await RefreshStations("");
        Area(state.Area is "guide" or "shelf" ? state.Area : "live");
        if (resumeItem != null && state.Auto && area == "live") PlayItem(resumeItem);
        else if(area=="live"&&!finding&&!railOpen&&current==null)
        {
            // A restored library has no onboarding button supplying keyboard focus.
            // Keep Ctrl+O and the other window shortcuts usable before the first tune.
            if(Resume.Visibility==Visibility.Visible)Resume.Focus(FocusState.Programmatic);
            else SwitchArea.Focus(FocusState.Programmatic);
        }
    }
    async Task LibraryReady()
    {
        try
        {
            await RefreshStations("");
            if (closing) return;
            shelf = guide = null; GoLive();
        }
        catch (Exception ex) when (Fault.Recoverable(ex)) { Notice("AETHER",Ui.Error(ex)); }
    }
    void WireDivider()
    {
        Resume.Click += (_,_)=> { if (resumeItem!=null) PlayItem(resumeItem); else if(!drawerOpen)ToggleList();else RevealStation(true); };
        Pin.Click += (_,_)=> PinList();
        DismissList.Click += (_,_)=> ToggleList();
        Divider.PointerPressed += (_,e)=>{sizing=true;Divider.CapturePointer(e.Pointer);e.Handled=true;};
        Divider.PointerMoved += (_,e)=>
        {
            if(!sizing)return;
            var size=Math.Clamp(e.GetCurrentPoint(Arena).Position.X,290,Math.Max(290,Math.Min(530,Arena.ActualWidth-390)));
            if (Arena.ActualWidth>1850) state.WideWidth=size; else state.Width=size;
            Layout();
        };
        Divider.PointerReleased += (_,e)=> { sizing=false;Divider.ReleasePointerCapture(e.Pointer);SaveState(); };
        Divider.PointerCaptureLost += (_,_)=>sizing=false;
    }
    static void MenuAction(MenuFlyout menu,string name,string glyph,Action action)
    {
        var item=new MenuFlyoutItem {Text=name,Icon=new FontIcon{Glyph=glyph,FontSize=15}};
        item.Click+=(_,_)=>action();menu.Items.Add(item);
    }
    void OpenMenu(MenuFlyout menu, FrameworkElement target)
    {
        inMenu=true;menu.Closed+=(_,_)=>{inMenu=false;ShowControls();};menu.ShowAt(target);
    }
    void GoLive()
    {
        Area("live");
        if(current!=null&&!IsLive&&!drawerOpen)SetDrawer(true);
    }
    void ReturnPlayer()
    {
        Area(current?.Kind==Kind.Live?"live":"watch");
        if(ended)EndAction.Focus(FocusState.Programmatic);
        else if(drawerOpen)RevealStation(true);
        else VideoSlot.Focus(FocusState.Programmatic);
    }
    void GoBack()
    {
        if(SettingsBack())return;
        if(ReturnToFinder())return;
        if(Loading&&area=="watch"){StopPlayback();return;}
        if(area=="shelf"){bool handled=false;BackShelf(ref handled);if(handled)return;}
        if(area=="watch"){Area("shelf");return;}
        if(area=="guide" && previousArea=="shelf"){Area("shelf");return;}
        if (area is "guide" or "shelf" or "setup" && current!=null)
        {
            ReturnPlayer();
            return;
        }
        GoLive();
    }
    partial void BackShelf(ref bool handled);
    void Area(string next)
    {
        if (closing) return;
        if (!cfg.Setup && next!="setup")return;
        CloseRail(false);DismissOptions(false);
        DismissSearch(false);
        // Keep focus on a surviving element before removing the active page or
        // return button. WinUI otherwise tabs into Search and opens it again.
        if(area!=next&&SwitchArea.Visibility==Visibility.Visible)
            SwitchArea.Focus(FocusState.Programmatic);
        if(area!=next)previousArea=area;
        if(current!=null&&!IsLive&&next=="shelf")SavePosition();
        area=next;
        if(area!="setup")welcome?.Leave();
        if(Viewing)WorkspaceHost.Child=null;
        bool first=area=="setup";
        NavStrip.Visibility=Visible(!first);
        Back.Visibility=Visible(!first||cfg.Setup);
        Back.IsEnabled=area!="live";Back.Opacity=Back.IsEnabled?1:0;
        if(!first){state.Area=area=="watch"?"shelf":area;SaveState();}
        Caption.Text=first?L("Einrichtung","Setup"):"";
        RefreshNavigation();
        Curtain.Visibility=Visible(Viewing&&(ended||Loading));
        WorkspaceHost.Visibility=Visible(!Viewing);
        StopMotion();
        guideOpen=false;Quick.Visibility=Visibility.Collapsed;
        drawerOpen=area=="live" && (state.Pin || current==null);
        Drawer.Visibility=Visible(drawerOpen);DrawerOffset.X=0;
        hudOpen=false;ConsoleBar.Visibility=Toast.Visibility=Visibility.Collapsed;
        if (area=="setup")WorkspaceHost.Child=CreateWelcome();
        if (area=="shelf")
        {
            shelf??=CreateShelf("");
            WorkspaceHost.Child=shelf;mediaPage?.RestoreSelection();
        }
        if (area=="guide")
        {
            if(guide==null||guidePosition.SourceChannel!=(IsLive?current!.Id:""))guide=CreateGridGuide("",current);
            WorkspaceHost.Child=guide;
        }
        if (Viewing)
        {
            ResumePanel.Visibility=Visible(current==null);
            ResumeTitle.Text=resumeItem?.Title??L("Wähle einen Sender","Choose a channel");
            ResumeText.Text=resumeItem!=null?L("Zuletzt gesehen","Last watched"):L("Öffne die Senderliste mit L oder suche nach einem Namen.","Press L for channels or search by name.");
            Resume.Content=resumeItem!=null?L("Weitersehen","Continue"):L("Sender öffnen","Show channels");
            ShowControls();
        }
        Layout();
        if (!Viewing)FadeIn19(WorkspaceHost);
        if (drawerOpen) RevealStation(false);
    }
}
