using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Windowing;
using System.Text.Json;

namespace AETHER;
public sealed partial class MainWindow
{
    sealed class Tile(Grid grid, VideoPlane surface, Button tag, TextBlock message)
    {
        public Grid Host=grid;
        public VideoPlane Surface=surface;
        public Button Tag=tag;
        public TextBlock Message=message;
        public PlaybackSlot Slot=new();
        public Item? Station;
        public int Generation,Attempts,Variants;
        public bool Failed,Alternate;
        public Captions? CaptionsOverride;
        public string? FrameMode;
        public int CaptionRequest;
        public long Opened,Motion;
        public double Position=-1;
        public Settings Config=new();
        public EngineSession? Engine=>Slot.Current?.Player;
    }
    readonly List<Tile> tiles=[];
    readonly List<Task> retiring=[];
    Button? primaryTag;
    Tile? FocusedTile;
    EngineSession? SelectedPlayer=>FocusedTile is {} panel?panel.Engine:Player;
    Item? SelectedChannel=>FocusedTile is {} panel?panel.Station:current;
    LiveCapture? capture;
    long nextCaptureCheck;
    EngineSession? writingPlayer;
    bool startingCapture;
    Task recordingChange=Task.CompletedTask;
    int audioVersion;
    string lastCapture="";
    void ConfigurePlayer(EngineSession p,bool audible)
    {
        p.Set("volume",cfg.Volume);
        p.Set("mute",muted||!audible?"yes":"no");
        var tile=tiles.FirstOrDefault(t=>t.Engine==p);
        p.Set("aether-framing",tile?.FrameMode??(tile==null?temporaryFrame:null)??state.FrameMode);
    }
    void ExportStats()
    {
        if(SelectedPlayer is not {} p)return;
        try
        {
            string path=Path.Combine(db.Root,"Playback-Stats.json");
            var participants=tiles.Select(x=>x.Engine).Prepend(Player).OfType<EngineSession>()
                .Where(x=>!x.DecoderExited).Select(x=>new{Worker=x.WorkerId,Muted=x.Get("mute"),
                    Video=x.Get("video-format"),Frames=x.Number("aether-frames",-1),Position=x.Number("time-pos",-1)}).ToArray();
            var snapshot=new { Participants=participants, PathName="AETHER ENGINE",p.PathReason,Worker=p.WorkerId,Status=p.Get("aether-status"),
                Frames=p.Number("aether-frames",-1),FrameSignalsMerged=p.Number("aether-coalesced",-1),DeviceResets=p.Number("aether-resets",-1),
                Video=p.Get("video-format"),FPS=p.Number("container-fps",-1),Audio=p.Get("audio-codec-name"),AudioTrack=p.Get("aid"),InputChannels=p.Get("audio-params/channel-count"),PcmChannels=p.Get("audio-out-params/channel-count"),AudioRate=p.Get("audio-params/samplerate"),SourceColor=p.Get("aether-color"),TargetColor=p.Get("video-target-params/primaries"),Surface=p.Get("video-target-params/gamma"),RenderMeter=p.Get("aether-meter"),TestLevels=p.Get("aether-levels"),Packets=p.Get("aether-packet"),Output=p.Get("current-ao"),
                Muted=p.Get("mute"),Volume=p.Number("volume"),Paused=p.Get("pause"),RangeStart=p.Get("aether-range-start"),RangeEnd=p.Get("aether-range-end"),
                FrameDrops=p.Number("frame-drop-count",-1),DecoderDrops=p.Number("decoder-frame-drop-count",-1),
                PresentationTime=p.Number("time-pos",-1),HW=p.Get("hwdec-current"),Vo=p.Get("current-vo"),
                Context=p.Get("current-gpu-context"),Width=p.Number("width"),Height=p.Number("height"),Scale=Root.XamlRoot.RasterizationScale,
                PlaneWidth=plane.Bounds.Width,PlaneHeight=plane.Bounds.Height,MediaProcesses=participants.Length,
                WindowDipWidth=Root.ActualWidth,WindowDipHeight=Root.ActualHeight,VideoDipWidth=VideoSlot.ActualWidth,VideoDipHeight=VideoSlot.ActualHeight,
                Aspect=p.Number("aether-aspect"),PAR=p.Number("aether-par"),Framing=p.Get("aether-framing"),Zoom=p.Number("aether-zoom"),
                ActiveTop=p.Number("aether-edge"),ActiveBottom=p.Number("aether-edge"),Samples=p.Number("aether-probes"),Screen=p.Get("aether-screen"),
                Fullscreen=full,Docked,Companion=Side.Visibility==Visibility.Visible?Side.ActualWidth:0,MainSid=p.Get("sid"),SecondSid=p.Get("secondary-sid"),
                SubVisible=p.Get("sub-visibility"),SecondVisible=p.Get("secondary-sub-visibility"),OffConfirmed=p.SubtitlesOff,Version=BuildNumber.Current.Label,Nominal=p.Get("aether-nominal"),VFR=p.Get("aether-vfr"),RateMax=p.Get("aether-fps-max"),Presented=p.Get("aether-rate"),SkippedMinimized=p.Get("aether-hidden"),Late=p.Get("aether-late"),Seeks=p.Get("aether-seeks") };
            File.WriteAllText(path+".tmp",JsonSerializer.Serialize(snapshot));
            File.Move(path+".tmp",path,true);
        }
        catch(Exception ex) when(Fault.Recoverable(ex)){Notice("AETHER",Ui.Error(ex));}
    }
    void WireMosaic()
    {
        WirePlanner();
        Label(PlayerMenu,L("Weitere Optionen","More options"));
        CaptureStatus26.Click+=(_,_)=>{if(capture is {} running)EditJob(running.Job,"stop");};
        PlayerMenu.Click+=(_,_)=>PlayerTools();
        Viewport.SizeChanged+=(_,_)=>Clip();
    }
    void LayoutMenu(FrameworkElement anchor)
    {
        var menu=new MenuFlyout();
        foreach(var count in new[]{1,2,4})
        {
            var text=count==1?L("Einzelansicht","Single view"):L($"{count} Sender",$"{count} channels");
            var entry=new ToggleMenuFlyoutItem{Text=text,IsChecked=tiles.Count+1==count};
            AutomationProperties.SetAutomationId(entry,"mosaic."+count);
            entry.Click+=(_,_)=>SetMosaic(count);
            menu.Items.Add(entry);
        }
        OpenMenu(menu,anchor);
    }
    Button MakeTag(int number)
    {
        var b=new Button{HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,Margin=new(12),
            Background=Paint17("Surface"),Padding=new(12,6,12,6),CornerRadius=new(6),BorderThickness=new(2)};
        AutomationProperties.SetAutomationId(b,"tile."+number);
        return b;
    }
    Brush Paint17(string key)=>(Brush)Application.Current.Resources[key];
    void ResizeTiles()
    {
        Viewport.ColumnDefinitions[1].Width=tiles.Count>0?new(1,GridUnitType.Star):new(0);
        Viewport.RowDefinitions[1].Height=tiles.Count>1?new(1,GridUnitType.Star):new(0);
        Layout();
        DispatcherQueue.TryEnqueue(Clip);
    }
    void SetMosaic(int count)
    {
        if(count==1){CloseMosaic();return;}
        if(!IsLive||current==null||mini||area!="live")return;
        if(writingPlayer!=null&&!PrimaryRecording){Notice("MultiView",L("Aufnahme zuerst beenden","Stop recording first"));return;}
        if(tiles.Count+1==count)return;
        if(tiles.Count>0)CloseMosaic();
        primaryTag=MakeTag(1);
        primaryTag.Click+=(_,_)=>SelectTile(null);
        VideoSlot.Children.Add(primaryTag);
        var choices=stationRows.Select(row=>row.Station).Where(s=>s.Id!=current.Id).Take(count-1).ToList();
        for(int i=1;i<count;i++)
        {
            var host=new Grid{Background=Paint17("CanvasColor"),IsTabStop=true};
            Grid.SetRow(host,i/2);Grid.SetColumn(host,i%2);
            var msg=new TextBlock{Text=L("Sender wählen","Choose channel"),VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center,
                Margin=new(16),TextWrapping=TextWrapping.Wrap,TextAlignment=TextAlignment.Center,Foreground=Paint17("Quiet")};
            host.Children.Add(msg);
            var tag=MakeTag(i+1);host.Children.Add(tag);
            var tile=new Tile(host,new VideoPlane(hwnd,host),tag,msg);
            tiles.Add(tile);Viewport.Children.Add(host);
            tag.Click+=(_,_)=>SelectTile(tile);
            host.Tapped+=(_,_)=>SelectTile(tile);
            host.SizeChanged+=(_,_)=>Clip();
            if(i<=choices.Count)TuneTile(tile,choices[i-1]);
        }
        DrawTags();ResizeTiles();ShowControls();
    }
    void DrawTags()
    {
        void Style(Button b,int n,string title,bool selected)
        {
            var text=$"{n}   {title}";
            b.Content=new TextBlock{Text=text,TextTrimming=TextTrimming.CharacterEllipsis,FontWeight=Microsoft.UI.Text.FontWeights.SemiBold};
            b.MaxWidth=Math.Max(120,Viewport.ActualWidth/2-34);
            b.Background=Paint17("Surface");
            b.BorderBrush=Paint17(selected?"Gold":"Surface");
            AutomationProperties.SetName(b,text+(selected?L(", aktiv",", active"):""));
            ToolTipService.SetToolTip(b,L("Für Ton und Senderwechsel auswählen","Select for sound and tuning"));
        }
        if(primaryTag!=null)Style(primaryTag,1,current?.Title??"",FocusedTile==null);
        for(int i=0;i<tiles.Count;i++)
        {
            var tile=tiles[i];
            Style(tile.Tag,i+2,tile.Station?.Title??L("Sender wählen","Choose channel"),tile==FocusedTile);
        }
        DispatcherQueue.TryEnqueue(Clip);
    }
    async void SelectTile(Tile? tile)
    {
        if(tile!=null&&!tiles.Contains(tile))return;
        if(FocusedTile==tile)return;
        var turn=++audioVersion;
        var before=SelectedPlayer;
        try
        {
            if(before!=null&&before.End==null&&!before.DecoderExited&&!await before.SetAsync("mute","yes",life.Token))
            {Busy();return;}
            if(turn!=audioVersion||closing)return;
            FocusedTile=tile;
            if(SelectedPlayer is {} after)ConfigurePlayer(after,true);
            MarkPlayingStation(SelectedChannel?.Id);
            DrawTags();UpdateCaption();PlaceHud();ShowControls();
            if(railOpen&&panelId=="info")RefreshPlaybackInfo();
            if(tile!=null&&tile.Station==null)SetDrawer(true);
        }
        catch(Exception ex) when(Fault.Recoverable(ex)){if(!closing)Busy();}
    }
    void UpdateCaption()
    {
        if(FocusedTile is {} tile)
        {
            Playing.Text=tile.Station?.Title??L("Sender wählen","Choose channel");
            Byline.Text=L("Aktives Bild ","Active tile ")+(tiles.IndexOf(tile)+2);
            Quick.Visibility=Visibility.Collapsed;
        }
        else if(current!=null)PresentShow(current);
    }
    async void TuneTile(Tile tile,Item station,bool automatic=false)
    {
        if(!tiles.Contains(tile)||closing)return;
        var id=++tile.Generation;
        bool Valid()=>!closing&&tiles.Contains(tile)&&id==tile.Generation;
        if(writingPlayer!=null&&writingPlayer==tile.Engine)await FinishCapture("interrupted");
        if(!Valid())return;
        if(!automatic)
        {
            tile.Attempts=tile.Variants=0;tile.Config=cfg with {};tile.Alternate=false;
            SetIntent(tile.Config,tile.CaptionsOverride??DefaultSubtitles);
            if(drawerOpen&&!state.Pin)SetDrawer(false);
        }
        if(tile.Station?.Id!=station.Id&&(tile.FrameMode=="cinema"||tile.FrameMode?.StartsWith("zoom-")==true))tile.FrameMode=null;
        tile.Failed=true;tile.Station=station;tile.Position=-1;
        tile.Message.Text=L("Verbindung wird aufgebaut …","Connecting…");
        DrawTags();
        if(FocusedTile==tile){MarkPlayingStation(station.Id);UpdateCaption();}
        void Fail(string cause)
        {
            if(!Valid())return;
            tile.Failed=true;tile.Message.Text=cause;
            _=tile.Slot.Stop();Clip();
        }
        try
        {
            (Source? Source,Media Media) target=studio&&station.Source==Studio.SourceId
                ?(null,new Media(await Task.Run(()=>Studio.PathFor(station),life.Token)))
                :await PlaybackSelection.Resolve(db,station,null,life.Token);
            if(!Valid())return;
            tile.Slot.Switch(sessions,network,new(target.Source,target.Media,tile.Surface.Handle,tile.Config with{LiveInput=true},tile.Alternate),false,ex=>
            {
                if(!Valid())return;
                if(ex!=null||tile.Engine==null){Fail(ex==null?L("Quelle fehlt","Source missing"):Ui.Error(ex));return;}
                ConfigurePlayer(tile.Engine,FocusedTile==tile);
                tile.Failed=false;tile.Opened=tile.Motion=Now;tile.Message.Text="";
                Clip();
            });
        }
        catch(Exception ex) when(Fault.Recoverable(ex)){Fail(Ui.Error(ex));}
    }
    void MonitorTiles()
    {
        foreach(var tile in tiles)
        {
            if(tile.Failed||tile.Engine is not {} p||tile.Station==null)continue;
            var time=p.Number("time-pos",-1);
            if(time!=tile.Position||p.Get("pause")=="yes"){tile.Motion=Now;tile.Position=time;}
            var issue=EngineOptions.OutputProblem(p,(Now-tile.Opened)/1000d,(Now-tile.Motion)/1000d,cfg.Timeout);
            if(p.End==null&&!p.DecoderExited&&issue==null)continue;
            tile.Failed=true;
            issue??=p.DecoderExited?"workerLost":EngineOptions.Problem(tile.Slot.Current!,true);
            bool rec=writingPlayer==p;
            if(rec)_=FinishCapture("interrupted");
            var path=tile.Variants<3?EngineOptions.Next(issue,tile.Config,tile.Slot.Current!.CanAlternate,ref tile.Alternate):null;
            bool loop=studio&&p.End=="eof"&&p.Started&&Now-tile.Opened>1000;
            if(!rec&&p.Get("pause")!="yes"&&(loop||path!=null||((issue=="workerLost"||Delivery.Temporary(issue))&&tile.Attempts<Math.Clamp(cfg.Attempts,0,3))))
            {
                if(path!=null)tile.Variants++;else if(!loop)tile.Attempts++;
                TuneTile(tile,tile.Station,true);
            }
            else
            {
                tile.Message.Text=Ui.T(issue);_=tile.Slot.Stop();Clip();
            }
        }
    }
    void CloseMosaic()
    {
        if(tiles.Count==0)return;
        retiring.RemoveAll(task=>task.IsCompletedSuccessfully);
        ++audioVersion;
        if(primaryTag!=null)VideoSlot.Children.Remove(primaryTag);
        primaryTag=null;FocusedTile=null;
        foreach(var tile in tiles.ToArray())
        {
            tiles.Remove(tile);tile.Generation++;
            captionsByHost.Remove(tile.Host);tile.Surface.Arrange(false);Viewport.Children.Remove(tile.Host);
            retiring.Add(Retire(tile));
        }
        if(!closing&&current!=null)
        {
            ResizeTiles();UpdateCaption();MarkPlayingStation();
            if(Player!=null)ConfigurePlayer(Player,true);
        }
        async Task Retire(Tile tile)
        {
            if(writingPlayer!=null&&writingPlayer==tile.Engine)await FinishCapture("done");
            await tile.Slot.Stop();tile.Surface.Dispose();
        }
    }
    async void ToggleCapture()
    {
        // A recorder surviving playback stop may belong to a different
        // channel. Confirm its title before acting on that background job.
        if(capture is {} background && (writingPlayer==null || writingPlayer!=SelectedPlayer))
        {EditJob(background.Job,"stop");return;}
        if(capture!=null||startingCapture){await FinishCapture("done");return;}
        if(applyingUpdate||closing)return;
        if(SelectedPlayer is not {Loaded:true} engine||SelectedChannel is not {Kind:Kind.Live} station){Busy();return;}
        if(!recordingChange.IsCompleted)return;
        startingCapture=true;writingPlayer=engine;
        recordingChange=Begin();
        await recordingChange;
        async Task Begin()
        {
            try
            {
                // Reconcile jobs from an earlier process before the first
                // instant recording can register itself as running.
                if(planner==null)await WithPlanner();
                if(closing||applyingUpdate||(engine!=SelectedPlayer&&openingRecordingLease?.Player!=engine))return;
                capture=await LiveCapture.StartAsync(db,engine,station,PlanFolder,openingRecordingLease);
                if(openingRecordingLease is {} retained)
                {
                    capture.Retain(retained);
                    openingRecordingLease=null;
                }
                nextCaptureCheck=0;
                Label(CaptureStatus26,L("Aufnahme beenden","Stop recording")+" · "+station.Title);
                CaptureStatus26.Visibility=Visibility.Visible;
                Layout();
                Notice(L("Aufnahme läuft","Recording"),station.Title);
            }
            catch(Exception ex) when(Fault.Recoverable(ex))
            {writingPlayer=null;Notice(L("Aufnahme fehlgeschlagen","Recording failed"),Ui.Error(ex));}
            finally
            {
                openingRecordingLease?.Dispose();
                openingRecordingLease=null;
                if(capture==null)writingPlayer=null;
                startingCapture=false;
            }
        }
    }
    async Task FinishCapture(string stateCode)
    {
        await recordingChange;
        if(capture is not {} activeCapture)return;
        capture=null;writingPlayer=null;
        recordingChange=activeCapture.End(stateCode);
        await recordingChange;
        if(closing)return;
        CaptureStatus26.Visibility=Visibility.Collapsed;
        Layout();
        bool done=activeCapture.Job.State=="done";
        if(done)lastCapture=activeCapture.Job.Path;
        Notice(done?L("Aufnahme gespeichert","Recording saved"):L("Aufnahme unterbrochen","Recording interrupted"),activeCapture.Job.Title);
    }
}
