namespace AETHER.Engine;

/// <summary>One MPEG transport timestamp domain (90 kHz). The PCR extension stays at 27 MHz.</summary>
public readonly record struct TsClocks(long? VideoPts,long? AudioPts,long? VideoDts,long? AudioDts,long? Pcr)
{
    internal long Anchor => VideoPts ?? AudioPts ?? throw new InvalidDataException("timestamp");
    public TsClocks Translate(long ticks)
    {
        long? Map(long? p)=>p is long v ? (v+ticks)&TsTimeline.Mask : null;
        return new(Map(VideoPts),Map(AudioPts),Map(VideoDts),Map(AudioDts),Map(Pcr));
    }
}

public readonly record struct TsKeyframe(int Packet,long LogicalTicks);
public enum TsBoundary { Initial,Continuous,Wrapped,Declared,Restart,Missing,FormatChange }
public sealed record TsSegment(long Sequence,long Section,long Start,long Duration,long Shift,
    TsBoundary Boundary,TsClocks Input,TsClocks Output,IReadOnlyList<TsKeyframe> RandomAccess);

/// <summary>One clock per stream. Use in delivery order for live. Supply the immutable EXTINF start
/// for on-demand data. Neither mode edits coded samples. A 33-bit wrap isn't an encoder reset.</summary>
public sealed class TsTimeline
{
    public const long Scale=90000;
    internal const long Mask=(1L<<33)-1;
    public static long Difference(long position,long reference)=>((position-reference+(1L<<32))&Mask)-(1L<<32);
    long? origin,section;
    long shift,logicalEnd,previousAnchor;
    int? firstVideo;
    readonly int[] continuities=new int[8192];

    // A PES timestamp describes the start of the first access unit, not the
    // end of the last one. Count intact ADTS frames, including headers split
    // at TS boundaries. Unknown framing is never assigned a guessed duration.
    sealed class AdtsRange
    {
        readonly byte[] header = new byte[7];
        int used, skip, remaining, rate, samples;
        long pts, dts;
        internal (long Pts, long Dts)? First, End;

        internal void Begin(ReadOnlySpan<byte> pes, int flags)
        {
            remaining = 0;
            int first = 9 + pes[8];
            int length = (pes[4] << 8) + pes[5] + 6 - first;
            if (first > pes.Length || length < 7) return;
            pts = Pts(pes[9..]);
            dts = (flags & 64) != 0 ? Pts(pes[14..]) : pts;
            used = skip = rate = samples = 0;
            remaining = length;
            Continue(pes[first..]);
        }

        internal void Continue(ReadOnlySpan<byte> data)
        {
            if (remaining <= 0) return;
            data = data[..Math.Min(remaining, data.Length)];
            remaining -= data.Length;
            while (!data.IsEmpty)
            {
                if (skip > 0)
                {
                    int n = Math.Min(data.Length, skip);
                    skip -= n;
                    data = data[n..];
                    continue;
                }
                int take = Math.Min(header.Length - used, data.Length);
                data[..take].CopyTo(header.AsSpan(used));
                data = data[take..];
                used += take;
                if (used < header.Length) break;
                used = 0;
                // MPEG-4 sampling-frequency indices, as in VideoSamplesAudio.
                ReadOnlySpan<int> rates = [96000,88200,64000,48000,44100,32000,24000,22050,16000,12000,11025,8000,7350];
                int index = (header[2] >> 2) & 15;
                int bytes = ((header[3] & 3) << 11) + (header[4] << 3) + (header[5] >> 5);
                int minimum = (header[1] & 1) == 1 ? 7 : 9;
                if (header[0] != 255 || (header[1] & 246) != 240 || index >= rates.Length ||
                    (rate != 0 && rate != rates[index]) || bytes <= minimum)
                {
                    remaining = 0;
                    return;
                }
                rate = rates[index];
                samples += 1024 * (1 + (header[6] & 3));
                skip = bytes - header.Length;
            }
            if (remaining != 0 || used != 0 || skip != 0 || samples == 0) return;
            // Round once over the whole PES. Rounding each AU would drift at 44.1 kHz.
            long ticks = (samples * Scale + rate / 2) / rate;
            First ??= (pts, dts);
            End = ((pts + ticks) & Mask, (dts + ticks) & Mask);
        }
    }

    readonly Dictionary<int, (long Pts, long Dts)> previousAudio = [];
    readonly Dictionary<int, AdtsRange> audio = [];

