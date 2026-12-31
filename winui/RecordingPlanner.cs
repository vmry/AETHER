using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using System.Globalization;

namespace AETHER;

public sealed partial class MainWindow
{
    // One writer for scheduling, dispatch, recovery and cancellation. The UI
    // tracks only the next deadline, without polling SQLite on every pulse.
    readonly SemaphoreSlim plannerGate=new(1,1);
    Recorder? planner;
    long nextPlan, nextCapture=long.MaxValue, planPoll;
    bool planRunning, planChecking;
    int planOperations;
    bool PlannerBusy=>planRunning||planOperations!=0||nextCapture<=Clock.Now+120;
    string PlanFolder=>studio?Path.Combine(db.Root,"Recordings"):cfg.Folder;
    void WirePlanner()
    {
        pulse.Tick+=(_,_)=>{
            if(!started||closing||applyingUpdate||planChecking||planOperations!=0||Now<planPoll||Clock.Now<nextPlan&&!planRunning)return;
            _=DispatchPlans();
        };
    }
    Media LocalSample(string id)
    {
        if(!studio||db.Find(id) is not {Kind:Kind.Live, Source:Studio.SourceId} channel||!Studio.Available)
            throw new Fault("unavailable");
        return new Media(Studio.PathFor(channel));
    }
    async Task<List<Job>> WithPlanner(Action<Recorder>? change=null)
    {
        ++planOperations;
        await plannerGate.WaitAsync();
        try
        {
            if(closing||applyingUpdate)throw new OperationCanceledException();
            var folder=PlanFolder;
            var options=studio?cfg with{Folder=folder}:cfg;
            var result=await Task.Run(()=>{
                if(planner==null)
                {
                    var service=new Recorder(db,sessions,options){SampleMedia=studio?LocalSample:null};
                    service.Recover();
                    service.Alert+=job=>DispatcherQueue.TryEnqueue(()=>{
                        if(!closing)Notice(L("Erinnerung","Reminder"),job.Title);
                    });
                    planner=service;
                }
                change?.Invoke(planner);
                planner.Tick();
                return db.Jobs();
            });
            nextPlan=result.Where(x=>x.State=="queued").Select(x=>x.Start).DefaultIfEmpty(long.MaxValue).Min();
            nextCapture=result.Where(x=>x.State=="queued"&&!x.Reminder).Select(x=>x.Start).DefaultIfEmpty(long.MaxValue).Min();
            planRunning=planner!.Running;
            return result;
        }
        finally{--planOperations;plannerGate.Release();}
    }
    async Task DispatchPlans()
    {
        planChecking=true;
        try
        {
            bool due=nextPlan<=Clock.Now;
            if(!due&&planner?.Completed!=true)return;
            bool recording=planRunning;
            var jobs=await WithPlanner();
            if(closing)return;
            if(railOpen&&panelId=="jobs")RenderJobs(jobs);
            if(!recording&&planRunning)Notice(L("Aufnahme läuft","Recording"),jobs.FirstOrDefault(x=>x.State=="running"&&x.Id!=capture?.Job.Id)?.Title??"");
            if(recording&&!planRunning)Notice(L("Aufnahmen","Recordings"),L("Aufnahmestatus in den Einstellungen prüfen.","Check the recording status in Settings."));
        }
        catch(Exception ex) when(Fault.Recoverable(ex))
        {
            if(!closing&&!applyingUpdate)Notice(L("Aufnahmen","Recordings"),Ui.Error(ex));
            planPoll=Now+30000;
        }
        finally{planChecking=false;planPoll=Math.Max(planPoll,Now+750);}
    }
    async Task StopPlanner()
    {
        await plannerGate.WaitAsync();
        try {if(planner!=null)await planner.Shutdown();}
        catch(Exception ex)when(Fault.Recoverable(ex)){Program.Failure(ex);}
        finally{plannerGate.Release();}
    }

