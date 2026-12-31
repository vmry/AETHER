using Microsoft.Data.Sqlite;

namespace AETHER;

internal static class Sql
{
    public static SqliteCommand Cmd(this SqliteConnection db, string text, params object?[] values)
    {
        var c = db.CreateCommand();
        c.CommandText = text;
        for (int i = 0; i < values.Length; i++) c.Parameters.AddWithValue("@p" + i, values[i] ?? DBNull.Value);
        return c;
    }
    public static int Run(this SqliteConnection db, string text, params object?[] args)
    { using var c = db.Cmd(text, args); return c.ExecuteNonQuery(); }
    public static object? One(this SqliteConnection db, string text, params object?[] args)
    { using var c = db.Cmd(text, args); return c.ExecuteScalar(); }
    public static List<T> Read<T>(this SqliteConnection db, string text, Func<SqliteDataReader, T> read, params object?[] args)
    {
        using var c = db.Cmd(text, args);
        using var r = c.ExecuteReader();
        var result = new List<T>();
        while (r.Read()) result.Add(read(r));
        return result;
    }
}
internal sealed partial class Library
{
    public string Root { get; }
    public string FileName => Path.Combine(Root, "library.db");
    readonly byte[] key;
    static Library() { SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3()); }

    readonly bool readOnly;
    internal Library(string root, bool readOnly)
    {
        if (!readOnly) throw new ArgumentException("Invalid argument", nameof(readOnly));
        Root = root; this.readOnly = true;
        using var db = Open();
        key = ProtectedData.Unprotect((byte[])db.One("SELECT value FROM meta WHERE name='key'")!, null, DataProtectionScope.CurrentUser);
    }
    Library(string root, SqliteConnection snapshot)
    {
        Root = root;
        key = ProtectedData.Unprotect((byte[])snapshot.One("SELECT value FROM meta WHERE name='key'")!, null, DataProtectionScope.CurrentUser);
    }
    readonly string? transient;
    // Keep an explicitly opened named, shared memory database alive for private, short-lived sessions.
    internal static Library Temporary(SqliteConnection anchor)
    {
        var config = new SqliteConnectionStringBuilder(anchor.ConnectionString);
        if (anchor.State != System.Data.ConnectionState.Open || config.Mode != SqliteOpenMode.Memory ||
            config.Cache != SqliteCacheMode.Shared || config.Pooling || config.DataSource.Length == 0) throw new Fault("dbError");
        return new Library("", anchor.ConnectionString);
    }
    public Library(string root) : this(root, (string?)null) { }
    Library(string root, string? memory)
    {
        transient = memory;
        Root = root; if (memory == null) Directory.CreateDirectory(root);
        using var db = Open();
        db.Run("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;");
        if (Convert.ToInt32(db.One("PRAGMA user_version"), CultureInfo.InvariantCulture) > 2) throw new Fault("newDatabase");
        using var t = db.BeginTransaction();
        if (Convert.ToInt32(db.One("PRAGMA user_version"), CultureInfo.InvariantCulture) == 0)
            db.Run("""
            CREATE TABLE meta(name TEXT PRIMARY KEY, value BLOB NOT NULL);
            CREATE TABLE sources(id TEXT PRIMARY KEY, enabled INTEGER, data BLOB);
            CREATE TABLE items(id TEXT PRIMARY KEY, src TEXT, kind INTEGER, title TEXT, cat TEXT, epg TEXT,
              num INTEGER, parent TEXT, info TEXT, data BLOB, added INTEGER, active INTEGER DEFAULT 1,
              alias TEXT, folder TEXT, mapping TEXT, rank INTEGER, fav TEXT DEFAULT '',hidden INTEGER DEFAULT 0,
              pos REAL DEFAULT 0,len REAL DEFAULT 0,seen INTEGER DEFAULT 0,last INTEGER DEFAULT 0,
              season INTEGER DEFAULT 0,episode INTEGER DEFAULT 0,search TEXT);
            CREATE INDEX catalog ON items(src,kind,active);
            CREATE INDEX children ON items(parent,season,episode);
            CREATE INDEX recent ON items(last DESC);
            CREATE INDEX favorites ON items(fav);
            CREATE INDEX added ON items(added DESC);
            CREATE TABLE guide(src TEXT, channel TEXT,start INTEGER, end INTEGER,title TEXT,body TEXT,genre TEXT,
              PRIMARY KEY(src,channel,start)) WITHOUT ROWID;
            CREATE INDEX timeline ON guide(start,end);
            CREATE TABLE jobs(id TEXT PRIMARY KEY, data BLOB);
            PRAGMA user_version=1;
            """);
        if (Convert.ToInt32(db.One("PRAGMA user_version"), CultureInfo.InvariantCulture) == 1)
            db.Run("CREATE TABLE IF NOT EXISTS searches(id INTEGER PRIMARY KEY,data BLOB); PRAGMA user_version=2;");
        if (db.One("SELECT value FROM meta WHERE name='key'") is byte[] saved)
            key = ProtectedData.Unprotect(saved, null, DataProtectionScope.CurrentUser);
        else
        {
            key = RandomNumberGenerator.GetBytes(32);
            db.Run("INSERT INTO meta VALUES('key',@p0)", ProtectedData.Protect(key, null, DataProtectionScope.CurrentUser));
        }
        // Only the retired encrypted HTTP metadata entry is obsolete. Do not
        // deserialize it. Running this in the existing transaction covers restores.
        db.Run("DELETE FROM meta WHERE name='aether-http-v1'");
        db.Run("CREATE INDEX IF NOT EXISTS station ON items(src,coalesce(mapping,epg))");
#if AETHER_CORE
        db.Run("""
            CREATE TABLE IF NOT EXISTS guideIds(src TEXT, item TEXT, supplied TEXT, PRIMARY KEY(src,item)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS guideLabels(src TEXT, channel TEXT, name TEXT, PRIMARY KEY(src,channel)) WITHOUT ROWID;
            """);
#endif
        db.Run("CREATE INDEX IF NOT EXISTS tuning ON items(kind,active,hidden,coalesce(rank,num))");
        db.Run("CREATE INDEX IF NOT EXISTS sections ON items(kind,active,hidden,src,coalesce(folder,cat))");
        t.Commit();
    }

    public SqliteConnection Open()
    {
        var db = new SqliteConnection(transient ?? new SqliteConnectionStringBuilder { DataSource = FileName, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate, Pooling = !readOnly, DefaultTimeout = 15 }.ToString());
        db.Open();
        db.Run("PRAGMA trusted_schema=OFF; PRAGMA foreign_keys=ON; PRAGMA temp_store=MEMORY;");
        return db;
    }

    internal byte[] Seal<T>(T obj, string context)
    {
        using var aes = new AesGcm(key, 16);
        return SealRecord(obj, context, aes);
    }
    static byte[] SealRecord<T>(T obj, string context, AesGcm aes)
    {
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(obj);
        byte[] data = new byte[28 + plain.Length];
        RandomNumberGenerator.Fill(data.AsSpan(0, 12));
        try { aes.Encrypt(data.AsSpan(0, 12), plain, data.AsSpan(28), data.AsSpan(12, 16), Encoding.UTF8.GetBytes(context)); }
        finally { CryptographicOperations.ZeroMemory(plain); }
        return data;
    }
    internal T Reveal<T>(byte[] data, string context)
    {
        using var aes = new AesGcm(key, 16);
        byte[] plain = new byte[checked(data.Length - 28)];
        try
        {
            aes.Decrypt(data.AsSpan(0, 12), data.AsSpan(28), data.AsSpan(12, 16), plain, Encoding.UTF8.GetBytes(context));
            return JsonSerializer.Deserialize<T>(plain) ?? throw new InvalidDataException();
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    public Settings Preferences()
    {
        using var db = Open();
        return db.One("SELECT value FROM meta WHERE name='prefs'") is byte[] b ? Reveal<Settings>(b, "prefs") : new();
    }
    public void Save(Settings s)
    { using var db = Open(); db.Run("INSERT OR REPLACE INTO meta VALUES('prefs',@p0)", Seal(s, "prefs")); }
    public List<Source> Sources()
    { using var db = Open(); return db.Read("SELECT id,data FROM sources ORDER BY rowid", r => Reveal<Source>((byte[])r[1], "src" + r.GetString(0))); }
    public void Save(Source s, SqliteConnection? db = null)
    {
        using var own = db == null ? Open() : null;
        (db ?? own!).Run("INSERT OR REPLACE INTO sources VALUES(@p0,@p1,@p2)", s.Id, s.Enabled, Seal(s, "src" + s.Id));
    }
    public void Remove(Source s)
    {
        using var db = Open(); using var tr = db.BeginTransaction();
        db.Run("DELETE FROM guide WHERE src=@p0;DELETE FROM items WHERE src=@p0;DELETE FROM sources WHERE id=@p0", s.Id);
#if AETHER_CORE
        db.Run("DELETE FROM guideIds WHERE src=@p0;DELETE FROM guideLabels WHERE src=@p0",s.Id);
#endif
        tr.Commit();
    }
    public void Edit(Item i, int? rank)
    {
        using var db = Open();
        db.Run("""
          UPDATE items SET alias=NULLIF(@p1,''),folder=NULLIF(@p2,''),mapping=NULLIF(@p3,''),
          rank=@p4,fav=@p5,hidden=@p6,seen=@p7 WHERE id=@p0
          """, i.Id, i.Title, i.Category, i.Epg, rank, i.Favorites, i.Hidden, i.Watched);
    }
    public void Star(Item i, string value)
    { using var db = Open(); db.Run("UPDATE items SET fav=@p1 WHERE id=@p0", i.Id, value); }
    public void Progress(Item i, double pos, double len, bool done)
    {
        using var db = Open();
        db.Run("UPDATE items SET pos=@p1,len=@p2,seen=@p3,last=@p4 WHERE id=@p0", i.Id, pos, len, done, Clock.Now);
        if (i.Parent.Length != 0) db.Run("UPDATE items SET last=@p1 WHERE id=@p0", i.Parent, Clock.Now);
    }
    public void Forget()
    {
        using var db = Open(); db.Run("DELETE FROM searches; UPDATE items SET last=0,pos=0,len=0,seen=0 WHERE last>0 OR seen=1;");
    }
    public void Remember(string text)
    {
        using var db = Open(); db.Run("INSERT INTO searches(data) VALUES(@p0); DELETE FROM searches WHERE id NOT IN(SELECT id FROM searches ORDER BY id DESC LIMIT 20)", Seal(text, "query"));
    }
    public IEnumerable<string> Searches()
    { using var db = Open(); return db.Read("SELECT data FROM searches ORDER BY id DESC", r => Reveal<string>((byte[])r[0], "query")).Distinct().Take(8); }
    public List<Job> Jobs()
    { using var db = Open(); return db.Read("SELECT id,data FROM jobs", r => Reveal<Job>((byte[])r[1], "job" + r.GetString(0))).OrderByDescending(j => j.Start).ToList(); }
    public void Save(Job j)
    { using var db = Open(); db.Run("INSERT OR REPLACE INTO jobs VALUES(@p0,@p1)", j.Id, Seal(j, "job" + j.Id)); }
    public void Delete(Job j)
    { using var db = Open(); db.Run("DELETE FROM jobs WHERE id=@p0", j.Id); }

    // User-bound, authenticated snapshot. Verification happens before a restore
    // opens the SQLite file. DVR media remain in the configured folder.
    public void Backup(string target) => Backup(target, null);
    internal void Backup(string target, byte[]? window)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(target))!;
        // Build the temporary SQLite image inside the private profile, not
        // in the chosen export folder. Publish only a complete envelope.
        var temp = Path.Combine(window == null ? folder : Root, Path.GetRandomFileName());
        var partial = Path.Combine(folder, ".aether-" + Guid.NewGuid().ToString("N") + ".part");
        try
        {
            using (var src = Open())
            using (var dst = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = temp, Pooling = false }.ToString()))
            {
                dst.Open(); src.BackupDatabase(dst);
                if (window != null)
                {
                    dst.Run("INSERT OR REPLACE INTO meta VALUES('winui-window',@p0)", Seal(window, "winui-window"));
                    dst.Run("PRAGMA wal_checkpoint(TRUNCATE)");
                }
            }
            using var input = File.OpenRead(temp);
            if (input.Length > 4L * 1024 * 1024 * 1024 - 16388) throw new InvalidDataException();
            var signature = ProtectedData.Protect(SHA256.HashData(input), readOnly ? Migration.OldSignature : "AETHERDB"u8.ToArray(), DataProtectionScope.CurrentUser);
            using (var output = new BinaryWriter(new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None)))
            {
                output.Write(signature.Length); output.Write(signature);
                input.Position = 0; input.CopyTo(output.BaseStream);
                ((FileStream)output.BaseStream).Flush(true);
            }
            File.Move(partial, target, window == null);
        }
        finally { File.Delete(temp); File.Delete(partial); }
    }

    public void StageRestore(string source) => ExtractBackup(source, Root);
    internal static void ExtractBackup(string source, string root, bool isolated = false)
    {
        var temp = Path.Combine(root, "restore.tmp");
        using var reader = new BinaryReader(File.OpenRead(source));
        int size = reader.ReadInt32();
        if (size is < 32 or > 16384 || reader.BaseStream.Length > 4L * 1024 * 1024 * 1024) throw new InvalidDataException();
        var signature = reader.ReadBytes(size);
        byte[] expected; bool legacy = false;
        try { expected = ProtectedData.Unprotect(signature, "AETHERDB"u8.ToArray(), DataProtectionScope.CurrentUser); }
        catch (CryptographicException) { legacy = true; expected = ProtectedData.Unprotect(signature, Migration.OldSignature, DataProtectionScope.CurrentUser); }
        using (var output = new FileStream(temp, isolated ? FileMode.CreateNew : FileMode.Create, FileAccess.Write, FileShare.None)) reader.BaseStream.CopyTo(output);
        using (var input = File.OpenRead(temp))
            if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(input), expected)) throw new InvalidDataException();
        using (var check = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = temp, Pooling = false }.ToString()))
        {
            check.Open();
            check.Run("PRAGMA trusted_schema=OFF");
            if ((string?)check.One("PRAGMA quick_check") != "ok" || Convert.ToInt32(check.One("PRAGMA user_version"), CultureInfo.InvariantCulture) is < 1 or > 2) throw new InvalidDataException();
            if (legacy && check.One("SELECT value FROM meta WHERE name='prefs'") is byte[] data)
            {
                var old = new Library(root, check);
                check.Run("UPDATE meta SET value=@p0 WHERE name='prefs'", old.Seal(Migration.Upgrade(old.Reveal<Settings>(data, "prefs")), "prefs"));
                check.Run("PRAGMA wal_checkpoint(TRUNCATE)");
            }
        }
        File.Move(temp, Path.Combine(root, isolated ? "library.db" : "restore.ready"), !isolated);
    }
