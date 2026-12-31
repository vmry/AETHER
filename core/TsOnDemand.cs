using AETHER.Engine;
using System.Net.Sockets;

namespace AETHER;

internal sealed partial class Relay
{
    FiniteWindow? onDemand;
    void Indexed(TsSegment pos,long size,double seconds)
    {
        Transport.Trace.Add(FormattableString.Invariant(
            $"ts.90k n={pos.Sequence} section={pos.Section} {pos.Boundary} v={pos.Input.VideoPts} a={pos.Input.AudioPts} vd={pos.Input.VideoDts} ad={pos.Input.AudioDts} pcr={pos.Input.Pcr} shift={pos.Shift} t={pos.Start} key={pos.RandomAccess.Count} cache={size}/{seconds:F3}"));
    }

    // An on-demand input advertises its complete index immediately. Media
    // remains fetched on request. Only the current bounded working set is kept.
    sealed class FiniteWindow(Relay owner, PlainPlaylist playlist)
    {
        readonly string prefix="/"+owner.token+"/movie/";
        internal string Address=>owner.origin+prefix+"index.m3u8";
        internal bool Owns(string path)=>path.StartsWith(prefix,StringComparison.Ordinal);
        readonly TsTimeline clock=new();
        readonly SemaphoreSlim barrier=new(1,1);
        readonly Dictionary<int,byte[]> cache=[];
        readonly Queue<int> order=[];
        int bytes;
        readonly int capacity=owner.web.HistoryMiB*1024*1024;

        byte[] Index()
        {
            var text=new StringBuilder("#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-PLAYLIST-TYPE:VOD\n")
                .Append("#EXT-X-TARGETDURATION:").Append(playlist.Target).Append('\n')
                .Append("#EXT-X-MEDIA-SEQUENCE:").Append(playlist.Parts[0].Sequence).Append('\n');
            for(int i=0;i<playlist.Parts.Count;i++)
            {
                var part=playlist.Parts[i];
                text.Append("#EXTINF:").Append(part.Seconds.ToString("0.######",CultureInfo.InvariantCulture))
                    .Append(",\n").Append(owner.origin).Append(prefix).Append(i).Append(".ts\n");
            }
            return Encoding.ASCII.GetBytes(text.Append("#EXT-X-ENDLIST\n").ToString());
        }

        internal async Task Send(NetworkStream stream,string route,string range,bool head,CancellationToken ct)
        {
            if(route==prefix+"index.m3u8")
            {
                await SendBytes(stream,Index(),"application/vnd.apple.mpegurl","",head,ct).ConfigureAwait(false);
                return;
            }
            if(!route.EndsWith(".ts",StringComparison.Ordinal)||route.Length<=prefix.Length+3||
               !int.TryParse(route.AsSpan(prefix.Length,route.Length-prefix.Length-3),NumberStyles.None,CultureInfo.InvariantCulture,out int index)||
               index>=playlist.Parts.Count){await WriteError(stream,"404 Not Found",ct).ConfigureAwait(false);return;}
            var part=playlist.Parts[index];
            byte[] data;
            await barrier.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if(!cache.TryGetValue(index,out data!))
                {
                    using var res=await owner.OpenProvider(part.Address,"",ct).ConfigureAwait(false);
                    var input=await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    data=await Network.Limit(input,LiveWindow.MaxPart,ct).ConfigureAwait(false);
                    var pos=clock.Publish(data,part.Sequence,part.Section,
                        Math.Max(1L,(long)Math.Round(part.Seconds*TsTimeline.Scale)),start:part.Start);
                    Interlocked.Add(ref owner.Transport.Received,data.Length);
                    while(order.Count>0&&(order.Count>=128||bytes+data.Length>capacity))
                    {
                        int old=order.Dequeue();
                        bytes-=cache[old].Length;cache.Remove(old);
                    }
                    if(data.Length<=capacity){order.Enqueue(index);cache[index]=data;bytes+=data.Length;}
                    owner.Indexed(pos,bytes,0);
                }
            }
            finally{barrier.Release();}
            owner.Transport.Trace.Add($"vod.send n={part.Sequence} t={part.Start}");
            await SendBytes(stream,data,"video/mp2t",range,head,ct).ConfigureAwait(false);
        }
    }
}
