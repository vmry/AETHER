using AETHER;
using Microsoft.Data.Sqlite;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

internal static class UpdateChecks
{
    static void Check(bool success, string test)
    {
        if (!success) throw new InvalidOperationException("Update check failed: " + test);
    }
    static void Reject(Action action, string test)
    {
        try { action(); }
        catch (Fault) { return; }
        throw new InvalidOperationException("Unexpectedly accepted " + test);
    }

    // Run in a separate test directory without the matching signed bootstrap.
    // The test must never change system packages or the user's installation.
    internal static void MissingRuntime()
    {
        Check(!FrameworkRuntime.Available(), "framework dependency must be unavailable for this test");
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Library).TypeHandle);
        CheckTransaction(false, "runtime-unavailable");
        CheckTransaction(true, "runtime-unavailable");
    }

    internal static async Task RunAsync()
    {
        const string repo = "example/aether-fixture";
        const string binary = "AETHER-1.0.0-beta.2-windows-x64.zip";
        var running = BuildNumber.Parse("1.0.0-beta.1");
        var next = BuildNumber.Parse("1.0.0-beta.2");
        var item = UpdateFeed.Item(next, 64, new string('a',64));
        var shared = UpdateApply.ArchivePrefix(BuildNumber.Current.Label).EndsWith("-framework-windows-x64/", StringComparison.Ordinal);
        Check(BuildNumber.Current.PublicChannel && Preview.Folder == (shared ? "AETHER-Desktop-Framework" : "AETHER-Desktop"), "desktop release identity");
        Check(UpdateFeed.PolicyUrl == UpdateFeed.Base + "aether-trust/aether-policy.json", "trust policy");
#if PUBLIC_BETA && SEALED_PREVIEW && !SHARED_WINUI
        Check(UpdateFeed.Repo == "vmry/AETHER" && UpdateFeed.Index == "https://api.github.com/repos/vmry/AETHER/releases?per_page=30"
            && UpdateFeed.Base == "https://github.com/vmry/AETHER/releases/download/" && SignedRelease.Configured, "official channel");
        Preview.RequireUpdateChannel();
#else
        Reject(Preview.RequireUpdateChannel, "preview update channel");
        int requests = 0;
        Reject(() => UpdateFeed.Discover(null!,true,(_,_,_) => { requests++; return Task.FromResult(Array.Empty<byte>()); },
            default).GetAwaiter().GetResult(), "network discovery");
        Check(requests == 0 && await UpdateApply.RunHelper(["--aether-apply"]) == 1
            && await UpdateApply.RunHelper(["--aether-recover"]) == 1, "discovery and helper isolation");
#endif
        Check(next.CompareTo(running)>0 && BuildNumber.Parse("1.0.0-beta.10").CompareTo(next)>0 &&
            BuildNumber.Parse("1.0.0").CompareTo(next)>0, "monotonic versions");
        object Row(string label, bool preview, bool draft = false) => new
        {
            draft, prerelease = preview, tag_name = "v"+label, published_at = DateTimeOffset.UtcNow,
            assets = new[] { $"AETHER-{label}-windows-x64.zip", "aether-update.json" }.Select(name => new {
                name, state = "uploaded", browser_download_url = UpdateFeed.Base + "v" + label + "/" + name,
                size = item.Size, digest = "sha256:"+item.Digest
            })
        };
        var feed = JsonSerializer.SerializeToUtf8Bytes(new[] {
            Row("2.0.0-engine.54",true), Row("2.0.0-internal.1",true), Row("2.0.0-design.19",true), Row("2.0.0-beta.1",false),
            Row("2.0.0",true), Row("2.0.0",false,true), Row("2.0.0-rc.3",true), Row(next.Label,true)
        });
        Check(UpdateFeed.Select(feed,true,running).Release == item && UpdateFeed.Select(feed,false,running).Release == null &&
            UpdateFeed.Select(feed,true,next).Release == null, "beta, stable, draft and internal filter");

        Check(UpdateFeed.Select(JsonSerializer.SerializeToUtf8Bytes(new[] { Row(running.Label,true) }),true,next).Release == null,
            "a private beta.2 cannot downgrade to beta.1");
        var stable = BuildNumber.Parse("1.0.0");
        var stableFeed = JsonSerializer.SerializeToUtf8Bytes(new[] { Row(stable.Label, false) });
        Check(UpdateFeed.Select(stableFeed,false,next).Release?.Number == stable, "beta to approved stable");
        Reject(() => UpdateFeed.Select(stableFeed, true, running).Release!.Verify([1]), "changed package");

        // Fresh, process-local trust chain. No test pin may work on the production entry points.
        item = item with { Asset = $"https://github.com/{repo}/releases/download/v{next.Label}/{binary}" };
        using var root = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pin = Convert.ToBase64String(root.ExportSubjectPublicKeyInfo());
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var grant = JsonSerializer.SerializeToUtf8Bytes(new SignedRelease.Grant(repo,2,now-30,now+3600,signer.ExportSubjectPublicKeyInfo()));
        var authorization = root.SignData(SignedRelease.Frame("delegation",grant),HashAlgorithmName.SHA256);
        var policy = JsonSerializer.SerializeToUtf8Bytes(new SignedRelease.Policy(grant,authorization));
        var payload = new SignedRelease.Payload(repo,2,now-15,now+600,item.Label,item.Asset,item.Size,item.Digest,"");
        byte[] Sign(SignedRelease.Payload data)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(data);
            var signature = signer.SignData(SignedRelease.Frame("package/windows-x64",bytes),HashAlgorithmName.SHA256);
            return JsonSerializer.SerializeToUtf8Bytes(new SignedRelease.Envelope(grant,authorization,bytes,signature));
        }
        var envelope = Sign(payload);
        var signed = SignedRelease.Verify(repo,item,envelope,pin,now);
        Check(signed.Release == item,"signed metadata");
        var note = "Signed notes · Prüfvermerk";
        Check(SignedRelease.Verify(repo,item,Sign(payload with { Notes=note }),pin,now).Release.Notes == note, "authenticated notes");
        var mutated = JsonSerializer.Deserialize<SignedRelease.Envelope>(envelope)!;
        mutated.Signature[10] ^= 0x20;
        Reject(()=>SignedRelease.Verify(repo,item,JsonSerializer.SerializeToUtf8Bytes(mutated),pin,now),"altered signature");
        Reject(()=>SignedRelease.Verify(repo,item,Sign(payload with { Digest=new string('b',64) }),pin,now), "altered asset digest");
        Reject(()=>SignedRelease.Verify(repo,item,Sign(payload with { From=now+50 }),pin,now),"future validity");
        Reject(()=>SignedRelease.Package(envelope), "test release key");
        Reject(()=>SignedRelease.ReadPolicy(policy), "test policy key");
        Reject(()=>SignedRelease.Verify(repo,item,envelope,pin,now+601), "expired authorization");
        Reject(()=>SignedRelease.Verify(repo,item,Sign(payload with { Repository="example/project" }),pin,now), "foreign target");
        Reject(()=>SignedRelease.Verify(repo,item,Sign(payload with { Asset="https://example.invalid/a.zip" }),pin,now), "foreign URL");
        Reject(()=>SignedRelease.Verify(repo,item,Sign(payload with { Epoch=3 }),pin,now), "mismatched delegation");
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Library).TypeHandle);
        using var connection = new SqliteConnection("Data Source=update-checks;Mode=Memory;Cache=Shared;Pooling=False");
        await connection.OpenAsync();
        var db = Library.Temporary(connection);
        db.AdvanceEpoch(2);
        db.CheckRelease(item,true,2);
        Reject(()=>db.CheckRelease(item with { Digest=new string('b',64) },epoch:2), "version reuse");
        Reject(()=>db.CheckRelease(UpdateFeed.Item(running,64,item.Digest),epoch:2), "older version");
        db.AdvanceEpoch(3);
        Reject(()=>db.AdvanceEpoch(2), "epoch rollback");
        Reject(()=>db.CheckRelease(item,epoch:2), "revoked signer");
        Console.WriteLine("OK beta/stable selection, RC/internal/draft exclusions, beta.2 downgrade blocked, signed notes, expiry, tamper rejection and revocation");
