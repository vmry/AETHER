namespace AETHER;

internal sealed record Release(Version Version, string Notes, string Asset, string Digest, long Size = 0)
{
    internal const int Maximum = 320 * 1024 * 1024;
    public string Suffix { get; init; } = "";
    public string Label => Version + Suffix;
    public BuildNumber Number => BuildNumber.Parse(Label);
    internal static void ValidateRepository(string repository)
    {
        if (repository.EndsWith("/.", StringComparison.Ordinal) || repository.EndsWith("/..", StringComparison.Ordinal) || !Regex.IsMatch(repository, @"\A[A-Za-z0-9][A-Za-z0-9-]{0,38}/[a-zA-Z0-9][a-zA-Z0-9._-]{0,95}\z")) throw new Fault("repoHint");
    }
    public void Verify(byte[] data)
    {
        if (data.Length != Size || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(data), Convert.FromHexString(Digest))) throw new Fault("mismatch");
    }
}
