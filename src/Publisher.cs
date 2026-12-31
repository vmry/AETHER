using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
namespace AETHER;

// Only an independently reviewed build can enrol a publisher. Network responses,
// repository preferences and imported profiles cannot change this trust anchor.
internal static class Publisher
{
    internal const string CertificateSha256 = "";
    // During a planned transition the old leaf remains valid only until the
    // cutover. The bridge build must itself be signed by the current leaf.
    internal const string SuccessorSha256 = "";
    internal const long RetireCurrentUtc = 0;
    internal static bool Configured => PinsValid(CertificateSha256, SuccessorSha256, RetireCurrentUtc);
    static bool Pin(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigit);
    internal static bool PinsValid(string current, string next, long until) => Pin(current) &&
        (next.Length == 0 ? until == 0 : Pin(next) && until is > 0 and <= 253402300799 &&
        !string.Equals(current, next, StringComparison.OrdinalIgnoreCase));
    internal static bool Matches(ReadOnlySpan<byte> leaf, string current, string next, long until, long now)
    {
        if (!PinsValid(current, next, until)) return false;
        if (next.Length != 0 && CryptographicOperations.FixedTimeEquals(leaf, Convert.FromHexString(next))) return true;
        return (next.Length == 0 || now < until) && CryptographicOperations.FixedTimeEquals(leaf, Convert.FromHexString(current));
    }
    [StructLayout(LayoutKind.Sequential)]
    struct TrustFile
    {
        public uint Size;
        public IntPtr Path, File, Subject;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct TrustData
    {
        public uint Size;
        public IntPtr Policy, Client;
        public uint UI, Revocation, Kind;
        public IntPtr Info;
        public uint Action;
        public IntPtr State, URL;
        public uint Flags, Context;
        public IntPtr Signature;
    }
    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);
    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr data, uint index, int counterSigner, uint counterIndex);
    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer, uint index);
    [StructLayout(LayoutKind.Sequential)]
    struct ProviderCertificatePrefix
    {
        public uint Size;
        public IntPtr Certificate;
    }

    internal static unsafe bool ValidSignature(string path, string expected, string successor = "", long until = 0)
    {
        var policy = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        fixed (char* name = path)
        {
            var file = new TrustFile { Size = (uint)sizeof(TrustFile), Path = (IntPtr)name };
            // WTD_UI_NONE, WTD_REVOKE_WHOLECHAIN, WTD_CHOICE_FILE, WTD_STATEACTION_VERIFY
            var request = new TrustData { Size = (uint)sizeof(TrustData), UI = 2, Revocation = 1, Kind = 1, Info = (IntPtr)(&file), Action = 1 };
            try
            {
                if (WinVerifyTrust(new IntPtr(-1), ref policy, ref request) != 0 || request.State == IntPtr.Zero) return false;
                var data = WTHelperProvDataFromStateData(request.State);
                if (data == IntPtr.Zero) return false;
                var signer = WTHelperGetProvSignerFromChain(data, 0, 0, 0);
                if (signer == IntPtr.Zero) return false;
                var leaf = WTHelperGetProvCertFromChain(signer, 0);
                if (leaf == IntPtr.Zero) return false;
                var prefix = Marshal.PtrToStructure<ProviderCertificatePrefix>(leaf);
                if (prefix.Size < sizeof(ProviderCertificatePrefix) || prefix.Certificate == IntPtr.Zero) return false;
                using var cert = new X509Certificate2(prefix.Certificate);
                return Matches(cert.GetCertHash(HashAlgorithmName.SHA256), expected, successor, until, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            }
            finally { request.Action = 2; _ = WinVerifyTrust(new IntPtr(-1), ref policy, ref request); }
        }
    }

    internal static void Verify(string path, Release release)
    {
        if (!Configured) throw new Fault("publisherMissing");
        using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(locked), Convert.FromHexString(release.Digest)) || !ValidSignature(path, CertificateSha256, SuccessorSha256, RetireCurrentUtc)) throw new Fault("signatureFailed");
        var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
        if (info.ProductName?.Trim() != "AETHER" || info.FilePrivatePart != 0 || info.IsPreRelease || new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart) != release.Version) throw new Fault("signatureFailed");
    }
}
