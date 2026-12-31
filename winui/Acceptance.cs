#if LOCAL_TEST
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Windowing;

namespace AETHER;

// Included only for a local PlayerTests build. A fresh demo library is
// mandatory, except for the explicit second process of the resume test.
public sealed partial class MainWindow
{
    async Task Acceptance(string phase)
    {
        void Note(string line)=>File.AppendAllText(Path.Combine(db.Root,"result.txt"),$"{phase} {line}\n");
        void Expect(bool ok,string line)
        {
            Note((ok?"OK ":"FAIL ")+line);
            if(!ok)throw new InvalidOperationException(line);
        }
        async Task MovingItem(Kind kind)
        {
            await WaitFor(()=>current?.Kind==kind&&Moving()&&firstSample&&!seekPending,"media ready");
            await Task.Delay(130);
        }
        async Task Pick(string id)
        {
            await WaitFor(()=>Named(id) is Control { IsLoaded:true,IsEnabled:true },"control "+id,5000);
            Invoke(Named(id)!);await Task.Delay(320);
        }
        async Task Ending()
        {
            var p=Player!;
            if(!p.Command("seek",(p.Number("duration")-1.6).ToString(System.Globalization.CultureInfo.InvariantCulture),"absolute","exact"))
                throw new IOException("seek");
            await WaitFor(()=>ended||Player!=p,"terminal signal",6500);
            await Task.Delay(260);
        }
        try
        {
            await SampleProfile();await MovingItem(Kind.Live);
            var series=db.Browse(new Query("series")).Single(x=>x.Id==Item.Key(Studio.SourceId,"alps"));
            var ep=db.Browse(new Query("episodes",Parent:series.Id,Season:1)).First();
            var film=db.Find(Item.Key(Studio.SourceId,"film-2"))!;
            if(phase=="transport26")
            {
                SetDrawer(false);ShowControls();await Task.Delay(480);
                Expect(IsLive&&StopButton.Visibility==Visibility.Visible&&ChannelNext.Visibility==Visibility.Visible&&
                    ForwardTen.Visibility==Visibility.Collapsed&&ListToggle.Visibility==Visibility.Visible,"direct live controls");
                var session=Player;
                await Pick("more");await Pick("picture");await Pick("frame.fit");
                Expect(!Choosing&&session==Player,"picture controls preserve playback");
                await Pick("captions");await Pick("tracks.captions");await Pick("cc.off");
                Expect(!Choosing&&session==Player,"tracks and captions return to live");
                await Pick("pause");await WaitFor(()=>session!.Get("pause")=="yes","pause");
                using var process=System.Diagnostics.Process.GetProcessById(session!.WorkerId!.Value);
                await Pick("stop");await slot.Settled;
                await WaitFor(()=>process.HasExited,"decoder process exit");
                Expect(process.HasExited&&current==null&&Player==null&&!hudOpen,"stop releases paused stream");
                PlayItem(film);await MovingItem(Kind.Film);ShowControls();await Task.Delay(420);
                Expect(ForwardTen.Visibility==Visibility.Visible&&ListToggle.Visibility==Visibility.Collapsed&&
                    PreviousEpisode.Visibility==Visibility.Collapsed&&FollowingEpisode.Visibility==Visibility.Collapsed,"movie has no episode links");
                await Pick("next");await WaitFor(()=>Player!.Number("time-pos")>9,"film forward");
                await Pick("previous");await WaitFor(()=>Player!.Number("time-pos")<5,"film back");
                Expect(AvailableTime.Text.Length>0&&Time.Text.Length>0,"elapsed time and total duration");
                PlayItem(ep);await MovingItem(Kind.Episode);ShowControls();
                var follow=db.Following(ep)!;
                await WaitFor(()=>FollowingEpisode.IsEnabled,"episode neighbour");
                Expect(!PreviousEpisode.IsEnabled&&nextInSeries?.Id==follow.Id,"first episode has no predecessor");
                await Pick("episode.next");await MovingItem(Kind.Episode);
                Expect(current?.Id==follow.Id&&previousInSeries?.Id==ep.Id,"next episode");
                await Pick("episode.previous");await MovingItem(Kind.Episode);
                Expect(current?.Id==ep.Id,"previous episode");
                VideoSlot.Focus(FocusState.Programmatic);
                await WaitFor(()=>!hudOpen&&ConsoleBar.Visibility==Visibility.Collapsed,"auto hide",7500);
                Expect(Moving(),"still playing after auto hide");
            }
            if(phase=="settings26")
            {
                var session=Player!;
                int worker=session.WorkerId!.Value;
                string station=current!.Id;
                double initial=session.Number("time-pos");
                bool SameLive()=>ReferenceEquals(Player,session)&&Player.WorkerId==worker&&current?.Id==station&&
                    area=="live"&&Moving()&&session.Get("pause")=="no";
                bool Focused(string id)=>Named(id) is {} item&&ReferenceEquals(FocusManager.GetFocusedElement(Root.XamlRoot),item);
                async Task Page(string name,string? focused=null)
                {
                    await WaitFor(()=>railOpen&&panelId==name&&Rail.IsLoaded&&Rail.Visibility==Visibility.Visible&&
                        !slides.ContainsKey(Rail)&&!dialogActive,"settings page "+name,3500);
                    if(focused!=null)await WaitFor(()=>Focused(focused),"restored focus "+focused,2500);
                    Expect(SameLive(),"same live worker on "+name+(focused==null?"":" · focus "+focused));
                }
                async Task ChooseSetting(string id)
                {
                    // IInvokeProvider does not focus controls. Give this button
                    // real keyboard focus before invoking its usual click path.
                    await WaitFor(()=>Named(id) is Button {IsLoaded:true,IsEnabled:true,Visibility:Visibility.Visible},"button "+id,3200);
                    ((Button)Named(id)!).Focus(FocusState.Keyboard);
                    await Pick(id);
                }
                void EscapeSettings()
                {
                    if(!SettingsBackKey(Windows.System.VirtualKey.Escape))throw new InvalidOperationException("Unhandled settings Escape");
                }
                double scale=Root.XamlRoot.RasterizationScale;
                AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(860*scale),(int)(460*scale)));
                await Task.Delay(340);
                await Pick("preferences");
                await Page("settings","settings.find");
                await WaitFor(()=>RailScroll.ScrollableHeight>25,"scrollable settings overview");
                RailScroll.ChangeView(null,RailScroll.ScrollableHeight,null,true);
                await WaitFor(()=>RailScroll.VerticalOffset>20,"overview scrolled");
                ((Button)Named("settings.help")!).Focus(FocusState.Keyboard);
                await Task.Delay(180);
                double position=RailScroll.VerticalOffset;
                await Pick("settings.help");await Page("help");
                await ChooseSetting("settings.updates");await Page("updates");
                await Pick("settings.back");await Page("help","settings.updates");
                EscapeSettings();await Page("settings","settings.help");
                await Task.Delay(190);
                Expect(position>10&&Math.Abs(RailScroll.VerticalOffset-position)<3,
                    $"overview scroll {position:F1} -> {RailScroll.VerticalOffset:F1} at {Root.ActualWidth:F0}x{Root.ActualHeight:F0} DIP");
                var searchBox=(TextBox)Named("settings.find")!;
                searchBox.Focus(FocusState.Keyboard);
                searchBox.Text="faq";
                await WaitFor(()=>Named("settings.general")?.Visibility==Visibility.Collapsed,"filter applied");
                Expect(Named("settings.help")?.Visibility==Visibility.Visible,"matching help remains visible");
                await ChooseSetting("settings.help");await Page("help");
                await Pick("settings.back");await Page("settings","settings.help");
                Expect(Named("settings.find") is TextBox {Text:"faq"}&&Named("settings.sound")?.Visibility==Visibility.Collapsed,"filter restored after back");
                EscapeSettings();
                await WaitFor(()=>Named("settings.find") is TextBox {Text:""}&&Named("settings.sound")?.Visibility==Visibility.Visible,"search cleared");
                await Page("settings","settings.find");
                await ChooseSetting("settings.recordings");await Page("recordings");
                await ChooseSetting("settings.files");await Page("jobs");
                await WaitFor(()=>Named("settings.schedule")!=null,"recording list loaded");
                EscapeSettings();await Page("recordings","settings.files");
                await Pick("rail.close");
                Expect(!railOpen&&SameLive()&&ReadState().SettingsCategory=="recordings","close remembers only category in sample profile");
                await Pick("preferences");await Page("recordings","settings.files");
                await Pick("settings.overview");await Page("settings","settings.find");
                Expect(RailScroll.VerticalOffset<2&&Named("settings.find") is TextBox {Text:""},"explicit overview is unfiltered and starts at top");
                await ChooseSetting("settings.sources");await Page("sources");
                // Studio intentionally omits the provider editor. Use the real
                // local guide entry point without leaving the isolated profile.
                OpenProgramData();await Page("listings");
                await Pick("settings.back");await Page("sources");
                await Pick("settings.overview");await Page("settings","settings.find");
                await ChooseSetting("settings.sound");await Page("sound");
                bool captions=state.Subtitles;
                await ChooseSetting("settings.captions");
                await WaitFor(()=>dialogActive&&currentSheet?.IsLoaded==true,"subtitle editor");
                var editor=(StackPanel)((ScrollViewer)currentSheet!.Content).Content;
                var defaultCaptions=editor.Children.OfType<CheckBox>().Single();
                defaultCaptions.IsChecked=!captions;
                currentSheet!.Hide();
                await Page("sound","settings.captions");
                Expect(state.Subtitles==captions,"dismissed editor leaves preference unchanged");
                await Pick("settings.overview");await Page("settings","settings.find");
                await ChooseSetting("settings.general");await Page("general");
                int oldClock=state.ClockStyle;
                var clock=(ComboBox)Named("settings.clock")!;
                clock.SelectedIndex=(oldClock+1)%3;
                Expect(ReadState().ClockStyle==clock.SelectedIndex&&panelId=="general","immediate change saved in category");
                clock.SelectedIndex=oldClock;
                await Pick("rail.close");
                Expect(!railOpen&&SameLive()&&session.Number("time-pos")>initial+1,"live playback advanced throughout settings");
            }
            if(phase=="planner")
            {
                var station=current!;
                var source=db.Sources().Single(x=>x.Id==station.Source);
                var now=Clock.Now;
                var alarm=new Job{ItemId=station.Id,Source=station.Source,Title="Reminder",Start=now+2,End=now+6,Reminder=true,Repeat=1};
                var plan=new Job{ItemId=station.Id,Source=station.Source,Title="Recording",Start=now+3,End=now+11};
                await WithPlanner(service=>{service.Schedule(alarm,source);service.Schedule(plan,source);});
                Expect(PlannerBusy,"imminent recording prevents update restart");
                bool conflict=false;
                try {await WithPlanner(service=>service.Schedule(plan with{Id=Guid.NewGuid().ToString("N")},source with{Connections=1}));}
                catch(Fault ex)when(ex.Message=="conflict"){conflict=true;}
                Expect(conflict,"overlap rejected");
                await WaitFor(()=>planRunning,"recording started",8000);
                await Task.Delay(1300);
                var jobs=db.Jobs();
                Expect(jobs.Any(j=>j.Id==alarm.Id&&j.State=="done")&&jobs.Any(j=>j.Id!=alarm.Id&&j.Reminder&&j.State=="queued"&&j.Start>alarm.End),"daily reminder fired and rescheduled");
                ShowRecordingLibrary();await Task.Delay(1100);
                Expect(railOpen&&panelId=="jobs"&&Moving()&&current?.Id==station.Id,"library and live coexist");
                await WaitFor(()=>!planRunning,"recording finished",17000);
                var saved=db.Jobs().Single(j=>j.Id==plan.Id);
                Expect(saved.State=="done"&&saved.Bytes>1024&&File.Exists(saved.Path),"scheduled transport stream "+saved.State+" "+saved.Bytes);
                CloseRail(false);
                PlayItem(new Item(saved.Id,"",Kind.Recording,saved.Title,Media:new Media(saved.Path)));
                await MovingItem(Kind.Recording);
                Expect(Moving(),"replay recording");
            }
            if(phase=="rapid")
            {
                var stations=stationRows.Select(row=>row.Station).ToList();
                Expect(stations.Count>=2,"station choices");
                for(int i=1;i<=12;i++){PlayItem(stations[i%stations.Count]);await Task.Delay(55);}
                await MovingItem(Kind.Live);await Task.Delay(1100);
                Expect(current?.Id==stations[12%stations.Count].Id&&Moving(),"final station after twelve rapid switches");
                await SortStations();
                Expect(stationAlphabetical&&stationRows.Count==stations.Count,"alphabetical sort");
                await SortStations();
                Expect(!stationAlphabetical&&stationRows[0].Station.Id==stations[0].Id,"channel order restored");
                var provider=new Source{Id="fixture20",Name="Fixture 20",Type=SourceType.Playlist,Address="https://fixture.invalid/list.m3u",Updated=Clock.Now};
                var items=Enumerable.Range(1,151).Select(i=>new Item(Item.Key(provider.Id,i.ToString()),provider.Id,Kind.Live,$"Planets {i:D3}","Sky",i.ToString(),i,Media:new Media($"https://fixture.invalid/{i}"))).ToList();
                await Task.Run(()=>db.Merge(provider,items,null,life.Token));
                FocusSearch();Search.Text="Planets";
                await WaitFor(()=>results.Count==60&&findWork==null,"first 60");
                await LoadMoreMatches(false);await WaitFor(()=>results.Count==120&&findWork==null,"second page");
                await LoadMoreMatches(false);await WaitFor(()=>results.Count==151&&findWork==null,"last page");
                Expect(!hasMore&&Moving(),"151 matches without interrupting playback");
                DismissSearch(true);
            }
            if(phase=="episode")
            {
                PlayItem(ep);await MovingItem(Kind.Episode);SeekTo(26);
                await WaitFor(()=>Player?.Number("time-pos")>=25,"episode seek");
                await Task.Delay(550);StopPlayback();await Task.Delay(600);
                Expect(db.Find(ep.Id)!.Position>=25,"episode saved");
            }
            if(phase=="resume20")
            {
                var saved=db.Find(ep.Id)!;
                GoSection(4);await Pick("shelf.continue.0");await MovingItem(Kind.Episode);
                Expect(current?.Id==saved.Id,"single continue item opens expected episode");
                double position=Player!.Number("time-pos");
                Expect(saved.Position>=25&&Math.Abs(saved.Position-position)<1.9,$"episode process restart {saved.Position:F2} -> {position:F2}");
            }
            if(phase is "picture" or "preserved" or "submenus")
            {
                string clips=Path.Combine(AppContext.BaseDirectory,"Clips");
                if(!full)Fullscreen();
                await WaitFor(()=>full,"fullscreen");
                async Task LoadClip(string name)
                {
                    PlayItem(new Item(name,"",Kind.Recording,name,Media:new Media(Path.Combine(clips,name))));
                    await MovingItem(Kind.Recording);
                    await WaitFor(()=>Player?.Number("time-pos")>=2.55,"time");
                    PausePlayer();
                    await WaitFor(()=>Player?.Get("pause")=="yes","pause");
                    SeekTo(4);await WaitFor(()=>Math.Abs(Player!.Number("time-pos")-4)<.05,"seek");
                }
                async Task Capture(string name,bool clean=true)
                {
                    if(clean){Toast.Visibility=Visibility.Collapsed;HideControls();Clip();}
                    await Task.Delay(425);
                    ExportStats();
                    var stats=File.ReadAllText(Path.Combine(db.Root,"Playback-Stats.json"));
                    Note(name+" "+stats);
                    string signal=Path.Combine(db.Root,"shot.txt");
                    File.WriteAllText(signal,name);
                    await WaitFor(()=>File.Exists(signal+".done"),"screen capture",phase=="submenus"?80000:12000);
                    File.Delete(signal);File.Delete(signal+".done");
                }
                async Task Switch(string a,string b="no")
                {
                    Choose(Player!,new(a,b));
                    await WaitFor(()=>!Player!.SubtitlePending&&Player.Get("sid")==a&&Player.Get("secondary-sid")==b,"sub "+a+"/"+b);
                }
                if(phase=="preserved")
                {
                    Expect(state.ManualOff,"manual off survived restart");
                    await LoadClip("07_Spuren.mkv");
                    Expect(Player!.SubtitlesOff,"off on startup");
                    Expect(state.FrameMode=="fit"&&Player!.Get("aether-framing")=="fit"&&Player.Number("aether-zoom")==1,"saved fit wins");
                    ChangeFrame("auto");await WaitFor(()=>state.FrameMode=="auto","reset mode");
                    PausePlayer();await WaitFor(()=>Player!.Number("aether-edge")==138,"detect again");
                    PausePlayer();await WaitFor(()=>Player!.Get("pause")=="yes","pause again");
                    SeekTo(4);await WaitFor(()=>Math.Abs(Player!.Number("time-pos")-4)<.05,"restart seek");
                    await Capture("restart");
                }
                else
                {
                    state.Subtitles=false;SaveState();
                    await LoadClip("07_Spuren.mkv");
                    Expect(Player!.SubtitlesOff,"default off after opening and seeking");
                    await Capture("off");
                    if(phase=="submenus")return;
                    await Switch("1");await Capture("A");
                    await Switch("2");await Capture("B");
                    await Switch("no");await Capture("offAgain");
                    await Switch("1","2");await Capture("AB");
                    ShowControls();await Capture("AB-HUD",false);
                    await AttachSrt(Player!,Path.Combine(clips,"09_Extern.srt"));
                    await WaitFor(()=>Player!.Get("sid")=="3","track C");
                    await Capture("C");
                    SeekTo(8);await WaitFor(()=>Math.Abs(Player!.Number("time-pos")-8)<.05,"second cue");
                    await Capture("Cseek");
                    state.Subtitles=true;await Switch("no");
                    await WaitFor(()=>state.ManualOff,"manual off");
                    await LoadClip("05_Letterbox.mp4");await Capture("reference");
                    await LoadClip("08_ImBild.mp4");await Capture("burned");
                    Expect(Player!.SubtitlesOff,"off after file change");
                    ChangeFrame("fit");await WaitFor(()=>state.FrameMode=="fit","save mode");
                    PlayItem(ep);await MovingItem(Kind.Episode);Expect(Player!.SubtitlesOff,"off next episode");
                }
            }
            // The studio MP4 files have no live segment ring. Exercise the
            // actual recording path with the same loopback TS as time shift.
            async Task CheckMosaic(Item liveInput)
            {
                SetMosaic(2);await WaitFor(()=>tiles.Count==1&&tiles[0].Engine?.Started==true,"two");
                var original=Player!.WorkerId;
                SetMosaic(4);await WaitFor(()=>tiles.Count==3&&tiles.All(t=>t.Engine?.Started==true),"four",14000);
                Expect(tiles.Select(t=>t.Engine!.WorkerId).Append(original).Distinct().Count()==4,"two then four independent workers");
                muted=false;SelectTile(tiles[0]);await Task.Delay(880);
                Expect(tiles.Select(t=>t.Engine!).Append(Player!).Count(p=>p.Get("mute")=="no")==1&&tiles[0].Engine!.Get("mute")=="no","only selected audible");
                muted=true;tiles[0].Engine!.Set("mute","yes");
                Choose(tiles[0].Engine!,new("no"));ChangeFrame("fit");
                await WaitFor(()=>tiles[0].CaptionsOverride?.Primary=="no"&&tiles[0].Engine!.SubtitlesOff&&tiles[0].FrameMode=="fit","secondary settings");
                Expect(!state.ManualOff&&state.FrameMode=="auto"&&tiles.Skip(1).All(t=>t.CaptionsOverride==null),"tile-specific captions and picture mode");
                foreach(var tile in tiles)
                {
                    SelectTile(tile);PlaybackInfo();await Task.Delay(285);
                    Expect(infoHeading.Text.Contains(tile.Station!.Title)&&infoHeading.Text.StartsWith("Kachel "+(tiles.IndexOf(tile)+2)),"info for "+infoHeading.Text);
                    CloseRail(false);
                }
                SelectTile(tiles[0]);await WaitFor(()=>FocusedTile==tiles[0],"selection before tune");
                var ids=tiles.Select(t=>t.Engine!.WorkerId).ToArray();
                var station=liveInput;PlayItem(station);
                await WaitFor(()=>tiles[0].Engine?.Started==true&&tiles[0].Station?.Id==station.Id&&tiles[0].Engine?.WorkerId!=ids[0],"targeted tune");
                await WaitFor(()=>tiles[0].Engine!.SubtitlesOff&&tiles[0].Engine!.Get("aether-framing")=="fit","tile retains selection on retune");
                var lost=tiles[1].Engine!.WorkerId!.Value;
                var survivor=tiles[0].Engine!.WorkerId;
                KillOwn(lost);
                await WaitFor(()=>tiles[1].Engine?.Started==true&&tiles[1].Engine!.WorkerId!=lost,"tile recovery");
                Expect(tiles[2].Engine!.WorkerId==ids[2]&&tiles[0].Engine!.WorkerId==survivor&&Player!.WorkerId==original,"tune and crash isolated");
                await WaitFor(()=>SelectedPlayer?.Loaded==true&&SelectedPlayer.InputRelay!=null,"live relay");
                ToggleCapture();await recordingChange;
                Expect(capture!=null&&writingPlayer==tiles[0].Engine,"secondary recording attached before failure");
                var recordingWorker=writingPlayer;
                KillOwn(original!.Value);
                await WaitFor(()=>Moving()&&Player!.WorkerId!=original,"recover during second tile recording");
                Expect(capture!=null&&writingPlayer==recordingWorker&&writingPlayer==tiles[0].Engine,"secondary recording survives primary crash");
                await Task.Delay(1500);await FinishCapture("done");
                var second=db.Jobs().Single(x=>x.ItemId==station.Id&&x.State=="done");
                Expect(File.Exists(second.Path)&&second.Bytes>1024,"secondary file closed and committed");
                CloseMosaic();
                PlayItem(liveInput);await MovingItem(Kind.Live);
                ToggleCapture();await recordingChange;await Task.Delay(4500);await FinishCapture("done");
                var job=db.Jobs().First();
                Expect(job.State=="done"&&File.Exists(job.Path)&&job.Bytes>1024,$"recorded bytes={job.Bytes}");
                PlayItem(new Item(job.Id,"",Kind.Recording,"Test",Media:new Media(job.Path)));
                await MovingItem(Kind.Recording);
                Expect(Player!.Get("vo-configured")=="yes","recording plays");
                PlayItem(liveInput);await MovingItem(Kind.Live);
                var bad=Path.Combine(db.Root,"not-folder");File.WriteAllText(bad,"x");
                bool refused=false;
                try{await LiveCapture.StartAsync(db,Player!,current!,bad);}
                catch(Exception e) when(Fault.Recoverable(e)){refused=true;}
                Expect(refused&&Player!.End==null,"storage failure isolated");
                ToggleCapture();await recordingChange;await Task.Delay(3100);
                Expect(capture!=null,"close with running recording");
            }
            if(phase is "stream" or "short" or "mosaic")
            {
                using var lifetime=new CancellationTokenSource();
                using var server=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
                server.Start();
                int port=((System.Net.IPEndPoint)server.LocalEndpoint).Port;
                string prefix="http://127.0.0.1:"+port;
                bool archiveServed=false;
                var ct=lifetime.Token;
                async Task Serve(System.Net.Sockets.TcpClient client)
                {
                    using(client)
                    try
                    {
                        using var channel=client.GetStream();
                        using var reader=new StreamReader(channel);
                        var line=await reader.ReadLineAsync(ct);
                        while(!string.IsNullOrEmpty(await reader.ReadLineAsync(ct))){}
                        if(line?.Contains("archive.ts?")==true)archiveServed=true;
                        await channel.WriteAsync(System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: video/mp2t\r\nConnection: close\r\n\r\n"),ct);
                        using var ts=File.OpenRead(Path.Combine(AppContext.BaseDirectory,"feed.ts"));
                        byte[] block=new byte[188*200];
                        long total=0;var timer=System.Diagnostics.Stopwatch.StartNew();
                        while(await ts.ReadAsync(block,ct) is int n&&n>0)
                        {
                            await channel.WriteAsync(block.AsMemory(0,n),ct);
                            total+=n;
                            await Task.Delay((int)Math.Clamp(100000L*total/ts.Length-5000-timer.ElapsedMilliseconds,0,500),ct);
                        }
                    }
                    catch(Exception ex) when(Fault.Recoverable(ex)){}
                }
                _=Task.Run(async ()=>
                {
                    try{while(!ct.IsCancellationRequested)_=Serve(await server.AcceptTcpClientAsync(ct));}
                    catch(Exception ex) when(ct.IsCancellationRequested&&Fault.Recoverable(ex)){}
                });
                try
                {
                    cfg.Cache=phase=="short"?8:24;cfg.Buffer=3;
                    var src=new Source{Id="test-loop",Name="Loop",Type=SourceType.Playlist,Address=prefix+"/list",AllowLan=true};
                    var ch=new Item(Item.Key(src.Id,"one"),src.Id,Kind.Live,"Lokal","Test","live",1,
                        Media:new Media(prefix+"/live.ts",Replay:"/archive.ts?start={utc}&length={duration}"),Details:new Info(Days:1));
                    long boundary=Clock.Now+31;
                    var earlier=new Show(src.Id,"live",boundary-600,boundary,"Vorher");
                    db.Merge(src,[ch],[earlier,new(src.Id,"live",boundary,boundary+800,"Jetzt")],ct);
                    if(phase=="mosaic")
                    {
                        await CheckMosaic(ch);
                        Note("PASS");
                        return;
                    }
                    PlayItem(ch);await MovingItem(Kind.Live);
                    var stream=Player!;
                    VideoSlot.Focus(FocusState.Programmatic);
                    await WaitFor(()=>!hudOpen,"auto-hide",8000);
                    var stamp=Now;
                    await Task.Delay(30300);
                    double t=stream.Number("time-pos");
                    var window=WindowFor(stream,t);
                    Note("demux "+stream.Get("demuxer-cache-state"));
                    Note($"range {window.Start:F2}..{window.End:F2}, displayed={Seek.Maximum:F2}, hidden={!hudOpen}, seconds={(Now-stamp)/1000d:F3}, title={Playing.Text}");
                    if(phase=="short")
                    {
                        Expect(!hudOpen&&window.Start>0&&window.End>window.Start+1,"moving buffer start");
                        Note("READY");
                        await WaitFor(()=>hudOpen&&editedPosition,"external Left",7200);
                        await Task.Delay(580);
                        var actual=stream.Number("time-pos");
                        var target=Math.Max(window.Start,t-10);
                        Expect(Math.Abs(target-actual)<1.9,$"Left clipped to {target:F3} observed={actual:F3}");
                        Note("PASS");return;
                    }
                    Expect(!hudOpen&&stream==Player&&t>27&&window.End-window.Start>10&&Playing.Text=="Jetzt","growing live stream");
                    ShowControls();Jump(-10);await Task.Delay(800);
                    var back=stream.Number("time-pos");
                    Expect(Math.Abs(t-back-9.2)<1.3&&Playing.Text=="Vorher",$"left {t:F3}->{back:F3}, title={Playing.Text}");
                    ShowControls();Jump(10);await Task.Delay(620);
                    Expect(stream.Number("time-pos")>back+8,$"right {stream.Number("time-pos"):F3}");
                    PausePlayer();await Task.Delay(2600);
                    LiveEdge();await Task.Delay(1200);
                    Expect(!awaitingEdge&&!editedPosition&&stream.Get("pause")=="no",$"End {stream.Number("time-pos"):F3}");
                    bool invalid=await stream.CommandAsync(ct,"seek","not-a-number","absolute");
                    Expect(!invalid,"invalid seek refused by worker");
                    Area("guide");await Task.Delay(500);
                    Expect(CanReplay(ch,earlier)&&!CanReplay(ch,earlier with {Start=boundary-90000}),"archive limits");
                    PlayArchive(ch,earlier);await MovingItem(Kind.Film);
                    Expect(archiveServed&&Player!.Get("vo-configured")=="yes","catch-up via local M3U template, decoded");
                }
                finally{lifetime.Cancel();}
            }
            if(phase=="health")
            {
                var old=Player!;
                await Task.Delay(1200);
                PausePlayer();await Task.Delay(500);
                Expect(old.Get("pause")=="yes"&&EngineOptions.OutputProblem(old,50,45,20)==null,"no timeout on pause");
                PausePlayer();await Task.Delay(630);
                FocusSearch();Search.Text="Orbit";await Task.Delay(450);
                // Keep IPC live. Inject a stale movement timestamp, not an actual decoder stall.
                observed=old.Number("time-pos");movingAt=Now-205000;Tick();
                await WaitFor(()=>Moving()&&old!=Player,"stagnation recovery");
                Expect(finding&&Search.Text=="Orbit","simulated quiet media time, search survived");
                KillOwn(Player!.WorkerId!.Value);
                var worker=Player;
                await WaitFor(()=>Moving()&&worker!=Player,"search reconnect");
                Expect(finding&&Search.Text=="Orbit","worker loss in search");
                DismissSearch(true);Area("shelf");await Task.Delay(640);
                worker=Player!;
                worker.Command("seek","99","absolute","exact");
                await WaitFor(()=>Moving()&&worker!=Player,"shelf rollover");
                Expect(area=="shelf","shelf after EOF");
                GoSection(3);await Task.Delay(720);
                await Pick("shelf.open.0");await Task.Delay(750);
                var row=Named("shelf.episode.1") as Button;
                row?.Focus(FocusState.Keyboard);
                worker=Player!;
                KillOwn(worker.WorkerId!.Value);
                await WaitFor(()=>Moving()&&worker!=Player,"series reconnect");
                Expect(area=="shelf"&&row!=null&&ReferenceEquals(row,FocusManager.GetFocusedElement(Root.XamlRoot)),"series after worker loss");
            }
            if(phase=="daily")
            {
                VideoSlot.Focus(FocusState.Programmatic);
                await WaitFor(()=>!hudOpen,"auto-hide",10000);
                var t0=Now;
                await Task.Delay(30400);
                var p0=Player!;
                double time=p0.Number("time-pos");
                Expect(!hudOpen&&Now-t0>=30000,$"hidden ms={Now-t0} before={time:F3} max={Seek.Maximum:F3}");
                ShowControls();Jump(-10);
                await Task.Delay(620);
                var shifted=p0.Number("time-pos");
                Expect(Math.Abs(time-shifted-9.4)<1.3,$"left position={shifted:F3}");
                ShowControls();Jump(10);await Task.Delay(500);
                Expect(p0.Number("time-pos")>shifted+9,$"right position={p0.Number("time-pos"):F3}");
                PausePlayer();await Task.Delay(2980);
                Expect(behindLive>2&&p0.Get("pause")=="yes","paused delivery behind edge");
                LiveEdge();await Task.Delay(850);
                Expect(!awaitingEdge&&!editedPosition&&p0.Get("pause")=="no",$"end after pause={p0.Number("time-pos"):F3}");
                FocusSearch();await Task.Delay(180);Search.Text="Orbit";await Task.Delay(350);
                p0.Command("seek","99","absolute","exact");
                await WaitFor(()=>Moving()&&p0!=Player,"loop recovery",7500);
                Expect(finding&&Search.Text=="Orbit"&&ReferenceEquals(FocusManager.GetFocusedElement(Root.XamlRoot),Search),"search focus and query after EOF");
                DismissSearch(true);
                Area("shelf");await Task.Delay(800);
                var firstMovie=Named("shelf.open.0") as Button;
                firstMovie?.Focus(FocusState.Keyboard);
                var oldWorker=Player!.WorkerId!.Value;
                KillOwn(oldWorker);
                await WaitFor(()=>Moving()&&Player!.WorkerId!=oldWorker,"reconnect");
                await Task.Delay(400);
                Expect(area=="shelf"&&firstMovie!=null&&ReferenceEquals(FocusManager.GetFocusedElement(Root.XamlRoot),firstMovie),"shelf and keyboard after worker loss");
                GoSection(3);await Task.Delay(750);
                await Pick("shelf.open.0");await Task.Delay(820);
                var episode=Named("shelf.episode.1") as Button;
                episode?.Focus(FocusState.Keyboard);
                var nextWorker=Player!.WorkerId!.Value;
                Player.Command("seek","99","absolute","exact");
                await WaitFor(()=>Moving()&&Player!.WorkerId!=nextWorker,"episode rollover");
                Expect(area=="shelf"&&episode!=null&&ReferenceEquals(episode,FocusManager.GetFocusedElement(Root.XamlRoot)),"series focus after EOF");
                ReturnPlayer();PausePlayer();await Task.Delay(670);KillOwn(Player!.WorkerId!.Value);
                await WaitFor(()=>ended,"pause loss");
                Expect(CurtainDetail.Text.Contains("Zeitversatz"),"lost buffer visible, no automatic unpause");
            }
            void KillOwn(int pid)
            {
                using var child=System.Diagnostics.Process.GetProcessById(pid);
                if(child.MainModule?.FileName!=Environment.ProcessPath)throw new IOException();
                child.Kill();
            }
            if(phase=="paths")
            {
                var old=Player!;
                var previous=cfg with{};
                string sample=Path.Combine(AppContext.BaseDirectory,"Studio","earth.mp4");
                PausePlayer();await Task.Delay(320);
                long id=old.WorkerId??0;
                DateTime dusk=new(2026,12,31,23,59,59);
                RefreshClock(dusk,true);
                string yesterday=CalendarPart.Text;
                RefreshClock(dusk.AddSeconds(1));
                Expect(yesterday!=CalendarPart.Text&&ClockPart.Text==dusk.AddSeconds(1).ToString("t"),"isolated midnight "+yesterday+" -> "+CalendarPart.Text+" "+ClockPart.Text);
                RefreshClock(DateTime.Now,true);
                var auto=cfg with{Decoder=0,Hardware=true,Renderer=0,Hdr=0};
                var safe=cfg with{Decoder=8,Hardware=false,Renderer=3,Hdr=1};
                var first=await ProbeRoute(auto,sample,life.Token);
                Expect(first.ok,"automatic sample "+first.status);
                var failed=await ProbeRoute(auto,sample+".missing",life.Token);
                Expect(!failed.ok&&old==Player&&id==old.WorkerId,"failed test preserves current playback");
                VideoSettings19();await Task.Delay(360);
                CloseRail();await Task.Delay(345);
                for(int n=0;n<4;n++){PlaybackInfo();await Task.Delay(58);CloseRail();await Task.Delay(48);}
                await Task.Delay(320);Expect(slides.Count==0&&Rail.Visibility==Visibility.Collapsed,"rapid rail reversal settled");
                cfg.Motion=2;PlaybackInfo();Expect(slides.Count==0&&RailOffset.X==0,"reduced motion snaps to open");
                Expect(!redactedReport.Contains(current!.Title)&&!redactedReport.Contains("://")&&!redactedReport.Contains('\\'),"diagnostic allowlist");
                Note(string.Join(" | ",infoFields.Select(x=>x.Key+"="+x.Value.Text)));
                CloseRail();Expect(slides.Count==0&&Rail.Visibility==Visibility.Collapsed,"reduced motion snaps shut");cfg.Motion=0;
                foreach(int n in new[]{1,2,3,4,0}){GoSection(n);await Task.Delay(390);Expect(CurrentPage==n&&old==Player&&old.Get("pause")=="yes","page "+n+" preserves paused session");}
                Fullscreen();await WaitFor(()=>full,"full");ShowControls();await Task.Delay(440);
                Expect(HudClock.Visibility==Visibility.Visible,"clock in full screen");HideControls();await Task.Delay(310);
                Expect(HudClock.Visibility==Visibility.Collapsed,"clock leaves with HUD");
                Fullscreen();await WaitFor(()=>!full,"normal");ToggleMini();await WaitFor(()=>mini,"mini");await Task.Delay(420);
                Expect(HudClock.Visibility==Visibility.Collapsed,"mini clock hidden");ToggleMini();await WaitFor(()=>!mini,"normal");
                ChangeFrame("zoom-125");await WaitFor(()=>temporaryFrame=="zoom-125","zoom");
                DismissOptions(false);PlayItem(film);await MovingItem(Kind.Film);
                Expect(temporaryFrame==null&&Player!.Get("aether-framing")=="auto","zoom reset on new title");
            }
            if(phase=="begin")
            {
                PlayItem(ep);await MovingItem(Kind.Episode);
                PausePlayer();await WaitFor(()=>Player?.Get("pause")=="yes","pause");await Task.Delay(450);
                var p=Player!;int proc=p.WorkerId!.Value;
                string aid=p.Get("aid");double pos=p.Number("time-pos");
                ShowControls();await Task.Delay(180);
                Expect(Pause.Focus(FocusState.Keyboard)&&ReferenceEquals(FocusManager.GetFocusedElement(Root.XamlRoot),Pause),"pause button focused");FocusSearch();await WaitFor(()=>finding,"focus");
                foreach(var (query,want) in new[]{("Alpen",true),("zzzz-nicht-im-Katalog",false),("Alp",true)})
                {
                    Search.Text=query;
                    await Task.Delay(490);
                    Expect(appliedSearch==query&&(results.Count>0)==want,$"query={query} matches={results.Count}");
                }
                Search.Text="Al";Search.Text="A";Search.Text="";
                await Task.Delay(450);
                Expect(results.Count==0&&appliedSearch=="","clear while older query pending");
                DismissSearch(true);await Task.Delay(380);
                var focused=FocusManager.GetFocusedElement(Root.XamlRoot);
                Expect(ReferenceEquals(focused,Pause)&&area=="watch"&&p==Player&&Player.WorkerId==proc&&p.Get("aid")==aid&&aid.Length>0&&
                    p.Get("pause")=="yes"&&Math.Abs(pos-p.Number("time-pos"))<.15,
                    $"paused search pid={proc} track={aid} time={pos:F3}->{p.Number("time-pos"):F3} focus={(focused as FrameworkElement)?.Name} same={p==Player} state={p.Get("pause")} area={area}");
                PausePlayer();await WaitFor(()=>p.Get("pause")=="no","unpause");
                FocusSearch();await Task.Delay(160);Search.Text="Alpen";await Task.Delay(850);DismissSearch(true);
                Expect(Player==p&&p.Number("time-pos")>pos+.35,"search during uninterrupted episode");
                StopPlayback();await Task.Delay(720);
                await Pick("shelf.open.0");await Pick("shelf.play");await MovingItem(Kind.Film);
                Expect(current?.Id==film.Id&&Player!.Number("duration")>=60,"original movie at least 60 seconds");
                await WaitFor(()=>Player!.Number("time-pos")>=24.95,"play until 25 seconds",33500);
                StopPlayback();await Task.Delay(630);
                double bookmark=db.Find(film.Id)!.Position;
                Expect(bookmark>24&&bookmark<27&&area=="shelf"&&Named("shelf.play")!=null,$"position written {bookmark:F3}");
                await Pick("shelf.play");await MovingItem(Kind.Film);
                double resumed=Player!.Number("time-pos");
                Expect(Math.Abs(resumed-bookmark)<1.9,$"same detail resumes at {resumed:F3}");
                StopPlayback();await Task.Delay(500);
            }
            if(phase=="restart")
            {
                double bookmark=film.Position;
                Area("shelf");await Task.Delay(620);await Pick("shelf.open.0");await Pick("shelf.play");
                await MovingItem(Kind.Film);double resumed=Player!.Number("time-pos");
                Expect(bookmark>24&&Math.Abs(resumed-bookmark)<1.9,$"new process persisted={bookmark:F3}, resumed={resumed:F3}");
                await Ending();
                Expect(ended&&complete&&db.Find(film.Id)!.Watched&&EndAction.Content?.ToString()=="Erneut abspielen","natural EOF, watched, replay");
                Invoke(EndAction);await Task.Delay(400);await MovingItem(Kind.Film);
                Expect(Player!.Number("time-pos")<2,"replay from start");
                StopPlayback();await Task.Delay(410);
            }
            if(phase=="extra")
            {
                db.Progress(film,26,100,false);cfg.History=false;
                PlayItem(film);await MovingItem(Kind.Film);await Task.Delay(640);
                Expect(Player!.Number("time-pos")<2,"history off starts at beginning");
                StopPlayback();await Task.Delay(300);Expect(db.Find(film.Id)!.Position==26,"history off preserves existing record");
                cfg.History=true;cfg.Next=false;
                PlayItem(ep);await MovingItem(Kind.Episode);await Ending();
                var follow=db.Following(ep);
                Expect(complete&&ended&&follow!=null&&nextEpisode?.Id==follow.Id&&db.Find(ep.Id)!.Watched,"manual next episode");
                cfg.Next=true;Invoke(EndAction);await Task.Delay(380);await MovingItem(Kind.Episode);
                Expect(current?.Id==follow!.Id,"next episode button");
                await Ending();await MovingItem(Kind.Episode);
                Expect(current?.Id==db.Following(follow!)?.Id,"automatic next episode");
                var last=db.Browse(new Query("episodes",Parent:series.Id,Season:2)).Last();
                PlayItem(last);await MovingItem(Kind.Episode);await Ending();
                Expect(ended&&complete&&nextEpisode==null&&db.Find(last.Id)!.Watched,"last episode offers replay only");
                StopPlayback();await Task.Delay(340);
                PlayItem(film);GoBack();await Task.Delay(1400);
                Expect(area=="shelf"&&slot.Current==null&&Player==null&&!slot.Opening,"cancelled loading, no late playback");
                string path=Path.Combine(db.Root,"blocked.mp4");
                File.Copy(Studio.Clip,path);
                var file=new Item("local","",Kind.Recording,"Test",Media:new Media(path));
                using(var guard=File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                {
                    PlayItem(file);await WaitFor(()=>ended,"read failure");
                    Expect(!complete&&nextEpisode==null&&CurtainDetail.Text.Length>0,"file locked against reads: "+CurtainDetail.Text);
                }
                StopPlayback();await Task.Delay(350);
                string empty=Path.Combine(db.Root,"empty.mp4");File.WriteAllBytes(empty,[]);
                PlayItem(file with {Media=new Media(empty)});
                await WaitFor(()=>ended,"empty input");
                Expect(!complete&&!firstSample&&CurtainDetail.Text=="Die Datei ist leer.","zero bytes: "+CurtainDetail.Text);
                StopPlayback();await Task.Delay(400);
                cfg.Motion=2;
                PlayItem(stationRows.First(x=>x.Title=="Riviera").Station);await MovingItem(Kind.Live);
                SetDrawer(true);ToggleQuick();Expect(Quick.Height==64&&slides.Count==0,"reduced motion");
                CloseQuick();SetDrawer(false);
                var old=Player!.WorkerId!.Value;
                using(var process=System.Diagnostics.Process.GetProcessById(old))
                {
                    if(process.MainModule?.FileName!=Environment.ProcessPath)throw new InvalidOperationException("Unexpected test worker");
                    process.Kill();
                }
                await WaitFor(()=>Moving()&&Player!.WorkerId!=old,"worker recovery",10000);
                Expect(retry,"unexpected worker exit and automatic recovery");
            }
            if(phase=="english")
            {
                Expect(!German&&film.Title.Length>0&&ListTitle.Text=="Channels","English studio "+film.Title+" · "+ep.Title);
                Expect(AutomationProperties.GetName(Seek).Length>0&&AutomationProperties.GetName(StopButton).Length>0&&
                    AutomationProperties.GetName(ListToggle).Length>0,"UI Automation accessible names");
            }
            Note("PASS");
        }
        catch(Exception ex){Note("ERROR "+ex);Program.Failure(ex);}
        finally{await Shutdown();}
    }
}
#endif
