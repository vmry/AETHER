using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AETHER;

internal static partial class UpdateApply
{
    const string Executable = "AETHER.exe";
    const string Recovery = "--aether-recover";
    static string UpdateLock => Preview.Instance + "transaction-" + Environment.UserName;
    static string DesktopLock => Preview.Instance + Environment.UserName;
    static Transaction? firstStart;

    static bool Enter(Mutex mutex)
    {
        try { return mutex.WaitOne(10000); }
        catch (AbandonedMutexException) { return true; }
    }

    static Transaction? Outstanding(string root)
    {
        Transaction? tx = null;
        foreach (var dir in new DirectoryInfo(root).EnumerateDirectories(Prefix + "*"))
        {
            if (!Guid.TryParseExact(dir.Name[Prefix.Length..], "N", out _)) continue;
            RealDirectory(dir.FullName);
            if (!Transaction.Pending(dir.FullName) || IsComplete(dir.FullName)) continue;
            Require(tx == null);
            tx = Transaction.Open(dir.FullName);
        }
        return tx;
    }

    // Called with the desktop mutex held, before SQLite is opened. Only a
    // verified trial launched by our waiting helper may cross this barrier.
    internal static bool ReadyToStart()
    {
        Preview.VerifyInventory(AppContext.BaseDirectory, false);
        var root = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        Require(!Path.GetFileName(root).StartsWith(Prefix, StringComparison.OrdinalIgnoreCase));
        var tx = Outstanding(root);
        if (tx == null) return true;
        Preview.RequireUpdateChannel();
        string? receipt = Environment.GetEnvironmentVariable(Receipt);
        if (receipt == tx.Id && EventWaitHandle.TryOpenExisting(Event(tx.Id, "loaded"), out var ack))
        {
            ack.Dispose();
            Require(!tx.Committed());
            tx.ValidateNew();
            firstStart = tx;
            return true;
        }
        tx.ValidateHelper();
        using var recovery = Process.Start(new ProcessStartInfo(Path.Combine(tx.Stage, Executable))
        {
            WorkingDirectory = tx.Stage,
            UseShellExecute = false,
            ArgumentList = { Recovery }
        }) ?? throw new Fault("failed");
        return false;
    }

    static int Recover(string stage)
    {
        // The native launcher (or a full managed host) exits immediately
        // after delegating. Wait for its image and desktop lock to be released.
        using var guard = new Mutex(false, DesktopLock);
        if (!Enter(guard)) return 6;
        Transaction tx;
        try
        {
            tx = Transaction.Open(stage);
            Require(Paths.Equals(Outstanding(tx.Root)?.Stage, tx.Stage) && !Preview.InstallationPending(tx.Root));
            tx.ValidateHelper();
            if (tx.Committed())
            {
                tx.ValidateNew();
                if (!tx.Portable) Register(tx.Root, tx.Version);
            }
            else tx.Restore();
            tx.Finish();
            Require(IsComplete(tx.Stage));
        }
        finally { guard.ReleaseMutex(); }
        guard.Dispose();
        Process.Start(StartInfo(tx.Root))?.Dispose();
        return 0;
    }

    [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern bool PublishFile(string source, string destination, uint flags);

    // All publications are single-volume renames. Do not silently fall back
    // to copy/delete or truncate a previous known-good file in place.
    static void Publish(string source, string destination)
    {
        const uint replaceExisting = 1, writeThrough = 8;
        NoLink(source);
        NoLink(destination);
        if (!PublishFile(source, destination, replaceExisting | writeThrough))
            throw new IOException("update rename", new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()));
    }

    static void SaveBytes(string path, byte[] bytes)
    {
        string scratch = path + "." + Guid.NewGuid().ToString("N");
        using (var stream = new FileStream(scratch, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(true);
        }
        Publish(scratch, path);
    }

    static string Duplicate(string source, string destination)
    {
        NoLink(source);
        using var input = File.OpenRead(source);
        using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            input.CopyTo(output);
            output.Flush(true);
        }
        string result = Hash(destination);
        input.Position = 0;
        Require(Paths.Equals(result, Convert.ToHexString(SHA256.HashData(input))));
        return result;
    }

