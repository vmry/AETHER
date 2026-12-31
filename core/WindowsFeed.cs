using System.Net;
using System.Net.Sockets;

namespace AETHER;

// All Windows-readable network inputs originate at the session's loopback
// listener. The original host, credentials and headers stay in this process.
internal sealed partial class Relay
{
    internal string InputKind { get; private set; } = "unknown";
    bool windowsInput;
    string? preparedRoute;
    HttpResponseMessage? prepared;
    static string KindOf(Uri uri, string? type = null)
    {
        if (type?.Contains("mpegurl", StringComparison.OrdinalIgnoreCase) == true) return "hls";
        if (type?.Contains("dash+xml", StringComparison.OrdinalIgnoreCase) == true) return "dash";
        if (string.Equals(type, "video/mp2t", StringComparison.OrdinalIgnoreCase)) return "ts";
        if (string.Equals(type, "video/mp4", StringComparison.OrdinalIgnoreCase)) return "mp4";
        var known=type?.ToLowerInvariant() switch
        {
            "video/x-matroska" or "audio/x-matroska"=>"mkv","video/webm" or "audio/webm"=>"webm",
            "audio/ogg" or "application/ogg"=>"ogg","video/x-flv"=>"flv","audio/mpeg"=>"mp3","audio/flac" or "audio/x-flac"=>"flac","audio/wav" or "audio/x-wav"=>"wav",
            "audio/aac" or "audio/aacp"=>"aac","video/x-msvideo"=>"avi","video/x-ms-wmv"=>"wmv",_=>null
        };
        if(known!=null)return known;
        return Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() switch
        {
            ".m3u8" or ".m3u" => "hls",
            ".mpd" => "dash",
            ".ts" or ".m2ts" or ".mts" => "ts",
            ".mp4" or ".mov" or ".m4v" or ".m4a" => "mp4",
            ".mka"=>"mkv",".oga"=>"ogg",".dts" or ".flv" or ".ogg" or ".mkv" or ".webm" or ".mp3" or ".flac" or ".wav" or ".avi" or ".wmv" or ".aac"
                => Path.GetExtension(uri.AbsolutePath).ToLowerInvariant()[1..],
            _ => "unknown"
        };
    }

    internal async Task PrepareAsync(CancellationToken ct)
    {
        if (preparedRoute != null) return;
        var chosen = await selected.Value.WaitAsync(ct).ConfigureAwait(false);
        var kind = KindOf(chosen);
        // Extensionless IPTV endpoints are classified from the actual response.
        // Retain that response for the first read instead of using a second
        // provider slot for a probe. No credentials enter the opaque route.
        if (kind == "unknown")
        {
            var response = await OpenProvider(chosen, "", ct).ConfigureAwait(false);
            kind = KindOf(response.RequestMessage!.RequestUri!, response.Content.Headers.ContentType?.MediaType);
            prepared = response;
        }
        InputKind = kind;
        preparedRoute = Register(chosen, extension: kind switch
        {
            "flv" or "ogg" or "mkv" or "webm" or "mp3" or "flac" or "wav" or "avi" or "wmv" or "aac"=>"."+kind,
            "hls" => ".m3u8", "dash" => ".mpd", "ts" => ".ts", "mp4" => ".mp4", _ => null
        });
    }

    internal async Task<string> WindowsAddressAsync(bool live, CancellationToken ct)
    {
        await PrepareAsync(ct).ConfigureAwait(false);
        windowsInput = true;
        if (InputKind == "unknown") throw new Fault("unsupported");
        if ((live || InputKind=="hls") && await LiveInputAsync(ct).ConfigureAwait(false) is string buffered) return buffered;
        return preparedRoute!;
    }

    Task<HttpResponseMessage> OpenProvider(Uri uri, string range, CancellationToken ct)
        => web.Send(uri, source.AllowLan, Network.Same(first, uri) ? headers : "", ct,
            range, delivery: Transport, secureParent: first.Scheme == "https");

    async Task<HttpResponseMessage> ProviderResponse(Uri url, string route, string range, CancellationToken ct)
    {
        if (url == first || origin + route == preparedRoute)
        {
            url = await selected.Value.WaitAsync(ct).ConfigureAwait(false);
            if (Interlocked.Exchange(ref prepared, null) is {} response)
            {
                if (range == "" || range == "bytes=0-") return response;
                response.Dispose();
            }
        }
        if (KindOf(url) is "hls" or "dash") range = "";
        return await OpenProvider(url, range, ct).ConfigureAwait(false);
    }

    static string MediaType(string type, Uri address, ReadOnlySpan<byte> prefix, bool beginning)
    {
        if (beginning && prefix.Length >= 188 && prefix[0] == 0x47 && (prefix.Length == 188 || prefix[188] == 0x47)) return "video/mp2t";
        if (beginning && prefix.Length >= 8 && prefix.Slice(4,4).SequenceEqual("ftyp"u8)) return "video/mp4";
        if (type.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) || type.StartsWith("video/", StringComparison.OrdinalIgnoreCase)) return type;
        return Path.GetExtension(address.AbsolutePath).ToLowerInvariant() switch
        {
            ".ts" or ".m2ts" or ".mts" => "video/mp2t",
            ".mp4" or ".m4v" or ".m4s" or ".cmfv" => "video/mp4",
            ".m4a" or ".cmfa" => "audio/mp4",
            ".aac" => "audio/aac", ".mp3" => "audio/mpeg", ".vtt" => "text/vtt",
            ".dts"=>"audio/vnd.dts",".flv"=>"video/x-flv",".ogg" or ".oga"=>"audio/ogg",".mkv" or ".mka"=>"video/x-matroska",".webm"=>"video/webm",".flac"=>"audio/flac",".wav"=>"audio/wav",
            ".avi"=>"video/x-msvideo",".wmv"=>"video/x-ms-wmv",
            _ => "application/octet-stream"
        };
    }
}
