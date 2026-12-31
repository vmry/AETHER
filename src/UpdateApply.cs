using System.Diagnostics;
using System.IO.Compression;
using Microsoft.Win32;

namespace AETHER;

// Both installations use the same signed ZIP. A temporary copy of this version
// runs outside the files being replaced, as the same user, without a service.
internal static partial class UpdateApply
{
    const string Prefix = ".aether-apply-";
    const string Receipt = "AETHER_UPDATE_RECEIPT";
    static readonly TimeSpan StartupLimit = TimeSpan.FromMinutes(2);
    static readonly string[] HostFiles = ["AETHER.exe", "AETHER.dll", "AETHER.Core.dll", "AETHER.Engine.dll"];
    static readonly string[] RequiredRuntime = [.. HostFiles, "AETHER.pri", "AETHER.ico", "App.xbf", "MainWindow.xbf",
        "Microsoft.WinUI.dll", "AETHER.runtimeconfig.json", "AETHER.deps.json", "LICENSE"];
    sealed class StartupUnconfirmed : Exception
    {
        public StartupUnconfirmed() { }
        public StartupUnconfirmed(string message) : base(message) { }
        public StartupUnconfirmed(string message, Exception innerException) : base(message, innerException) { }
    }
    static string Event(string id, string kind) => Preview.Instance + "update-" + id + "-" + kind;
    static StringComparer Paths => StringComparer.OrdinalIgnoreCase;
    static void Require(bool condition)
    {
        if (!condition) throw new Fault("mismatch");
    }