    // The intent is immutable. It is published twice before the first
    // replacement. Until Loaded publishes the receipt, recovery always
    // restores the complete old set, regardless of the last file moved.
    sealed record Plan(int Schema, bool Portable, string Version, string RescueHash,
        Dictionary<string, string> Before, Dictionary<string, string> After, Dictionary<string, string> Database);

    static readonly string[] DbFiles = ["library.db", "library.db-wal", "library.db-shm", "library.db-journal", "window.json"];
    static readonly string[] Copies = [".transaction-a", ".transaction-b"];
    const string Accepted = ".accepted";
    internal sealed class Transaction
    {
        internal readonly string Root, Stage, Id;
        readonly string profile, snapshot, backup;
        readonly Plan plan;
        string Launcher => Path.Combine(Stage, ".launcher");
        string Active => Path.Combine(Root, Executable);
        internal string Version => plan.Version;
        internal bool Portable => plan.Portable;

        Transaction(string stage, string profile, Plan plan)
        {
            var dir = new DirectoryInfo(stage);
            Stage = Path.TrimEndingDirectorySeparator(dir.FullName);
            RealDirectory(Stage);
            Root = dir.Parent!.FullName;
            Require(dir.Name.StartsWith(Prefix, StringComparison.Ordinal));
            Id = dir.Name[Prefix.Length..];
            Require(Guid.TryParseExact(Id, "N", out _));
            this.plan = plan;
            this.profile = profile;
            snapshot = Path.Combine(profile, ".aether-rollback-" + Id);
            backup = Path.Combine(Stage, "backup");
        }

        static byte[] Entropy(string stage, string kind) => Encoding.UTF8.GetBytes("AETHER/transaction/v1/" + kind + "/" +
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(stage)).ToUpperInvariant());

