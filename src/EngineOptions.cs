namespace AETHER;

internal static class EngineOptions
{
    // A selected track needs a working output. An intentionally absent one does not.
    // The UI can keep its own clock in milliseconds, this policy uses seconds.
    internal static string? OutputProblem(EngineSession p, double elapsed, double quiet, int timeout)
    {
        double frame=p.Number("aether-frames",-1);
        if(p.Watch.Stalled(Environment.TickCount64,p.Number("time-pos"),frame+Math.Max(0,p.Number("aether-hidden",0)),
            p.Started&&p.End==null&&p.Get("pause")!="yes"&&p.Get("paused-for-cache")!="yes"&&frame>0&&p.Number("vid")>0,timeout))return "timedOut";
        if(p.End!=null || p.Get("pause")=="yes")return null;
        if(p.Get("paused-for-cache")=="yes")
            return quiet>Math.Clamp(timeout+24,36,210)?"timedOut":null;
        if(p.Loaded&&p.Number("current-tracks/video/dolby-vision-profile")==5&&
            (p.Get("current-vo")=="gpu"||p.Started&&p.Get("video-params/colormatrix")!="dolbyvision"))return "dvRenderer";
        if(p.Started&&elapsed>=4)
        {
            if(p.Number("aid")>0&&p.Get("current-ao").Length==0)return "audioFail";
            if(p.Number("vid")>0&&p.Get("vo-configured")!="yes")return "decodeFail";
        }
        return quiet>Math.Clamp(timeout+8,12,190)?"timedOut":null;
    }
    internal static string Problem(Session session, bool linear)
    {
        var p = session.Player;
        if (session.Error is { } problem) return problem;
        if (p.End == "eof") return p.Started ? (linear ? "serverEnd" : "done") : "noData";
        return p.NativeError switch
        {
            MediaWorker.Lost => "workerLost",
            -14 => "audioFail",
            -15 => "renderFail",
            -16 => "noData",
            -17 or -18 or -19 => "unsupported",
            -13 => p.Trace.Fault ?? "noData",
            _ => p.Trace.Fault ?? (p.Started ? "disconnected" : "timedOut")
        };
    }
    internal static string? Next(string problem, Settings config, bool mayAlternate, ref bool alternate)
    {
        if (mayAlternate && !alternate && problem is "noData" or "missingStream" or "unsupported" or "badRange" or "serverFail" or "expiredLink")
        { alternate = true; return "alternateFormat"; }
        return null;
    }
}
