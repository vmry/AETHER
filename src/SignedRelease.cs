using System.Text.Json.Serialization;
namespace AETHER;

// Only an independently reviewed build can change this root or the minimum delegation.
// No network or user profile setting is a trust anchor.
internal sealed class SignedRelease
{
    internal static readonly string RootSpki = ReadRoot();
    static string ReadRoot()
    {
        using var reader = new StreamReader(typeof(SignedRelease).Assembly.GetManifestResourceStream("AETHER.updateRoot")!);
        return reader.ReadToEnd().Trim();
    }
    internal const long MinimumEpoch = 1;
    internal static bool Configured => RootSpki.Length > 0;
    internal const int Limit = 65536;
    internal sealed record Envelope(byte[] Grant, byte[] Authorization, byte[] Payload, byte[] Signature);
    internal sealed record Policy(byte[] Grant, byte[] Authorization);
    internal sealed record Grant(string Repository, long Epoch, long From, long Until, byte[] Key);
    internal sealed record Payload(string Repository, long Epoch, long From, long Until, string Version,
                                   string Asset, long Size, string Digest, string Notes);
    internal Release Release { get; }
    internal long Epoch { get; }
    internal static void RequirePolicy(byte[] envelope, byte[] raw)
    {
        _ = ReadPolicy(raw);
        var policy = Parse<Policy>(raw);
        if (!Parse<Envelope>(envelope).Grant.AsSpan().SequenceEqual(policy.Grant)) throw new Fault("signatureFailed");
    }
    readonly long from, until;
    SignedRelease(Release release, Payload payload)
    {
        Release = release;
        Epoch = payload.Epoch;
        from = payload.From;
        until = payload.Until;
    }

    static readonly JsonSerializerOptions Strict = new()
    {
        MaxDepth = 4,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false
    };
    static T Parse<T>(byte[] data) where T : class => JsonSerializer.Deserialize<T>(data, Strict) ?? throw new Fault("signatureFailed");

    internal static byte[] Frame(string context, byte[] data) => [.. Encoding.ASCII.GetBytes("AETHER/" + context + "/v1\0"), .. data];

    static void Check(byte[] spki, string context, byte[] message, byte[] signature)
    {
        if (spki.Length != 91 || signature.Length != 64) throw new Fault("signatureFailed");
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(spki, out int used);
        if (used != spki.Length || key.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7" ||
            !key.VerifyData(Frame(context, message), signature, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) throw new Fault("signatureFailed");
    }

    internal static long ReadPolicy(byte[] raw)
    {
        if (raw.Length is 0 or > Limit) throw new Fault("signatureFailed");
        try
        {
            var policy = Parse<Policy>(raw);
            var root = Convert.FromBase64String(RootSpki);
            Check(root, "delegation", policy.Grant, policy.Authorization);
            var grant = Parse<Grant>(policy.Grant);
            if (grant.Repository != UpdateFeed.Repo || grant.Epoch < MinimumEpoch || grant.From < 0 ||
                grant.Until <= grant.From || grant.Until - grant.From > 366L * 86400 ||
                grant.Key is not { Length: 91 } || root.AsSpan().SequenceEqual(grant.Key))
                throw new Fault("signatureFailed");
            if (grant.From > Clock.Now || grant.Until <= Clock.Now) throw new Fault("updateExpired");
            return grant.Epoch;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException or ArgumentException)
        { throw new Fault("signatureFailed"); }
    }

    internal static SignedRelease Package(byte[] bytes)
    {
        if (bytes.Length is 0 or > Limit) throw new Fault("signatureFailed");
        try
        {
            var p = Parse<Payload>(Parse<Envelope>(bytes).Payload);
            var build = BuildNumber.Parse(p.Version);
            if (!build.PublicChannel) throw new Fault("olderRelease");
            var offered = UpdateFeed.Item(build, p.Size, p.Digest);
            return Verify(UpdateFeed.Repo, offered, bytes, RootSpki, Clock.Now);
        }
        catch (JsonException) { throw new Fault("signatureFailed"); }
    }

    internal static SignedRelease Verify(string repo, Release offered, byte[] bytes, string pin, long now)
    {
        if (bytes.Length is 0 or > Limit || pin.Length == 0) throw new Fault("signatureFailed");
        try
        {
            Release.ValidateRepository(repo);
            var e = Parse<Envelope>(bytes);
            var root = Convert.FromBase64String(pin);
            Check(root, "delegation", e.Grant, e.Authorization);
            var g = Parse<Grant>(e.Grant);
            if (g.From > now || g.Until <= now) throw new Fault("updateExpired");
            if (g.Repository != repo || g.Epoch < MinimumEpoch || g.From < 0 ||
                g.Until - g.From > 366L * 86400 || root.AsSpan().SequenceEqual(g.Key)) throw new Fault("signatureFailed");
            if (!offered.Number.PublicChannel) throw new Fault("olderRelease");
            Check(g.Key, "package/windows-x64", e.Payload, e.Signature);
            var m = Parse<Payload>(e.Payload);
            if (m.From > now || m.Until <= now) throw new Fault("updateExpired");
            if (m.Repository != repo || m.Epoch != g.Epoch || m.From < g.From ||
                m.Until > g.Until || m.Until - m.From > 181L * 86400 || m.Version != offered.Label ||
                m.Asset != offered.Asset || m.Size != offered.Size || m.Digest != offered.Digest || m.Notes is null or { Length: > 4096 } ||
                m.Asset != $"https://github.com/{repo}/releases/download/v{m.Version}/AETHER-{m.Version}-windows-x64.zip" ||
                m.Size is < 1 or > Release.Maximum || !Regex.IsMatch(m.Digest, @"\A[0-9a-f]{64}\z"))
                throw new Fault("signatureFailed");
            return new SignedRelease(offered with { Notes = m.Notes }, m);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException or ArgumentException)
        { throw new Fault("signatureFailed"); }
    }

    internal void Require(Release rel)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (rel != Release || now < from || now >= until) throw new Fault("signatureFailed");
    }
}
