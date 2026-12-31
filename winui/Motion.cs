using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Input;
using System.Runtime.InteropServices;
using Windows.Graphics;
using Windows.System;
using Windows.UI.Core;

namespace AETHER;
public sealed partial class MainWindow
{
    [DllImport("user32.dll")] static extern bool GetCursorPos(out PointInt32 p);
    [DllImport("user32.dll")] static extern bool ScreenToClient(nint hwnd,ref PointInt32 point);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    // The disabled video child has no pointer handler of its own. In a WinUI
    // window it can inherit a stale IDC_WAIT after the cursor leaves XAML.
    // Respect native controls, resize handles, captures and application startup.
    [DllImport("user32.dll")] static extern nint ChildWindowFromPointEx(nint parent,PointInt32 point,uint flags);
    [DllImport("user32.dll")] static extern nint GetCursor();
    [DllImport("user32.dll")] static extern nint GetCapture();
    [DllImport("user32.dll")] static extern nint SetCursor(nint cursor);
    [DllImport("user32.dll")] static extern nint LoadCursorW(nint module,nint name);
    static readonly nint normalPointer=LoadCursorW(0,32512),busyPointer=LoadCursorW(0,32514);

    void VideoPointer(PointInt32 location)
    {
        if(!firstSample||ended||inMenu||dialogActive||GetCursor()!=busyPointer||GetCapture()!=0||normalPointer==0)return;
        var child=ChildWindowFromPointEx(hwnd,location,1);
        if(child==0)return;
        if(child==plane.Handle){SetCursor(normalPointer);return;}
        foreach(var tile in tiles)
            if(child==tile.Surface.Handle){SetCursor(normalPointer);return;}
    }
    PointInt32 lastCursor;
    long motionAt, toastUntil;
    bool hoverHud,lastMenu;
    static long Now => Environment.TickCount64;
    readonly Dictionary<Border, Slide> slides = [];
    sealed record Slide(TranslateTransform Shift,bool Horizontal,double Start,double Target,long At,int Duration,bool Opening);
    void MovePanel(Border panel, TranslateTransform offset, bool horizontal, double distance, bool open, int duration)
    {
        bool hidden = panel.Visibility != Visibility.Visible;
        if (hidden && !open) return;
        var start = hidden ? distance : horizontal ? offset.X : offset.Y;
        var end = open ? 0 : distance;
        if (horizontal) offset.X=start; else offset.Y=start;
        panel.Visibility = Visibility.Visible;
        panel.IsHitTestVisible = open;
        if (slides.Count==0) CompositionTarget.Rendering += Animate;
        var fraction = Math.Min(1,Math.Abs(end-start)/Math.Max(1,Math.Abs(distance)));
        slides[panel] = new(offset,horizontal,start,end,Now,MotionAllowed?(int)(duration*fraction):0,open);
        Animate(null,null);
    }
    void Animate(object? sender,object? args)
    {
        foreach (var (panel,s) in slides.ToArray())
        {
            double progress = s.Duration==0 ? 1 : Math.Clamp((Now-s.At)/(double)s.Duration,0,1);
            double offset = panel==ConsoleBar&&!s.Opening ?
                s.Start+(s.Target-s.Start)*progress*progress*(3-2*progress) :
                s.Target+(s.Start-s.Target)*Math.Pow(1-progress,3);
            if (s.Horizontal) s.Shift.X=offset;else s.Shift.Y=offset;
            if (progress>=1)
            {
                if (!s.Opening){panel.Visibility=Visibility.Collapsed;if(panel==Rail)RailScroll.Content=null;}
                slides.Remove(panel);
            }
        }
        if(slides.Count==0)CompositionTarget.Rendering-=Animate;
        PlaceHud();Clip();
    }
    void StopMotion()
    {
        if(!railOpen){Rail.Visibility=Visibility.Collapsed;RailScroll.Content=null;}
        slides.Clear(); CompositionTarget.Rendering-=Animate;
        expanding=false;CompositionTarget.Rendering-=Grow;
        DrawerOffset.X=HudOffset.Y=Quick.Height=0;Quick.Clip=null;
        Drawer.IsHitTestVisible=Quick.IsHitTestVisible=ConsoleBar.IsHitTestVisible=true;
    }
    void Layout()
    {
        if(!started||closing||Arena.ActualWidth<1)return;
        double width=Arena.ActualWidth, height=Arena.ActualHeight;
        SizeHeader(width);
        Finder.Width=Math.Clamp(width-26,1,578);Finder.MaxHeight=Math.Max(140,height-15);
        Matches.MaxHeight=Math.Clamp(height-155,65,402);
        FrameBar.Padding=new Thickness(10,0,Math.Max(145,AppWindow.TitleBar.RightInset/Root.XamlRoot.RasterizationScale+4),0);
        double rail = Math.Clamp(width>1850?state.WideWidth:state.Width,Math.Min(290,width),Math.Min(width,Math.Clamp(width-390,315,530)));
        Drawer.Width=Docked ? rail : Math.Min(width,Math.Clamp(width*.30,334,390));
        Pin.IsEnabled=!Narrow && current!=null && !full;
        PinGlyph.Glyph=Docked?"\uE77A":"\uE718";
        PinGlyph.Foreground=(Brush)Application.Current.Resources[Docked?"Gold":"Quiet"];
        Label(Pin,Docked?L("Senderliste lösen","Unpin channels"):L("Senderliste andocken","Dock channels"));
        DismissList.Visibility=Visible(current!=null);
        Divider.Visibility=Visible(Docked);
        Divider.Margin=new Thickness(rail,0,0,0);
        double left=Docked?rail+6:0;
        double spare=width-left-height*videoAspect;
        bool companion=Docked&&IsLive&&tiles.Count==0&&videoAspect>0&&spare>=324&&state.FrameMode is "auto" or "fit";
        double right=companion?Math.Min(spare,Math.Clamp(width*.14,316,436)):0;
        if (companion && Side.Visibility!=Visibility.Visible)Side.Child=SideSchedule();
        if(companion!= (Side.Visibility==Visibility.Visible))
        {
            Quick.Visibility=Visible(!companion&&guideOpen);
            Quick.Height=guideOpen&&!companion?64:0;
        }
        Side.Visibility=Visible(companion);
        Side.Width=right;
        Viewport.Margin=new Thickness(left,0,right,tiles.Count>0?183:0);
        Viewport.ColumnSpacing=Viewport.RowSpacing=tiles.Count==0?0:5;
        PlaceHud();PlaceOptions();
        ResumePanel.MaxWidth=Math.Max(160,width-left-right-70);
        Clip();
        if (!layoutQueued)
        {
            layoutQueued=true;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,()=>{layoutQueued=false;Clip();});
        }
    }
    bool layoutQueued;
    void PlaceHud()
    {
        if(!started||closing||Arena.ActualWidth<1)return;
        double width=Arena.ActualWidth,right=Side.Visibility==Visibility.Visible?Side.Width:0;
        double left=Docked?Drawer.Width+6:0;
        double visible=Drawer.Visibility==Visibility.Visible ? Math.Clamp(Drawer.Width+DrawerOffset.X,0,width):0;
        double pad=width<620?6:18;
        // Move only once the advancing edge reaches the controls. Both geometries
        // are derived from the same translation, including a mid-drag reversal.
        double x0=left+pad;
        double x1=Math.Max(x0+2,width-right-pad);
        if(Rail.Visibility==Visibility.Visible)x1=Math.Max(x0+2,Math.Min(x1,width-Rail.Width+RailOffset.X-pad));
        double initialWidth=Math.Min(1160,x1-x0);
        double normal=x0+(x1-x0-initialWidth)/2;
        double start=Math.Max(normal,Math.Min(visible+pad,x1-360));
        if(!Docked && width<720)start=Math.Max(normal,visible+pad);
        double room=Math.Min(initialWidth,x1-start);
        double bottom=room<600?7:16;
        bool compact=mini||room<413||Arena.ActualHeight<294;
        bool narrow=room<620;
        bool two=room>=780;
        ConsoleBar.HorizontalAlignment=HorizontalAlignment.Left;
        ConsoleBar.Opacity=room<208?0:1;
        ConsoleBar.Width=Math.Max(1,room);
        ConsoleBar.Margin=new Thickness(start,0,0,bottom);
        ConsoleBar.Padding=compact?new(5,1,5,4):narrow?new(10,9,10,7):new(21,14,21,12);
        Controls.ColumnSpacing=compact?1:6;
        TitleBand.Visibility=Visible(!compact);
        CompactStop.Visibility=Visible(compact);
        LiveBadge.Visibility=Visible(IsLive&&!behindEdge&&!narrow);
        StopTitle.Text=IsLive&&!narrow?L("Live-TV beenden","Stop live TV"):L("Beenden","Stop");
        Playing.FontSize=narrow?15:19;
        Playing.MaxLines=Arena.ActualHeight>=340&&tiles.Count==0?2:1;
        TitleBand.ColumnSpacing=0;
        LiveBadge.Margin=new Thickness(0,0,14,0);
        StopButton.Margin=new Thickness(narrow?6:14,0,0,0);
        Byline.Visibility=Visible(Byline.Text.Length>0);
        Byline.FontSize=narrow?12:13;
        if(IsLive&&FocusedTile==null&&current!=null)
        {
            string detail=room<570&&onAir!=null?current.Title+"   ·   "+remaining:liveSummary;
            if(Byline.Text!=detail)Byline.Text=detail;
        }
        Pause.Width=Pause.Height=compact?36:narrow?42:48;
        TransportKeys.Spacing=compact?0:narrow?3:12;
        Tools.Spacing=two?6:0;
        Prior.Visibility=Following.Visibility=Visible(room>=310);
        bool hasEpisodes=current?.Kind==Kind.Episode&&two&&!compact;
        PreviousEpisode.Visibility=FollowingEpisode.Visibility=Visible(hasEpisodes&&(previousInSeries!=null||nextInSeries!=null));
        PreviousEpisode.IsEnabled=previousInSeries!=null;FollowingEpisode.IsEnabled=nextInSeries!=null;
        PreviousEpisode.Opacity=previousInSeries==null?0:1;FollowingEpisode.Opacity=nextInSeries==null?0:1;
        ListToggle.Visibility=Visible(IsLive&&!mini&&room>=414);
        ListTitle.Visibility=Visible(room>=810);
        TracksTitle.Visibility=Visible(room>=(IsLive?982:820));
        CaptionsButton.Visibility=Visible(!compact&&room>=510);
        PlayerMenu.Visibility=Visible(room>=252);
        Full.Visibility=Visible(!mini||room>=370);
        Mini.Visibility=Visible(mini);
        Volume.Visibility=Visible(room>=510&&(!compact||room>=630));
        Volume.Width=narrow?64:two?122:91;
        Mute.Visibility=Visible(room>=267);
        AvailableTime.Visibility=Visible(room>410||!IsLive&&room>=315);
        TimelineBand.ColumnSpacing=0;
        Seek.Margin=new Thickness(AvailableTime.Visibility==Visibility.Visible?9:0,0,9,0);
        ToLive.Margin=new Thickness(6,0,0,0);
        TimelineBand.Visibility=Visible(FocusedTile==null&&(!compact||Arena.ActualHeight>=150));
        Toast.Margin=new Thickness(left+pad,16,pad+right,0);
        Toast.MaxWidth=Math.Max(128,room);
        HudClock.Visibility=Visible(full&&!mini&&state.ClockStyle!=2&&hudOpen&&!railOpen&&!Choosing&&Viewing);
        ArtworkBox.Visibility=Visible(StartingArt.Source!=null&&Arena.ActualHeight>=450);
    }
    long expandAt;
    double expandFrom,expandTo;
    bool expanding;
    void ExpandNext()
    {
        if(Side.Visibility==Visibility.Visible)
        {
            Quick.Visibility=Visibility.Collapsed;
            if(guideOpen)Side.Child=SideSchedule();
            Side.Opacity=guideOpen?1:.92;
            if(guideOpen&&Side.Child is StackPanel sp && sp.Children[sp.Children.Count-1] is Button b)b.Focus(FocusState.Programmatic);
            return;
        }
        expandAt=Now;
        expandFrom=Quick.Height;
        expandTo=guideOpen?64:0;
        Quick.Visibility=Visibility.Visible;
        Quick.IsHitTestVisible=guideOpen;
        if(!expanding){expanding=true;CompositionTarget.Rendering+=Grow;}
        Grow(null,null);
    }
    void Grow(object? s,object? e)
    {
        var t=MotionAllowed?Math.Min(1,(Now-expandAt)/186d):1;
        Quick.Height=expandTo+(expandFrom-expandTo)*Math.Pow(1-t,3);
        Quick.Clip=new RectangleGeometry{Rect=new Windows.Foundation.Rect(0,0,Math.Max(1,ConsoleBar.Width),Quick.Height)};
        if(t>=1)
        {
            expanding=false;CompositionTarget.Rendering-=Grow;
            Quick.Visibility=Visible(guideOpen&&Side.Visibility!=Visibility.Visible);
            Quick.Clip=null;
        }
        Clip();
    }
    void Clip()
    {
        if(!started||closing)return;
        List<VideoPlane.Cut> cuts = [new(Docked?null:Drawer),new(ConsoleBar.Opacity>0?ConsoleBar:null,14),new(Finder,12),new(Toast,10),new(OptionsPane,12),new(Rail),new(HudClock,8)];
        if((inMenu||lastMenu)&&Root.XamlRoot!=null)
        {
            var popups=VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot);
            for(int i=0;i<popups.Count;i++)
                if(popups[i].Child is FrameworkElement view)cuts.Add(new(view,6));
        }
        if(dialogActive)cuts.Add(new(Arena));
        if(primaryTag!=null)cuts.Add(new(primaryTag,6));
        foreach(var captions in captionsByHost.Values){cuts.Add(new(captions.A.Box,5));cuts.Add(new(captions.B.Box,5));}
        var all=cuts.ToArray();
        bool soundOnly=Viewing&&current!=null&&firstSample&&!ended&&Player is {Started:true} player&&
            player.Get("vid")=="no"&&player.Get("audio-codec-name")!=""&&tiles.Count==0;
        Listening.Visibility=Visible(soundOnly);
        plane.Arrange(!soundOnly&&Viewing&&current!=null&&Curtain.Visibility!=Visibility.Visible,all);
        foreach(var tile in tiles)
            tile.Surface.Arrange(Viewing&&tile.Slot.Current!=null&&!tile.Failed,[..all,new(tile.Tag,6)]);
    }
    void PinList()
    {
        if (full||Narrow||current==null)return;
        state.Pin=!state.Pin;drawerOpen=true;SaveState();
        slides.Remove(Drawer);DrawerOffset.X=0;
        Drawer.Visibility=Visibility.Visible;Drawer.IsHitTestVisible=true;
        Layout();ShowControls();RevealStation(false);
    }
    void SetDrawer(bool open, bool focus=true)
    {
        bool wasDocked=Docked;
        drawerOpen=open;
        if (wasDocked||Docked)
        {
            slides.Remove(Drawer);
            Drawer.IsHitTestVisible=open;Drawer.Visibility=Visible(open);DrawerOffset.X=0;
        }
        else MovePanel(Drawer,DrawerOffset,true,-Drawer.Width,open,209);
        Layout();
        if(open)DispatcherQueue.TryEnqueue(()=>{if(drawerOpen&&!closing)RevealStation(focus);});
        else if(focus)VideoSlot.Focus(FocusState.Programmatic);
        ShowControls();
    }
    void ToggleList(bool focus=true)
    {
        if(area!="live"||mini)return;
        if(hudOpen)ShowControls();
        if(guideOpen)CloseQuick();
        if(current==null && drawerOpen){RevealStation(focus);return;}
        SetDrawer(!drawerOpen,focus);
    }
    void ShowControls()
    {
        if(closing||!Viewing||current==null||ended||Curtain.Visibility==Visibility.Visible)return;
        motionAt=Now;
        if(hudOpen)return;
        hudOpen=true;
        MovePanel(ConsoleBar,HudOffset,false,Math.Max(192,ConsoleBar.ActualHeight+28),true,215);
    }
    void HideControls()
    {
        if(!hudOpen)return;
        hudOpen=false;
        MovePanel(ConsoleBar,HudOffset,false,Math.Max(192,ConsoleBar.ActualHeight+28),false,205);
    }
    void Notice(string heading,string text)
    {
        if(closing)return;
        if(!Viewing){Caption.Text=text;return;}
        ToastKicker.Text=heading;ToastText.Text=text;
        Toast.Visibility=Visibility.Visible;
        toastUntil=Now+1950;
        if(MotionAllowed)
        {
            var v=Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(Toast);
            var anim=v.Compositor.CreateScalarKeyFrameAnimation();
            anim.InsertKeyFrame(0,.64f);anim.InsertKeyFrame(1,1);anim.Duration=TimeSpan.FromMilliseconds(108);
            v.StartAnimation("Opacity",anim);
        }
        Clip();
    }
    void MonitorInput()
    {
        if(Choosing&&(SelectedPlayer!=optionPlayer||ended||!Viewing))DismissOptions(false);
        if(inMenu||lastMenu)Clip();
        lastMenu=inMenu;
        if(Toast.Visibility==Visibility.Visible && Now>=toastUntil){Toast.Visibility=Visibility.Collapsed;Clip();}
        if(!Viewing||current==null)return;
        if(GetForegroundWindow()==hwnd && GetCursorPos(out var cursor))
        {
            bool moved=!cursor.Equals(lastCursor);
            lastCursor=cursor;
            if(ScreenToClient(hwnd,ref cursor) && cursor.X>=0 && cursor.Y>=0 && cursor.X<AppWindow.ClientSize.Width && cursor.Y<AppWindow.ClientSize.Height)
            {
                VideoPointer(cursor);
                if(moved){keyboard=false;ShowControls();}
            }
        }
        bool activeFocus=keyboard && FocusManager.GetFocusedElement(Root.XamlRoot) is Control focus && focus.FocusState==FocusState.Keyboard;
        if(!railOpen&&!finding&&!ended&&!dragging&&!sizing&&!inMenu&&!Choosing&&!guideOpen&&!hoverHud&&!activeFocus&&Now-motionAt>2620)HideControls();
    }
    static bool Down(VirtualKey key)=>(InputKeyboardSource.GetKeyStateForCurrentThread(key)&CoreVirtualKeyStates.Down)!=0;
    void FocusSearch()
    {
        if(!finding && ReturnToFinder())return;
        if(!finding){RememberFocus();OpenFinder();}
        FocusFinderInput();
    }
    void Keys(object sender,KeyRoutedEventArgs e)
    {
        if (applyingUpdate) { e.Handled=true; return; }
        if(closing||e.Handled||dialogActive)return;
        if(e.Key==VirtualKey.F1&&!Choosing){e.Handled=true;Help17();return;}
        if(e.Key==VirtualKey.O&&Down(VirtualKey.Control)&&!Down(VirtualKey.Menu)&&!Down(VirtualKey.Shift)&&!e.KeyStatus.WasKeyDown)
        {e.Handled=true;DispatchOpen();return;}
        if(area=="setup"){if(!inMenu&&!Choosing&&SettingsBackKey(e.Key))e.Handled=true;return;}
        keyboard=true;ShowControls();
        var key=e.Key;
        bool ctrl=Down(VirtualKey.Control);
        if(Choosing){e.Handled=OptionKey(key,Down(VirtualKey.Shift));return;}
        if(inMenu)return;
        if(railOpen)
        {
            if(SettingsBackKey(key)){e.Handled=true;return;}
            if(key==VirtualKey.Escape){CloseRail();e.Handled=true;return;}
            if(e.OriginalSource is TextBox or PasswordBox or AutoSuggestBox or ComboBox or NumberBox)return;
            if(key==VirtualKey.I&&panelId=="info"){CloseRail();e.Handled=true;return;}
            if(!ctrl)return;
        }
        if(ctrl&&key==VirtualKey.Enter&&current!=null&&!finding)
        {CloseRail(false);ReturnPlayer();e.Handled=true;return;}
        if(ctrl&&key==VirtualKey.G&&area=="live"&&!finding&&!railOpen)
        {
            if(!drawerOpen){SetDrawer(true);DispatcherQueue.TryEnqueue(()=>{if(!closing&&drawerOpen)ShowStationGroups(Categories);});}
            else ShowStationGroups(Categories);e.Handled=true;return;
        }
        if(ctrl&&!Down(VirtualKey.Menu)&&!Down(VirtualKey.Shift)&&key is >=VirtualKey.Number1 and <=VirtualKey.Number5)
        {GoSection((int)key-(int)VirtualKey.Number1);e.Handled=true;return;}
        if(ctrl&&key==(VirtualKey)188){PreferencesMenu();e.Handled=true;return;}
        if(ctrl&&Down(VirtualKey.Shift)&&key==VirtualKey.I){ExportStats();e.Handled=true;return;}
        if(ctrl&&key==VirtualKey.K)
        {
            CloseRail(false);FocusSearch();
            e.Handled=true;return;
        }
        if(finding)
        {
            if(key==VirtualKey.Escape){DismissSearch(true);e.Handled=true;}
            return;
        }
        if(key==VirtualKey.Escape&&!inMenu&&ReturnToFinder()){e.Handled=true;return;}
        if(key==VirtualKey.Escape)
        {
            if(e.OriginalSource is TextBox or PasswordBox||inMenu)return;
            if(Loading||ended)StopPlayback();
            else if(guideOpen)CloseQuick();
            else if(drawerOpen&&!Docked&&current!=null)ToggleList();
            else if(full||mini)WindowMode(AppWindowPresenterKind.Overlapped);
            else if(Viewing&&current!=null){VideoSlot.Focus(FocusState.Programmatic);HideControls();}
            else if(area!="live") GoBack();
            e.Handled=true;return;
        }
        if(e.OriginalSource is TextBox or PasswordBox or AutoSuggestBox or ComboBox or NumberBox || inMenu)return;
        if(!ctrl&&key==VirtualKey.I&&Viewing&&!Down(VirtualKey.Menu)&&!e.KeyStatus.WasKeyDown){PlaybackInfo();e.Handled=true;return;}
        if(ctrl&&!Down(VirtualKey.Menu)&&!Down(VirtualKey.Shift)&&key==VirtualKey.S&&Viewing&&current!=null&&!railOpen){StopPlayback();e.Handled=true;return;}
        if(ctrl&&key==VirtualKey.D&&drawerOpen){StarStation();e.Handled=true;return;}
        if(ctrl&&Viewing&&!Down(VirtualKey.Menu)&&ViewingShortcut(key)){e.Handled=true;return;}
        if(ctrl||Down(VirtualKey.Menu))return;
        if(area=="guide"&&key==VirtualKey.G){GoBack();e.Handled=true;return;}
        if(!Viewing)return;
        if (e.OriginalSource is Slider && key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Home or VirtualKey.End or VirtualKey.Up or VirtualKey.Down)return;
        // Mouse-opened menus restore programmatic focus to their anchor.
        // Space must still pause. Preserve activation on keyboard-focused buttons.
        if (e.OriginalSource is ButtonBase button &&
            (key==VirtualKey.Enter || key==VirtualKey.Space&&button.FocusState==FocusState.Keyboard))return;
        string press = key switch { VirtualKey.PageUp=>"PageUp",VirtualKey.PageDown=>"PageDown",_=>key.ToString() };
        var command=cfg.Keys.FirstOrDefault(x=>x.Value==press).Key;
        if(command==null)command=key switch
        {VirtualKey.A=>"audioTrack",VirtualKey.L=>"list",VirtualKey.G=>"guide",VirtualKey.P=>"mini",VirtualKey.F11=>"fullscreen",VirtualKey.End=>"live",_=>""};
        if (e.KeyStatus.WasKeyDown && command is not ("previous" or "next" or "back" or "forward"))return;
        switch(command)
        {
            case "audioTrack":NextAudioTrack();break;
            case "list": ToggleList();break;
            case "guide": ToggleQuick();break;
            case "fullscreen":Fullscreen();break;
            case "mini":ToggleMini();break;
            case "mute":MutePlayer();break;
            case "pause":PausePlayer();break;
            case "back":Jump(-10);break;
            case "forward":Jump(10);break;
            case "previous":NavigateVideo(-1);break;
            case "next":NavigateVideo(1);break;
            case "live":LiveEdge();break;
            case "stop":StopPlayback();break;
            default:return;
        }
        e.Handled=true;
    }
    void WindowMode(AppWindowPresenterKind mode)
    {
        if(current==null)return;
        if(mode==AppWindowPresenterKind.CompactOverlay&&tiles.Count>0){Notice("MultiView",L("Zuerst Einzelansicht wählen","Select single view first"));return;}
        if(mode==AppWindowPresenterKind.CompactOverlay)
        {
            var presenter=CompactOverlayPresenter.Create();
            AppWindow.SetPresenter(presenter);
        }
        else AppWindow.SetPresenter(mode);
        ShowControls();
    }
    void NextAudioTrack()
    {
        if(SelectedPlayer is not {} p)return;
        var tracks=Enumerable.Range(0,Math.Clamp((int)p.Number("track-list/count"),0,256))
            .Select(i=>"track-list/"+i+"/").Where(key=>p.Get(key+"type")=="audio").ToList();
        if(tracks.Count==0)return;
        int n=(tracks.FindIndex(key=>p.Get(key+"id")==p.Get("aid"))+1)%tracks.Count;
        var key=tracks[n];
        if(!p.Set("aid",p.Get(key+"id"))){Busy();return;}
        Notice(L("Tonspur","Audio track")+"  "+(n+1)+" / "+tracks.Count,
            Join19(p.Get(key+"lang"),p.Get(key+"codec")));
    }
    void Fullscreen()=>WindowMode(full?AppWindowPresenterKind.Overlapped:AppWindowPresenterKind.FullScreen);
    void ToggleMini()=>WindowMode(mini?AppWindowPresenterKind.Overlapped:AppWindowPresenterKind.CompactOverlay);
}
