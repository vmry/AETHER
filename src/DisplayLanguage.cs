using System.Runtime.InteropServices;
namespace AETHER;

internal static class DisplayLanguage
{
    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern ushort GetUserDefaultUILanguage();

    internal static CultureInfo Windows()
    {
        try { return CultureInfo.GetCultureInfo(GetUserDefaultUILanguage()); }
        catch (CultureNotFoundException) { return CultureInfo.InstalledUICulture; }
    }

    internal static string Resolve(string? preference, CultureInfo display)
    {
        if (preference is "de" or "en") return preference;
        for (CultureInfo c = display; c.Name.Length != 0; c = c.Parent)
            if (c.Name is "de" or "en") return c.Name;
        return "en";
    }
    internal static void Apply(string? preference)
    {
        var language = Resolve(preference, Windows());
        Ui.German = language == "de";
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture =
            CultureInfo.GetCultureInfo(Ui.German ? "de-DE" : "en-US");
    }
}
