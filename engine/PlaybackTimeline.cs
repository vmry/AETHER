namespace AETHER.Engine;

public readonly record struct SubtitleSelection(int Primary,int Secondary);
public readonly record struct CaptionPair(Cue? Bottom,Cue? Top);
public readonly record struct PlaybackRange(double Start,double End)
{
    public double Resolve(double wanted)
    {
        if(!double.IsFinite(wanted)||!double.IsFinite(Start)||!double.IsFinite(End)||End<=Start)
            throw new ArgumentOutOfRangeException(nameof(wanted));
        return Math.Clamp(wanted,Start,Math.Max(Start,End-.08));
    }
}

// Created per session. Local packet times are seconds on the presentation
// timeline. Seeking and switching do not reuse cached cue payloads.
public sealed class PlaybackTimeline
{
    readonly List<CaptionStream> tracks=[];
    public IReadOnlyList<CaptionStream> Tracks=>tracks;
    public SubtitleSelection Selection {get;private set;}
    public int Insert(CaptionStream stream)
    {
        if(stream.Count==0||tracks.Count>=64)return 0;
        tracks.Add(stream);return tracks.Count;
    }
    public bool Select(SubtitleSelection next)
    {
        if(next.Primary<0||next.Secondary<0||next.Primary>tracks.Count||next.Secondary>tracks.Count||
            next.Secondary>0&&(next.Primary==0||next.Secondary==next.Primary))return false;
        Selection=next;return true;
    }
    public void Automatic()
    {
        var i=tracks.FindIndex(t=>t.Forced);
        if(i<0)i=tracks.FindIndex(t=>t.Preferred);
        Select(new(i+1,0));
    }
    public CaptionPair Resolve(double position,double delay)
    {
        Cue? At(int i)=>i==0?null:tracks[i-1].At(position-delay);
        return new(At(Selection.Primary),At(Selection.Secondary));
    }
}