        static byte[] ReadProtected(string stage, string name, string kind)
        {
            var path = Path.Combine(stage, name);
            NoLink(path);
            Require(new FileInfo(path).Length is > 0 and <= 2097152);
            return ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy(stage, kind), DataProtectionScope.CurrentUser);
        }

        static byte[] ReadPlan(string stage)
        {
            byte[]? body = null;
            foreach (var name in Copies)
            {
                byte[] candidate;
                try { candidate = ReadProtected(stage, name, "plan"); }
                catch (Exception e) when (Fault.Recoverable(e)) { continue; }
                Require(body == null || body.AsSpan().SequenceEqual(candidate));
                body = candidate;
            }
            return body ?? throw new Fault("mismatch");
        }

        internal static bool Pending(string stage) => Copies.Any(name => File.Exists(Path.Combine(stage, name))) ||
            File.Exists(Path.Combine(stage, Accepted));

        internal static Transaction Open(string stage)
        {
            RealDirectory(stage);
            var plan = JsonSerializer.Deserialize<Plan>(ReadPlan(stage)) ?? throw new Fault("mismatch");
            Require(plan.Schema == 1 && plan.Before.Count is >= 2 and <= 4000 &&
                plan.After.Count == plan.Before.Count && plan.Database.Count == DbFiles.Length);
            foreach (var name in plan.Before.Keys)
            {
                ValidateName(name);
                Require(plan.After.ContainsKey(name));
            }
            foreach (var name in DbFiles) Require(plan.Database.ContainsKey(name));
            foreach (var name in HostFiles) Require(plan.Before[name].Length == 64 && plan.After[name].Length == 64);
            string root = new DirectoryInfo(stage).Parent!.FullName;
            string profile = plan.Portable ? Path.Combine(root, "Profile") : Preview.InstalledRoot;
            return new Transaction(stage, profile, plan);
        }

        internal bool Committed()
        {
            if (!File.Exists(Path.Combine(Stage, Accepted))) return false;
            Require(CryptographicOperations.FixedTimeEquals(ReadProtected(Stage, Accepted, "accepted"), SHA256.HashData(ReadPlan(Stage))));
            return true;
        }

        internal void Commit()
        {
            var hash = SHA256.HashData(ReadPlan(Stage));
            SaveBytes(Path.Combine(Stage, Accepted), ProtectedData.Protect(hash, Entropy(Stage, "accepted"), DataProtectionScope.CurrentUser));
            Require(Committed());
        }

        static void ValidateSet(string folder, Dictionary<string, string> files)
        {
            foreach (var (name, expected) in files)
            {
                var path = Destination(folder, name);
                Require(!Directory.Exists(path));
                if (expected.Length == 0) Require(!File.Exists(path));
                else Require(Paths.Equals(Hash(path), expected));
            }
        }

        internal void ValidateNew() => ValidateSet(Root, plan.After);

        internal void ValidateHelper()
        {
            // Validate against the original SBOM, not a possibly already
            // exchanged live SBOM. The sealed plan authenticates that copy.
            RealDirectory(backup);
            Require(Paths.Equals(Hash(Path.Combine(backup, "SBOM.cdx.json")), plan.Before["SBOM.cdx.json"]));
            var runtime = Runtime(backup);
            foreach (var (name, hash) in runtime)
            {
                if (name.Contains('/', StringComparison.Ordinal)) continue;
                Require(Paths.Equals(Hash(Destination(Stage, name)), hash));
            }
            foreach (var file in Directory.EnumerateFiles(Stage))
            {
                string name = Path.GetFileName(file);
                if (Path.GetExtension(name).ToUpperInvariant() is ".EXE" or ".DLL")
                    Require(runtime.ContainsKey(name));
            }
        }

        internal static Transaction Prepare(string root, string stage, string profile, bool portable,
            Dictionary<string, string> payload, Dictionary<string, string> runtime, string version, Action<string, string> rescue)
        {
            RealDirectory(root);
            RealDirectory(profile);
            Require(Outstanding(root) == null && !File.Exists(Path.Combine(profile, "restore.ready")) && !Preview.InstallationPending(root));
            Require(File.Exists(Path.Combine(root, "portable.flag")) == portable);
            var before = new Dictionary<string, string>(Paths);
            var after = new Dictionary<string, string>(payload, Paths);
            if (!portable) after.Remove("portable.flag");
            foreach (var (name, hash) in runtime)
            {
                Require(Paths.Equals(Hash(Destination(root, ValidateName(name))), hash));
                after.TryAdd(name, "");
            }
            var database = new Dictionary<string, string>(Paths);
            var tx = new Transaction(stage, profile, new Plan(1, portable, version, "", before, after, database));
            Require(Paths.Equals(tx.Root, Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))) &&
                !Directory.Exists(tx.backup) && !Directory.Exists(tx.snapshot));
            foreach (string name in after.Keys) ValidateName(name);
            ValidateSet(Path.Combine(stage, "next"), after);
            RequireSpace(root, after.Keys);
            RequireSpace(profile, DbFiles);
            Directory.CreateDirectory(tx.backup);
            RealDirectory(tx.backup);
            foreach (string name in after.Keys)
            {
                string file = Destination(root, name);
                Require(!Directory.Exists(file));
                before.Add(name, File.Exists(file) ? Duplicate(file, Destination(tx.backup, name)) : "");
            }
            Require(before[Executable].Length == 64 && before["AETHER.dll"].Length == 64);
            rescue(tx.Stage, tx.Launcher);
            var complete = new Transaction(stage, profile, tx.plan with { RescueHash = Hash(tx.Launcher) });
            try
            {
                complete.Snapshot();
                var clear = JsonSerializer.SerializeToUtf8Bytes(complete.plan);
                var sealedPlan = ProtectedData.Protect(clear, Entropy(stage, "plan"), DataProtectionScope.CurrentUser);
                foreach (string name in Copies) SaveBytes(Path.Combine(stage, name), sealedPlan);
                Require(ReadPlan(stage).AsSpan().SequenceEqual(clear));
                return complete;
            }
            catch (Exception ex) when (Fault.Recoverable(ex))
            {
                if (!Pending(stage)) complete.RemoveSnapshot();
                throw;
            }
        }

        static void RequireSpace(string directory, IEnumerable<string> names)
        {
            long total = 0, largest = 0;
            foreach (string name in names)
            {
                var path = Destination(directory, name);
                if (!File.Exists(path)) continue;
                long length = new FileInfo(path).Length;
                total = checked(total + length);
                largest = Math.Max(largest, length);
            }
            long available = new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace;
            Require(available >= checked(total + largest + 16777216));
        }

        void Snapshot()
        {
            // Hold non-writable, non-deletable handles to the whole SQLite
            // family until the database, WAL and sidecars have all been copied.
            Directory.CreateDirectory(snapshot);
            RealDirectory(snapshot);
            var locked = new List<FileStream>();
            try
            {
                foreach (string name in DbFiles)
                {
                    string file = Destination(profile, name);
                    if (File.Exists(file)) locked.Add(File.OpenRead(file));
                }
                foreach (string name in DbFiles)
                {
                    string file = Destination(profile, name);
                    plan.Database.Add(name, File.Exists(file) ? Duplicate(file, Destination(snapshot, name)) : "");
                }
                ValidateSet(profile, plan.Database);
            }
            finally { foreach (var handle in locked) handle.Dispose(); }
        }

        static void RestoreCopy(string file, string dest, string digest, string scratch)
        {
            if (File.Exists(dest) && Paths.Equals(Hash(dest), digest)) return;
            if (digest.Length == 0) { File.Delete(dest); return; }
            string tmp = Path.Combine(scratch, ".restore-" + Guid.NewGuid().ToString("N"));
            Require(Paths.Equals(Duplicate(file, tmp), digest));
            Publish(tmp, dest);
        }

        void InstallRescue()
        {
            Require(Paths.Equals(Hash(Launcher), plan.RescueHash));
            RestoreCopy(Launcher, Active, plan.RescueHash, Stage);
        }

        internal void Install()
        {
            ValidateSet(Root, plan.Before);
            InstallRescue();
            foreach (var (name, hash) in plan.After.OrderBy(p => Paths.Equals(p.Key, Executable)))
            {
                bool host = Paths.Equals(name, Executable);
                if (!host && Paths.Equals(hash, plan.Before[name])) continue;
                var target = Destination(Root, name);
                if (hash.Length == 0) File.Delete(target);
                else
                {
                    var source = Destination(Path.Combine(Stage, "next"), name);
                    Require(Paths.Equals(hash, Hash(source)));
                    Publish(source, target);
                }
            }
            ValidateNew();
        }

        internal void Restore()
        {
            Require(!Committed());
            RealDirectory(backup);
            RealDirectory(snapshot);
            ValidateSet(backup, plan.Before);
            ValidateSet(snapshot, plan.Database);
            // A second interruption during rollback must also leave a
            // runnable host, even if the new CLR is being replaced.
            if (!Matches(Active, plan.Before[Executable]) ||
                plan.Before.Any(p => !Paths.Equals(p.Key, Executable) && !Matches(Destination(Root, p.Key), p.Value)))
                InstallRescue();
            foreach (var (name, hash) in plan.Before)
            {
                if (Paths.Equals(name, Executable)) continue;
                RestoreCopy(Path.Combine(backup, name), Destination(Root, name), hash, Stage);
            }
            foreach (var (name, hash) in plan.Database)
                RestoreCopy(Path.Combine(snapshot, name), Destination(profile, name), hash, snapshot);
            ValidateSet(profile, plan.Database);
            RestoreCopy(Path.Combine(backup, Executable), Active, plan.Before[Executable], Stage);
            ValidateSet(Root, plan.Before);
        }

        static bool Matches(string path, string digest) => File.Exists(path) ? Paths.Equals(Hash(path), digest) : digest.Length == 0;

        void RemoveSnapshot()
        {
            try
            {
                if (!Directory.Exists(snapshot)) return;
                RealDirectory(snapshot);
                foreach (string name in DbFiles)
                {
                    string file = Path.Combine(snapshot, name);
                    NoLink(file);
                    File.Delete(file);
                }
                Directory.Delete(snapshot);
            }
            catch (Exception ex) when (Fault.Recoverable(ex)) { }
        }

        internal void Finish()
        {
            MarkDone(Stage);
            if (!IsComplete(Stage)) return;
            RemoveSnapshot();
            // Once the receipt is durable, completed portable folders may
            // move. Do not require decrypting the old machine's transaction
            // merely to start a later portable copy. Cleanup still checks
            // the receipt before it ever deletes a staging directory.
            try
            {
                foreach (string name in Copies) File.Delete(Path.Combine(Stage, name));
                File.Delete(Path.Combine(Stage, Accepted));
            }
            catch (Exception ex) when (Fault.Recoverable(ex)) { }
        }
    }
}
