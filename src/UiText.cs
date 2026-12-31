namespace AETHER;

internal static partial class Ui
{
    static readonly Dictionary<string, string[]> words = ReadWords();
    static Dictionary<string, string[]> ReadWords()
    {
        using var r = new StreamReader(typeof(Ui).Assembly.GetManifestResourceStream("AETHER.strings.tsv")!);
        return r.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => x.TrimEnd('\r').Split('\t')).ToDictionary(a => a[0]);
    }
    public static bool German;
    public static int LanguageKeys => words.Count;
    public static string T(string key) => words.TryGetValue(key, out var row) ? row[German ? 2 : 1] : key;
    public static string Error(Exception e) => T(e switch { Fault f when words.ContainsKey(f.Message) => f.Message, OperationCanceledException => "cancelled", System.Xml.XmlException => "xmlError", HttpRequestException => "networkError", Microsoft.Data.Sqlite.SqliteException => "dbError", CryptographicException => "vaultError", DllNotFoundException => "engineError", _ => "failed" });
}