#if AETHER_CORE
    static readonly byte[] ProfileSettingsContext = "AETHER settings"u8.ToArray();
    internal static void ExportProfileSettings(Settings settings, string target)
    {
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(settings);
        try
        {
            var data = ProtectedData.Protect(plain, ProfileSettingsContext, DataProtectionScope.CurrentUser);
            if (data.Length > 262144) throw new InvalidDataException();
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output.Write(data); output.Flush(true);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    static Settings RestorePreferences(Settings imported, Settings current, bool settingsOnly)
    {
        if (imported.Keys == null || imported.Folder == null || imported.Language == null) throw new InvalidDataException();
        // Update consent and verification times belong to this installation.
        return imported with
        {
            AutoUpdates = current.AutoUpdates, BetaUpdates = current.BetaUpdates,
            UpdateDays = current.UpdateDays, Checked = current.Checked, Repository = current.Repository,
            Setup = settingsOnly ? current.Setup : imported.Setup
        };
    }

    internal static Settings ImportProfileSettings(string source, Settings current)
    {
        using var input = File.OpenRead(source);
        if (input.Length is < 1 or > 262144) throw new InvalidDataException();
        var data = new byte[(int)input.Length];
        input.ReadExactly(data);
        return RestorePreferences(Migration.ImportSettings(data, ProfileSettingsContext), current, true);
    }

    internal byte[]? RestoredWindow(bool clear = false)
    {
        using var sql = Open();
        if (clear) { sql.Run("DELETE FROM meta WHERE name='winui-window'"); return null; }
        return sql.One("SELECT value FROM meta WHERE name='winui-window'") is byte[] data ? Reveal<byte[]>(data, "winui-window") : null;
    }

    // Only the quiescent desktop process may call this, while it owns the
    // instance mutex. Never consume a restore.ready file from an earlier run.
    internal void RestoreOffline(string source, Settings current, byte[] window, Action<byte[]>? validateWindow = null)
    {
        string dir = Path.Combine(Root, ".import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            ExtractBackup(source, dir, isolated: true);
            var incoming = new Library(dir);
            incoming.Save(RestorePreferences(incoming.Preferences(), current, false));
            _ = incoming.Sources(); _ = incoming.Jobs(); _ = incoming.Groups();
            if (incoming.RestoredWindow() is { } serialized)
            {
                using var parsed = JsonDocument.Parse(serialized);
                if (parsed.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
                validateWindow?.Invoke(serialized);
            }
            using var from = incoming.Open();
            using var live = Open();
            // The profile may have a different database key. Carry forward
            // this installation's authenticated release floors and transfer
            // journal, never a pending download named by the archive.
            using (var tx = from.BeginTransaction())
            {
                void Preserve<T>(string name)
                {
                    from.Run("DELETE FROM meta WHERE name=@p0", name);
                    if (live.One("SELECT value FROM meta WHERE name=@p0", name) is byte[] value)
                        from.Run("INSERT INTO meta VALUES(@p0,@p1)", name, incoming.Seal(Reveal<T>(value, name), name));
                }
                Preserve<long>(EpochKey);
                Preserve<VerifiedAsset>(UpdateKey);
                Preserve<PendingAsset>(PendingKey);
                tx.Commit();
            }
            // Keep a recoverable, authenticated copy before SQLite performs
            // its atomic destination transaction. Leave transaction files and
            // update helpers completely outside the import.
            Backup(Path.Combine(Root, "Before-" + Guid.NewGuid().ToString("N") + ".trbackup"), window);
            from.BackupDatabase(live);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try
            {
                foreach (string name in new[] { "library.db", "restore.tmp" })
                    foreach (string suffix in new[] { "", "-wal", "-shm", "-journal" })
                        File.Delete(Path.Combine(dir, name + suffix));
                Directory.Delete(dir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
#endif

    public static void ApplyRestore(string root)
    {
        var ready = Path.Combine(root, "restore.ready");
        var db = Path.Combine(root, "library.db");
        if (!File.Exists(ready)) return;
        SqliteConnection.ClearAllPools();
        if (File.Exists(db))
        {
            using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString()))
            { c.Open(); c.Run("PRAGMA wal_checkpoint(TRUNCATE)"); }
            File.Replace(ready, db, db + ".previous");
        }
        else File.Move(ready, db);
    }
}
