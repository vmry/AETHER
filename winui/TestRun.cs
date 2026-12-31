#if LOCAL_TEST
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Windowing;
namespace AETHER;
public sealed partial class MainWindow
{
    readonly Comparison? qa;
    void Evidence(string text) => File.AppendAllText(Path.Combine(qa!.Profile,"checks.txt"), $"{Now} {text}\n");
    async Task WaitFor(Func<bool> test, string stage, int limit=12000)
    {
        long start=Now;
        while(!test())
        {
            if(Now-start>limit)throw new TimeoutException($"{stage} opened={slot.Opening} started={Player?.Started} loaded={Player?.Loaded} end={Player?.End} n={Player?.NativeError} title={current?.Title} status={ToastText.Text}");
            await Task.Delay(20,life.Token);
        }
    }
    bool Moving()=>Player is {Started:true,Loaded:true,WorkerId:>0,End:null} p&&p.Get("vo-configured")=="yes"&&p.Number("time-pos")>0;
    async Task TestRun()
    {
        var input=qa!;
        try
        {
            cfg.Setup=true;cfg.Hardware=true;Volume.Value=0;cfg.Volume=0;muted=true;cfg.Artwork=false;
            cfg.Proxy=false;cfg.Cache=128;cfg.Buffer=3;cfg.Timeout=8;
            db.Save(cfg);
            bool verify=Program.Arguments[0]=="--verify";
            bool movieTour=input.Tour&&File.Exists(Path.Combine(AppContext.BaseDirectory,"cinema-tour"));
            var source=new Source{Name="Studio",Address=input.Playlist,Guides=input.Guide,AllowLan=true,Connections=1,Interval=0};
            var stats=await Task.Run(()=>import.Refresh(source,life.Token));
            if(stats.Count!=4096||stats.Shows!=12288)throw new InvalidDataException("Invalid fixture");
            if(verify||movieTour)cfg.Artwork=true;
            if(verify||movieTour)await Task.Run(()=>import.Refresh(new Source{Name="Cinema",Address=input.English,AllowLan=true,Connections=1,Interval=0},life.Token));
            await RefreshStations("");
            var orbit=stationRows.Single(row=>row.Title=="Orbit").Station;
            Area("live");
            PlayItem(orbit);
            await WaitFor(Moving,"start",18000);
            if(movieTour){Area("shelf");await Task.Delay(1050);}
            input.Ready(Player!.WorkerId!.Value,hwnd);
            if(verify||input.Tour)
            {
                await input.WaitForRecordAsync();
                if(movieTour)await ShelfTour();
                else if(verify)await Verify();else await Tour();
                input.Done();
            }
            await input.WaitForFinishAsync();
            var p=Player!;
            input.End(p.WorkerId!.Value,p.Get("current-vo"),p.Get("current-gpu-context"),p.Get("hwdec-current"),p.Number("time-pos"),p.Number("frame-drop-count",-1),p.Number("decoder-frame-drop-count",-1),p.Get("current-ao"),p.Number("audio-pts",-1));
        }
        catch(Exception ex){Program.Failure(ex);}
        await Shutdown();
    }
    static void Invoke(FrameworkElement el)
    {
        var peer=FrameworkElementAutomationPeer.CreatePeerForElement(el);
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
    }
    async Task Shot(string name,int settle=450)
    {
        await Task.Delay(settle);
        Evidence($"{name} {area} {current?.Title} worker={Player?.WorkerId} pos={Player?.Number("time-pos")} plane={plane.Bounds.X},{plane.Bounds.Y} {plane.Bounds.Width}x{plane.Bounds.Height} seek={Time.Text} scale={Root.XamlRoot.RasterizationScale} focus={Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(Root.XamlRoot)?.GetType().Name}");
        await qa!.ShotAsync(name,hwnd);
    }
    FrameworkElement? Named(string id, DependencyObject? root=null)
    {
        root??=Root;
        if(root is FrameworkElement element && Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(element)==id)return element;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            if(Named(id,VisualTreeHelper.GetChild(root,i)) is {} hit)return hit;
        return null;
    }
    void Check(bool good,string message)
    {
        Evidence((good?"OK ":"CHECK ")+message);
        if(!good)throw new InvalidOperationException(message);
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct ScreenBounds { internal int Left,Top,Right,Bottom; }
    delegate bool DisplayEnumerator(nint monitor,nint dc,ref ScreenBounds bounds,nint data);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool EnumDisplayMonitors(nint hdc,nint clip,DisplayEnumerator callback,nint data);
    static List<Windows.Graphics.RectInt32> Screens()
    {
        List<Windows.Graphics.RectInt32> rects=[];
        bool Read(nint monitor,nint dc,ref ScreenBounds r,nint data)
        {
            rects.Add(new(r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top));
            return true;
        }
        if(!EnumDisplayMonitors(0,0,Read,0))throw new InvalidOperationException("display");
        return rects;
    }
    async Task ShelfTour()
    {
        await Task.Delay(1380);
        Invoke(Named("shelf.open.0")!);
        await Task.Delay(2050);GoBack();
        await Task.Delay(1200);
        ((SelectorBarItem)Named("shelf.series")!).IsSelected=true;
        await Task.Delay(1320);Invoke(Named("shelf.open.0")!);
        await Task.Delay(2010);Invoke(Named("shelf.episode.1")!);
        await Task.Delay(2750);GoBack();await Task.Delay(1690);
        GoBack();await Task.Delay(1040);
    }
    async Task SetupCheck()
    {
        cfg.Setup=false;
        Area("setup");
        await Shot("setup",730);
        Check(Named("welcome.sample")!=null,"studio entry available");
        string path=Path.Combine(qa!.Profile,"demo.m3u");
        File.WriteAllText(path,"#EXTM3U\n#EXTINF:-1,Sample AETHER\nhttps://studio.invalid/watch/channel\n");
        SetWelcomeFiles(path);
        Check(await SubmitWelcomeAsync(),"local file via onboarding");
        await WaitFor(()=>area=="live" && stationLoad==null,"onboarding");
        ShowControls();SetDrawer(true);
        await Shot("list");
        Invoke(Categories);await Shot("categories",780);
        var popups=VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot);
        for(int i=0;i<popups.Count;i++)
            if(Named("groups.apply",popups[i].Child) is {} apply)Invoke(apply);
        await Task.Delay(550);
        Invoke(SwitchArea);await Shot("navigation",630);
        popups=VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot);
        for(int i=0;i<popups.Count;i++)popups[i].IsOpen=false;
        await Task.Delay(460);
        Area("shelf");await Shot("poster",1400);
        Invoke(Named("shelf.open.0")!);await Shot("film",820);GoBack();
        await Task.Delay(500);((SelectorBarItem)Named("shelf.series")!).IsSelected=true;await Task.Delay(550);
        Invoke(Named("shelf.open.0")!);await Shot("series",1060);
        GoBack();GoLive();await Task.Delay(650);
        var w=Player!;
        if(!w.WorkerId.HasValue)throw new InvalidOperationException();
        int old=w.WorkerId.Value;
        using(var sub=System.Diagnostics.Process.GetProcessById(old))
        {
            if(sub.MainModule?.FileName!=Environment.ProcessPath)throw new InvalidOperationException("Unexpected test worker");
            sub.Kill();
        }
        await WaitFor(()=>Moving()&&Player!.WorkerId!=old,"worker recovery",12000);
        Evidence($"recovered worker {old} -> {Player!.WorkerId}");
    }
    async Task Verify()
    {
        if(File.Exists(Path.Combine(AppContext.BaseDirectory,"setup-check"))){await SetupCheck();return;}
        if(!File.Exists(Path.Combine(AppContext.BaseDirectory,"layout-only")))
        {
        await Task.Delay(2130);
        ShowControls();await Shot("live");
        int worker=Player!.WorkerId!.Value;
        var bounds=plane.Bounds;
        Invoke(ListToggle);await Task.Delay(66);
        Evidence($"transition at 66ms x={DrawerOffset.X}, open={drawerOpen}");
        ToggleList();await Task.Delay(47);ToggleList();await Shot("list");
        Check(plane.Bounds.Equals(bounds)&&Player.WorkerId==worker&&drawerOpen&&DrawerOffset.X==0,"overlay, interrupted twice, no geometry change");
        SelectStation(3,true);await Task.Delay(120);
        Check(current!.Title=="Orbit"&&tune==1,"browse without tune");RevealStation(true);
        var selected=Channels.ContainerFromIndex(0) as FrameworkElement;
        var top=selected?.TransformToVisual(Root).TransformPoint(default).Y;
        StarStation();await Task.Delay(260);
        Check(stationRows[0].Station.Star&&top!=null&&top==selected?.TransformToVisual(Root).TransformPoint(default).Y,"favourite anchor");
        Invoke(Pin);await Shot("dock");
        Check(Docked&&Player.WorkerId==worker,"pinned");
        ToggleQuick();await Shot("now");
        CloseQuick();await Task.Delay(245);
        Area("guide");await Shot("grid",900);
        long stamp=guidePosition.Start;
        GoBack();await Task.Delay(380);
        Area("guide");await Task.Delay(530);
        Check(stamp>0 && guidePosition.Start==stamp,"guide time restored");
        GoBack();await Shot("back");
        await Task.Delay(250);
        var timer=System.Diagnostics.Stopwatch.StartNew();
        long render=-1;
        void Frame(object? s,object? e)
        {
            if(Byline.Text.StartsWith("Alpin",StringComparison.Ordinal))
            { render=timer.ElapsedMilliseconds;CompositionTarget.Rendering-=Frame; }
        }
        CompositionTarget.Rendering+=Frame;
        NavigateVideo(1);
        await WaitFor(()=>Moving()&&current?.Title=="Alpin","alpin");
        Evidence($"zap visual-render-event={render}ms first-vo-sample={timer.ElapsedMilliseconds}ms pos={Player?.Number("time-pos")}");
        await Shot("tuned");
        for(int i=0;i<10;i++){NavigateVideo(1);await Task.Delay(68);}
        await WaitFor(Moving,"burst");await Task.Delay(220);
        Check(current!.Id==stationRows[11].Station.Id&&active==slot.Current?.Player,"ten changes, latest wins");
        FocusSearch();await Task.Delay(120);
        Search.Text="Orbit";await WaitFor(()=>appliedSearch=="Orbit"&&stationLoad==null,"filter");
        FocusSearch();await Task.Delay(180);
        Check(Search.Text=="Orbit"&&Search.SelectionLength==5&&stationRows.Count>15,"search retained");
        Check(results.Count>0&&stationRows.Count>4000,"finder independent of stations");
        await Shot("search");DismissSearch(true);
        Invoke(Sort);await Task.Delay(440);await WaitFor(()=>stationLoad==null,"sort");
        var at=CurrentStationIndex();
        NavigateVideo(1);await WaitFor(Moving,"sorted next");
        Check(current!.Id==stationRows[(at+1)%stationRows.Count].Station.Id,"sorted next");
        NavigateVideo(-1);await WaitFor(Moving,"sorted previous");
        Check(current!.Id==stationRows[at].Station.Id,"sorted previous");
        Invoke(Sort);await Task.Delay(440);
        ShowControls();await Task.Delay(500);Invoke(Pause);await WaitFor(()=>Player?.Get("pause")=="yes","pause");
        Invoke(Pause);await WaitFor(()=>Player?.Get("pause")=="no","resume");
        await WaitFor(()=>Player?.Number("time-pos")>=6.8,"buffer");
        ShowControls();await Task.Delay(400);
        var range=(IRangeValueProvider)FrameworkElementAutomationPeer.CreatePeerForElement(Seek).GetPattern(PatternInterface.RangeValue);
        Evidence($"seek {range.Minimum}-{range.Maximum} pos={Player!.Number("time-pos")}");
        range.SetValue(Math.Max(range.Minimum,range.Maximum-6));
        await WaitFor(()=>ToLive.Visibility==Visibility.Visible,"timeshift",3000);
        await Shot("delay");
        Invoke(ToLive);await WaitFor(()=>ToLive.Visibility==Visibility.Collapsed,"live edge");
        await Shot("returned");
        worker=Player.WorkerId!.Value;
        ToggleMini();await Shot("mini",850);
        Check(mini&&Moving(),"mini");
        ToggleMini();await Task.Delay(540);Fullscreen();await Shot("fullscreen",780);
        Fullscreen();await Task.Delay(500);
        Check(!full&&!mini&&worker==Player.WorkerId&&Moving(),"presenters, same PID");
        }else{SetDrawer(true);PinList();await Task.Delay(520);}
        int originalPid=Player!.WorkerId!.Value;
        var origin=AppWindow.Position;var size=AppWindow.Size;
        var original=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Primary);
        var visited=new HashSet<ulong>{original.DisplayId.Value};
        AppWindow.Resize(new Windows.Graphics.SizeInt32(840,580));
        await Task.Delay(650);ShowControls();await Shot("small");
        Evidence($"small client {AppWindow.ClientSize.Width}x{AppWindow.ClientSize.Height} scale={Root.XamlRoot.RasterizationScale}");
        var dimensions=new Dictionary<int,int>();
        foreach(var r in Screens().OrderBy(x=>x.Width))
        {
            Evidence($"screen {r.X}/{r.Y} {r.Width}x{r.Height}");
            var w=r.Width;
            int number=dimensions[w]=dimensions.GetValueOrDefault(w)+1;
            AppWindow.MoveAndResize(r);await Task.Delay(750);ShowControls();
            var actual=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Primary);
            if(actual.OuterBounds.X!=r.X||actual.OuterBounds.Y!=r.Y)
            {Evidence($"SKIP requested display {w} not reached");continue;}
            visited.Add(actual.DisplayId.Value);
            Evidence($"visited {AppWindow.ClientSize.Width}x{AppWindow.ClientSize.Height} scale={Root.XamlRoot.RasterizationScale}");
            await Shot("screen-"+w+(number==1?"":"-"+number));
        }
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(origin.X,origin.Y,size.Width,size.Height));
        await Task.Delay(480);
        if(visited.Count<2)Evidence("SKIP monitor transfer: fewer than two distinct displays visited");
        else Check(DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Primary).DisplayId.Value==original.DisplayId.Value &&
            originalPid==Player.WorkerId&&Moving(),"monitor transfer and return, same PID");
        Area("shelf");await Shot("movies",1400);
        Invoke(Named("shelf.open.0")!);await Shot("detail",900);
        Invoke(Named("shelf.play")!);await Task.Delay(300);await WaitFor(()=>current?.Kind==Kind.Film&&Moving(),"film");
        await Task.Delay(450);GoBack();await Task.Delay(510);
        Check(area=="shelf"&&Named("shelf.play")!=null,"movie detail restored");
        GoBack();await Task.Delay(340);
        ((SelectorBarItem)Named("shelf.series")!).IsSelected=true;await Task.Delay(620);
        Invoke(Named("shelf.open.0")!);await Shot("episodes",1100);
        Invoke(Named("shelf.episode.0")!);await Task.Delay(300);await WaitFor(()=>current?.Kind==Kind.Episode&&Moving(),"episode");
        GoBack();await Shot("episode-return");
        Check(area=="shelf"&&Named("shelf.episode.0")!=null,"episode detail restored");
        Area("setup");await Shot("welcome");
        GoLive();PlayItem(stationRows[0].Station);await WaitFor(Moving,"back to live");
        cfg.Motion=2;SetDrawer(false);SetDrawer(true);
        Check(slides.Count==0&&DrawerOffset.X==0,"reduced motion");
    }
    async Task Tour()
    {
        await Task.Delay(1350);ShowControls();await Task.Delay(580);
        Invoke(ListToggle);await Task.Delay(1670);
        Invoke(Pin);await Task.Delay(1560);
        Invoke(Following);await Task.Delay(300);await WaitFor(Moving,"next");
        await Task.Delay(1980);ToggleQuick();await Task.Delay(2750);
        CloseQuick();await Task.Delay(500);Invoke(DismissList);await Task.Delay(800);
        ShowControls();Jump(-6);await Task.Delay(1870);
        Invoke(ToLive);await Task.Delay(1430);
        Invoke(Full);await Task.Delay(4130);
        Fullscreen();await Task.Delay(1400);
    }
}
#endif
