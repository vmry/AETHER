using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Windowing;
using System.Globalization;
namespace AETHER;

public sealed partial class MainWindow
{
    readonly PlaybackSlot slot = new();
    CancellationTokenSource? pending;
    int tune;
    long savedAt, guideUntil, edgeClock;
    double edgeOrigin;
    // The demuxer may prefetch seconds of future media, even on live feeds.
    // Follow the position of normal playout. Never equate readahead with user delay.
    double LiveLimit(double position, double start, double end)
    {
        if(edgeClock==0){edgeOrigin=position;edgeClock=Now;}
        double at=edgeOrigin+(Now-edgeClock)/1000d;
        if(!editedPosition && Player?.Get("pause")!="yes" || at> end+2 && end>start || at<position-1)
        {edgeOrigin=position;edgeClock=Now;at=position;}
        return Math.Clamp(Math.Max(at,position),start,Math.Max(start,end));
    }
    bool updating, firstSample, retry, ended, editedPosition;
    EngineSession? active;
    EngineSession? Player => active;
    Control? beforeGuide;

    long openedAt;
    double lastPosition, lastDuration;
    bool complete, delayShown, seekPending;
    Item? nextEpisode;
    bool Loading => current!=null && !ended && !firstSample;
    Settings transportOptions=new();
    (double Time,bool Paused,string Audio)? restoreAfterSwitch;
    bool alternate, wasPaused, internalRestart;
    int attempts,variants;
    double observed=-1;
    long movingAt,retryAt;
    string resumeNotice="";
    bool PrimaryRecording=>writingPlayer!=null&&writingPlayer==Player;
    void Recover(string problem)
    {
        if(current==null||ended||closing)return;
        bool recording=PrimaryRecording;
        if(recording)_=FinishCapture("interrupted");
        if(active?.IsWindows==true&&problem is "unsupported" or "audioFail" or "renderFail")
        {Failed(null);return;}
        DiagnosticFailure(problem,null);
        if(IsLive&&(firstSample&&(wasPaused||behindLive>=2)||recording))
        {
            EndScreen(false,recording?L("Aufnahme unterbrochen. Datei in Aufnahmen prüfen.","Recording interrupted. Check Recordings."):
                L("Zeitversatz verloren. Erneut versuchen startet Live-TV.","Buffer lost. Retry starts live TV."));
            return;
        }
        string? path=variants>=3?null:EngineOptions.Next(problem,transportOptions,slot.Current?.CanAlternate==true,ref alternate);
        if(path!=null){variants++;fallbackReason=Ui.T(problem)+" · "+Ui.T(path);}
        else if(IsLive&&(problem=="workerLost"||Delivery.Temporary(problem))&&attempts<Math.Clamp(cfg.Attempts,0,3))
            attempts++;
        else{EndScreen(false,Ui.T(problem));return;}
        if(!IsLive)SavePosition();
        resumeNotice=path==null?L("Verbindung wiederhergestellt","Reconnected"):Ui.T(path);
        ++tune;active=null;_ = slot.Stop();
        retryAt=Now+(path!=null?250:500*(1<<Math.Max(0,attempts-1)));
        Diagnosis.Note(DiagnosticKind.Retry,ms:retryAt-Now,attempt:attempts+variants);
        if(Viewing)Notice(L("Wiedergabe","Playback"),L("Erneuter Verbindungsversuch …","Reconnecting…"));
    }
    void PlayItem(Item item)
    {
        if(item.Kind==Kind.Live&&FocusedTile!=null){TuneTile(FocusedTile,item);return;}
        if(item.Kind!=Kind.Live)CloseMosaic();
        Start(item,false);
    }
    void Start(Item item,bool recovering,bool restart=false)
    {
        if(closing)return;
        DismissOptions(false);
        if(!recovering)
        {
            DismissSearch(false);
            if(current?.Id!=item.Id)temporaryFrame=null;
            fallbackReason="";restoreAfterSwitch=null;
            transportOptions=cfg with {};SetIntent(transportOptions,Preference(item));alternate=false;attempts=variants=0;resumeNotice="";
        }
        if(PrimaryRecording)
        {
            var sequence=++tune;
            _=AfterClose();return;
            async Task AfterClose()
            {
                await FinishCapture("done");
                if(!closing&&sequence==tune)Start(item,recovering,restart);
            }
        }
        internalRestart=recovering;retryAt=0;observed=-1;movingAt=Now;wasPaused=false;
        ++seekVersion;awaitingEdge=false;behindLive=listingDelay=0;
        SavePosition();
        bool live=item.Kind==Kind.Live;
        bool reuse=live&&IsLive&&current!.Source==item.Source&&current.Id!=item.Id&&
            Player is {End:null} old&&old.Get("pause")=="no"&&!editedPosition&&!recovering;
        int request=++tune;
        pending?.Cancel();
        var cancel=pending=CancellationTokenSource.CreateLinkedTokenSource(life.Token);
        bool showOpening=!recovering&&(!live || current==null);
        active=null; warnedAudio="";edgeClock=0;openedAt=Now;
        if(!recovering)Diagnosis.Journal.BeginPlayback();
        if(!recovering)lastPlaybackSnapshot.Clear();
        diagnosticInput=("unknown","unknown");
        Diagnosis.Note(DiagnosticKind.Connecting,attempt:attempts+variants);
        current=item;retry=recovering;videoAspect=0;
        firstSample=ended=editedPosition=complete=delayShown=seekPending=false;
        lastDuration=lastPosition=0;
        nextEpisode=null;dragging=false;
        if(!recovering)
        {
        if(guideOpen)CloseQuick();
        if(area!=(live?"live":"watch"))Area(live?"live":"watch");
        if(drawerOpen&&!state.Pin)SetDrawer(false);
        else if(drawerOpen)RevealStation(false);
        ResumePanel.Visibility=Visibility.Collapsed;
        Caption.Text="";Toast.Visibility=Visibility.Collapsed;
        }
        Time.Text=AvailableTime.Text="";Seek.IsEnabled=false;ToLive.Visibility=Visibility.Collapsed;
        updating=true;Seek.Minimum=0;Seek.Maximum=1;Seek.Value=0;updating=false;
        SetPauseAction(false);MarkPlayingStation(null);
        ConfigureTransport(item,request);
        PresentShow(item);
        ShowOpening(item,showOpening);
        Layout();
        if(!recovering&&!showOpening)ShowControls();
        _=Resolve();

        async Task Resolve()
        {
            try
            {
                if(!live && item.Kind!=Kind.Recording)
                {
                    var (fresh,parent)=await Task.Run(()=>(db.Find(item.Id),
                        item.Kind==Kind.Episode&&item.Parent.Length>0?db.Find(item.Parent)?.Title:null),cancel.Token);
                    if(cancel.IsCancellationRequested||request!=tune)return;
                    item=fresh??item;
                    if(restart||!cfg.History||item.Watched)item=item with{Position=0};
                    current=item;
                    if(!string.IsNullOrEmpty(parent))Playing.Text=ShelfPage.NameForEpisode(parent,item);
                }
                (Source? Source,Media Media) target = studio && item.Source==Studio.SourceId
                    ? (null,new Media(await Task.Run(()=>Studio.PathFor(item),cancel.Token))) : await PlaybackSelection.Resolve(db,item,null,cancel.Token);
                if(cancel.IsCancellationRequested||request!=tune)return;
                if(item.Kind==Kind.Recording && Path.IsPathFullyQualified(target.Media.Url) && !target.Media.Url.StartsWith(@"\\",StringComparison.Ordinal))
                {
                    bool empty=await Task.Run(()=>
                    {
                        var info=new FileInfo(target.Media.Url);
                        return info.Exists&&info.Length==0;
                    },cancel.Token);
                    if(cancel.IsCancellationRequested||request!=tune)return;
                    if(empty){EndScreen(false,L("Die Datei ist leer.","The file is empty."));return;}
                }
                diagnosticInput=Diagnosis.Input(target.Media.Url);
                slot.Switch(sessions,network,new(target.Source,target.Media,plane.Handle,transportOptions with {LiveInput=live},alternate),reuse,ex=>
                {
                    if(closing||request!=tune)return;
                    if(ex!=null||slot.Current==null){Failed(ex);return;}
                    var p=active=slot.Current.Player;
                    p.DiagnosticOperation=Diagnosis.CurrentOperation;
                    Diagnosis.Note(DiagnosticKind.WorkerReady,ms:Now-openedAt);
                    ConfigurePlayer(p,FocusedTile==null);
                    p.Changed+=Changed;
                    void Changed()
                    {
                        if(!DispatcherQueue.TryEnqueue(()=>
                        {
                            if(!closing&&request==tune&&active==p)Tick();
                            else p.Changed-=Changed;
                        }))p.Changed-=Changed;
                    }
                    savedAt=Now;
                    Tick();
                });
            }
            catch(Exception e) when (Fault.Recoverable(e))
            {
                if(!closing&&request==tune){_ = slot.Stop();Failed(e);}
            }
            finally { if(pending==cancel)pending=null;cancel.Dispose(); }
        }
    }