    static long PlanTime(DateTime day,TimeSpan wall,long? original)
    {
        var local=DateTime.SpecifyKind(day.Date+wall,DateTimeKind.Unspecified);
        if(original is {} utc)
        {
            var source=Clock.Local(utc);
            if(local==source.AddTicks(-(source.Ticks%TimeSpan.TicksPerMinute)))return utc;
        }
        if(TimeZoneInfo.Local.IsInvalidTime(local)||TimeZoneInfo.Local.IsAmbiguousTime(local))throw new Fault("epgTimeInvalid");
        return Clock.Unix(local);
    }
    string PlanError(Exception ex)=>ex is Fault {Message:"required"}
        ?L("Bitte einen Titel eingeben.","Enter a title."):Ui.Error(ex);
    async void PlanRecording(Item channel,Show? entry=null,bool reminder=false)
    {
        if(channel.Kind!=Kind.Live||closing||applyingUpdate||dialogActive)return;
        var body=DialogBody();
        body.Children.Add(Hint17(channel.Title,true));
        var title=Id17(new TextBox{Header=L("Titel","Title"),Text=entry?.Name??channel.Title,MaxLength=180},"plan.title",L("Titel","Title"));
        body.Children.Add(title);
        var date=Clock.Local(entry?.Start??Clock.Now+120);
        var end=Clock.Local(entry?.End??Clock.Now+3720);
        (CalendarDatePicker Date,TimePicker Time) TimeRow(string id,string label,DateTime time)
        {
            var row=new Grid{ColumnSpacing=9};
            row.ColumnDefinitions.Add(new());row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            var day=Id17(new CalendarDatePicker{Date=new DateTimeOffset(time),MinWidth=110,HorizontalAlignment=HorizontalAlignment.Stretch},"plan."+id+".day",label);
            var clock=Id17(new TimePicker{Time=new TimeSpan(time.Hour,time.Minute,0),MinWidth=118},"plan."+id+".clock",label);
            body.Children.Add(new TextBlock{Text=label});
            row.Children.Add(day);Grid.SetColumn(clock,1);row.Children.Add(clock);body.Children.Add(row);
            return(day,clock);
        }
        var from=TimeRow("start",L("Beginn","Start"),date);
        var until=TimeRow("end",L("Ende","End"),end);
        string repeatTitle=L("Wiederholen","Repeat");
        var repeat=Id17(new ComboBox{Header=repeatTitle,HorizontalAlignment=HorizontalAlignment.Stretch},"plan.repeat",repeatTitle);
        repeat.Items.Add(L("Einmalig","Once"));repeat.Items.Add(L("Täglich","Daily"));repeat.Items.Add(L("Wöchentlich","Weekly"));
        repeat.SelectedIndex=0;
        body.Children.Add(repeat);
        if(!reminder)
            body.Children.Add(Hint17(L($"Vorlauf {cfg.Before} Min. · Nachlauf {cfg.After} Min. Eine geplante Aufnahme benötigt eine freie Verbindung. Für den laufenden Sender genügt die Kreistaste im Player.",
                $"Start {cfg.Before} min early · end {cfg.After} min late. A scheduled recording needs a free connection. Use the circle in the player for the current channel.")));
        body.Children.Add(Hint17(L("AETHER muss geöffnet und der PC wach bleiben. Die Zeiten sind Ortszeiten.",
            "Keep AETHER open and the PC awake. Times are local.")));
        var error=Hint17("",true);error.Visibility=Visibility.Collapsed;body.Children.Insert(0,error);
        while(await Sheet17(reminder?L("Erinnerung planen","Schedule reminder"):L("Aufnahme planen","Schedule recording"),body,L("Speichern","Save")))
        {
            try
            {
                if(string.IsNullOrWhiteSpace(title.Text))throw new Fault("required");
                if(from.Date.Date==null||until.Date.Date==null)throw new Fault("invalidTime");
                long a=PlanTime(from.Date.Date.Value.Date,from.Time.Time,entry?.Start);
                long b=PlanTime(until.Date.Date.Value.Date,until.Time.Time,entry?.End);
                if(a>=b||b<=Clock.Now||reminder&&a<=Clock.Now)throw new Fault("invalidTime");
                if(!reminder){a-=cfg.Before*60;b+=cfg.After*60;}
                var job=new Job{ItemId=channel.Id,Source=channel.Source,Title=title.Text.Trim(),Start=a,End=b,
                    Reminder=reminder,Repeat=repeat.SelectedIndex switch{1=>1,2=>7,_=>0}};
                var jobs=await WithPlanner(service=>{
                    if(db.Sources().FirstOrDefault(x=>x.Id==channel.Source) is not {} provider)throw new Fault("unavailable");
                    if(db.Jobs().Any(x=>x.State=="queued"&&x.ItemId==channel.Id&&x.Reminder==reminder&&x.Start==a))throw new Fault("conflict");
                    service.Schedule(job,provider);
                });
                if(!closing)RenderJobs(jobs);
                return;
            }
            catch(Exception ex) when(Fault.Recoverable(ex))
            {
                if(closing||applyingUpdate)return;
                error.Text=PlanError(ex);error.Visibility=Visibility.Visible;
            }
        }
    }

