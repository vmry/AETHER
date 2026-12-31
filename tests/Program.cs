using AETHER;
using System.Security.Cryptography;

if(args is ["--playback24",var kit24,var original24]){Playback24.Run(kit24,original24);return;}
if(args is ["--flac-movie",var movie, var reference]){CodecChecks.FlacMovie(movie,reference);return;}
if(args is ["--codec",var root]){CodecChecks.Run(root);return;}
if(args is ["--runtime-unavailable"]) { UpdateChecks.MissingRuntime(); return; }
if(args is ["--updates"]) { await UpdateChecks.RunAsync(); return; }
if(args is ["--diagnosis"]){await DiagnosticChecks.Run();return;}
if(args is ["--diagnosis",var proofFolder]){await DiagnosticChecks.Run(proofFolder);return;}
if(args is ["--engine"])
{
    await DiagnosticChecks.Run();
    Checks.EngineTest(); Checks.DashTest();
    await Checks.TransportRegression();
    return;
}

if (args is [string file,string stage, ..] && args.Length is 2 or 4)
{
    if(Directory.Exists(stage)) throw new IOException("Use a new check directory");
    using var stream=File.OpenRead(file);
    string digest=Convert.ToHexStringLower(SHA256.HashData(stream));
    stream.Position=0;
    var version=BuildNumber.Current.Label;
    var entries=UpdateApply.Extract(stream,stage,version,stream.Length,digest);
    if(args.Length==4)
    {
        byte[] manifest=File.ReadAllBytes(args[2]);
        var trust=File.ReadAllBytes(args[3]);
        var epoch=SignedRelease.ReadPolicy(trust);
        SignedRelease.RequirePolicy(manifest,trust);
        _=SignedRelease.Verify(UpdateFeed.Repo,UpdateFeed.Item(BuildNumber.Current,stream.Length,digest),manifest,SignedRelease.RootSpki,Clock.Now);
        Console.WriteLine($"Verified matching production signatures and policy epoch {epoch}");
    }
    Console.WriteLine($"Accepted {entries.Count} update entries for {version} with SHA256 {digest}");
    return;
}
if(args.Length!=0) throw new ArgumentException("Expected no arguments or ZIP, new directory and optionally manifest and policy.");
await UpdateChecks.RunAsync();
ProfileChecks.Run();
await Checks.TransportRegression();
Console.WriteLine("OK update, playback transport and relay contracts");

internal static partial class Checks
{
    internal static void EngineTest()
    {
        var shared = UpdateApply.ArchivePrefix(BuildNumber.Current.Label).EndsWith("-framework-windows-x64/", StringComparison.Ordinal);
        Assert(Preview.Folder==(shared ? "AETHER-Desktop-Framework" : "AETHER-Desktop"),"isolated product identity");
        var epochs=new AETHER.Engine.Epoch();
        var first=epochs.Advance();
        long last=0;
        for(int i=0;i<5000;i++)last=epochs.Advance();
        Assert(!epochs.Owns(first)&&epochs.Owns(last),"generation ownership");
        var w=new AETHER.Engine.ProgressWatch();
        for(int i=1;i<=30;i++)if(w.Stalled(i*1000,i,0,false,8))throw new Exception("pause");
        Assert(!w.Stalled(31000,31,1,true,8),"resume after pause");
        bool fault=false;
        for(int i=32;i<=42;i++)fault|=w.Stalled(i*1000,i,1,true,8);
        Assert(fault&&!w.Stalled(43000,43,2,true,8),"stationary image while audio advances, then recovery");
        Assert(Math.Abs(AETHER.Engine.Picture.Zoom(16d/9,3440d/1440,2160d/1600,"auto")-3440d/2560)<.00001,"ultrawide safe crop");
        Assert(AETHER.Engine.Picture.Border(new byte[320*180*4],320,180,1280)<0,"do not crop dark scenes");
        foreach(int width in new[]{320,641,1920,3840})
        {
            int pitch=4*width+32;
            var scene=new byte[360*pitch];var grid=new byte[360*272];
            var rnd=new Random(31);
            foreach(int edge in new[]{0,3,44,54,78})
            {
                Array.Clear(scene);
                for(int y=edge;y<360-edge;y++)rnd.NextBytes(scene.AsSpan(y*pitch,width*4));
                for(int y=0;y<360;y++)for(int x=0;x<64;x++)
                    scene.AsSpan(y*pitch+((2*x+1)*width/128)*4,4).CopyTo(grid.AsSpan(y*272+x*4));
                int actual=AETHER.Engine.Picture.BorderColumns(grid,360,272);
                Assert(actual==AETHER.Engine.Picture.Border(scene,width,360,pitch)&&actual==(edge<7?0:edge),"sparse border "+width+" "+edge);
            }
        }
        var sender=new MediaWorker.SnapshotStream();
        var receiver=new MediaWorker.SnapshotStream();
        var sample=Enumerable.Range(0,120).ToDictionary(i=>"track-list/"+i+"/lang",_=>"de");
        sample["time-pos"]="1";sample["sid"]="no";
        var firstState=new MediaWorker.State(Ok:true,Event:true,Loaded:true,Started:true,Sample:sample);
        MediaWorker.State Transfer(MediaWorker.State frame)
        {
            var bytes=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(frame);
            return receiver.Decode(System.Text.Json.JsonSerializer.Deserialize<MediaWorker.State>(bytes)!);
        }
        var original=Transfer(sender.Encode(firstState));
        sample["time-pos"]="2";
        var diff=sender.Encode(firstState);var changed=Transfer(diff);
        Assert(diff.Delta&&diff.Sample!.Count==1&&changed.Sample!["time-pos"]=="2"&&original.Sample!["time-pos"]=="1","IPC delta keeps published snapshots immutable");
        Console.WriteLine($"IPC full {System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(firstState).Length} bytes delta {System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(diff).Length} bytes");
        sample.Remove("sid");sample["secondary-sid"]="no";
        var schema=sender.Encode(firstState);
        Assert(!schema.Delta&&!Transfer(schema).Sample!.ContainsKey("sid"),"IPC removes stale keys");
        Assert(!sender.Encode(firstState with{Reset=true}).Delta&&!sender.Encode(firstState with{Event=false}).Delta,"IPC reset and command snapshots");
        bool rejectDelta=false;
        try{new MediaWorker.SnapshotStream().Decode(diff);}catch(InvalidDataException){rejectDelta=true;}
        Assert(rejectDelta,"IPC rejects delta without same-session baseline");
        var q=new MediaWorker.PlayerMailbox();
        for(int i=0;i<=2000;i++)
        {
            if(!q.TryWrite(new(new("set",["volume",(i%101).ToString()]),null,default))||
               !q.TryWrite(new(new("command",["cycle","pause"]),null,default))||
               !q.TryWrite(new(new("command",["seek",i.ToString(),"absolute","exact"]),null,default)))throw new Exception("lost control");
        }
        var drained=new List<string>();
        while(q.TryTake(out var op))drained.Add(string.Join(" ",op.Command.Args));
        Assert(drained.Count==3&&drained.Contains("volume 81")&&drained.Contains("cycle pause")&&drained.Contains("seek 2000 absolute exact"),"control flood preserves last intent");
    }

    internal static void Assert(bool check,string name)
    {
        if(!check)throw new InvalidOperationException(name);
        Console.WriteLine("OK "+name);
    }
}