#if PUBLIC_BETA && SEALED_PREVIEW && !SHARED_WINUI
        // The transfer primitive consumes an already authenticated offer. Use
        // ephemeral keys only in this test, never in the release root resource.
        await CheckTransfer(data => {
            var asset = item with { Size = data.Length, Digest = Convert.ToHexStringLower(SHA256.HashData(data)) };
            return SignedRelease.Verify(repo,asset,Sign(payload with { Size = asset.Size, Digest = asset.Digest }),pin,now);
        });
#endif
        CheckArchive(BuildNumber.Current.Label);
        foreach (bool portable in new[] { false, true })
        {
            foreach (var scenario in new[] { "confirm", "cancel", "failed-start", "locked-file", "pending-install" })
                CheckTransaction(portable, scenario);
        }
        // Opening an installed journal derives a real user-profile path. Reopen
        // only a portable journal. Both normal paths above use explicit fixtures.
        CheckTransaction(true, "interrupted");
    }

    static async Task CheckTransfer(Func<byte[],SignedRelease> authorize)
    {
        using var connection = new SqliteConnection("Data Source=update-transfer;Mode=Memory;Cache=Shared;Pooling=False");
        await connection.OpenAsync();
        var db = Library.Temporary(connection);
        var lab = Directory.CreateTempSubdirectory("aether-transfer-");
        try
        {
            var data = RandomNumberGenerator.GetBytes(196627);
            var proof = authorize(data);
            string file = Path.Combine(lab.FullName,"signed.zip");
            Reject(() => UpdateStore.ValidateTarget(Path.ChangeExtension(file,".exe")), "direct installer download");
            const int checkpoint = 73491;
            Task<HttpResponseMessage> Response(byte[] bytes, int from=0)
            {
                var response = new HttpResponseMessage(from==0 ? System.Net.HttpStatusCode.OK : System.Net.HttpStatusCode.PartialContent)
                    { Content = new ByteArrayContent(bytes) };
                if (from==0 && bytes.Length < data.Length) response.Content.Headers.ContentLength = data.Length;
                if (from!=0) response.Content.Headers.ContentRange = new(from, data.Length-1, data.Length);
                return Task.FromResult(response);
            }
            try
            {
                await UpdateStore.Download(file, proof, db, (_,_) => Response(new byte[data.Length]), default);
                throw new InvalidOperationException("Tampered package accepted");
            }
            catch (Fault error) when (error.Message=="mismatch") { }
            Check(!File.Exists(file) && db.PendingDownload()==null,"corrupted bytes discarded");
            try
            {
                await UpdateStore.Download(file, proof, db, (_,_) => Response(data[..checkpoint]), default);
                throw new InvalidOperationException("Truncated package accepted");
            }
            catch (EndOfStreamException) { }
            Check(!File.Exists(file) && db.PendingDownload()!=null,"incomplete transfer held");
            await UpdateStore.Download(file, proof, db, (offset,_) => {
                Check(offset==checkpoint,"resume offset");
                return Response(data[checkpoint..],checkpoint);
            },default);
            Check(db.PendingDownload()==null && File.ReadAllBytes(file).AsSpan().SequenceEqual(data),"verified transfer");
            var ignoredRange = Path.Combine(lab.FullName,"restart.zip");
            try
            {
                await UpdateStore.Download(ignoredRange,proof,db,(_,_) => Response(data[..checkpoint]), default);
                throw new InvalidOperationException("Truncated retry accepted");
            }
            catch (EndOfStreamException) { }
            await UpdateStore.Download(ignoredRange,proof,db,(offset,_) => {
                Check(offset==checkpoint,"restart offset");
                return Response(data);
            },default);
            Check(db.PendingDownload()==null && File.ReadAllBytes(ignoredRange).AsSpan().SequenceEqual(data),"ignored range restarted");
            Console.WriteLine("OK installer target refused, tampered payload discarded, interrupted 73491/196627 bytes resumed via HTTP 206, HTTP 200 fallback restarted and verified");
        }
        finally { lab.Delete(true); }
    }

    static readonly string[] Host = ["AETHER.exe","AETHER.dll","AETHER.Core.dll","AETHER.Engine.dll","AETHER.pri","AETHER.ico",
        "App.xbf","MainWindow.xbf","Microsoft.WinUI.dll","AETHER.runtimeconfig.json","AETHER.deps.json","LICENSE"];

    static void CheckArchive(string version)
    {
        string[] required = [..Host, "aether.inventory", "aether.signature", "portable.flag", "SBOM.cdx.json", "Microsoft.UI.Xaml/Assets/logo.png",
            "az-Latn-AZ/locale.dll.mui", "WinUILicenses/Microsoft.UI.Xaml/1.2.3/tools/LICENSE.txt"];
        foreach (string name in required) Check(UpdateApply.ValidateName(name) == name, "valid package paths");
        void Invalid(IEnumerable<string> names, string reason, bool staged = false, bool wrongHash = false, string? prefix = null)
        {
            using var bytes = new MemoryStream();
            using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, true))
                foreach (var name in names) archive.CreateEntry((prefix ?? UpdateApply.ArchivePrefix(version)) + name);
            var folder = Directory.CreateTempSubdirectory("aether-update-checks-");
            try
            {
                bytes.Position = 0;
                var hash = wrongHash ? new string('0',64) : Convert.ToHexString(SHA256.HashData(bytes.ToArray()));
                Reject(() => UpdateApply.Extract(bytes,folder.FullName,version,bytes.Length,hash), reason);
                Check(folder.EnumerateFileSystemInfos().Any() == staged, "staging order " + reason);
            }
            finally { folder.Delete(true); }
        }
        var bundled = $"AETHER-{version}-windows-x64/";
        var shared = $"AETHER-{version}-framework-windows-x64/";
        var own = UpdateApply.ArchivePrefix(version);
        Check(own == bundled || own == shared, "x64 archive layout");
        Invalid(required, "wrong Windows App Runtime edition", prefix:own == bundled ? shared : bundled);
        Invalid(required, "synthetic unsigned inventory", staged:true);
        Invalid(required, "wrong SHA256", wrongHash:true);
        Invalid(required.Except(["MainWindow.xbf"]), "incomplete WinUI package");
        Invalid(required.Except(["AETHER.Engine.dll"]), "missing engine");
        foreach (var name in new[] { "Profile/settings.json", "aether.dll", "engine/player.dll", "Studio/demo.mp4", "build/engine/test.txt", "NUL.dll" })
            Invalid(required.Append(name), name);
        Console.WriteLine("OK local archive digest, runtime edition, required files, early rejection before staging, unsigned inventory rejected");
    }

    static void CheckTransaction(bool portable, string scenario)
    {
        // Only disposable inert bytes are ever used as replacement files.
        // No child is launched. The confirmation callback models startup.
        var lab = Directory.CreateTempSubdirectory("aether-journal-");
        try
        {
            string root = lab.CreateSubdirectory("Application").FullName;
            string profile = Directory.CreateDirectory(Path.Combine(portable ? root : lab.FullName, "Profile")).FullName;
            string stage = Directory.CreateDirectory(Path.Combine(root,".aether-apply-"+Guid.NewGuid().ToString("N"))).FullName;
            string next = Directory.CreateDirectory(Path.Combine(stage,"next")).FullName;
            static string Digest(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
            static string Seed(string dir, string name, string text)
            {
                string path = Path.Combine(dir,name);
                File.WriteAllText(path,text);
                return Digest(path);
            }
            string library = Path.Combine(profile,"library.db");
            using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=library, Pooling=false }.ToString()))
            {
                db.Open();
                using var cmd = db.CreateCommand();
                cmd.CommandText = "CREATE TABLE sequence(n INTEGER); INSERT INTO sequence VALUES(22);";
                cmd.ExecuteNonQuery();
            }
            string originalDb = Digest(library);
            string prefs = Seed(profile,"window.json","{}");
            var before = Host.Append("obsolete.txt").ToDictionary(n=>n,n=>Seed(root,n,"before "+n));
            var after = Host.Append("added.txt").ToDictionary(n=>n,n=>Seed(next,n,"after "+n));
            static string Bom(Dictionary<string,string> files) => JsonSerializer.Serialize(new {
                components = files.Select(pair => new { type = "file", name = pair.Key,
                    hashes = new[] { new { alg = "SHA-256", content = pair.Value } } })
            });
            foreach (string name in before.Keys) File.Copy(Path.Combine(root,name),Path.Combine(stage,name));
            before["SBOM.cdx.json"] = Seed(root,"SBOM.cdx.json",Bom(before));
            after["SBOM.cdx.json"] = Seed(next,"SBOM.cdx.json",Bom(after));
            if (portable) Seed(root,"portable.flag",Preview.Folder);
            after["portable.flag"] = Seed(next,"portable.flag",Preview.Folder);
            static void Rescue(string _, string path) => File.WriteAllText(path, "inert recovery marker");
            bool called = false;
            bool Launch()
            {
                called = true;
                Check(Digest(Path.Combine(root,"AETHER.Engine.dll")) == after["AETHER.Engine.dll"], "engine replacement");
                File.WriteAllText(library,"modified");
                Seed(profile,"window.json","{\"new\":true}");
                Seed(profile,"library.db-wal","changed");
                if (scenario == "cancel") throw new OperationCanceledException();
                return scenario == "confirm";
            }
            if (scenario == "interrupted")
            {
                var tx = UpdateApply.Transaction.Prepare(root,stage,profile,true,after,before,BuildNumber.Current.Label,Rescue);
                tx.ValidateHelper();
                // Simulate process loss after a single replacement and damage to one journal copy.
                File.Move(Path.Combine(next,"AETHER.Engine.dll"),Path.Combine(root,"AETHER.Engine.dll"),true);
                File.WriteAllText(Path.Combine(stage,".transaction-a"),"incomplete");
                File.WriteAllText(library,"interrupted");
                var resumed = UpdateApply.Transaction.Open(stage);
                resumed.ValidateHelper();
                resumed.Restore();
                resumed.Restore();
                resumed.Finish();
            }
            else
            {
                if (scenario == "pending-install") Directory.CreateDirectory(Path.Combine(root,".aether-install-pending"));
                using var locked = scenario == "locked-file" ? File.OpenRead(Path.Combine(root,"MainWindow.xbf")) : null;
                bool ok = UpdateApply.Replace(root,stage,after,portable,profile,Launch,before,BuildNumber.Current.Label,Rescue);
                Check(ok == (scenario=="confirm") && called == (scenario is "confirm" or "failed-start" or "cancel"), scenario);
            }
            bool accepted = scenario == "confirm";
            foreach (var (name, value) in accepted ? after : before)
                if (name != "portable.flag") Check(Digest(Path.Combine(root,name)) == value, scenario + " " + name);
            Check(File.Exists(Path.Combine(root,"portable.flag")) == portable, "portable marker");
            Check(File.Exists(Path.Combine(root,"added.txt")) == accepted && File.Exists(Path.Combine(root,"obsolete.txt")) != accepted, "file set");
            if (!accepted) Check(Digest(library) == originalDb && Digest(Path.Combine(profile,"window.json")) == prefs &&
                !File.Exists(library+"-wal"), "profile rollback");
            Check(!UpdateApply.Transaction.Pending(stage) && !Directory.EnumerateDirectories(profile,".aether-rollback-*").Any(), "closed journal");
            Console.WriteLine($"OK {(portable ? "portable" : "installed-layout")} {scenario} / verified file set, profile and journal");
        }
        finally { lab.Delete(true); }
    }
}
