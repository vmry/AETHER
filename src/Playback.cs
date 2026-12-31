using System.Net;
using System.Net.Sockets;
using System.Collections.Concurrent;

namespace AETHER;

internal sealed partial class Sessions(Network network, Settings settings)
{
    readonly Dictionary<string, List<object>> used = [];
    public int Used(string src) { lock (used) return used.GetValueOrDefault(src)?.Count ?? 0; }
    public async Task<Session> StartAsync(Source? provider, Media media, IntPtr window, bool headless = false, string? record = null, bool alternate = false, Settings? playback = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var slot = new object();
        if (provider != null)
        {
            lock (used)
            {
                if (!provider.Enabled) throw new Fault("unavailable");
                if (Used(provider.Id) >= provider.Connections) throw new Fault("limit");
                if (!used.TryGetValue(provider.Id, out var slots)) used[provider.Id] = slots = [];
                slots.Add(slot);
            }
        }
        void Release()
        {
            if (provider == null) return;
            lock (used) { var slots = used[provider.Id]; slots.Remove(slot); if (slots.Count == 0) used.Remove(provider.Id); }
        }
        int Position() { lock (used) return used.GetValueOrDefault(provider!.Id)?.IndexOf(slot) is >= 0 and int i ? i + 1 : int.MaxValue; }
        Relay? relay = null;
        EngineSession? sessionPlayer = null;
        try
        {
            string input = media.Url;
            if (provider != null)
            {
                var address = Network.Url(media.Url, provider.AllowLan, true);
                if (address.Scheme is "http" or "https")
                {
                    relay = new Relay(network, provider, media, alternate, provider.Type == SourceType.Xtream ? new AccountTicket(provider, Position) : null);
                    input = relay.Address;
                }
                else if (address.Scheme is "rtsp" or "rtmp" or "srt")
                {
                    if (provider.Type != SourceType.Direct || !provider.AllowLan || address.AbsoluteUri != Network.Url(provider.Address, true, true).AbsoluteUri) throw new Fault("blocked");
                    input = address.AbsoluteUri;
                }
                else input = address.Scheme + "://@" + address.Host + ":" + address.Port;
            }
            else if (!Network.Local(input) || !File.Exists(input)) throw new Fault("unavailable");
            var config = playback ?? settings;
            if (headless || record != null || provider != null && relay == null) throw new Fault("unsupported");
            if (relay != null)
            {
                await relay.PrepareAsync(ct).ConfigureAwait(false);
                input = await relay.WindowsAddressAsync(config.LiveInput,ct).ConfigureAwait(false);
            }
            var initial = new MediaWorker.Presentation(settings.SubSize, settings.SubPos, settings.SubColor,
                settings.SubDelay, settings.AudioDelay, headless ? null : config.AudioDevice);
            sessionPlayer = new EngineSession(window,cacheMb:config.Cache,bufferSec:config.Buffer,preferences:config,
                transport:provider==null?"file":"http",windows:true)
                { PathReason=relay?.InputKind??"file", InputRelay=relay };
            await sessionPlayer.ReadyAsync(ct).ConfigureAwait(false);
            await sessionPlayer.OpenAsync(input,ct,initial).ConfigureAwait(false);
            var session = new Session(sessionPlayer, relay, Release, provider, provider == null ? "File" : Network.Url(media.Url, provider.AllowLan, true).Scheme.ToUpperInvariant());
            sessionPlayer = null;
            relay = null;
            return session;
        }
        catch
        {
            try { relay?.Dispose(); if(sessionPlayer!=null)await sessionPlayer.DisposeAsync().ConfigureAwait(false); }
            finally { Release(); }
            throw;
        }
    }
}

internal sealed class Session(EngineSession sessionPlayer, Relay? relay, Action release, Source? owner, string transport = "") : IDisposable, IAsyncDisposable
{
    // Called on the stage dispatcher only, for the same unchanged source.
    // Keep the connection slot. Every HTTP item receives a fresh guarded relay.
    internal async Task<bool> ReplaceAsync(Network web, Source? source, Media media, CancellationToken ct, Settings? playback = null)
    {
        if (disposed != 0 || owner != source || sessionPlayer.End!=null || playback==null || !playback.LiveInput || transport=="File") return false;
        if (source == null) return false;
        if (!source.Enabled || relay == null) return false;
        var endpoint = Network.Url(media.Url, source.AllowLan, true);
        if (endpoint.Scheme is not ("http" or "https")) return false;
        Relay? fresh = new(web, source, media, ticket: relay.Ticket);
        try
        {
            // Close the previous upstream before making the first request for the next channel.
            // Retain only the authenticated slot and the isolated worker process.
            relay.Dispose();
            await fresh.PrepareAsync(ct).ConfigureAwait(true);
            var guarded = await fresh.WindowsAddressAsync(true,ct).ConfigureAwait(true);
            if (!await sessionPlayer.ReplaceAsync(guarded, ct, playback).ConfigureAwait(true) || Volatile.Read(ref disposed) != 0) return false;
            relay = fresh;
            sessionPlayer.InputRelay = relay;
            sessionPlayer.PathReason = relay.InputKind;
            fresh = null;
            transport = endpoint.Scheme.ToUpperInvariant();
            return true;
        }
        finally { fresh?.Dispose(); }
    }
    public ValueTask DisposeAsync() { Dispose(); return new(sessionPlayer.Shutdown); }
    public string Transport => transport;
    public EngineSession Player => sessionPlayer;
    public string? Error => relay?.Failure;
    public Delivery? Delivery => relay?.Transport;
    public bool CanAlternate => relay?.CanAlternate == true;
    int disposed;
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        relay?.Dispose();
        try { sessionPlayer.Dispose(); }
        finally { release(); }
    }
}
