using Microsoft.Data.Sqlite;

namespace AETHER;

// This is the only compatibility boundary with the pre-rebrand product.
internal static class Migration
{
#if !AETHER_CORE
    internal static string LegacyRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tunerill", "Profile");
    internal static string InstalledRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AETHER", "IPTV", "Profile");
#endif
    internal static readonly byte[] OldSignature = "TunerillDB"u8.ToArray();
    internal static Settings ImportSettings(byte[] input, byte[] context)
    {
        byte[] bytes;
        bool legacy = false;
        try { bytes = ProtectedData.Unprotect(input, context, DataProtectionScope.CurrentUser); }
        catch (CryptographicException)
        {
            bytes = ProtectedData.Unprotect(input, "Tunerill settings"u8.ToArray(), DataProtectionScope.CurrentUser);
            legacy = true;
        }
        try
        {
            var cfg = JsonSerializer.Deserialize<Settings>(bytes) ?? throw new InvalidDataException();
            return legacy ? Upgrade(cfg) : cfg;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    internal static Settings Upgrade(Settings cfg)
    {
        var old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Tunerill");
        return cfg with
        {
            Folder = string.Equals(cfg.Folder, old, StringComparison.OrdinalIgnoreCase) ? new Settings().Folder : cfg.Folder,
            Repository = "",
            UpdateDays = 0,
            Checked = 0
        };
    }
#if !AETHER_CORE
    public static bool Installed()
    {
        if (File.Exists(Path.Combine(InstalledRoot, "library.db")) || !File.Exists(Path.Combine(LegacyRoot, "library.db"))) return false;
        using var guard = new Mutex(true, @"Local\Tunerill-" + Environment.UserName, out bool first);
        if (!first) throw new Fault("migrationBusy");
        return Copy(LegacyRoot, InstalledRoot);
    }
    public static bool Copy(string from, string to)
    {
        string dbPath = Path.Combine(to, "library.db");
        string parent = Path.GetDirectoryName(to)!;
        var marker = Path.Combine(parent, "migration.complete");
        if (File.Exists(dbPath) || File.Exists(marker) || !File.Exists(Path.Combine(from, "library.db"))) return false;
        if (File.Exists(Path.Combine(from, "restore.ready")) || File.Exists(Path.Combine(to, "restore.ready"))) throw new Fault("migrationBusy");
        if (Directory.Exists(to) && Directory.EnumerateFileSystemEntries(to).Any()) throw new Fault("migrationBusy");
        var original = new Library(from, true);
        using (var sql = original.Open())
        {
            if (Convert.ToInt32(sql.One("PRAGMA user_version"), CultureInfo.InvariantCulture) is < 1 or > 2 || (string?)sql.One("PRAGMA quick_check") != "ok") throw new Fault("dbError");
        }
        var token = Guid.NewGuid().ToString("N");
        string backups = Path.Combine(parent, "MigrationBackups");
        Directory.CreateDirectory(backups);
        var backup = Path.Combine(backups, "Before-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + token[..8] + ".trbackup");
        original.Backup(backup);
        var staging = Path.Combine(parent, "transfer-" + token);
        Directory.CreateDirectory(staging);
        // Verify the exact snapshot prior to migration. Keep the original and the backup intact.
        Library.ExtractBackup(backup, staging);
        Library.ApplyRestore(staging);
        var copy = new Library(staging);
        var sources = copy.Sources();
        var jobs = copy.Jobs();
        copy.Save(Upgrade(copy.Preferences()));
        foreach (var s in sources) copy.Save(s); // Discard the retired blanket HTTP option.
        using (var check = copy.Open())
        {
            var sample = check.Read("SELECT id FROM items WHERE data IS NOT NULL GROUP BY src,kind", r => r.GetString(0));
            foreach (var id in sample) _ = copy.Resolve(id);
            check.Run("INSERT OR REPLACE INTO meta VALUES('transfer',@p0)", copy.Seal(new long[] { Clock.Now, sources.Count, jobs.Count }, "transfer"));
            check.Run("PRAGMA wal_checkpoint(TRUNCATE)");
            if ((string?)check.One("PRAGMA quick_check") != "ok") throw new Fault("dbError");
        }
        SqliteConnection.ClearAllPools();
        Directory.CreateDirectory(to);
        File.Move(copy.FileName, dbPath, false);
        File.WriteAllText(marker, "AETHER " + Resources.Release[0] + Environment.NewLine + Path.GetFileName(backup));
        if (!Directory.EnumerateFileSystemEntries(staging).Any()) Directory.Delete(staging);
        return true;
    }
#endif
}