    long AudioPreroll(ReadOnlySpan<byte> data, bool rebase)
    {
        audio.Clear();
        for (int i = 0; i < data.Length; i += 188)
        {
            ReadOnlySpan<byte> packet = data.Slice(i, 188);
            if ((packet[3] & 16) == 0) continue;
            int pid = ((packet[1] & 31) << 8) + packet[2];
            if ((packet[1] & 64) == 0)
            {
                if (audio.TryGetValue(pid, out var part)) part.Continue(packet[Payload(packet)..]);
                continue;
            }
            int offset = Payload(packet);
            if (!Pes(packet, offset, out int flags) || packet[offset + 3] is < 0xc0 or > 0xdf) continue;
            if (!audio.TryGetValue(pid, out var range))
            {
                if (audio.Count >= 32) continue;
                audio[pid] = range = new();
            }
            range.Begin(packet[offset..], flags);
        }
        long extend = 0;
        foreach (var (pid, range) in audio)
        {
            if (range.First is not { } first) continue;
            if (!previousAudio.TryGetValue(pid, out var tail))
            {
                // A section may remap PIDs. Never guess which of several
                // language tracks an unrecognised PID should continue.
                if (!rebase || audio.Count != 1 || previousAudio.Count != 1) continue;
                tail = previousAudio.Values.First();
            }
            long overlap = Math.Max(Difference(tail.Pts, first.Pts + shift), Difference(tail.Dts, first.Dts + shift));
            // One tick can arise from converting independent sample clocks.
            // Ignore grossly inconsistent clock domains instead of introducing
            // an unbounded jump into every stream of a multiplex.
            if (overlap > 1 && overlap <= Scale / 2) extend = Math.Max(extend, overlap);
        }
        previousAudio.Clear();
        foreach (var (pid, range) in audio)
            if (range.End is { } end)
                previousAudio[pid] = ((end.Pts + shift + extend) & Mask, (end.Dts + shift + extend) & Mask);
        return extend;
    }

    public TsSegment Publish(Span<byte> data,long sequence,long sectionNumber,long duration,bool gap=false,long? start=null)
    {
        if(duration<=0||duration>Scale*60||sequence<0||sectionNumber<0||start is <0)
            throw new ArgumentOutOfRangeException(nameof(duration));
        var input=Inspect(data,out int? video);
        long logical=start??logicalEnd;
        long source=input.Anchor;
        long target=(origin??=source-logical)+logical;
        long residual=Difference(source+shift,target);
        var boundary=section is null ? TsBoundary.Initial : gap ? TsBoundary.Missing :
            firstVideo!=video ? TsBoundary.FormatChange : section!=sectionNumber ? TsBoundary.Declared :
            start==null&&Math.Abs(residual)>Scale/2 ? TsBoundary.Restart :
            previousAnchor-source>(1L<<32) ? TsBoundary.Wrapped : TsBoundary.Continuous;
        bool rebase=boundary is TsBoundary.Declared or TsBoundary.FormatChange or TsBoundary.Missing or TsBoundary.Restart;
        // Let normal inter-segment jitter through. VOD requests may arrive in any
        // order. Use the precomputed timeline, never a previous seek's offset.
        if(rebase||start.HasValue)shift=Difference(target,source);
        // On live input, leave room for every complete access unit of the
        // preceding segment. Apply the same translation to PCR, audio, video
        // and decode timestamps. The leading interval belongs to this part,
        // keeping all already published DVR positions immutable. Random VOD
        // fetches have no reliable predecessor and keep their EXTINF index.
        long lead = start.HasValue ? 0 : AudioPreroll(data, rebase);
        if (lead != 0)
        {
            shift = Difference(shift + lead, 0);
            duration = checked(duration + lead);
        }
        var keys=new List<TsKeyframe>();
        Span<byte> seen=stackalloc byte[1024];seen.Clear();
        for(int i=0;i<data.Length;i+=188)
        {
            Span<byte> p=data.Slice(i,188);
            int payload=Payload(p);
            int pid=((p[1]&31)<<8)+p[2];
            if(!start.HasValue&&pid!=8191)
            {
                // Correct CC at the first packet of each PID on epoch change,
                // leaving real loss visible to the decoder within each epoch.
                ref int state=ref continuities[pid];
                int cc=p[3]&15;
                if(state!=0)
                {
                    int prior=(state>>4)&15;
                    int extra=state&15;
                    if(rebase&&(seen[pid>>3]&(1<<(pid&7)))==0)extra=(prior+((p[3]>>4)&1)-cc)&15;
                    cc=(cc+extra)&15;
                    p[3]=(byte)((p[3]&240)|cc);
                    state=256|(cc<<4)|extra;
                }
                else state=256|(cc<<4);
                seen[pid>>3]|=(byte)(1<<(pid&7));
            }
            if(payload>=6&&shift!=0)
            {
                int pos=6;
                for(int flag=16;flag>=8;flag>>=1)
                {
                    if((p[5]&flag)==0)continue;
                    if(pos+6>payload)throw new InvalidDataException("clock");
                    PutPcr(p.Slice(pos,6),(Pcr(p[pos..])+shift)&Mask);
                    pos+=6;
                }
            }
            if(!Pes(p,payload,out int flags))continue;
            var pts=p.Slice(payload+9,5);
            long stamp=Pts(pts);
            if(pid==video&&payload>=6&&(p[5]&64)!=0&&keys.Count<4096)
                keys.Add(new(i/188,logical+lead+Difference(stamp,source)));
            if(shift==0)continue;
            PutPts(pts,(stamp+shift)&Mask);
            if((flags&64)!=0)
            {
                var dts=p.Slice(payload+14,5);
                PutPts(dts,(Pts(dts)+shift)&Mask);
            }
        }
        logicalEnd=checked(logical+duration);
        section=sectionNumber;previousAnchor=source;firstVideo=video;
        return new(sequence,sectionNumber,logical,duration,shift,boundary,input,input.Translate(shift),keys);
    }