    void ShowOpening(Item item,bool visible)
    {
        Curtain.Visibility=Visible(visible&&Viewing);
        ArtworkBox.Visibility=Visibility.Collapsed;
        StartingArt.Source=null;
        if(!visible)return;
        if(studio&&item.Kind!=Kind.Live)
        {
            var path=Path.Combine(AppContext.BaseDirectory,"Studio",$"poster-{Studio.ArtFor(item)}.png");
            if(File.Exists(path))StartingArt.Source=new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(path));
        }
        else if(item.Kind!=Kind.Live)StartingArt.Source=ShelfCover(item);
        ArtworkBox.Visibility=Visible(StartingArt.Source!=null&&Arena.ActualHeight>=450);
        CurtainHeading.Text=L("Wird geöffnet …","Opening…");
        CurtainTitle.Text=item.Title;CurtainDetail.Text="";
        TestOutput.Visibility=Replay.Visibility=EndAction.Visibility=Visibility.Collapsed;
        LeavePlayer.Content=L("Abbrechen","Cancel");
        hudOpen=false;ConsoleBar.Visibility=Visibility.Collapsed;
    }

    void Failed(Exception? why)
    {
        if(current==null||ended)return;
        string problem=slot.Current is {} handle?EngineOptions.Problem(handle,IsLive):"";
        DiagnosticFailure(problem,why);
        var message=why!=null?Ui.Error(why):problem switch
        {
            "unsupported" when active?.IsWindows==true=>L("Dieses Format kann mit den zugelassenen Decodern nicht wiedergegeben werden.","This format cannot be played with the permitted decoders."),
            "audioFail" when active?.IsWindows==true=>L("Windows kann die Tonspur nicht ausgeben. Prüfe das Standardgerät und die Tonspur.","Windows cannot play the audio track. Check the default device and audio track."),
            "workerLost"=>L("Der Medienprozess wurde beendet.","The media process exited."),
            "noData" when current.Kind==Kind.Recording&&active?.NativeError==-13=>
                L("Die Datei konnte nicht gelesen werden.","Could not read the file."),
            "noData"=>L("Die Quelle enthält keine abspielbaren Daten.","The source contains no playable data."),
            "serverEnd"=>L("Die Live-Übertragung wurde beendet.","The stream ended."),
            ""=>L("Die Quelle konnte nicht geöffnet werden.","The source could not be opened."),
            _=>Ui.T(problem)
        };
        EndScreen(false,message);
    }
    void FinishContent()
    {
        if(current==null||ended)return;
        var item=current;
        complete=true;
        if(cfg.History)
        {
            try{db.Progress(item,0,lastDuration,true);}
            catch(Exception ex) when(Fault.Recoverable(ex)){Caption.Text=Ui.Error(ex);}
        }
        if(item.Kind==Kind.Episode)
        {
            try{nextEpisode=db.Following(item);}
            catch(Exception ex) when(Fault.Recoverable(ex)){Caption.Text=Ui.Error(ex);}
        }
        if(nextEpisode!=null&&cfg.Next&&Viewing&&!finding){Start(nextEpisode,false);return;}
        EndScreen(true,nextEpisode?.Title??(item.Kind==Kind.Episode?L("Letzte Folge","Last episode"):""));
    }
    void EndScreen(bool done,string detail)
    {
        ended=true;complete=done;retryAt=0;
        if(PrimaryRecording)_=FinishCapture("interrupted");
        MarkPlayingStation(null);
        if(guideOpen)CloseQuick();
        if(full||mini)WindowMode(AppWindowPresenterKind.Overlapped);
        ++tune;pending?.Cancel();active=null;_ = slot.Stop();
        hudOpen=false;Toast.Visibility=ConsoleBar.Visibility=Visibility.Collapsed;
        CurtainHeading.Text=done?L("Zu Ende gesehen","Finished"):L("Wiedergabe unterbrochen","Playback interrupted");
        CurtainTitle.Text=current!.Title;
        CurtainDetail.Text=detail;
        EndAction.Visibility=Visibility.Visible;
        EndAction.Content=nextEpisode!=null?L("Nächste Folge","Next episode"):done?L("Erneut abspielen","Play again"):L("Erneut versuchen","Try again");
        Replay.Visibility=Visible(nextEpisode!=null);
        TestOutput.Visibility=Visible(!done&&(!IsLive||variants>0));
        Replay.Content=L("Erneut abspielen","Play again");
        LeavePlayer.Content=IsLive?L("Senderliste","Channels"):L("Mediathek","Library");
        Curtain.Visibility=Visible(Viewing);
        if(Viewing&&!finding)EndAction.Focus(FocusState.Programmatic);
        Clip();
    }
    void StopPlayback()=>EndPlayback26();

    bool behindEdge;
    Item? previousInSeries,nextInSeries;
    void ConfigureTransport(Item item,int generation)
    {
        bool live=item.Kind==Kind.Live;
        previousInSeries=nextInSeries=null;behindEdge=false;
        ChannelBack.Visibility=ChannelNext.Visibility=Visible(live);
        BackTen.Visibility=ForwardTen.Visibility=Visible(!live);
        Label(Prior,live?L("Vorheriger Sender","Previous channel"):L("10 Sekunden zurück","Back 10 seconds"));
        Label(Following,live?L("Nächster Sender","Next channel"):L("10 Sekunden vor","Forward 10 seconds"));
        string stop=live?L("Live-TV beenden","Stop live TV"):L("Wiedergabe beenden","Stop playback");
        stop+=L(" · Strg+S"," · Ctrl+S");
        Label(StopButton,stop);Label(CompactStop,stop);
        if(item.Kind==Kind.Episode&&!string.IsNullOrEmpty(item.Parent))_=FindAdjacent();
        async Task FindAdjacent()
        {
            try
            {
                var pair=await Task.Run(()=>(db.Preceding(item),db.Following(item)));
                if(closing||generation!=tune||current?.Id!=item.Id)return;
                (previousInSeries,nextInSeries)=pair;
                Label(PreviousEpisode,L("Vorherige Folge","Previous episode")+(pair.Item1==null?"":" · "+pair.Item1.Title));
                Label(FollowingEpisode,L("Nächste Folge","Next episode")+(pair.Item2==null?"":" · "+pair.Item2.Title));
                PlaceHud();
            }
            catch(Exception e) when(Fault.Recoverable(e)) { /* Keep seek available when the catalogue is offline. */ }
        }
    }

    Item? removedResumeItem;
    void SavePosition()
    {
        if(ReferenceEquals(current,removedResumeItem))return;
        if(!cfg.History||complete||ended||current==null||!firstSample||seekPending)return;
        var pos=Player?.Number("time-pos",lastPosition)??lastPosition;
        if(pos<=0)return;
        try { db.Progress(current,IsLive?0:pos,IsLive?0:lastDuration,false); }
        catch(Exception ex) when(Fault.Recoverable(ex)){Caption.Text=Ui.Error(ex);}
        savedAt=Now;
    }
    void WirePlayer()
    {
        Label(StopButton,L("Wiedergabe beenden","Stop playback"));
        ListTitle.Text=L("Sender","Channels");
        CompactStop.Click+=(_,_)=>StopPlayback();
        PreviousEpisode.Click+=(_,_)=>{if(previousInSeries is {} entry)PlayItem(entry);};
        FollowingEpisode.Click+=(_,_)=>{if(nextInSeries is {} entry)PlayItem(entry);};
        Playing.RegisterPropertyChangedCallback(TextBlock.TextProperty,(_,_)=>ToolTipService.SetToolTip(Playing,Playing.Text));
        Byline.RegisterPropertyChangedCallback(TextBlock.TextProperty,(_,_)=>Byline.Visibility=Visible(Byline.Text.Length>0));
        FullGuide.Content=L("Zum Zeitraster","Full guide");
        FullGuide.Click+=(_,_)=>OpenGrid();
        StopButton.Click+=(_,_)=>StopPlayback();
        LeavePlayer.Click+=(_,_)=>StopPlayback();
        EndAction.Click+=(_,_)=>{if(nextEpisode is {} next)PlayItem(next);else if(current!=null)Start(current,false,complete);};
        Replay.Click+=(_,_)=>{if(current!=null)Start(current,false,true);};
        Label(Seek,L("Zeitposition","Seek"));
        Label(Pause,L("Wiedergabe oder Pause · Leertaste","Play or pause · Space"));
        Label(Volume,L("Lautstärke","Volume"));
        Label(Prior,L("Zurück","Previous")); Label(Following,L("Weiter","Next"));
        Label(ListToggle,L("Sender · L","Channels · L"));
        Label(Mini,L("Mini-Player · P","Mini player · P"));
        Label(Full,L("Vollbild · F11","Full screen · F11"));
        Label(Mute,muted?L("Ton einschalten · M","Unmute · M"):L("Stummschalten · M","Mute · M"));
        ToLive.Content=L("Zurück zu Live","Go live");
        Prior.Click+=(_,_)=>NavigateVideo(-1);
        Following.Click+=(_,_)=>NavigateVideo(1);
        Pause.Click+=(_,_)=>PausePlayer();
        ToLive.Click+=(_,_)=>LiveEdge();
        Mute.Click+=(_,_)=>MutePlayer();
        ListToggle.Click+=(_,_)=>ToggleList();
        Mini.Click+=(_,_)=>ToggleMini();Full.Click+=(_,_)=>Fullscreen();
        ConsoleBar.PointerEntered+=(_,_)=>hoverHud=true;
        ConsoleBar.PointerExited+=(_,_)=>{hoverHud=false;motionAt=Now;};
        Volume.Value=cfg.Volume; SoundGlyph.Glyph=muted?"\uE74F":"\uE767";
        Volume.ValueChanged+=(_,e)=>
        {
            cfg.Volume=(int)Math.Round(e.NewValue);
            if(muted&&cfg.Volume>0)MutePlayer();
            SelectedPlayer?.Set("volume",cfg.Volume);
            Feedback19(L("Lautstärke","Volume"),cfg.Volume+" %");
        };
        Seek.AddHandler(UIElement.PointerPressedEvent,new PointerEventHandler((_,_)=>dragging=true),true);
        PointerEventHandler release=(_,_)=>{if(!dragging)return;dragging=false;SeekTo(Seek.Value);};
        Seek.AddHandler(UIElement.PointerReleasedEvent,release,true);
        Seek.AddHandler(UIElement.PointerCaptureLostEvent,release,true);
        Seek.ValueChanged+=(_,e)=>
        {
            if(updating)return;
            if(dragging)ShowPosition(e.NewValue,Seek.Maximum);
            else SeekTo(e.NewValue);
        };
    }
    void MutePlayer()
    {
        muted=!muted;
        Label(Mute,muted?L("Ton einschalten · M","Unmute · M"):L("Stummschalten · M","Mute · M"));
        SoundGlyph.Glyph=muted?"\uE74F":"\uE767";
        SelectedPlayer?.Set("mute",muted?"yes":"no");
        Feedback19(L("Ton","Sound"),muted?L("Stumm","Muted"):cfg.Volume+" %");
    }
    void Feedback19(string label,string value)
    {
        if(!Viewing||!firstSample||ended)return;
        Notice(label,value); toastUntil=Now+870;
    }
    void SetPauseAction(bool paused)
    {
        if(PlayGlyph.Glyph!=(paused?"\uE768":"\uE769"))Feedback19(L("Wiedergabe","Playback"),paused?"Pause":L("Fortsetzen","Resume"));
        PlayGlyph.Glyph=paused?"\uE768":"\uE769";
        Label(Pause,paused?L("Fortsetzen · Leertaste","Resume · Space"):L("Pause · Leertaste","Pause · Space"));
    }
    void PausePlayer()
    {
        if(ended&&current!=null){PlayItem(current);return;}
        if(FocusedTile is {} tile){if(tile.Engine?.Command("cycle","pause")!=true)Busy();return;}
        if(Player?.Command("cycle","pause")!=true)Busy();
        else if(IsLive)editedPosition=true;
    }
    void Busy()=>Notice("AETHER",L("Player beschäftigt","Player busy"));
    void NavigateVideo(int delta)
    {
        if(IsLive)StepStation(delta);else Jump(delta*10);
    }
    // Never use Slider.Maximum for transport commands. It is a view of the last
    // displayed sample. Re-read the current demuxer interval when accepting input.
    int seekVersion;
    bool awaitingEdge;
    double edgeTarget, behindLive;
    long edgeDeadline, listingDelay;
    (double Start,double End) WindowFor(EngineSession player,double pos)
    {
        if(!IsLive)return (0,Math.Max(0,player.Number("duration",lastDuration)));
        var span=current?.Source==Studio.SourceId&&lastDuration>0?(Start:0d,End:lastDuration):player.History(pos)??(Start:pos,End:pos);
        return (span.Start,LiveLimit(pos,span.Start,span.End));
    }
    void Jump(double seconds)
    {
        if(Player!=null)SeekTo(Player.Number("time-pos")+seconds);
    }
    void LiveEdge()
    {
        if(IsLive)SeekTo(double.MaxValue,true);
    }
    void Refused()
    {
        awaitingEdge=false;
        Notice("AETHER",L("Sprung nicht verfügbar","Seek unavailable"));
    }
    async void SeekTo(double position,bool edge=false)
    {
        if(FocusedTile!=null||Player is not {} p||!firstSample||ended)return;
        var pos=p.Number("time-pos");
        var bounds=WindowFor(p,pos);
        if(bounds.End<=bounds.Start){Refused();return;}
        var t=Math.Clamp(position,bounds.Start,bounds.End);
        var version=++seekVersion;
        bool previouslyEdited=editedPosition;
        if(IsLive)editedPosition=true;
        awaitingEdge=edge;edgeTarget=t;edgeDeadline=Now+5000;
        try
        {
            bool accepted=await p.CommandAsync(life.Token,"seek",t.ToString(CultureInfo.InvariantCulture),"absolute","exact",edge?"aether-live":IsLive?"aether-timeshift":"aether-file");
            if(p!=Player||closing||version!=seekVersion)return;
            if(accepted&&edge)accepted=await p.SetAsync("pause","no",life.Token);
            if(p!=Player||closing||version!=seekVersion)return;
            if(!accepted){editedPosition=previouslyEdited;Refused();return;}
            Feedback19(L("Position","Position"),edge?L("Zurück zu Live","Back to live"):Stamp(t));
            guideUntil=0;
        }
        catch(Exception ex) when(Fault.Recoverable(ex))
        {if(!closing&&p==Player&&version==seekVersion){editedPosition=previouslyEdited;Refused();}}
    }
    void FollowTime(EngineSession p,double pos)
    {
        if(!IsLive||!firstSample)return;
        if(p.Get("pause")=="yes")editedPosition=true;
        if(!editedPosition)
        {
            edgeOrigin=pos;edgeClock=Now;behindLive=0;
        }
        else
        {
            behindLive=Math.Max(0,WindowFor(p,pos).End-pos);
            if(awaitingEdge)
            {
                if((p.Get("aether-at-edge")=="yes"||pos>=edgeTarget-.55&&behindLive<1.6)&&p.Get("pause")=="no")
                {awaitingEdge=editedPosition=false;edgeClock=0;behindLive=0;guideUntil=0;}
                else if(Now>edgeDeadline)Refused();
            }
        }
        if(Math.Abs(listingDelay-behindLive)>1.5||onAir!=null&&onAir.End<=Clock.Now-(long)behindLive)
        {listingDelay=(long)behindLive;guideUntil=0;}
    }
    static string Stamp(double seconds) => TimeSpan.FromSeconds(Math.Clamp(seconds,0,31536000)).ToString(seconds>=3600?@"h\:mm\:ss":@"mm\:ss");
    void ShowPosition(double pos,double max)
    {
        bool behind=IsLive&&max-pos>=2;
        bool wasBehind=behindEdge;
        behindEdge=behind||awaitingEdge;
        if(wasBehind!=behindEdge)LiveBadge.Visibility=Visible(IsLive&&!behindEdge&&ConsoleBar.Width>=620);
        bool shortHud=ConsoleBar.Width<620||mini;
        Time.Text=!IsLive?(max>0?Stamp(max):"—"):
            awaitingEdge?L("Verbinden …","Connecting…"):
            behind?"−"+Stamp(max-pos):shortHud?"Live":"";
        Time.Visibility=Visible(Time.Text.Length>0);
        ToLive.Visibility=Visible(behind&&!awaitingEdge);
        if(behind)ToLive.Content=shortHud?"Live":L("Zurück zu Live","Go live");
        double available=Math.Max(0,max-Seek.Minimum);
        string label=IsLive?(available>=1?"−"+Stamp(available):""):Stamp(pos);
        if(AvailableTime.Text!=label||wasBehind!=behindEdge)
        {
            AvailableTime.Text=label;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(Seek,
                !IsLive?label+" / "+Time.Text:L("Verfügbar ab ","Available from ")+label+"  ·  "+(behindEdge?Time.Text:"Live"));
        }
    }

    string warnedAudio="";
    static bool UnconfirmedAudio(EngineSession p)=>p.Get("aether-packet")!="AETHER"&&p.Get("audio-codec-name") is ("TrueHD" or "DTS");
    void Tick()
    {
        if(closing)return;
        MonitorInput();MonitorTiles();RefreshTextLayers();
        // A secondary tile can still be writing while the main tile retries
        // or has ended. Keep monitoring disk space independently of it.
        if(capture!=null&&Now>=nextCaptureCheck&&(!PrimaryRecording||Player is {DecoderExited:false,End:null}))
        {
            nextCaptureCheck=Now+1000;
            if(capture.Poll() is {} stateCode)_=FinishCapture(stateCode);
        }
        if(current==null||ended)return;
        if(retryAt!=0){if(Now>=retryAt)Start(current,true);return;}
        if(!firstSample&&!delayShown&&Now-openedAt>=1200)
        {
            delayShown=true;
            CurtainDetail.Text=L("Warte auf Mediendaten …","Waiting for media…");
            if(IsLive)Notice(L("Verbindung wird aufgebaut","Connecting"),current.Title);
        }
        if(!firstSample&&Now-openedAt>Math.Clamp(cfg.Timeout+10,18,190)*1000L)
        {Failed(new TimeoutException());return;}
        if(Player is not {} p)return;
        if(Diagnosis.Journal.Recording&&Now>=nextDiagnosticSample)
        {
            nextDiagnosticSample=Now+2000;
            Diagnosis.Note(DiagnosticKind.Sample,ms:Now-openedAt,get:p.Get,worker:p.WorkerId);
        }
        if(p.End!=null||p.DecoderExited)
        {
            if(p.End=="eof"&&p.Started&&slot.Current?.Error==null)
            {
                if(!IsLive){FinishContent();return;}
                if(current.Source==Studio.SourceId&&IsLive&&!wasPaused&&behindLive<2&&!PrimaryRecording&&Now-openedAt>=600){Start(current,true);return;}
            }
            string fault=p.DecoderExited?"workerLost":EngineOptions.Problem(slot.Current!,IsLive);
            if(current.Kind==Kind.Recording)
            {
                if(fault=="workerLost"&&attempts++<1&&!wasPaused)
                {
                    if(firstSample)current=current with{Position=lastPosition};
                    Start(current,true);return;
                }
                Failed(null);return;
            }
            Recover(fault);return;
        }
        bool pauseNow=p.Get("pause")=="yes";
        if(pauseNow&&!wasPaused&&!IsLive)SavePosition();
        wasPaused=pauseNow;
        double sample=p.Number("time-pos",-1);
        if(wasPaused||sample!=observed||p.Get("paused-for-cache")=="yes"&&!firstSample){movingAt=Now;observed=sample;}
        if(EngineOptions.OutputProblem(p,(Now-openedAt)/1000d,(Now-movingAt)/1000d,cfg.Timeout) is {} problem)
        { Recover(problem);return; }
        if(p.TakeRejection())Busy();
        if(!p.Loaded)return;
        var pos=p.Number("time-pos");
        lastDuration=p.Number("duration",lastDuration);
        if(!firstSample&&p.Started)
        {
            firstSample=true;
            Diagnosis.Note(DiagnosticKind.Ready,ms:Now-openedAt,get:p.Get);
            if(IsLive){state.Last=current.Id;resumeItem=current;MarkPlayingStation();DrawTags();}
            else if(restoreAfterSwitch is {} keep)
            {
                restoreAfterSwitch=null;
                p.PathReason="subtitles";
                if(keep.Paused)p.Set("pause","yes");
                if(keep.Time>0)p.Command("seek",keep.Time.ToString(CultureInfo.InvariantCulture),"absolute","exact");
                if(keep.Audio!="no"&&Enumerable.Range(0,Math.Clamp((int)p.Number("track-list/count"),0,256))
                    .Any(i=>p.Get($"track-list/{i}/type")=="audio"&&p.Get($"track-list/{i}/id")==keep.Audio))p.Set("aid",keep.Audio);
            }
            else if(cfg.History&&!current.Watched&&current.Position>1)
                seekPending=p.Command("seek",current.Position.ToString(CultureInfo.InvariantCulture),"absolute","exact");
            Curtain.Visibility=Visibility.Collapsed;
            if(resumeNotice!=""){Notice("AETHER",resumeNotice);resumeNotice="";}
            if(Viewing&&!internalRestart)
            {
                ShowControls();
                if(!finding&&!drawerOpen)VideoSlot.Focus(FocusState.Programmatic);
            }
            Clip();
        }
        if(p.Get("vid")=="no"&&p.Get("audio-codec-name")!="")
        {
            string src=p.Get("audio-params/channel-count"),hz=p.Get("audio-params/samplerate");
            string label=Join19(p.Get("audio-codec-name"),src switch{"1"=>"Mono","2"=>"Stereo",""=>"",_=>src+L(" Kanäle"," channels")},
                hz==""?"":hz+" Hz",p.Get("audio-out-params/channel-count")=="2"&&src!="2"?"→ Stereo":"");
            if(ListeningFormat.Text!=label||ListeningTitle.Text!=current.Title)
            {
                ListeningFormat.Text=label;ListeningTitle.Text=current.Title;Clip();
            }
            ListeningIcon.Glyph=p.Get("mute")=="yes"?"\uE74F":p.Get("pause")=="yes"?"\uE769":"\uE995";
        }
        else if(Listening.Visibility==Visibility.Visible)Clip();
        var audioKey=p.Get("aid");
        if(audioKey!=warnedAudio && UnconfirmedAudio(p))
        {
            warnedAudio=audioKey;
            Notice(p.Get("audio-codec-name"),L("Ton unbestätigt · Bei Stille eine andere Tonspur wählen","Audio unconfirmed · If silent, choose another track"));
        }
        else if(!UnconfirmedAudio(p))warnedAudio="";
        if(seekPending&&(Math.Abs(pos-current.Position)<2||Now-openedAt>8000))seekPending=false;
        if(!seekPending)lastPosition=pos;
        if(Now-savedAt>=10000)SavePosition();
        FollowTime(p,pos);UpdateViewing();
        if(Now>guideUntil&&IsLive&&Viewing)PresentShow(current);
        if(!Viewing||!hudOpen||dragging||!firstSample)return;
        bool paused=SelectedPlayer?.Get("pause")=="yes";
        if(paused!=(PlayGlyph.Glyph=="\uE768"))SetPauseAction(paused);
        if(FocusedTile is {} secondary)
        {
            Seek.IsEnabled=false; AvailableTime.Text="";Time.Text=secondary.Failed?L("Unterbrochen","Interrupted"):"";ToLive.Visibility=Visibility.Collapsed;
            return;
        }
        var (min,max)=WindowFor(p,pos);
        updating=true;
        try
        {
            Seek.Minimum=min;Seek.Maximum=Math.Max(min,max);
            Seek.IsEnabled=max>min;Seek.Value=Math.Clamp(pos,min,Seek.Maximum);
            ShowPosition(pos,max);
        }
        finally { updating=false; }
    }

    string remaining="",liveSummary="";
    Show? onAir,nextShow;
    long programmeRequest;
    void PresentShow(Item item)
    {
        long version=++programmeRequest;
        guideUntil=Now+30000;
        if(!IsLive)
        {
            Playing.Text=item.Title;
            Byline.Text=item.Kind==Kind.Episode&&item.Details is {} d?
                L($"Staffel {d.Season}   ·   Folge {d.Episode}",$"Season {d.Season}   ·   Episode {d.Episode}"):
                string.Join("   ·   ",new[]{item.Details?.Year,item.Details?.Genre,item.Details?.Runtime}.Where(t=>!string.IsNullOrWhiteSpace(t)));
            return;
        }
        if(onAir?.Channel!=item.Epg||onAir?.Source!=item.Source)
        {onAir=nextShow=null;ApplyProgrammes(item);}
        var now=Clock.Now-(long)behindLive;
        _=Read();
        async Task Read()
        {
            try
            {
                var entries=await Task.Run(()=>db.Shows(item.Source,item.Epg,now,now+86400).Take(3).ToArray());
                if(closing||version!=programmeRequest||current?.Id!=item.Id)return;
                onAir=entries.FirstOrDefault(e=>e.Start<=now&&e.End>now);
                nextShow=entries.FirstOrDefault(e=>e.Start>now);
                if(onAir!=null)guideUntil=Now+Math.Min(30000,Math.Max(1000,(onAir.End-now)*1000));
                ApplyProgrammes(item);
            }
            catch(Exception e) when(Fault.Recoverable(e)){if(!closing&&current?.Id==item.Id)ApplyProgrammes(item);}
        }
    }
    void ApplyProgrammes(Item item)
    {
        if(FocusedTile!=null){UpdateCaption();return;}
        Playing.Text=onAir?.Name??item.Title;
        remaining=onAir==null?"":L("noch ","")+Math.Max(1,(onAir.End-Clock.Now+(long)behindLive+59)/60)+L(" Min."," min left");
        if(behindLive>=2)remaining=L("ca. ","approx. ")+Clock.Local(Clock.Now-(long)behindLive).ToString("t")+"   ·   "+remaining;
        liveSummary=onAir==null?L("Keine Programmdaten","No programme information"):
            $"{item.Title}    ·    {onAir.Times}    ·    {remaining}";
        Byline.Text=ConsoleBar.Width<570&&onAir!=null?item.Title+"   ·   "+remaining:liveSummary;
        NextTime.Text=L("Danach","Up next")+(nextShow==null?"":"    ·    "+nextShow.Times);
        NextTitle.Text=nextShow?.Name??L("Keine weitere Sendung angekündigt","No further listing");
        if(Side.Visibility==Visibility.Visible)Side.Child=SideSchedule();
        Clip();
    }
    FrameworkElement SideSchedule()
    {
        StackPanel panel=new(){Spacing=12,VerticalAlignment=VerticalAlignment.Center};
        panel.Children.Add(new TextBlock{Text=NextTime.Text,Foreground=(Brush)Application.Current.Resources["Gold"],FontWeight=Microsoft.UI.Text.FontWeights.SemiBold});
        panel.Children.Add(new TextBlock{Text=NextTitle.Text,FontSize=24,MaxLines=4,TextWrapping=TextWrapping.Wrap,FontWeight=Microsoft.UI.Text.FontWeights.SemiBold});
        if(!string.IsNullOrWhiteSpace(nextShow?.Body))
            panel.Children.Add(new TextBlock{Text=nextShow.Body,FontSize=15,MaxLines=6,TextWrapping=TextWrapping.Wrap,Foreground=(Brush)Application.Current.Resources["Quiet"]});
        var action=new Button{Content=FullGuide.Content,Margin=new(0,8,0,0)};
        action.Click+=(_,_)=>OpenGrid();
        panel.Children.Add(action);
        return panel;
    }
    void OpenGrid()
    {
        if(full)WindowMode(AppWindowPresenterKind.Overlapped);
        Area("guide");
    }
    void ToggleQuick()
    {
        if(!IsLive||mini||ended||FocusedTile!=null)return;
        if(guideOpen){CloseQuick();return;}
        beforeGuide=FocusManager.GetFocusedElement(Root.XamlRoot) as Control;
        guideOpen=true;ShowControls();
        ExpandNext();
    }
    void CloseQuick()
    {
        guideOpen=false;ExpandNext();
        if(beforeGuide is { IsLoaded:true })beforeGuide.Focus(FocusState.Programmatic);
        beforeGuide=null;
    }
}