    async void ShowRecordingLibrary()
    {
        if(closing||applyingUpdate)return;
        try
        {
            var loading=Hint17(L("Aufnahmen laden …","Loading recordings…"));
            OpenRail(L("Aufnahmen","Recordings"),loading,"jobs");
            var jobs=await WithPlanner();
            if(!closing&&railOpen&&panelId=="jobs")RenderJobs(jobs);
        }
        catch(Exception ex) when(Fault.Recoverable(ex)){if(!closing)Notice(L("Aufnahmen","Recordings"),Ui.Error(ex));}
    }
    void RenderJobs(List<Job> jobs)
    {
        if(closing)return;
        var page=Page19();
        page.Children.Add(Entry19("schedule","\uE787",L("Im Programm planen","Schedule from guide"),
            L("Künftige Sendung auswählen","Select an upcoming programme"),()=>GoSection(1)));
        if(SelectedChannel is {Kind:Kind.Live} channel)
            page.Children.Add(Entry19("timer","\uE823",L("Zeit festlegen","Set a time"),channel.Title,()=>PlanRecording(channel)));
        if(jobs.Count==0)
            page.Children.Add(Hint17(L("Noch keine Aufnahmen. Wähle im Live-TV unter „Weitere Optionen“ die Aktion „Aufnahme starten“.",
                "No recordings yet. In live TV, choose More options, then Record now.")));
        int i=0;
        foreach(var job in jobs.OrderBy(j=>j.State=="running"?0:j.State=="queued"?1:2).ThenBy(j=>j.State=="queued"?j.Start:-j.Start))
        {
            int index=i++;
            bool active=job.State=="running";
            var card=new StackPanel{Spacing=5,Margin=new(0,8,0,6)};
            card.Children.Add(Hint17(job.Title,true));
            var a=Clock.Local(job.Start);var b=Clock.Local(job.End);
            string time=a.ToString("g",CultureInfo.CurrentCulture)+(job.Reminder?"":" – "+b.ToString(a.Date==b.Date?"t":"g",CultureInfo.CurrentCulture));
            string stateText=job.Reminder?L("Erinnerung","Reminder")+" · "+Ui.T(job.State):Ui.T(job.State);
            string repeat=job.Repeat==1?L(" · täglich"," · daily"):job.Repeat==7?L(" · wöchentlich"," · weekly"):"";
            var meta=Hint17(time+repeat+"\n"+stateText+(job.Bytes>0?$" · {job.Bytes/1048576d:N1} MiB":""));
            card.Children.Add(meta);
            var actions=new StackPanel{Orientation=Orientation.Horizontal,Spacing=6};
            void Add(string id,string label,Action action)
            {
                var button=Id17(new Button{Content=label},"job."+index+"."+id,label);
                button.Click+=(_,_)=>action();actions.Children.Add(button);
            }
            if(active)Add("stop",L("Beenden","Stop"),()=>EditJob(job,"stop"));
            else
            {
                if(job.Path.Length>0&&Network.Local(job.Path)&&File.Exists(job.Path))
                    Add("play",L("Abspielen","Play"),()=>{CloseRail(false);PlayItem(new Item(job.Id,"",Kind.Recording,job.Title,Media:new Media(job.Path)));});
                else if(job.Path.Length>0)card.Children.Add(Hint17(L("Datei nicht verfügbar.","File unavailable.")));
                Add("edit",L("Umbenennen","Rename"),()=>EditJob(job,"rename"));
                Add("remove",L("Entfernen","Remove"),()=>EditJob(job,"remove"));
            }
            card.Children.Add(actions);page.Children.Add(card);
        }
        OpenRail(L("Aufnahmen","Recordings"),page,"jobs",485);
    }
    async void EditJob(Job job,string operation)
    {
        if(closing||applyingUpdate||dialogActive)return;
        var body=DialogBody();body.Children.Add(Hint17(job.Title,true));
        var title=new TextBox{Text=job.Title,Header=L("Titel","Title"),MaxLength=180};
        string action=operation=="rename"?L("Umbenennen","Rename"):operation=="stop"?L("Beenden","Stop"):L("Entfernen","Remove");
        if(operation=="rename")body.Children.Add(title);
        else body.Children.Add(Hint17(operation=="stop"?L("Aufnahme jetzt beenden?","Stop this recording now?"):
            L("Eintrag entfernen? Eine vorhandene Videodatei bleibt im Aufnahmeordner.","Remove this entry? An existing video file stays in the recordings folder.")));
        if(!await Sheet17(L("Aufnahmen","Recordings"),body,action))return;
        try
        {
            if(operation=="stop"&&job.Id==capture?.Job.Id)await FinishCapture("done");
            else
            {
                string name=title.Text.Trim();
                await WithPlanner(service=>{
                    if(operation=="stop"){service.Stop(job.Id);return;}
                    if(!db.Jobs().Contains(job))throw new Fault("epgDataChanged");
                    if(operation=="remove")db.Delete(job);
                    else if(name.Length>0)db.Save(job with{Title=name});
                    else throw new Fault("required");
                });
            }
            ShowRecordingLibrary();
        }
        catch(Exception ex)when(Fault.Recoverable(ex))
        {
            if(!closing)await Sheet17(L("Aufnahmen","Recordings"),new StackPanel{Children={Hint17(PlanError(ex))}});
        }
    }
}