    static int Payload(ReadOnlySpan<byte> p)
    {
        if(p[0]!=0x47||(p[1]&128)!=0||(p[3]&192)!=0||(p[3]&48)==0)throw new InvalidDataException("packet");
        int pos=(p[3]&32)!=0?5+p[4]:4;
        if(pos>188)throw new InvalidDataException("adaptation");
        return pos;
    }
    static bool Pes(ReadOnlySpan<byte> p,int start,out int flags)
    {
        flags=0;
        if((p[1]&64)==0||(p[3]&16)==0||start+4>188||
           !p.Slice(start,3).SequenceEqual("\0\0\u0001"u8)||p[start+3] is not (>=0xc0 and <=0xef or 0xbd or 0xfd))return false;
        if(start+9>188)throw new InvalidDataException("pes");
        if((p[start+6]&192)!=128||(p[start+7]&128)==0)return false;
        flags=p[start+7];
        int stamps=(flags&64)!=0?10:5;
        if(p[start+8]<stamps||start+9+stamps>188)throw new InvalidDataException("stamp");
        return true;
    }
    public static TsClocks Inspect(ReadOnlySpan<byte> data,out int? videoPid)
    {
        if(data.Length<188||data.Length%188!=0)throw new InvalidDataException("alignment");
        long? v=null,a=null,vd=null,ad=null,pcr=null,privatePts=null,privateDts=null;
        videoPid=null;
        for(int i=0;i<data.Length;i+=188)
        {
            var p=data.Slice(i,188);
            int pos=Payload(p);
            if(pos>=12&&(p[5]&16)!=0)pcr??=Pcr(p[6..]);
            if(!Pes(p,pos,out int flags))continue;
            int id=p[pos+3];
            long pts=Pts(p[(pos+9)..]);
            long? dts=(flags&64)!=0?Pts(p[(pos+14)..]):null;
            if(id is >=0xe0 and <=0xef && v is null)
            { v=pts;vd=dts;videoPid=((p[1]&31)<<8)+p[2]; }
            if(id is >=0xc0 and <=0xdf && a is null){a=pts;ad=dts;}
            if(id==0xbd && privatePts is null){privatePts=pts;privateDts=dts;}
            if(v!=null&&a!=null&&pcr!=null)break;
        }
        return new(v,a??privatePts,vd,a==null?privateDts:ad,pcr);
    }
    static long Pcr(ReadOnlySpan<byte> v)=>((long)v[0]<<25)|((long)v[1]<<17)|((long)v[2]<<9)|((long)v[3]<<1)|(uint)(v[4]>>7);
    static void PutPcr(Span<byte> v,long n)
    {
        v[0]=(byte)(n>>25);v[1]=(byte)(n>>17);v[2]=(byte)(n>>9);v[3]=(byte)(n>>1);
        v[4]=(byte)((v[4]&127)|((int)(n&1)<<7));
    }
    static long Pts(ReadOnlySpan<byte> v)
    {
        if((v[0]&v[2]&v[4]&1)==0)throw new InvalidDataException("marker");
        return ((long)(v[0]&14)<<29)+(v[1]<<22)+((v[2]>>1)<<15)+(v[3]<<7)+(v[4]>>1);
    }
    static void PutPts(Span<byte> v,long n)
    {
        v[0]=(byte)((v[0]&241)|((int)(n>>29)&14));
        v[1]=(byte)(n>>22);v[2]=(byte)(((n>>14)&254)+1);v[3]=(byte)(n>>7);v[4]=(byte)(((n<<1)&254)+1);
    }
}
