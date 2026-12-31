using Microsoft.Win32.SafeHandles;
using System.Net;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
namespace AETHER;

internal sealed partial class Library
{
    const string UpdateKey = "verified-stable-x64";
    sealed record VerifiedAsset(Version Version, string Digest, long Epoch = 0, string Suffix = "");
    const string EpochKey = "signed-release-epoch";

    internal void AdvanceEpoch(long next)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        var floor = db.One("SELECT value FROM meta WHERE name=@p0", EpochKey) is byte[] data ? Reveal<long>(data, EpochKey) : 0;
        if (next < floor) throw new Fault("olderRelease");
        if (next > floor) db.Run("INSERT OR REPLACE INTO meta VALUES(@p0,@p1)", EpochKey, Seal(next, EpochKey));
        tx.Commit();
    }

    const string PendingKey = "pending-stable-x64";
    internal sealed record PendingAsset(string Target, Guid Id, string FileId);
    internal PendingAsset? PendingDownload()
    {
        using var db = Open();
        return db.One("SELECT value FROM meta WHERE name=@p0", PendingKey) is byte[] data
            ? Reveal<PendingAsset>(data, PendingKey) : null;
    }
    internal void RememberDownload(PendingAsset? item)
    {
        using var db = Open();
        if (item == null) db.Run("DELETE FROM meta WHERE name=@p0", PendingKey);
        else db.Run("INSERT OR REPLACE INTO meta VALUES(@p0,@p1)", PendingKey, Seal(item, PendingKey));
    }

    // Advance only after authentication and full-file verification.
    // Re-downloading an identical package is allowed after an interrupted move.
    internal void CheckRelease(Release release, bool remember = false, long epoch = 0)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        if (db.One("SELECT value FROM meta WHERE name=@p0", EpochKey) is byte[] epochData && epoch < Reveal<long>(epochData, EpochKey))
            throw new Fault("olderRelease");
        if (db.One("SELECT value FROM meta WHERE name=@p0", UpdateKey) is byte[] data)
        {
            var previous = Reveal<VerifiedAsset>(data, UpdateKey);
            int order = release.Number.CompareTo(BuildNumber.Parse(previous.Version + previous.Suffix));
            if (previous.Version == null || epoch < previous.Epoch || order < 0 ||
              order == 0 && !string.Equals(previous.Digest, release.Digest, StringComparison.Ordinal))
                throw new Fault("olderRelease");
        }
        if (remember)
            db.Run("INSERT OR REPLACE INTO meta VALUES(@p0,@p1)", UpdateKey, Seal(new VerifiedAsset(release.Version, release.Digest, epoch, release.Suffix), UpdateKey));
        tx.Commit();
    }
}

internal static class UpdateStore
{
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern SafeFileHandle OpenForCommit(string name, uint access, uint share, nint security, uint creation, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, byte[] info, uint size);

