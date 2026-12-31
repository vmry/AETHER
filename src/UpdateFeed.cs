namespace AETHER;

// The release trains accepted by the installer. Compare sequence numbers as integers.
internal readonly record struct BuildNumber(Version Core, int Train, int Sequence) : IComparable<BuildNumber>
{
    public static BuildNumber Current { get; } = Parse(typeof(BuildNumber).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
        .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion.Split('+')[0]);
    public bool Preview => Train != 3;
    internal bool PublicChannel => Train is 1 or 3;
    public string Label => Core + (Train == 3 ? "" :
        "-" + (Train == -1 ? "engine" : Train == 0 ? "internal" : Train == 1 ? "beta" : "rc") + "." + Sequence.ToString(CultureInfo.InvariantCulture));
    public int CompareTo(BuildNumber other)
    {
        int n = Core.CompareTo(other.Core);
        if (n != 0) return n;
        return Train == other.Train ? Sequence.CompareTo(other.Sequence) : Train.CompareTo(other.Train);
    }
    public static BuildNumber Parse(string value)
    {
        var match = Regex.Match(value, @"\A([0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5})(?:-(engine|internal|beta|rc)\.([1-9][0-9]{0,4}))?\z");
        if (!match.Success || !Version.TryParse(match.Groups[1].Value, out var core) ||
            Math.Max(core.Build, Math.Max(core.Major, core.Minor)) > 65535) throw new Fault("origin");
        int train = match.Groups[2].Value switch { "engine" => -1, "internal" => 0, "beta" => 1, "rc" => 2, _ => 3 };
        var version = new BuildNumber(core, train, train == 3 ? 0 : int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture));
        if (version.Sequence > 65535 || version.Label != value) throw new Fault("origin");
        return version;
    }
}

internal sealed record UpdateOffer(SignedRelease Proof, byte[] Envelope)
{
    internal Release Item => Proof.Release;
    internal string Location => Path.Combine(Preview.Packages, Item.Digest + ".zip");
}

internal static class UpdateFeed
{
    // All builds validate the same signed release metadata. Only sealed
    // distributions may perform discovery, download or installation.
    internal const string Repo = "vmry/AETHER";
    internal const string Index = "https://api.github.com/repos/" + Repo + "/releases?per_page=30";
    internal const string Base = "https://github.com/" + Repo + "/releases/download/";
    internal const string PolicyUrl = Base + "aether-trust/aether-policy.json";
    internal static Release Item(BuildNumber build, long size, string digest) =>
        new(build.Core, "", Base + "v" + build.Label + "/AETHER-" + build.Label + "-windows-x64.zip", digest, size)
        { Suffix = build.Label[build.Core.ToString().Length..] };

    static JsonElement Asset(JsonElement row, string name, string tag)
    {
        var list = row.GetProperty("assets").EnumerateArray().Where(a => a.GetProperty("name").GetString() == name).ToArray();
        if (list.Length != 1 || list[0].GetProperty("state").GetString() != "uploaded" ||
            list[0].GetProperty("browser_download_url").GetString() != Base + tag + "/" + name) throw new Fault("missingAsset");
        return list[0];
    }
    internal static (Release? Release, int Count) Select(byte[] data, bool beta, BuildNumber running)
    {
        if (data.Length > 4 * 1024 * 1024) throw new Fault("tooLarge");
        using var doc = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 24, AllowDuplicateProperties = false });
        var best = running;
        Release? selected = null;
        foreach (var row in doc.RootElement.EnumerateArray())
        {
            if (row.GetProperty("draft").GetBoolean() || !row.GetProperty("published_at").TryGetDateTimeOffset(out _)) continue;
            var tag = row.GetProperty("tag_name").GetString() ?? "";
            if (!tag.StartsWith('v')) continue;
            BuildNumber version;
            try { version = BuildNumber.Parse(tag[1..]); } catch (Fault) { continue; }
            if (!version.PublicChannel || !beta && version.Preview || version.Preview != row.GetProperty("prerelease").GetBoolean() ||
                version.CompareTo(best) <= 0) continue;
            var file = Asset(row, "AETHER-" + version.Label + "-windows-x64.zip", tag);
            _ = Asset(row, "aether-update.json", tag);
            var digest = file.GetProperty("digest").GetString() ?? "";
            if (!Regex.IsMatch(digest, @"\Asha256:[a-f0-9]{64}\z") ||
                !file.GetProperty("size").TryGetInt64(out long size) || size is < 1 or > Release.Maximum) throw new Fault("origin");
            selected = Item(version, size, digest[7..]);
            best = version;
        }
        return (selected, doc.RootElement.GetArrayLength());
    }

    internal static async Task<UpdateOffer?> Discover(Library db, bool beta,
        Func<string, int, CancellationToken, Task<byte[]>> fetch, CancellationToken token)
    {
        Preview.RequireUpdateChannel();
        Release? release = null;
        // A page full of previews must not hide an older stable release.
        for (int page = 1; page <= 10; page++)
        {
            var data = await fetch(page == 1 ? Index : Index + "&page=" + page.ToString(CultureInfo.InvariantCulture),
                4 * 1024 * 1024, token).ConfigureAwait(false);
            var parsed = Select(data, beta, release?.Number ?? BuildNumber.Current);
            release = parsed.Release ?? release;
            if (parsed.Count < 30) break;
            if (page == 10) throw new Fault("tooLarge");
        }
        var bytes = await fetch(PolicyUrl, SignedRelease.Limit, token).ConfigureAwait(false);
        var epoch = SignedRelease.ReadPolicy(bytes);
        db.AdvanceEpoch(epoch);
        if (release == null) return null;
        var raw = await fetch(Base + "v" + release.Label + "/aether-update.json", SignedRelease.Limit, token).ConfigureAwait(false);
        var proof = SignedRelease.Verify(Repo, release, raw, SignedRelease.RootSpki, Clock.Now);
        SignedRelease.RequirePolicy(raw, bytes);
        if (proof.Epoch != epoch) throw new Fault("signatureFailed");
        db.CheckRelease(proof.Release, epoch: proof.Epoch);
        return new(proof, raw);
    }
}

internal static partial class UpdateApply
{
    internal static (string Version, string Digest, long Size) Verify(byte[] envelope)
    {
        Preview.RequireUpdateChannel();
        var release = SignedRelease.Package(envelope).Release;
        if (!release.Number.PublicChannel || release.Number.CompareTo(BuildNumber.Current) <= 0) throw new Fault("olderRelease");
        return (release.Label, release.Digest, release.Size);
    }
}
