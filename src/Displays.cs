using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AETHER;

internal static class Displays
{
    // Path source (20 bytes), target (48 bytes), flags (4). LUID is two DWORDs.
    [StructLayout(LayoutKind.Explicit, Size = 72)]
    struct PathInfo
    {
        [FieldOffset(20)] public uint Low;
        [FieldOffset(24)] public uint High;
        [FieldOffset(28)] public uint Id;
        [FieldOffset(48)] public uint Rate;
        [FieldOffset(52)] public uint Divisor;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct ColorInfo { public uint Type, Size, Low, High, Id, Bits, Encoding, Depth, Mode; }
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint n, [Out] PathInfo[] paths, ref uint count, [Out] byte[] modes, IntPtr topology);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref ColorInfo info);
    internal static string Inspect()
    {
        var lines = new List<string>();
        try
        {
            using var video = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (video != null) foreach (string name in video.GetSubKeyNames().Where(x => Regex.IsMatch(x, "^[0-9]{4}$")))
            {
                using var driver = video.OpenSubKey(name);
                if (driver?.GetValue("DriverDesc") is string gpu && driver.GetValue("DriverVersion") is string version) lines.Add(gpu + "  ·  " + version);
            }
            if (GetDisplayConfigBufferSizes(2, out var n, out var count) == 0 && n <= 256 && count <= 4096)
            {
                var paths = new PathInfo[n];
                if (QueryDisplayConfig(2, ref n, paths, ref count, new byte[count * 80], 0) == 0)
                    for (int i = 0; i < n; i++)
                    {
                        var path = paths[i];
                        var info = new ColorInfo { Type = 15, Size = 36, Low = path.Low, High = path.High, Id = path.Id };
                        string state;
                        if (DisplayConfigGetDeviceInfo(ref info) == 0)
                        {
                            state = info.Mode switch { 0 => "SDR", 1 => "WCG", 2 => "HDR", _ => "—" };
                            if ((info.Bits & 16) != 0 && info.Mode != 2) state += " (HDR " + T("off") + ")";
                        }
                        else
                        {
                            info.Type = 9; info.Size = 32;
                            if (DisplayConfigGetDeviceInfo(ref info) != 0) continue;
                            state = (info.Bits & 2) != 0 ? "Advanced Color" : "SDR";
                        }
                        string hz = path.Divisor == 0 || path.Rate == 0 ? "—" : ((double)path.Rate / path.Divisor).ToString("0.##", CultureInfo.CurrentCulture);
                        lines.Add($"Display {i + 1}  ·  {hz} Hz  ·  {info.Depth} bit  ·  {state}");
                    }
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
        return lines.Count == 0 ? "—" : string.Join("\n", lines);
    }
}