    // Rename the very handle that passed the hash check, with no overwrite
    // and no second lookup of the temporary name. FILE_RENAME_INFO uses a
    // pointer-aligned root directory and a byte count for the UTF-16 name.
    static void Commit(SafeFileHandle file, string path)
    {
        var name = Encoding.Unicode.GetBytes(Path.GetFullPath(path));
        int length = 2 * IntPtr.Size;
        var info = new byte[length + 4 + name.Length + 2];
        BinaryPrimitives.WriteInt32LittleEndian(info.AsSpan(length), name.Length);
        name.CopyTo(info, length + 4);
        const int rename = 3;
        if (!SetFileInformationByHandle(file, rename, info, (uint)info.Length))
            throw new IOException("rename", new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()));
    }

    internal static void ValidateTarget(string path, bool existing = false)
    {
        if (!Network.Local(path) || !string.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase)) throw new Fault("folderError");
        if ((!existing && File.Exists(path)) || Directory.Exists(path)) throw new Fault("existingUpdate");
        var folder = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(path))!);
        for (DirectoryInfo? p = folder; p != null; p = p.Parent)
            if (!p.Exists || p.Attributes.HasFlag(FileAttributes.ReparsePoint) || File.Exists(Path.Combine(p.FullName, "library.db"))) throw new Fault("folderError");
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file, [Out] byte[] info);

    // BY_HANDLE_FILE_INFORMATION. Never resume through a link or a replacement file.
    static string? Identity(SafeFileHandle file)
    {
        var info = new byte[52];
        if (file.IsInvalid || !GetFileInformationByHandle(file, info)
            || File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)
            || BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(40)) != 1) return null;
        return Convert.ToHexString(info, 28, 4) + Convert.ToHexString(info, 44, 8) + Convert.ToHexString(info, 4, 8);
    }

    const uint OpenExisting = 3, CreateNew = 1, OverlappedNoFollow = 0x40200000;
    const uint ReadDelete = 0x80010000, ReadWrite = 0xC0000000;
    const string Zone = "[ZoneTransfer]\r\nZoneId=3\r\n";

    internal static string TargetId(string path, Release rel) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path) + "\n" + rel.Digest)));

    static SafeFileHandle OpenPartial(string path, Release rel, Library db, out string name, out string fileId)
    {
        const uint writeThrough = 0x80000000;
        var folder = Path.GetDirectoryName(path)!;
        var target = TargetId(path, rel);
        var pending = db.PendingDownload();
        SafeFileHandle? handle = null;
        try
        {
            if (pending?.Target == target)
            {
                name = Path.Combine(folder, ".aether-" + pending.Id.ToString("N") + ".partial");
                handle = OpenForCommit(name, ReadWrite, 0, 0, OpenExisting, OverlappedNoFollow | writeThrough, 0);
                if (Identity(handle) is { } id && id == pending.FileId && RandomAccess.GetLength(handle) <= rel.Size)
                {
                    fileId = id;
                    var resume = handle;
                    handle = null;
                    return resume;
                }
                handle.Dispose();
            }
            var unique = Guid.NewGuid();
            name = Path.Combine(folder, ".aether-" + unique.ToString("N") + ".partial");
            handle = OpenForCommit(name, ReadWrite, 0, 0, CreateNew, OverlappedNoFollow | writeThrough, 0);
            fileId = Identity(handle) ?? throw new Fault("folderError");
            db.RememberDownload(new(target, unique, fileId));
            var created = handle;
            handle = null;
            return created;
        }
        finally { handle?.Dispose(); }
    }

    static async Task Receive(FileStream file, long size, Func<long, CancellationToken, Task<HttpResponseMessage>> send, CancellationToken token, IProgress<(long Done, long Total, double Rate)>? progress)
    {
        long offset = file.Length;
        if (offset == size) return;
        using var response = await send(offset, token).ConfigureAwait(false);
        var headers = response.Content.Headers;
        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            var range = headers.ContentRange;
            if (offset == 0 || range?.Unit != "bytes" || range.From != offset || range.To != size - 1 || range.Length != size)
                throw new Fault("mismatch");
        }
        else if (response.StatusCode == HttpStatusCode.OK) offset = 0;
        else throw new Fault("mismatch");
        if (headers.ContentLength is long length && length != size - offset) throw new Fault("mismatch");
        if (offset == 0) file.SetLength(0);
        file.Position = offset;
        using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var buffer = new byte[65536];
        var started = System.Diagnostics.Stopwatch.StartNew();
        long last = -300;
        for (int n; (n = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0;)
        {
            if (file.Position + n > size) throw new Fault("mismatch");
            await file.WriteAsync(buffer.AsMemory(0, n), token).ConfigureAwait(false);
            if (progress != null && (file.Position == size || started.ElapsedMilliseconds - last >= 250))
            {
                last = started.ElapsedMilliseconds;
                progress.Report((file.Position, size, (file.Position - offset) / Math.Max(0.001, started.Elapsed.TotalSeconds)));
            }
        }
        if (file.Position != size) throw new EndOfStreamException();
        await file.FlushAsync(token).ConfigureAwait(false);
    }

    static void Discard(string name, string fileId, Library db)
    {
        using var invalid = OpenForCommit(name, ReadDelete, 0, 0, OpenExisting, OverlappedNoFollow, 0);
        if (Identity(invalid) != fileId) return;
        const int disposition = 4;
        if (SetFileInformationByHandle(invalid, disposition, [1, 0, 0, 0], 4)) db.RememberDownload(null);
    }

    internal static async Task Download(string path, SignedRelease proof, Library db,
        Func<long, CancellationToken, Task<HttpResponseMessage>> send, CancellationToken token, IProgress<(long Done, long Total, double Rate)>? progress = null)
    {
        Preview.RequireUpdateChannel();
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(proof);
        ValidateTarget(path);
        var rel = proof.Release;
        proof.Require(rel);
        db.CheckRelease(rel, epoch: proof.Epoch);
        using var staging = OpenPartial(path, rel, db, out string temp, out string id);
        try
        {
            var output = new FileStream(staging, FileAccess.ReadWrite, 65536, true);
            await using (output.ConfigureAwait(false))
            {
                await Receive(output, rel.Size, send, token, progress).ConfigureAwait(false);
                output.Position = 0;
                if (!CryptographicOperations.FixedTimeEquals(await SHA256.HashDataAsync(output, token).ConfigureAwait(false), Convert.FromHexString(rel.Digest)))
                    throw new Fault("mismatch");
                // The separate NTFS data stream is written while the base file is held.
                await File.WriteAllTextAsync(temp + ":Zone.Identifier", Zone, token).ConfigureAwait(false);
            }
            using var handle = OpenForCommit(temp, ReadDelete, (uint)FileShare.Read, 0, OpenExisting, OverlappedNoFollow, 0);
            if (Identity(handle) != id) throw new Fault("folderError");
            using var locked = new FileStream(handle, FileAccess.Read, 65536, true);
            if (locked.Length != rel.Size || !CryptographicOperations.FixedTimeEquals(await SHA256.HashDataAsync(locked, token).ConfigureAwait(false), Convert.FromHexString(rel.Digest)))
                throw new Fault("mismatch");
            token.ThrowIfCancellationRequested();
            ValidateTarget(path);
            proof.Require(rel);
            db.CheckRelease(rel, true, proof.Epoch);
            Commit(locked.SafeFileHandle, path);
        }
        catch (Fault error) when (error.Message is "mismatch" or "signatureFailed")
        {
            Discard(temp, id, db);
            throw;
        }
        db.RememberDownload(null);
    }
}
