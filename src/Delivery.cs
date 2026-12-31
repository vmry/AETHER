using System.Net;
using System.Net.Sockets;

namespace AETHER;

internal sealed class Delivery
{
    internal readonly TraceLog Trace = new();
    readonly Dictionary<string, CookieContainer> cookies = [];
    internal CookieContainer? Jar(Uri uri, bool add = false)
    {
        string origin = uri.GetLeftPart(UriPartial.Authority);
        lock (cookies)
        {
            if (cookies.TryGetValue(origin, out var jar)) return jar;
            if (!add || cookies.Count >= 16) return null;
            return cookies[origin] = new CookieContainer(16, 16, 4096);
        }
    }

    internal long Received;
    internal int Status;
    internal long Started = Environment.TickCount64;
    internal string? Error;

    internal string Protocol = "";
#if AETHER_CORE
    readonly Guid? diagnosticOperation=Diagnosis.CurrentOperation;
#endif
    internal void Response(HttpResponseMessage r, int hops)
    {
        Status = (int)r.StatusCode;
#if AETHER_CORE
        if(Status>=400||Diagnosis.Extended&&(Status>=300||hops>0))
            Diagnosis.Note(Status>=400?DiagnosticKind.HttpFailed:DiagnosticKind.Response,code:Status,attempt:hops,operation:diagnosticOperation);
#endif
        Trace.Add($"HTTP {Status} · hop {hops} · {r.RequestMessage!.RequestUri!.Scheme}");
        if (r.Headers.TryGetValues("Set-Cookie", out var values))
            foreach (string value in values)
                try { Jar(r.RequestMessage.RequestUri, true)?.SetCookies(r.RequestMessage.RequestUri, value); } catch (CookieException) { Trace.Add("cookie.invalid"); }
    }
    internal static string Classify(Exception e)
    {
        for (Exception? i = e; i != null; i = i.InnerException)
        {
            if (i is Fault f) return f.Message;
            if (i is SocketException so) return so.SocketErrorCode switch
            {
                SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => "dnsFail",
                SocketError.TimedOut => "timedOut",
                SocketError.ConnectionRefused => "refused",
                SocketError.ConnectionReset or SocketError.ConnectionAborted => "disconnected",
                _ => "networkError"
            };
            if (i is System.Security.Authentication.AuthenticationException) return "tlsFail";
            if (i is HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError }) return "dnsFail";
            if (i is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError }) return "tlsFail";
        }
        return e switch { OperationCanceledException => "timedOut", UriFormatException => "urlError", EndOfStreamException => "noData", _ => "networkError" };
    }
    internal static string StatusCode(int status) => status switch
    {
        401 => "unauthorized",
        403 => "forbidden",
        404 => "missingStream",
        408 => "timedOut",
        410 => "expiredLink",
        416 => "badRange",
        429 => "rateLimit",
        >= 500 => "serverFail",
        _ => "unavailable"
    };
    internal static bool Temporary(string problem) => problem is "timedOut" or "serverFail" or "networkError" or "disconnected" or "interrupted" or "serverEnd" or "refused";
}
