namespace AETHER;

internal enum SourceType { Playlist, Direct, Xtream }
internal enum Kind { Live, Film, Series, Episode, Recording }
internal sealed record Source
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = "";
    public SourceType Type { get; init; }
    public string Address { get; init; } = "";
    public string User { get; init; } = "";
    public string Password { get; init; } = "";
    public string Headers { get; init; } = "";
    public string Guides { get; init; } = "";
    public bool ListingsEnabled { get; init; } = true;
#if AETHER_CORE
    // Kept with the encrypted source, never in the window preferences.
    public string GuideHints { get; init; } = "";
    public string SharedGuide { get; init; } = "";
    public int GuideHours { get; init; } = 24;
    public long GuideUpdated { get; init; }
#endif
    public int LiveFormat { get; init; }
    public string ArchiveZone { get; init; } = "";
    public bool AllowLan { get; init; }
    public int Interval { get; init; } = 24;
    public int Connections { get; init; } = 1;
    public bool Enabled { get; init; } = true;
    public int Offset { get; init; }
    public long Updated { get; init; }
    public override string ToString() => "Source(" + Id + ")";
    public string Api => Address.TrimEnd('/') + "/player_api.php?username=" + Uri.EscapeDataString(User) + "&password=" + Uri.EscapeDataString(Password);
    public string Base => Uri.EscapeDataString(User) + "/" + Uri.EscapeDataString(Password);
}
internal sealed record Media(string Url = "", string Art = "", string Replay = "", string Headers = "", string Backdrop = "")
{
    public override string ToString() => "Media(redacted)";
}
internal sealed record Info(string Description = "", string Year = "", string Genre = "", string Rating = "", string Runtime = "", int Season = 0, int Episode = 0, int Days = 0);
internal sealed record Item(string Id, string Source, Kind Kind, string Title, string Category = "", string Epg = "", int Number = 0,
    string Parent = "", Info? Details = null, Media? Media = null, string Favorites = "", bool Hidden = false,
    double Position = 0, double Length = 0, bool Watched = false, long Last = 0, long Added = 0)
{
    public bool Star => Favorites.Length > 0;
    public static string Key(string source, string id) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source + "\n" + id)));
    public Item Public() => this with { Media = null };
}
internal sealed record Show(string Source, string Channel, long Start, long End, string Name, string Body = "", string Genre = "")
{
    public double Progress(long t) => Math.Clamp((double)(t - Start) / Math.Max(1, End - Start), 0, 1);
    public string Times => Clock.Local(Start).ToString("t", CultureInfo.CurrentCulture) + " – " + Clock.Local(End).ToString("t", CultureInfo.CurrentCulture);
}
internal sealed record Job
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string ItemId { get; init; } = "";
    public string Source { get; init; } = "";
    public string Title { get; init; } = "";
    public long Start { get; init; }
    public long End { get; init; }
    public int Repeat { get; init; }
    public bool Reminder { get; init; }
    public string State { get; init; } = "queued";
    public string Path { get; init; } = "";
    public long Bytes { get; init; }
}
internal sealed record Settings
{
    [System.Text.Json.Serialization.JsonIgnore] public bool LiveInput { get; set; }
    public bool Setup { get; set; }
    public string Language { get; set; } = "system";
    public int Theme { get; set; } = 1;
    public int Motion { get; set; }
    public int Accent { get; set; }
    public bool Slim { get; set; }
    public bool SystemControls { get; set; }
    public bool Hardware { get; set; } = true;
    public int BufferMode { get; set; }
    public int Decoder { get; set; }
    public int Renderer { get; set; }
    public int Hdr { get; set; }
    public bool Exclusive { get; set; }
    public int Layout { get; set; }
    public int RowHeight { get; set; } = 48;
    public int HourWidth { get; set; } = 300;
    public bool Next { get; set; } = true;
    public bool History { get; set; } = true;
    public bool Artwork { get; set; } = true;
    public bool Passthrough { get; set; }
    public int Volume { get; set; } = 65;
    public int Cache { get; set; } = 128;
    public int Buffer { get; set; } = 3;
    public bool Proxy { get; set; }
    public int Timeout { get; set; } = 20;
    public int Attempts { get; set; } = 3;
    public int Before { get; set; } = 1;
    public int After { get; set; } = 3;
    public int Retention { get; set; } = 7;
#if AETHER_CORE
    // Session-local track choices. The UI owns any durable preference. Do
    // not serialize a media-specific numeric track into global settings.
    [System.Text.Json.Serialization.JsonIgnore] public string SubtitleId { get; set; } = "auto";
    [System.Text.Json.Serialization.JsonIgnore] public string SecondarySubtitleId { get; set; } = "no";
    public string Folder { get; set; } = File.Exists(Path.Combine(AppContext.BaseDirectory,"portable.flag"))
        ? Path.Combine(AppContext.BaseDirectory,"Profile","Recordings")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), Preview.Folder);
#else
    public string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "AETHER");
#endif
    public int SubSize { get; set; } = 42;
    public int SubPos { get; set; } = 98;
    public string SubColor { get; set; } = "#FFFFFF";
    public int AudioDelay { get; set; }
    public int SubDelay { get; set; }
    public string AudioDevice { get; set; } = "auto";
    // Legacy profiles may still include a repository. Never use a profile value for update requests.
    public string Repository { get; set; } = "";
    public int UpdateDays { get; set; }
    public string DeferredPackage { get; set; } = "";
    public string AttemptedPackage { get; set; } = "";
    public bool AutoUpdates { get; set; } = true;
    public bool BetaUpdates { get; set; } = BuildNumber.Current.Preview;
    public long Checked { get; set; }
    public Dictionary<string, string> Keys { get; set; } = new()
    { ["pause"] = "Space", ["fullscreen"] = "F", ["mute"] = "M", ["shot"] = "S", ["back"] = "Left", ["forward"] = "Right", ["previous"] = "PageUp", ["next"] = "PageDown", ["stop"] = "Escape" };
}
internal sealed class Fault : Exception
{
    // Errors caused by storage, input, network, Windows APIs or unavailable codecs.
    // Programming defects and resource exhaustion must reach the top-level handler.
    internal static bool Recoverable(Exception error) => error is Fault or IOException or InvalidDataException
        or UnauthorizedAccessException or OperationCanceledException or HttpRequestException or System.Net.Sockets.SocketException
        or System.Net.CookieException or System.Xml.XmlException or Microsoft.Data.Sqlite.SqliteException or JsonException
        or ArgumentException or FormatException or OverflowException or InvalidOperationException or NotSupportedException
        or System.Runtime.InteropServices.ExternalException or DllNotFoundException or EntryPointNotFoundException
        or BadImageFormatException or CryptographicException or TimeoutException or KeyNotFoundException
        or System.Security.SecurityException or System.Security.Authentication.AuthenticationException or RegexMatchTimeoutException;
    public Fault() : this("failed") { }
    public Fault(string key) : base(key) { }
    public Fault(string message, Exception innerException) : base(message, innerException) { }
}
internal static class Clock
{
    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public static DateTime Local(long t) => DateTimeOffset.FromUnixTimeSeconds(t).LocalDateTime;
    public static long Unix(DateTime time) => new DateTimeOffset(time).ToUnixTimeSeconds();
}
internal sealed record Stats(int Count, int Duplicates, int Invalid, int Shows, string Warning = "");
internal sealed record Query(string View = "all", string Text = "", string Category = "", string Favorite = "", string Parent = "", int Sort = 0, int Page = 0, int Limit = 100, string Provider = "", int Season = 0, string[]? Include = null, string[]? Exclude = null);
