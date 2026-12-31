using System.Net.Sockets;

namespace AETHER;

internal sealed partial class Relay
{
    static async Task WriteError(NetworkStream stream, string status, CancellationToken ct)
        => await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 "+status+"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), ct).ConfigureAwait(false);

    static async Task SendBytes(NetworkStream stream, byte[] bytes, string mime, string range, bool head, CancellationToken ct)
    {
        int begin = 0, end = bytes.Length-1;
        string status = "200 OK", tail = "";
        if (range != "")
        {
            var fields = range[6..].Split('-');
            if (fields.Length != 2 || !int.TryParse(fields[0], out begin) || begin < 0 || begin >= bytes.Length ||
                fields[1] != "" && (!int.TryParse(fields[1],out end) || end < begin))
            {
                await WriteError(stream,"416 Range Not Satisfiable",ct).ConfigureAwait(false);
                return;
            }
            end = Math.Min(end, bytes.Length-1);
            status = "206 Partial Content";
            tail = "Content-Range: bytes "+begin+"-"+end+"/"+bytes.Length+"\r\n";
        }
        var body = bytes.AsMemory(begin,end-begin+1);
        string info = "HTTP/1.1 "+status+"\r\nContent-Type: "+mime+"\r\nContent-Length: "+body.Length+
            "\r\nCache-Control: no-store\r\nAccept-Ranges: bytes\r\n"+tail+"Connection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(info),ct).ConfigureAwait(false);
        if (!head) await stream.WriteAsync(body,ct).ConfigureAwait(false);
    }

    async Task PumpTransport(LiveWindow window, Uri original, CancellationToken ct)
    {
        using var res = await ProviderResponse(original, preparedRoute![origin.Length..], "", ct).ConfigureAwait(false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var stream = await res.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        Transport.Trace.Add("ts.connected");
        var segments = new Segmenter(window,Transport.Trace);
        byte[] buffer = new byte[188*96];
        int carry = 0;
        while (true)
        {
            timeout.CancelAfter(20000);
            int read = await stream.ReadAsync(buffer.AsMemory(carry),timeout.Token).ConfigureAwait(false);
            if (read == 0)
            {
                if (carry != 0) throw new Fault("noData");
                segments.Finish();
                return;
            }
            int total = read + carry;
            int end = total - total%188;
            for (int i = 0; i < end; i+=188) segments.Add(buffer.AsSpan(i,188));
            carry = total-end;
            if (carry > 0) Buffer.BlockCopy(buffer,end,buffer,0,carry);
        }
    }

    // Split only at random-access video PES packets preceded by PAT and PMT.
    // Retiming and recording are handled once by the ring after packetization.
    sealed class Segmenter(LiveWindow window,TraceLog trace)
    {
        readonly MemoryStream data = new();
        int pat = -1, priorPid = -1, video = -1, mapPid = -1;
        long first = -1;
        bool reset, hasMap, initialPat, initialPmt;
        double previousDuration = 2;
        internal void Add(ReadOnlySpan<byte> p)
        {
            if (p[0] != 0x47 || (p[1]&128) != 0 || (p[3]&192) != 0) throw new Fault("unsupported");
            int pid = ((p[1]&31)<<8) + p[2];
            if ((p[1]&64) != 0 && (p[3]&16) != 0 && (pid == 0 || pid == mapPid))
            {
                int table = (p[3]&32) != 0 ? 5+p[4] : 4;
                if (table >= 188) throw new Fault("unsupported");
                table += 1+p[table];
                if (table+12 > 188) throw new Fault("unsupported");
                if (pid == 0 && p[table] == 0)
                {
                    // Find a program entry. A zero program number denotes
                    // network information, not a PMT.
                    int end = Math.Min(188,table+3+((p[table+1]&15)<<8)+p[table+2]-4);
                    for (int i=table+8;i+4<=end;i+=4)
                    {
                        if (p[i]==0 && p[i+1]==0) continue;
                        mapPid = ((p[i+2]&31)<<8)+p[i+3];
                        if(!initialPat){trace.Add("ts.pat");initialPat=true;}
                        pat = (int)data.Length - (priorPid == 17 ? 188 : 0);
                        hasMap = false;
                        break;
                    }
                }
                else if (pid == mapPid && p[table] == 2)
                {
                    if(!initialPmt){trace.Add("ts.pmt");initialPmt=true;}
                    hasMap=true;
                }
            }
            priorPid = pid;
            if ((p[1]&64) != 0 && (p[3]&48) == 48 && p[4] > 0 && (p[5]&64) != 0)
            {
                int offset = 5+p[4];
                if (offset+14 <= 188 && p.Slice(offset,3).SequenceEqual("\0\0\u0001"u8) &&
                    (p[offset+3]&240) == 224 && (p[offset+7]&128) != 0 && (video == -1 || video == pid))
                {
                    video = pid;
                    var v = p.Slice(offset+9,5);
                    long stamp = ((long)(v[0]&14)<<29) + (v[1]<<22) + ((v[2]>>1)<<15) + (v[3]<<7) + (v[4]>>1);
                    if (first < 0 && hasMap)
                    {
                        trace.Add("ts.keyframe");
                        first=stamp;
                        if(pat>0)
                        {
                            // Joining in the middle of a GOP must not release
                            // pictures that have no matching reference frame.
                            var raw=data.GetBuffer();
                            int remain=(int)data.Length-pat;
                            Buffer.BlockCopy(raw,pat,raw,0,remain);
                            data.SetLength(remain);data.Position=remain;
                        }
                        pat=-1;
                    }
                    else if (first >= 0 && pat > 0 && hasMap)
                    {
                        long diff=Engine.TsTimeline.Difference(stamp,first);
                        bool jump = diff <= 0 || diff > 90000*30 ||
                            diff > 90000*Math.Max(8,previousDuration*3);
                        if (!jump) previousDuration = diff/90000d;
                        var raw = data.GetBuffer();
                        window.Publish(raw.AsSpan(0,pat).ToArray(),previousDuration,reset,2);
                        int rest = (int)data.Length-pat;
                        Buffer.BlockCopy(raw,pat,raw,0,rest);
                        data.SetLength(rest); data.Position = rest;
                        first = stamp; pat = -1; reset = jump;
                    }
                }
            }
            if (data.Length+188 > LiveWindow.MaxPart) throw new Fault("unsupported");
            data.Write(p);
        }
        internal void Finish()
        {
            if (first < 0 || data.Length == 0) throw new Fault("unsupported");
            window.Publish(data.ToArray(),previousDuration,reset,2);
        }
    }
}
