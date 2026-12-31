using Windows.Devices.Enumeration;
using Windows.Media.Devices;
using AETHER.Engine;
using System.Security.Cryptography;
using System.Text;
using System.Net;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices.WindowsRuntime;

namespace AETHER;

internal sealed partial class WindowsDecoder
{
    readonly PlaybackTimeline timeline=new();
    Cadence timing;
    MatroskaIndex? matroska;
    string nominal="";
    int seeks;
    double delay;
    volatile bool seeking;
    long seekLimit;
    (string Token,DeviceInformation Device)[] outputs=[];
    string activeDevice="auto";
    string requestedDevice="auto";
    string extension="";
    Windows.Storage.Streams.IRandomAccessStream? random;
    MemoryStream? cached;
    bool tracksReady;
    string Caption(bool secondary)
    {
        if(!silentTracks||seeking||timeline.Selection.Primary==0)return "";
        var pair=timeline.Resolve(position,delay);
        var cue=secondary?pair.Top:pair.Bottom;
        if(cue==null)return "";
        return cue.Image==null?cue.Text:"\u0001"+cue.Image;
    }
    static string Key(int id)=>id>0?N(id):"no";
    int TrackNo(string key)=>int.TryParse(key,out var v)?v:0;
    void ApplyTracks()
    {
        if(tracksReady)return;
        var c=start.Subtitles??new("no","no");
        if(c.Primary=="auto")timeline.Automatic();
        else timeline.Select(new(TrackNo(c.Primary),TrackNo(c.Secondary)));
        tracksReady=true;
    }
    bool Choose(MediaWorker.SubtitleTracks pair)
    {
        if(!pair.Valid)return false;
        if(pair.Primary=="auto"){timeline.Automatic();return true;}
        return timeline.Select(new(TrackNo(pair.Primary),TrackNo(pair.Secondary)));
    }
    sealed class RouteInfo
    {
        public volatile string Description = "Windows Audio";
    }
    volatile RouteInfo route = new();
    void ProbeRoute()
    {
        // Replace the whole result on a route change. A late COM completion
        // belongs only to its own route, even after unplug/replug of the same ID.
        var info = route = new RouteInfo();
        var key = activeDevice;
        var devices = outputs;
        if(life.IsCancellationRequested)return;
        var token = life.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                if(token.IsCancellationRequested || route != info)return;
                string? native = key == "auto" ? MediaDevice.GetDefaultAudioRenderId(AudioDeviceRole.Default)
                    : devices.FirstOrDefault(e=>e.Token==key).Device?.Id;
                if(string.IsNullOrEmpty(native))return;
                var capabilities = await AudioEndpoint.Probe(native,token);
                if(token.IsCancellationRequested || route != info)return;
                info.Description = capabilities.Description;
                events?.TryWrite(true);
            }
            catch(Exception) { } // Device removal cannot interrupt decoding.
        });
    }
    bool Device(string id)
    {
        if(id=="auto"){player.AudioDevice=null;activeDevice=id;ProbeRoute();return true;}
        var match=outputs.FirstOrDefault(e=>e.Token==id);
        if(match.Device==null)return false;
        player.AudioDevice=match.Device;
        activeDevice=id;
        ProbeRoute();
        return true;
    }
    DeviceWatcher? audioWatcher;
    int refreshOutputs,routePending,readingOutputs;
    long afterChange;
    void WatchOutputs()
    {
        try
        {
            var watcher=DeviceInformation.CreateWatcher(MediaDevice.GetAudioRenderSelector());
            watcher.Added+=DeviceAppeared;watcher.Removed+=DeviceDisappeared;
            watcher.Updated+=DeviceDisappeared;
            audioWatcher=watcher;watcher.Start();
            try{MediaDevice.DefaultAudioRenderDeviceChanged+=DefaultRenderChanged;}catch(Exception){}
        }
        catch(Exception){StopWatching();}
    }
    void StopWatching()
    {
        var old=Interlocked.Exchange(ref audioWatcher,null);
        if(old==null)return;
        try{MediaDevice.DefaultAudioRenderDeviceChanged-=DefaultRenderChanged;}catch(Exception){}
        try
        {
            old.Added-=DeviceAppeared;old.Removed-=DeviceDisappeared;old.Updated-=DeviceDisappeared;
            if(old.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)old.Stop();
        }
        catch(Exception){}
    }
    void DefaultRenderChanged(object? sender,DefaultAudioRenderDeviceChangedEventArgs args)=>ChangedOutput();
    void DeviceAppeared(DeviceWatcher watcher,DeviceInformation info)
    {
        if(watcher.Status==DeviceWatcherStatus.EnumerationCompleted)ChangedOutput();
    }
    void DeviceDisappeared(DeviceWatcher watcher,DeviceInformationUpdate info)=>ChangedOutput();
    void ChangedOutput()
    {
        Interlocked.Exchange(ref afterChange,Environment.TickCount64+180);
        Interlocked.Exchange(ref refreshOutputs,1);
        events?.TryWrite(true);
    }
    void RefreshRoute()
    {
        if(Volatile.Read(ref refreshOutputs)!=0&&Environment.TickCount64>=Interlocked.Read(ref afterChange)
            &&Volatile.Read(ref readingOutputs)==0&&Interlocked.Exchange(ref refreshOutputs,0)!=0)
            _=Outputs(life.Token);
        if(Interlocked.Exchange(ref routePending,0)==0)return;
        if(requestedDevice=="auto"){ProbeRoute();return;}
        // A missing explicitly selected endpoint falls back to the Windows
        // default. Keep the opaque preference in order to restore it later.
        string next=outputs.Any(o=>o.Token==requestedDevice)?requestedDevice:"auto";
        if(activeDevice==next){ProbeRoute();return;}
        try{Device(next);}catch(Exception){try{Device("auto");}catch(Exception){}}
    }
    async Task Outputs(CancellationToken ct)
    {
        if(Interlocked.Exchange(ref readingOutputs,1)!=0)return;
        try
        {
            var list=await DeviceInformation.FindAllAsync(MediaDevice.GetAudioRenderSelector()).AsTask(ct);
            ct.ThrowIfCancellationRequested();
            outputs=list.Where(o=>o.IsEnabled).Take(100).Select(o=>
                (Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(o.Id)))[..24],o)).ToArray();
        }
        catch(Exception){outputs=[];}
        finally{Interlocked.Exchange(ref readingOutputs,0);Interlocked.Exchange(ref routePending,1);}
    }
    string Endpoint(string key)
    {
        var devices=outputs;
        if(key=="audio-device-list/count")return N(devices.Length+1);
        string[] labels=key.Split('/');
        if(labels.Length!=3||!int.TryParse(labels[1],out var n)||n<0||n>devices.Length)return "";
        if(n==0)return labels[2]=="name"?"auto":"Windows";
        return labels[2]=="name"?devices[n-1].Token:devices[n-1].Device.Name;
    }
    bool AddExternal(string path)
    {
        try{return timeline.Insert(CaptionStream.ExternalFile(path))>0;}
        catch(Exception){return false;}
    }
    // Do not hand containers with packaged Web Media Extensions codecs to MF.
    // Probe before activating a source, including renamed Ogg and Matroska files.
    static bool RequiresExtension(ReadOnlySpan<byte> prefix) =>
        prefix.StartsWith("OggS"u8)||prefix.IndexOf("A_VORBIS"u8)>=0||prefix.IndexOf("V_THEORA"u8)>=0||
        prefix.IndexOf("\u0001vorbis"u8)>=0||prefix.IndexOf("theora"u8)>=0;
    sealed class ExternalCodec : Exception {}
    static bool Probe(Stream file)
    {
        byte[] bytes=new byte[(int)Math.Min(file.Length,262144)];
        file.ReadExactly(bytes);file.Position=0;
        if(RequiresExtension(bytes))throw new ExternalCodec();
        return bytes.AsSpan().StartsWith(new byte[]{0x1a,0x45,0xdf,0xa3});
    }
    void Index(Stream file,CancellationToken cancel,bool allowEngine=false)
    {
        try
        {
            matroska=MatroskaIndex.Read(file,cancel);
            if(matroska.Theora||matroska.NeedsExternalDecoder&&!allowEngine)throw new ExternalCodec();
            timing=matroska.Timing;
            foreach(var sub in matroska.Tracks)timeline.Insert(sub);
        }
        catch(Exception ex) when(ex is IOException or ArgumentException or InvalidDataException or OverflowException or NotSupportedException)
        {matroska=null;}
    }
    async Task OpenIndexedHttp(Uri loopback,CancellationToken token)
    {
        using var request=new HttpClient(new SocketsHttpHandler{UseProxy=false,UseCookies=false,AllowAutoRedirect=false});
        using var res=await request.GetAsync(loopback,HttpCompletionOption.ResponseHeadersRead,token);
        res.EnsureSuccessStatusCode();
        // Keep only small local-relay objects in RAM. Large streams use MF's
        // range reader. The sniff request is closed before a second read.
        if(res.Content.Headers.ContentLength is >0 and <=16777216)
        {
            var data=new byte[checked((int)res.Content.Headers.ContentLength.Value)];
            await (await res.Content.ReadAsStreamAsync(token)).ReadExactlyAsync(data,token);
            cached=new MemoryStream(data,false);
            List<PacketTrack>? packets=null;
            if(extension==".dts")packets=[DtsStream.Read(cached,token)];
            else if(extension==".ogg")packets=[PacketTrack.Ogg(cached,token)];
            else if(extension==".flv")packets=FlashVideo.Read(cached,token)??throw new NotSupportedException();
            else if(extension==".flac")packets=[new PacketTrack{Codec="A_FLAC"}];
            else
            {
                Index(cached,token,true);
                if(matroska?.EnginePackets==true)packets=matroska.Streams.Values.ToList();
                else if(RequiresExtension(data))throw new ExternalCodec();
                cached.Position=0;
            }
            if(packets!=null)
            {
                custom=new StreamAdapter(cached,null,packets,token,hr=>Fail(-18,hr)){PlaybackPosition=()=>position};
                source=custom.Create();
                return;
            }
            random=cached.AsRandomAccessStream();
            source=Windows.Media.Core.MediaSource.CreateFromStream(random,"video/x-matroska");
        }
        else
        {
            if(extension is ".ogg" or ".flv" or ".dts")throw new ExternalCodec();
            var head=new byte[262144];
            int read=await (await res.Content.ReadAsStreamAsync(token)).ReadAtLeastAsync(head,head.Length,false,token);
            if(RequiresExtension(head.AsSpan(0,read)))throw new ExternalCodec();
            res.Dispose();
            source=Windows.Media.Core.MediaSource.CreateFromUri(loopback);
        }
    }
}
