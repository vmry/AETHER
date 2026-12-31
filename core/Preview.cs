using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
namespace AETHER;

// Keep WinUI installations, portable copies and the optional demo isolated
// from the classic desktop edition and the earlier design builds.
internal static class Preview
{
    internal const string Edition = "beta.1";
#if SHARED_WINUI
    internal const string Folder = "AETHER-Desktop-Framework";
    const string installed = ".aether-engine-DBFE0FDE-BF2E-46B7-BA23-C1E254F37E57";
#else
    internal const string Folder = "AETHER-Desktop";
    const string installed = ".aether-engine-FC0E7A71-AE55-4A15-AC3E-A557096ED9C7";
#endif
    internal const string Instance = @"Local\" + Folder + "-";
    // Source builds cannot opt into the official update feed at runtime.
#if PUBLIC_BETA && !SHARED_WINUI && SEALED_PREVIEW
    internal static void RequireUpdateChannel()
    {
        if (!SignedRelease.Configured || BuildNumber.Current.Train is not (1 or 3)) throw new Fault("origin");
    }
#else
    internal static void RequireUpdateChannel() => throw new Fault("origin");
#endif
    internal static bool Portable => File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag"));
    internal static string DataRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Folder);
    internal static string InstalledRoot => Path.Combine(DataRoot, "Profile");
    internal static string Profile(bool studio) => Path.Combine(Portable ? AppContext.BaseDirectory : DataRoot,
        studio ? "Studio-Profile" : "Profile");
    internal static string Packages => Path.Combine(Portable ? AppContext.BaseDirectory : DataRoot, "Packages-" + Edition);
    internal static bool InstallationPending(string folder) => Directory.Exists(Path.Combine(folder, ".aether-install-pending"));

    // This guard is also needed for the separate media process, which is
    // dispatched before the normal desktop startup checks.
    internal static void VerifyWorkerBoundary() => VerifyInventory(AppContext.BaseDirectory, true);

    // The local packaging key is ephemeral. Only its public part is compiled
    // into the sealed core, and it has no authority over the update channel.
    // The desktop checks the entire distribution before reading user data.
    // A worker rechecks its entry assemblies and the signed inventory, without
    // hashing the entire runtime again for every channel change.
    internal static void VerifyInventory(string root, bool worker)
    {
        if (InstallationPending(root)) throw new Fault("setupPending");
        if (Directory.Exists(Path.Combine(root, "engine"))) throw new Fault("mismatch");
#if SEALED_PREVIEW
        try { VerifySealedPackage(Path.GetFullPath(root), worker); }
        catch (Exception error) when (error is CryptographicException or FormatException or ArgumentException or
            InvalidOperationException or UnauthorizedAccessException or IOException) { throw new Fault("mismatch"); }
#else
        // A development binary must not be dropped into a sealed package.
        if (File.Exists(Path.Combine(root, "aether.inventory")) || File.Exists(Path.Combine(root, "aether.signature")))
            throw new Fault("mismatch");
#endif
    }

