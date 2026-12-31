using System.Runtime.InteropServices;
namespace AETHER;

// Only the framework edition resolves WinUI from the per-user Windows package graph.
// An update helper must check this before committing a replacement.
internal static class FrameworkRuntime
{
    internal static bool Available()
    {
#if SHARED_WINUI
        using var session = Bind();
        return session != null;
#else
        return true;
#endif
    }

#if SHARED_WINUI
    // Stable package 1.8.12 (1.8.260921001), not the NuGet number or OS build.
    const ulong Minimum = 0x1F4003E2085E0000UL; // 8000.994.2142.0
    const string Digest = "280275D5C4D509E85E394FF99BFB271FB0D6426718B1FA0913DCE5888F847D14";

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int Initialize(uint version, nint tag, ulong min, uint options);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate void Shutdown();

    sealed class Session(nint module, Shutdown shutdown) : IDisposable
    {
        nint handle = module;
        public void Dispose()
        {
            nint owned = Interlocked.Exchange(ref handle, 0);
            if (owned == 0) return;
            try { shutdown(); }
            finally { NativeLibrary.Free(owned); }
        }
    }

    // Call before WinUI activation. Never prompt for or install a package from here.
    internal static IDisposable? Bind()
    {
        nint module = 0;
        try
        {
            if (RuntimeInformation.ProcessArchitecture != Architecture.X64) return null;
            string path = Path.Combine(AppContext.BaseDirectory, "Microsoft.WindowsAppRuntime.Bootstrap.dll");
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(file), Convert.FromHexString(Digest)))
                return null;
            module = NativeLibrary.Load(path, typeof(FrameworkRuntime).Assembly, DllImportSearchPath.System32);
            var initialize = Marshal.GetDelegateForFunctionPointer<Initialize>(NativeLibrary.GetExport(module, "MddBootstrapInitialize2"));
            var shutdown = Marshal.GetDelegateForFunctionPointer<Shutdown>(NativeLibrary.GetExport(module, "MddBootstrapShutdown"));
            if (initialize(0x00010008, 0, Minimum, 0) < 0) return null;
            var session = new Session(module, shutdown);
            module = 0;
            return session;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or
            BadImageFormatException or EntryPointNotFoundException or CryptographicException)
        {
            return null;
        }
        finally { if (module != 0) NativeLibrary.Free(module); }
    }
#endif
}
