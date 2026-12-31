namespace AETHER;

internal static partial class UpdateApply
{
    // Mark exactly the previous runtime which can run while the installed
    // runtime is incomplete. Native recovery never reads a user-supplied path.
    internal static void WriteRescue(string stage, string destination)
    {
        stage = Path.TrimEndingDirectorySeparator(Path.GetFullPath(stage));
        RealDirectory(stage);
        var parent = Path.GetDirectoryName(stage)!;
        Require(Path.GetFileName(stage).StartsWith(Prefix, StringComparison.Ordinal) &&
            Guid.TryParseExact(Path.GetFileName(stage)[Prefix.Length..], "N", out _));
        using var buffer = new MemoryStream();
        buffer.Write(Encoding.Unicode.GetBytes(stage + "\0"));
        foreach (var (leaf, digest) in Runtime(parent))
        {
            if (leaf.Contains('/', StringComparison.Ordinal)) continue;
            var path = Path.Combine(stage, leaf);
            NoLink(path);
            Require(Paths.Equals(Hash(path), digest));
            buffer.Write(Encoding.Unicode.GetBytes(leaf + "\0"));
            buffer.Write(Convert.FromHexString(digest));
        }
        var protectedList = ProtectedData.Protect(buffer.ToArray(), null, DataProtectionScope.CurrentUser);
        Require(protectedList.Length < 131072);
        using (var ticket = new FileStream(Path.Combine(stage, ".rescue"), FileMode.CreateNew, FileAccess.Write))
        {
            ticket.Write(protectedList);
            ticket.Flush(true);
        }
        using var rescue = typeof(UpdateApply).Assembly.GetManifestResourceStream("AETHER.recovery")!;
        using var file = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
        rescue.CopyTo(file);
        file.Flush(true);
    }
}