#if SEALED_PREVIEW
    static void Check(bool success)
    {
        if (!success) throw new Fault("mismatch");
    }

    // Read inert ECMA-335 metadata. Never execute a staged assembly to obtain
    // its version or inventory key. This check is subordinate to the signed
    // archive digest, not a way to enrol an update signer.
    internal static void VerifyStaged(string root,string expected)
    {
        try
        {
            using var input=File.OpenRead(Path.Combine(root,"AETHER.Core.dll"));
            Check(input.Length is > 0 and < 33554432);
            using var pe=new PEReader(input);
            var reader=pe.GetMetadataReader();
            var module=reader.GetAssemblyDefinition();
            Check(reader.GetString(module.Name)=="AETHER.Core");
            string? key=null,version=null;
            foreach(var handle in module.GetCustomAttributes())
            {
                var attribute=reader.GetCustomAttribute(handle);
                if(attribute.Constructor.Kind!=HandleKind.MemberReference)continue;
                var parent=reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent;
                if(parent.Kind!=HandleKind.TypeReference)continue;
                var type=reader.GetTypeReference((TypeReferenceHandle)parent);
                if(reader.GetString(type.Namespace)!="System.Reflection")continue;
                string name=reader.GetString(type.Name);
                if(name is not ("AssemblyMetadataAttribute" or "AssemblyInformationalVersionAttribute"))continue;
                var blob=reader.GetBlobReader(attribute.Value);
                Check(blob.ReadUInt16()==1);
                var value=blob.ReadSerializedString();
                if(name=="AssemblyMetadataAttribute")
                {
                    if(value!="PreviewInventoryKey")continue;
                    Check(key==null);key=blob.ReadSerializedString();
                }
                else{Check(version==null);version=value;}
            }
            Check(key is {Length: > 0 and <=512} && version!=null && version.StartsWith(expected+"+",StringComparison.Ordinal)
                && Regex.IsMatch(version[(expected.Length+1)..],@"\A[a-f0-9]{40}\z"));
            VerifySealedPackage(Path.GetFullPath(root),false,key,version);
        }
        catch(Exception ex) when(ex is BadImageFormatException or IOException or CryptographicException or FormatException or ArgumentException or InvalidOperationException)
        {throw new Fault("mismatch");}
    }

    static void VerifySealedPackage(string root, bool worker,string? candidateKey=null,string? candidateVersion=null)
    {
        string Local(string name) => Path.Combine(root, name);
        bool portable = File.Exists(Local("portable.flag"));
        Check(portable != Directory.Exists(Local(installed)));
        if (portable) Check(new FileInfo(Local("portable.flag")).Length < 100 &&
            File.ReadAllText(Local("portable.flag")).Trim() == Folder);
        Check(new FileInfo(Local("aether.inventory")).Length is > 0 and < 524288);
        Check(new FileInfo(Local("aether.signature")).Length is > 0 and < 256);
        var assembly = typeof(Preview).Assembly;
        var encoded = candidateKey ?? assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(x => x.Key == "PreviewInventoryKey").Value;
        var key = Convert.FromHexString(encoded!);
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(key, out int used);
        var data = File.ReadAllBytes(Local("aether.inventory"));
        var signature = Convert.FromBase64String(File.ReadAllText(Local("aether.signature")));
        Check(used == key.Length && verifier.KeySize == 256 && verifier.VerifyData(data, signature, HashAlgorithmName.SHA256));

        using var lines = new StringReader(Encoding.UTF8.GetString(data));
        Check(lines.ReadLine() == Folder + " " + (candidateVersion ?? assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion));
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (lines.ReadLine() is { } line)
        {
            Check(line.Length > 66 && line.AsSpan(64, 2).SequenceEqual("  "));
            string name = line[66..];
            Check(!Path.IsPathRooted(name) && !name.Contains('\\') && !name.Contains(':') && names.Add(name));
            if (worker && name is not ("AETHER.exe" or "AETHER.Core.dll" or "AETHER.dll" or "AETHER.Engine.dll")) continue;
            string path = root;
            foreach (string part in name.Split('/'))
            {
                Check(part is not ("" or "." or ".."));
                path = Path.Combine(path, part);
                if (directories.Add(path)) Check((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0);
            }
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            Check(CryptographicOperations.FixedTimeEquals(SHA256.HashData(file), Convert.FromHexString(line[..64])));
        }
        Check(names.Contains("AETHER.exe") && names.Contains("AETHER.Core.dll") && names.Contains("AETHER.dll") &&
            names.Contains("AETHER.Engine.dll") && names.Contains("SBOM.cdx.json"));
        Check(!names.Any(name => name.StartsWith("engine/", StringComparison.OrdinalIgnoreCase)));
        if (worker) return;
        // Scan only application directories. User profiles and recordings may
        // contain large media files and are never part of the trusted payload.
        directories.Add(root);
        foreach (string dir in directories.Where(Directory.Exists))
        {
            foreach (var path in Directory.EnumerateFiles(dir))
            {
                string name = Path.GetRelativePath(root, path).Replace('\\', '/');
                if (names.Contains(name) || name is "aether.inventory" or "aether.signature" or "portable.flag") continue;
                if (!portable && Regex.IsMatch(name, @"^unins\d{3}\.(exe|dat|msg)$", RegexOptions.IgnoreCase)) continue;
                Check(Path.GetExtension(name).ToLowerInvariant() is not (".exe" or ".dll" or ".winmd" or ".xbf" or ".pri"));
            }
        }
    }
#endif
}
