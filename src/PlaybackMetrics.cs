namespace AETHER;

internal static class PlaybackMetrics
{
    // Restrict output to decoder-generated values. Never expose metadata/title, device
    // names, command lines or file properties. No paths or native log text in copies.
    static string Value(EngineSession p, string key)
    {
        string v = p.Get(key);
        return Regex.IsMatch(v, @"\A[\w.,+ -]{1,64}\z", RegexOptions.CultureInvariant) ? v : "—";
    }
    public static string DynamicRange(EngineSession p)
    {
        int profile = (int)p.Number("current-tracks/video/dolby-vision-profile");
        if (profile > 0) return $"DV P{profile}";
        string gamma = p.Get("video-params/gamma");
        return gamma switch
        {
            "hlg" => "HLG",
            "pq" when p.Number("video-params/scene-max-r") > 0 => $"PQ · {Ui.T("sceneData")}",
            "pq" when p.Number("video-params/max-cll") > 0 => "PQ · MaxCLL",
            "pq" => "PQ",
            "" => "—",
            _ => "SDR"
        };
    }
    internal static string Summary(Session session)
    {
        var p = session.Player; var net = session.Delivery;
        string V(string name) => Value(p, name);
        string Num(string name, double scale = 1, string fmt = "0.##") => p.Number(name, double.NaN) is double d && double.IsFinite(d) ? (d * scale).ToString(fmt, CultureInfo.CurrentCulture) : "—";
        string pix = V("video-params/hw-pixelformat"); if (pix == "—") pix = V("video-params/pixelformat");
        string fmt = pix switch { "nv12" or "yuv420p" => "8 bit 4:2:0", "p010" or "yuv420p10" => "10 bit 4:2:0", "yuv422p10" => "10 bit 4:2:2", "yuv444p12" => "12 bit 4:4:4", _ => pix };
        string wire = net == null ? session.Transport : $"{net.Protocol} · HTTP {net.Status} · Ø {(Interlocked.Read(ref net.Received) * .008 / Math.Max(1, Environment.TickCount64 - net.Started)):0.00} Mb/s";
        var audio = p.Get("current-ao").Length == 0 ? "Audio   —" : $"{V("audio-codec-name")}   {V("audio-params/channel-count")} → {V("audio-out-params/channel-count")} ch   {V("audio-out-params/samplerate")} Hz   {V("current-ao")}   {V("audio-out-params/format")}";
        var audioFormat = p.Get("audio-out-params/format");
        if (audioFormat.StartsWith("spdif-", StringComparison.OrdinalIgnoreCase)) audio += " · Bitstream";
        else if (p.Number("audio-out-params/channel-count") is > 0 and <= 2 && p.Number("audio-params/channel-count") > 2)
            audio += " · Downmix";
        string buffered = "—";
        try { using var doc = JsonDocument.Parse(p.Get("demuxer-cache-state")); if (doc.RootElement.TryGetProperty("fw-bytes", out var bytes) && bytes.TryGetInt64(out long size)) buffered = (size / 1048576d).ToString("0.0", CultureInfo.CurrentCulture); } catch (JsonException) { }
        return string.Join("\n",
            $"{V("video-format")}  {V("current-tracks/video/codec-profile")}   {V("width")} × {V("height")}   {Num("container-fps", 1, "0.###")} fps   {fmt}",
            $"{DynamicRange(p)}   {V("video-params/primaries")}  {V("video-params/gamma")}  →  {V("video-target-params/gamma")}   {Ui.T("tonePolicy")} · {V("tone-mapping")}",
            $"{Ui.T("targetInfo")}   {V("video-target-params/primaries")}  {V("video-target-params/gamma")}  {V("video-target-params/colormatrix")}",
            audio,
            $"{V("file-format")}   {wire}   Video {Num("video-bitrate", .000001)} Mb/s",
            $"Cache   {Num("demuxer-cache-duration")} s   {buffered} MiB   {Num("cache-buffering-state")} %",
            $"{V("hwdec-current")}   {V("current-vo")}   {V("current-gpu-context")}   A/V {Num("avsync", 1000)} ms   {Ui.T("framesDropped")} {V("decoder-frame-drop-count")} / {V("frame-drop-count")}   {Ui.T("framesLate")} {V("mistimed-frame-count")}");
    }
}