    static void RealDirectory(string path)
    {
        for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
            Require(dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) == 0);
    }

    static void NoLink(string path)
    {
        try { Require((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0); }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    static string Destination(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        var directory = Path.GetDirectoryName(path)!;
        NoLink(directory);
        Directory.CreateDirectory(directory);
        RealDirectory(directory);
        NoLink(path);
        return path;
    }

    static string Hash(string file)
    {
        NoLink(file);
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    internal static string ValidateName(string name)
    {
        // Only paths that the Windows x64 publisher emits. In particular, no
        // profile, uninstaller, links, ADS, duplicate aliases or DOS devices.
        Require(Regex.IsMatch(name, @"\A(?:(?:[a-z]{2,3}(?:-[a-zA-Z0-9]{2,8}){0,3}|licenses|NpuDetect|Microsoft\.UI\.Xaml/Assets|build|WinUILicenses(?:/[A-Za-z0-9_][A-Za-z0-9_+.-]{0,150}){0,3})/)?[A-Za-z0-9_][A-Za-z0-9_+.-]{0,150}\z"));
        foreach (var segment in name.Split('/'))
            Require(!segment.EndsWith('.') && !segment.StartsWith("unins", StringComparison.OrdinalIgnoreCase) &&
                !Regex.IsMatch(segment, @"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
        Require(name == "LICENSE" || name == "portable.flag" || Path.GetExtension(name).ToLowerInvariant() is
            ".dll" or ".exe" or ".json" or ".txt" or ".csv" or ".md" or ".xbf" or ".pri" or ".winmd" or ".ico" or
            ".mui" or ".html" or ".png" or ".sha256" or ".inventory" or ".signature");
        return name;
    }

    internal static string ArchivePrefix(string version) =>
#if SHARED_WINUI
        $"AETHER-{version}-framework-windows-x64/";
#else
        $"AETHER-{version}-windows-x64/";
#endif

    internal static Dictionary<string, string> Extract(Stream stream, string folder, string version, long size, string digest)
    {
        Require(stream.Position == 0 && size is > 0 and <= Release.Maximum && stream.Length == size &&
            CryptographicOperations.FixedTimeEquals(SHA256.HashData(stream), Convert.FromHexString(digest)));
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, true);
        Require(zip.Entries.Count is >= 6 and <= 2000);
        Require(BuildNumber.Parse(version).PublicChannel);
        string prefix = ArchivePrefix(version);
        string destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        var archive = new Dictionary<string, ZipArchiveEntry>(Paths);
        long total = 0;
        byte[] buffer = new byte[65536];
        foreach (var entry in zip.Entries)
        {
            Require(entry.FullName.StartsWith(prefix, StringComparison.Ordinal) && entry.Length is >= 0 and <= 268435456 &&
                (total += entry.Length) <= 1073741824 && (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) == 0 &&
                ((entry.ExternalAttributes >> 16) & 0xF000) is 0 or 0x8000);
            string name = ValidateName(entry.FullName[prefix.Length..]);
            Require(archive.TryAdd(name, entry));
        }
        // Check the whole directory and required files before writing a single byte.
        foreach (var file in RequiredRuntime) Require(archive.ContainsKey(file));
        foreach (var file in new[] { "aether.inventory", "aether.signature", "portable.flag", "SBOM.cdx.json" })
            Require(archive.ContainsKey(file));
        Require(!Directory.Exists(destination) || !Directory.EnumerateFileSystemEntries(destination).Any());
        var inventory = new Dictionary<string, string>(Paths);
        foreach (var (name, entry) in archive)
        {
            string path = Path.GetFullPath(Path.Combine(destination, name));
            if (!path.StartsWith(destination, StringComparison.OrdinalIgnoreCase)) throw new Fault("mismatch");
            Require(Paths.Equals(path, Path.GetFullPath(Destination(folder, name))));
            using var input = entry.Open();
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            int read;
            while ((read = input.Read(buffer)) != 0)
            {
                Require(output.Position + read <= entry.Length);
                hash.AppendData(buffer, 0, read);
                output.Write(buffer, 0, read);
            }
            Require(output.Position == entry.Length);
            output.Flush(true);
            inventory.Add(name, Convert.ToHexString(hash.GetHashAndReset()));
        }
#if PUBLIC_BETA && SEALED_PREVIEW
        // Verify the *next* package using its own inventory key. The only trust
        // for the next key comes from the signed manifest binding the entire ZIP.
        Preview.VerifyStaged(destination, version);
#else
        Preview.VerifyInventory(destination, false);
#endif
        return inventory;
    }

    // Only the installed AETHER process can create this request. No executable
    // or target directory is accepted on the command line.
    internal static Task LaunchAsync(string zipPath, byte[] envelope, CancellationToken token) => Task.Run(() =>
    {
        Preview.RequireUpdateChannel();
        var root = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        RealDirectory(root);
        Require(Paths.Equals(Environment.ProcessPath, Path.Combine(root, "AETHER.exe")));
        Require(Outstanding(root) == null);
        Require(envelope.Length is > 0 and <= 65536 && Network.Local(zipPath));
        envelope = envelope.ToArray();
        var release = Verify(envelope);
        var binding = Convert.ToHexString(SHA256.HashData(envelope));
        string id = Guid.NewGuid().ToString("N");
        string work = Path.Combine(root, Prefix + id);
        Require(!Directory.Exists(work));
        Directory.CreateDirectory(work);
        RealDirectory(work);
        bool handedOff = false;
        try
        {
            token.ThrowIfCancellationRequested();
            using (var input = File.OpenRead(zipPath))
            {
                Require(input.Length == release.Size && CryptographicOperations.FixedTimeEquals(SHA256.HashData(input), Convert.FromHexString(release.Digest)));
                input.Position = 0;
                using var copy = new FileStream(Path.Combine(work, "update.zip"), FileMode.CreateNew, FileAccess.Write);
                input.CopyTo(copy);
            }
            File.WriteAllBytes(Path.Combine(work, "envelope.json"), envelope);
            // Never copy an unrelated DLL dropped beside the installation.
            foreach (var (name, hash) in Runtime(root))
            {
                token.ThrowIfCancellationRequested();
                string path = Path.Combine(root, name);
                NoLink(path);
                if (name.Contains('/', StringComparison.Ordinal))
                {
                    RealDirectory(Path.GetDirectoryName(path)!);
                    Require(Paths.Equals(Hash(path), hash));
                    continue;
                }
                string target = Path.Combine(work, name);
                Require(Paths.Equals(Duplicate(path, target), hash));
            }
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, Event(id, "ready"), out bool created);
            Require(created);
            using var proceed = new EventWaitHandle(false, EventResetMode.ManualReset, Event(id, "commit"), out created);
            Require(created);
            using var helper = Process.Start(new ProcessStartInfo(Path.Combine(work, "AETHER.exe"))
            {
                WorkingDirectory = work,
                UseShellExecute = false,
                ArgumentList = { "--aether-apply", Environment.ProcessId.ToString(CultureInfo.InvariantCulture), binding }
            }) ?? throw new Fault("failed");
            var clock = Stopwatch.StartNew();
            while (!ready.WaitOne(100))
            {
                token.ThrowIfCancellationRequested();
                if (helper.HasExited || clock.Elapsed > TimeSpan.FromMinutes(3)) throw new Fault("failed");
            }
            token.ThrowIfCancellationRequested();
            handedOff = proceed.Set();
            Require(handedOff);
        }
        finally { if (!handedOff) MarkDone(work); }
    }, token);

    static Dictionary<string, string> Runtime(string root)
    {
        var result = new Dictionary<string, string>(Paths);
        var file = Path.Combine(root, "SBOM.cdx.json");
        NoLink(file);
        Require(new FileInfo(file).Length <= 4194304);
        using var inventory = JsonDocument.Parse(File.ReadAllBytes(file));
        foreach (var item in inventory.RootElement.GetProperty("components").EnumerateArray())
        {
            string type = item.GetProperty("type").GetString()!;
            string raw = item.GetProperty("name").GetString()!;
            if (type != "file")
            {
                Require(!raw.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
                continue;
            }
            string name = ValidateName(raw);
            var fingerprint = item.GetProperty("hashes")[0];
            Require(fingerprint.GetProperty("alg").GetString() == "SHA-256");
            result.Add(name, fingerprint.GetProperty("content").GetString()!);
        }
        foreach (var name in RequiredRuntime) Require(result.ContainsKey(name));
        return result;
    }

    internal static bool IsHelper(string[] args) => args is ["--aether-apply" or Recovery, ..];
#if !PUBLIC_BETA || SHARED_WINUI || !SEALED_PREVIEW
    // Fail closed before consulting paths, the registry or update receipts.
    internal static Task<int> RunHelper(string[] args) => Task.FromResult(1);
#else
    internal static Task<int> RunHelper(string[] args) => Task.Run(() =>
    {
        try
        {
            var stage = new DirectoryInfo(AppContext.BaseDirectory);
            string root = stage.Parent!.FullName;
            RealDirectory(stage.FullName);
            Require(stage.Name.StartsWith(Prefix, StringComparison.Ordinal) && Guid.TryParseExact(stage.Name[Prefix.Length..], "N", out _));
            using var lease = new Mutex(false, UpdateLock, out bool exclusive);
            if (!exclusive) return 6;
            if (args is [Recovery]) return Recover(stage.FullName);
            if (args is not ["--aether-apply", var pid, { Length: 64 } binding] || !int.TryParse(pid, out int parentId)) return 1;
            Require(Outstanding(root) == null);
            var id = stage.Name[Prefix.Length..];
            using var parent = Process.GetProcessById(parentId);
            // Hold the original Windows process object through exit. Looking it
            // up by PID after the handshake may be too late or see a reused ID.
            _ = parent.SafeHandle;
            Require(Paths.Equals(parent.MainModule?.FileName, Path.Combine(root, "AETHER.exe")));
            foreach (var file in HostFiles)
                Require(Hash(Path.Combine(root, file)) == Hash(Path.Combine(stage.FullName, file)));
            using var ready = EventWaitHandle.OpenExisting(Event(id, "ready"));
            using var proceed = EventWaitHandle.OpenExisting(Event(id, "commit"));
            string metadata = Path.Combine(stage.FullName, "envelope.json");
            NoLink(metadata);
            Require(new FileInfo(metadata).Length is > 0 and <= 65536);
            var envelope = File.ReadAllBytes(metadata);
            // A second signed envelope is not necessarily the grant and
            // release that the parent just authorized against the live feed.
            Require(CryptographicOperations.FixedTimeEquals(SHA256.HashData(envelope), Convert.FromHexString(binding)));
            var release = Verify(envelope);
            Dictionary<string, string> files;
            string next = Path.Combine(stage.FullName, "next");
            using (var input = File.OpenRead(Path.Combine(stage.FullName, "update.zip")))
                files = Extract(input, next, release.Version, release.Size, release.Digest);
            var runtime = Runtime(next);
            Require(files.Keys.All(name => name is "SBOM.cdx.json" or "portable.flag" or "aether.signature" or "aether.inventory" || runtime.ContainsKey(name)));
            foreach (var (name, hash) in runtime)
                Require(files.TryGetValue(name, out string? included) && Paths.Equals(hash, included));
            Require(FileVersionInfo.GetVersionInfo(Path.Combine(next, "AETHER.dll")).ProductVersion?.Split('+')[0] == release.Version);
            ready.Set();
            if (!proceed.WaitOne(30000) || !parent.WaitForExit(300000)) return 2;
            if (parent.ExitCode != 0) return 3;
            Verify(envelope);
            bool portable = File.Exists(Path.Combine(root, "portable.flag"));
            string profile = portable ? Path.Combine(root, "Profile") : Preview.InstalledRoot;
            bool upgraded;
            try
            {
                upgraded = Replace(root, stage.FullName, files, portable, profile, () => StartAndConfirm(root, id),
                    Runtime(root), release.Version, WriteRescue);
                if (upgraded && !portable)
                {
                    try { Register(root, release.Version); }
                    catch (Exception ex) when (Fault.Recoverable(ex)) { /* Registration is informational once startup succeeded. */ }
                }
            }
            catch (StartupUnconfirmed)
            {
                // The exact child may still hold the database or binaries.
                // Keep both snapshots. Never write back into a live profile.
                return 4;
            }
            catch (Exception ex) when (Fault.Recoverable(ex))
            {
                // Incomplete rollback must retain the previous bytes for repair.
                if (Transaction.Pending(stage.FullName) && !IsComplete(stage.FullName)) return 4;
                upgraded = false;
            }
            MarkDone(stage.FullName);
            if (!upgraded)
            {
                if (Transaction.Pending(stage.FullName) && !IsComplete(stage.FullName)) return 4;
                Process.Start(StartInfo(root))?.Dispose();
            }
            return upgraded ? 0 : 5;
        }
        catch (Exception ex) when (Fault.Recoverable(ex) || ex is WaitHandleCannotBeOpenedException) { return 1; }
    });

#endif
    static ProcessStartInfo StartInfo(string root) => new(Path.Combine(root, "AETHER.exe")) { WorkingDirectory = root, UseShellExecute = false };
    static bool StartAndConfirm(string root, string id)
    {
        using var ack = new EventWaitHandle(false, EventResetMode.ManualReset, Event(id, "loaded"), out bool created);
        Require(created);
        using var gate = new Mutex(false, Event(id, "startup"), out created);
        Require(created);
        var start = StartInfo(root);
        start.Environment[Receipt] = id;
        using var child = Process.Start(start) ?? throw new Fault("failed");
        try
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < StartupLimit)
            {
                if (ack.WaitOne(200)) return true;
                if (child.HasExited) return ack.WaitOne(0);
            }
            // The new UI takes this gate before starting playback or the
            // recorder. A late successful startup and timeout cannot race.
            try { if (!gate.WaitOne(5000)) throw new StartupUnconfirmed(); }
            catch (AbandonedMutexException) { }
            try
            {
                if (ack.WaitOne(0)) return true;
                if (!child.HasExited)
                {
                    // This is only the unacknowledged child we just launched.
                    // Never enumerate processes or terminate a process tree.
                    try { child.Kill(); }
                    catch (Exception ex) when (Fault.Recoverable(ex) && child.HasExited) { }
                }
                if (!child.WaitForExit(10000)) throw new StartupUnconfirmed();
                return false;
            }
            finally { gate.ReleaseMutex(); }
        }
        catch (Exception e) when (Fault.Recoverable(e)) { throw new StartupUnconfirmed(); }
    }

    internal static bool Acknowledge()
    {
        string? id = Environment.GetEnvironmentVariable(Receipt);
        if (!Guid.TryParseExact(id, "N", out _)) return false;
        Environment.SetEnvironmentVariable(Receipt, null);
        var current = firstStart;
        if (current == null || current.Id != id) return false;
        try
        {
            using var ack = EventWaitHandle.OpenExisting(Event(id, "loaded"));
            using var gate = Mutex.OpenExisting(Event(id, "startup"));
            try { Require(gate.WaitOne(15000)); }
            catch (AbandonedMutexException) { }
            try
            {
                current.Commit();
                firstStart = null;
                ack.Set();
                return true;
            }
            finally { gate.ReleaseMutex(); }
        }
        catch (Exception e) when (Fault.Recoverable(e) || e is WaitHandleCannotBeOpenedException)
        {
            // Do not let a provisional process schedule recordings or modify
            // the library if the watchdog disappeared before the handshake.
            throw new Fault("failed", e);
        }
    }

    static void Register(string root, string version)
    {
        const string key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{FC0E7A71-AE55-4A15-AC3E-A557096ED9C7}_is1";
        using var entry = Registry.CurrentUser.OpenSubKey(key, true);
        if (entry?.GetValue("InstallLocation") is string location && Paths.Equals(Path.TrimEndingDirectorySeparator(location), root))
            entry.SetValue("DisplayVersion", version);
    }

    internal static bool Replace(string root, string work, Dictionary<string, string> files, bool portable, string profile,
        Func<bool> launch, Dictionary<string, string> runtime, string version, Action<string, string> rescue)
    {
        Mutex guard = new(true, DesktopLock, out bool first);
        if (!first) { guard.Dispose(); throw new Fault("instance"); }
        bool ownsMutex = true;
        Transaction? tx = null;
        try
        {
            // The runtime has to bind before the first journal or profile change.
            // Rollback itself must not depend on a working WinUI installation.
            Require(FrameworkRuntime.Available());
            foreach (var name in HostFiles) Require(files.ContainsKey(name) && runtime.ContainsKey(name));
            tx = Transaction.Prepare(root, work, profile, portable, files, runtime, version, rescue);
            tx.Install();
            guard.ReleaseMutex();
            guard.Dispose();
            ownsMutex = false;
            if (!launch()) throw new Fault("failed");
            if (!tx.Committed()) tx.Commit();
            tx.Finish();
            return true;
        }
        catch (Exception e) when (Fault.Recoverable(e))
        {
            if (tx == null)
            {
                if (Transaction.Pending(work)) throw;
                return false;
            }
            if (tx.Committed())
            {
                tx.Finish();
                return true;
            }
            if (!ownsMutex)
            {
                guard = new Mutex(false, DesktopLock);
                ownsMutex = Enter(guard);
                Require(ownsMutex);
            }
            tx.Restore();
            tx.Finish();
            return false;
        }
        finally
        {
            if (ownsMutex) guard.ReleaseMutex();
            guard.Dispose();
        }
    }

    // Only folders whose own completion receipt authenticates under the current
    // Windows account may be removed. Never follow junctions or symbolic links.
    static byte[] ReceiptBytes(string work) => Encoding.UTF8.GetBytes("AETHER update " + Path.TrimEndingDirectorySeparator(Path.GetFullPath(work)));
    static void MarkDone(string work)
    {
        try
        {
            RealDirectory(work);
            if (!IsComplete(work))
                SaveBytes(Path.Combine(work, ".complete"), ProtectedData.Protect(ReceiptBytes(work), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (Fault.Recoverable(ex)) { }
    }

    static bool IsComplete(string work)
    {
        string marker = Path.Combine(work, ".complete");
        NoLink(marker);
        return File.Exists(marker) && new FileInfo(marker).Length <= 16384 &&
            ProtectedData.Unprotect(File.ReadAllBytes(marker), null, DataProtectionScope.CurrentUser).AsSpan().SequenceEqual(ReceiptBytes(work));
    }

    internal static void Cleanup()
    {
        try
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            RealDirectory(root.FullName);
            foreach (var stage in root.EnumerateDirectories(Prefix + "*"))
            {
                try
                {
                    if (!Guid.TryParseExact(stage.Name[Prefix.Length..], "N", out _)) continue;
                    RealDirectory(stage.FullName);
                    string marker = Path.Combine(stage.FullName, ".complete");
                    if (!IsComplete(stage.FullName)) continue;
                    Purge(stage, marker, 0);
                }
                catch (Exception e) when (Fault.Recoverable(e)) { }
            }
        }
        catch (Exception ex) when (Fault.Recoverable(ex)) { }
    }

    static void Purge(DirectoryInfo folder, string marker, int depth)
    {
        // backup/WinUILicenses/<package>/<version>/tools and the equivalent
        // next/ tree are the deepest publisher paths admitted by ValidateName.
        Require(depth <= 5);
        foreach (var item in folder.EnumerateFileSystemInfos())
        {
            Require(!item.Attributes.HasFlag(FileAttributes.ReparsePoint));
            if (item is DirectoryInfo child) Purge(child, marker, depth + 1);
            else if (!Paths.Equals(item.FullName, marker)) item.Delete();
        }
        if (depth == 0) File.Delete(marker);
        folder.Delete();
    }
}
