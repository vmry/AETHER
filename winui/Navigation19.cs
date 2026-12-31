using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Windowing;
using System.Globalization;
using System.Numerics;
using Windows.System;
namespace AETHER;
public sealed partial class MainWindow
{
    Button[] mainLinks=[];
    string[] navTitles=[];
    int categoryLayout=-1,previousNav=-1;
    double requestedRail;
    bool railOpen;
    string panelId="";
    Control? focusBeforeRail;
    void WireNavigation()
    {
        mainLinks=[SwitchArea,NavGuide,NavFilms,NavSeries,NavResume];
        navTitles=[L("Live-TV","Live TV"),L("Programm","Guide"),L("Filme","Movies"),L("Serien","Series"),L("Weiterschauen","Continue watching")];
        for(int i=0;i<mainLinks.Length;i++)
        {
            var n=i;var link=mainLinks[i];
            link.Height=39;link.CornerRadius=new(7);link.BorderThickness=new(0);link.Padding=new(10,4,10,5);
            link.Background=new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            Label(link,navTitles[n]);AutomationProperties.SetAcceleratorKey(link,"Ctrl+"+(n+1));
            ToolTipService.SetToolTip(link,navTitles[n]+L("   Strg+","   Ctrl+")+(n+1));
            link.Click+=(_,_)=>GoSection(n);
        }
        ElementCompositionPreview.SetIsTranslationEnabled(NavLine,true);
        Destinations.SizeChanged+=(_,_)=>MoveUnderline(false);
        NavOverflow.Click+=(_,_)=>{
            var menu=new MenuFlyout();
            MenuAction(menu,navTitles[1],"\uE787",()=>GoSection(1));
            MenuAction(menu,navTitles[4],"\uE823",()=>GoSection(4));
            OpenMenu(menu,NavOverflow);
        };
        Label(NavOverflow,L("Programm und Weiterschauen","Guide and continue watching"));
        Label(Back,L("Zurück","Back"));Back.Click+=(_,_)=>GoBack();
        PrefName.Text=L("Einstellungen","Settings");
        Label(Options,PrefName.Text);ToolTipService.SetToolTip(Options,PrefName.Text+L("   Strg+,","   Ctrl+,"));
        Options.Click+=(_,_)=>{if(SettingsActive)CloseRail();else PreferencesMenu();};
        WireSettingsTrail();
        NowTitle.Text=L("Zur Wiedergabe","Return to player");Label(NowPlaying,NowTitle.Text);
        NowPlaying.Click+=(_,_)=>{CloseRail(false);ReturnPlayer();};
        Label(RailClose,L("Schließen","Close"));RailClose.Click+=(_,_)=>CloseRail();
        Search.PlaceholderText=L("Suchen   Strg+K","Search   Ctrl+K");
        Label(Search,L("Suchen","Search"));Label(QuickSearch,Search.PlaceholderText);
        QuickSearch.Click+=(_,_)=>{CloseRail(false);FocusSearch();};
        Search.GettingFocus+=(_,_)=>{if(railOpen)CloseRail(false);};
        TestOutput.Content=L("Wiedergabe prüfen","Check playback");TestOutput.Click+=(_,_)=>VideoSettings19();
        Rail.SizeChanged+=(_,_)=>Clip();
        Root.AddHandler(UIElement.PointerPressedEvent,new PointerEventHandler((_,e)=>{
            if(dialogActive||inMenu)return;
            if(e.GetCurrentPoint(Root).Properties.PointerUpdateKind==Microsoft.UI.Input.PointerUpdateKind.XButton1Pressed)
            {
                if(SettingsBack())e.Handled=true;
                return;
            }
            if(!railOpen||Choosing)return;
            var at=e.GetCurrentPoint(Rail).Position;
            if(at.X<0&&at.Y>=0)CloseRail(false);
        }),true);
        pulse.Tick+=(_,_)=>{
            if(closing)return;
            ReadClock();
            if(railOpen&&panelId=="info"&&Now>=refreshInfoAt)RefreshPlaybackInfo();
        };
        RefreshClock(DateTime.Now,true);
    }
    void GoSection(int index)
    {
        if(!cfg.Setup||closing||dialogActive)return;
        if(full||mini)WindowMode(AppWindowPresenterKind.Overlapped);
        DismissOptions(false);CloseRail(false);DismissSearch(false);
        switch(index)
        {
            case 0:
                if(area=="live"&&current!=null){if(!drawerOpen)SetDrawer(true);else RevealStation(true);}
                else GoLive();
                break;
            case 1:Area("guide");break;
            default:NavigateShelf(index==2?"films":index==3?"series":"resume");break;
        }
        RefreshNavigation();
    }
    int CurrentPage=>area switch{
        "guide"=>1,"watch"=>current?.Kind==Kind.Episode?3:2,
        "shelf"=>shelfSection=="series"?3:shelfSection=="resume"?4:2,_=>0};
    void RefreshNavigation()
    {
        if(mainLinks.Length==0)return;
        for(int i=0;i<mainLinks.Length;i++)
        {
            bool selected=i==CurrentPage;
            mainLinks[i].Foreground=Paint17(selected?"Gold":"Quiet");
            AutomationProperties.SetItemStatus(mainLinks[i],selected?L("Aktiv","Selected"):"");
        }
        NavOverflow.Foreground=Paint17(CurrentPage is 1 or 4?"Gold":"Quiet");
        MoveUnderline(previousNav>=0&&previousNav!=CurrentPage);
        previousNav=CurrentPage;
    }
    void MoveUnderline(bool animate)
    {
        if(mainLinks.Length==0||NavStrip.ActualWidth<=1||area=="setup")return;
        var target=mainLinks[CurrentPage];
        if(target.Visibility!=Visibility.Visible)target=NavOverflow;
        if(target.ActualWidth<=1)return;
        double x=target.TransformToVisual(NavStrip).TransformPoint(new()).X;
        NavLine.Width=Math.Max(19,target.ActualWidth-18);
        float dest=(float)(x+(target.ActualWidth-NavLine.Width)/2);
        var visual=ElementCompositionPreview.GetElementVisual(NavLine);
        if(animate&&MotionAllowed)
        {
            var move=visual.Compositor.CreateScalarKeyFrameAnimation();
            move.InsertKeyFrame(1,dest);move.Duration=TimeSpan.FromMilliseconds(185);
            visual.StartAnimation("Translation.X",move);
        }
        else {visual.StopAnimation("Translation.X");visual.Properties.InsertVector3("Translation",new Vector3(dest,0,0));}
    }
    void SizeHeader(double width)
    {
        bool setup=area=="setup";
        double available=width-(capture!=null?44:0)-Math.Max(145,AppWindow.TitleBar.RightInset/Root.XamlRoot.RasterizationScale+4);
        int compact=available<465?2:available<805?1:0;
        NavStrip.Visibility=Visible(!setup);
        if(categoryLayout!=compact)
        {
            string[] glyphs=["\uE7F4","\uE787","\uE8B2","\uE7F9","\uE823"];
            categoryLayout=compact;
            for(int i=0;i<mainLinks.Length;i++)
            {
                var link=mainLinks[i];link.Visibility=Visible(compact<2||i is 0 or 2 or 3);
                link.Content=compact==0?new TextBlock{Text=navTitles[i],FontWeight=Microsoft.UI.Text.FontWeights.SemiBold}:
                    new FontIcon{Glyph=glyphs[i],FontSize=17};
                link.Width=compact==0?double.NaN:40;
            }
            NavOverflow.Visibility=Visible(compact==2);
            DispatcherQueue.TryEnqueue(()=>{if(!closing)MoveUnderline(false);});
        }
        Brand.Visibility=Visible(available>432||setup);
        Wordmark.Visibility=Visible(available>=1020||setup&&available>330);
        NowPlaying.Visibility=Visible(current!=null&&(!Viewing||railOpen||area=="live"&&!IsLive));
        NowTitle.Visibility=Visible(available>=1180);
        PrefName.Visibility=Visible(available>=1140);
        bool edit=available>=1040||available is >=600 and <805;
        SearchSlot.Visibility=Visible(!setup);
        Search.Visibility=Magnifier.Visibility=Visible(edit&&!setup);
        QuickSearch.Visibility=Visible(!edit&&!setup);
        Search.Width=available>=1430?232:available>=1140?166:130;
        Search.PlaceholderText=Search.Width<150?L("Suchen","Search"):L("Suchen   Strg+K","Search   Ctrl+K");
        WallClock.Visibility=Visible(state.ClockStyle!=2&&available>=532);
        CalendarPart.Visibility=Visible(state.ClockStyle==0&&available>=1180);
        if(Rail.Visibility==Visibility.Visible)Rail.Width=Math.Max(190,Math.Min(requestedRail,width));
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,ExactSpelling=true)]
    [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
    static extern int GetUserDefaultLocaleName(System.Text.StringBuilder name,int length);
    long nextTimeCheck;
    DateTime displayedMinute=DateTime.MinValue;
    void ReadClock()
    {
        if(Now<nextTimeCheck)return;nextTimeCheck=Now+500;
        RefreshClock(DateTime.Now,false);
    }
    void RefreshClock(DateTime time,bool force=false)
    {
        if(!force&&displayedMinute.Ticks/TimeSpan.TicksPerMinute==time.Ticks/TimeSpan.TicksPerMinute)return;
        displayedMinute=time;
        // Use the Windows regional settings even when AETHER's UI language is overridden.
        // Recreate the format once per minute to pick up user overrides in a running session.
        var name=new System.Text.StringBuilder(85);
        var region=GetUserDefaultLocaleName(name,name.Capacity)>0 ?
            new CultureInfo(name.ToString(),true) : CultureInfo.CurrentCulture;
        string pattern=region.DateTimeFormat.ShortDatePattern;
        string day=(pattern.Contains("ddd",StringComparison.Ordinal)?"":time.ToString("ddd",region)+" ")+time.ToString("d",region);
        const string separator="  ·  ";
        string stamp=time.ToString("t",region);
        CalendarPart.Text=day+separator.TrimEnd();ClockPart.Text=stamp;
        HudClockValue.Text=state.ClockStyle==0?day+separator+stamp:stamp;
        var spoken=time.ToString("D",region)+", "+stamp;
        ToolTipService.SetToolTip(WallClock,spoken);
        AutomationProperties.SetName(WallClock,spoken);
    }
    void FadeIn19(FrameworkElement element,int milliseconds=170)
    {
        if(!MotionAllowed||closing)return;
        var v=ElementCompositionPreview.GetElementVisual(element);
        var enter=v.Compositor.CreateScalarKeyFrameAnimation();enter.InsertKeyFrame(0,.34f);enter.InsertKeyFrame(1,1);
        enter.Duration=TimeSpan.FromMilliseconds(milliseconds);v.StartAnimation("Opacity",enter);
    }
    void Hover19(FrameworkElement element)
    {
        bool hover=false,focus=false;
        void Adjust()
        {
            if(!MotionAllowed||!element.IsLoaded||closing)return;
            var v=ElementCompositionPreview.GetElementVisual(element);
            v.CenterPoint=new((float)element.ActualWidth*.5f,(float)element.ActualHeight*.5f,0);
            var anim=v.Compositor.CreateVector3KeyFrameAnimation();
            float factor=hover||focus?1.012f:1;
            anim.InsertKeyFrame(1,new(factor,factor,1));anim.Duration=TimeSpan.FromMilliseconds(114);
            v.StartAnimation("Scale",anim);
        }
        element.PointerEntered+=(_,_)=>{hover=true;Adjust();};element.PointerExited+=(_,_)=>{hover=false;Adjust();};
        element.GotFocus+=(_,_)=>{focus=true;Adjust();};element.LostFocus+=(_,_)=>{focus=false;Adjust();};
    }
    void OpenRail(string title,FrameworkElement body,string id,double width=452)
    {
        if(closing)return;
        RememberSettingsPage();
        if(!railOpen)focusBeforeRail=FocusManager.GetFocusedElement(Root.XamlRoot) as Control;
        if(Choosing)DismissOptions(false);
        if(finding)DismissSearch(false);
        routeCheck?.Cancel();requestedRail=width;panelId=id;railOpen=true;
        RailTitle.Text=title;AutomationProperties.SetAutomationId(Rail,"rail."+id);
        // Move focus off the outgoing content before removing the focused child.
        if(Rail.IsLoaded&&Rail.Visibility==Visibility.Visible)RailClose.Focus(FocusState.Programmatic);
        PrepareSettingsPage(body,id);
        RailScroll.Content=body;RailScroll.ChangeView(null,0,null,true);
        SizeHeader(Arena.ActualWidth);
        Rail.Width=Math.Max(190,Math.Min(requestedRail,Arena.ActualWidth));
        if(Rail.Visibility!=Visibility.Visible||slides.ContainsKey(Rail))MovePanel(Rail,RailOffset,true,Rail.Width,true,205);
        FadeIn19(body);RailClose.Focus(FocusState.Programmatic);
        PlaceHud();Clip();
    }
    void CloseRail(bool focus=true)
    {
        if(!railOpen)return;
        RememberSettingsPage();
        routeCheck?.Cancel();railOpen=false;panelId="";
        if(focus&&focusBeforeRail is {IsLoaded:true} target&&target.Visibility==Visibility.Visible)target.Focus(FocusState.Programmatic);
        else if(Viewing)VideoSlot.Focus(FocusState.Programmatic);
        focusBeforeRail=null;
        MovePanel(Rail,RailOffset,true,Rail.Width,false,176);
        SizeHeader(Arena.ActualWidth);ShowControls();
    }
}
