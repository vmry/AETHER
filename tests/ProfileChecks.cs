using AETHER;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal static class ProfileChecks
{
    internal static void Run()
    {
        void Expect(bool passes, string step)
        {
            if(!passes)throw new InvalidOperationException(step);
            Console.WriteLine("OK "+step);
        }
        bool Refuses(Action f)
        {
            try{ f();return false; }
            catch(Exception e)when(e is Fault or InvalidDataException or IOException or CryptographicException){return true;}
        }
        var root=Path.Combine(AppContext.BaseDirectory,"fixture-"+Guid.NewGuid().ToString("N"));
        var a=new Library(Path.Combine(root,"synthetic-a"));
        var b=new Library(Path.Combine(root,"synthetic-b"));
        var jobs=new Job{Title="Clock test",Start=Clock.Now+400,End=Clock.Now+900,Source="a",ItemId="fixture"};
        var old=new Settings{Volume=17,Setup=true,AutoUpdates=false,Language="de"};
        var now=new Settings{Volume=44,Setup=false,AutoUpdates=true,Language="en"};
        a.Save(old);
        a.Save(new Source{Id="a",Name="Studio",Address="https://placeholder.invalid/file.m3u",Enabled=true});
        a.Save(jobs);
        b.Save(now);
        b.Save(new Source{Id="b",Name="Before",Address="https://placeholder.invalid/other.m3u",Enabled=true});
        var releaseOld=new Release(new Version(1,0,1),"","",new string('a',64));
        var releaseNew=new Release(new Version(1,0,2),"","",new string('b',64));
        a.AdvanceEpoch(1);a.CheckRelease(releaseOld,true,1);
        b.AdvanceEpoch(9);b.CheckRelease(releaseNew,true,9);
        var pending=new Library.PendingAsset("Fixture",Guid.NewGuid(),"xx");
        b.RememberDownload(pending);
        var raw=Path.Combine(root,"profile.trbackup");
        var bad=Path.Combine(root,"corrupt.trbackup");
        var settings=Path.Combine(root,"prefs.trconfig");
        var window=Encoding.UTF8.GetBytes("""{"Area":"guide","ClockStyle":1}""");
        var before=Encoding.UTF8.GetBytes("""{"Area":"live"}""");
        a.Backup(raw,window); Library.ExportProfileSettings(old,settings);
        Expect(File.Exists(raw)&&File.Exists(settings),"Snapshot and DPAPI configuration created");
        Expect(Refuses(()=>a.Backup(raw,window))&&Refuses(()=>Library.ExportProfileSettings(old,settings)),"Existing copy never overwritten");
        var okay=Library.ImportProfileSettings(settings,now);
        Expect(okay.AutoUpdates&&okay.Volume==17&&okay.Language=="de"&&!okay.Setup,"Config import preserves current setup and update consent");
        void Corrupt(string input,string target)
        {
            var data=File.ReadAllBytes(input); data[^4]^=1; File.WriteAllBytes(target,data);
        }
        Corrupt(settings,settings); Corrupt(raw,bad);
        Expect(Refuses(()=>Library.ImportProfileSettings(settings,now)),"Corrupt configuration rejected");
        Expect(Refuses(()=>b.RestoreOffline(bad,now,before)),"Corrupt snapshot rejected");
        Expect(b.Preferences().Volume==44&&b.Sources().Single().Id=="b","Rejected import leaves prior library intact");
        var trap=Path.Combine(b.Root,"restore.ready");
        File.WriteAllText(trap,"do not use");
        b.RestoreOffline(raw,now,before);
        var restored=new Library(b.Root);
        Expect(File.ReadAllText(trap)=="do not use","No unsolicited restore.ready consumed");
        Expect(restored.Sources().Single().Id=="a"&&restored.Jobs().Single().Title=="Clock test","Library and schedule transferred between distinct profile keys");
        var prefs=restored.Preferences();
        Expect(prefs.Volume==17&&prefs.Language=="de"&&prefs.Setup&&prefs.AutoUpdates,"Preferences recovered, update policy preserved");
        Expect(restored.RestoredWindow()!.SequenceEqual(window),"Window state metadata restored");
        restored.RestoredWindow(clear:true);
        Expect(restored.RestoredWindow()==null,"One-time window state consumed");
        Expect(Refuses(()=>restored.AdvanceEpoch(8))&&Refuses(()=>restored.CheckRelease(releaseOld,false,9)),"Epoch and version rollback rejected");
        Expect(restored.PendingDownload()==pending,"Verified pending-download journal preserved");
        var previous=Directory.GetFiles(b.Root,"Before-*.trbackup").Single();
        restored.RestoreOffline(previous,prefs,window);
        var rolledBack=new Library(b.Root);
        Expect(rolledBack.Sources().Single().Id=="b"&&rolledBack.Preferences().Volume==44,"Authenticated before-image restores original profile");
        var legacy=Path.Combine(root,"classic.trbackup");
        a.Backup(legacy);
        rolledBack.RestoreOffline(legacy,now,before);
        var fromLegacy=new Library(b.Root);
        Expect(fromLegacy.Sources().Single().Id=="a"&&fromLegacy.Preferences().Volume==17&&fromLegacy.RestoredWindow()==null,"Classic profile without WinUI state restored");
        var foreign=Path.Combine(root,"broken-window.trbackup");
        a.Backup(foreign,Encoding.UTF8.GetBytes("""{"Tracks":null}"""));
        Expect(Refuses(()=>fromLegacy.RestoreOffline(foreign,prefs,before,_=>throw new InvalidDataException())),"Invalid window metadata refused before commit");
        Expect(!Directory.GetFiles(root,"*.part",SearchOption.AllDirectories).Any(),"No incomplete exported profile left after refusal");
        Console.WriteLine("OK profile restore contracts");
    }
}
