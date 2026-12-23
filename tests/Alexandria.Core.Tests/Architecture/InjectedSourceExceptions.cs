using Alexandria.Testing;

namespace Alexandria.Core.Tests.Architecture;

/// <summary>One permitted use: one type's use of one banned member, with the reason.</summary>
internal sealed record SourceException(string Assembly, string Type, string Member, string Reason);

/// <summary>
/// The exceptions to the injected-sources rule, read from <c>injected-source-exceptions.txt</c> beside
/// this file, one <c>assembly | type | member | reason</c> per line; the type is the outermost type
/// that makes the call, the member is written <c>System.Guid::NewGuid</c>. The entry-point type of a
/// host may use <c>TimeProvider.System</c> without a line: that is where the real clock is chosen.
/// </summary>
internal static class InjectedSourceExceptions
{
    public const string SystemProvider = "System.TimeProvider::get_System";

    private static readonly string[] Hosts = ["Alexandria.Web", "Alexandria.Cli", "Alexandria.Inference", "Alexandria.SandboxSelfTest"];

    public static string FilePath =>
        Path.Combine(RepoLayout.Tests, "Alexandria.Core.Tests", "Architecture", "injected-source-exceptions.txt");

    public static IReadOnlyList<SourceException> Load() => Parse(File.ReadAllText(FilePath));

    public static IReadOnlyList<SourceException> Parse(string text) =>
        [.. ExceptionList.Parse(text, 4, "injected-source-exceptions.txt").Select(c => new SourceException(c[0], c[1], c[2], c[3]))];

    /// <summary>True when the use is a host's entry-point type naming <c>TimeProvider.System</c>.</summary>
    public static bool IsHostEntryPointUse(IlScan scan, BannedUse use) =>
        use.Member == SystemProvider && Hosts.Contains(scan.Assembly) && use.Type == scan.EntryPointType;

    /// <summary>The uses that no exception and no entry-point allowance covers.</summary>
    public static IReadOnlyList<BannedUse> Unexcused(IlScan scan, IReadOnlyList<SourceException> exceptions) =>
        [.. scan.Uses.Where(u => !IsHostEntryPointUse(scan, u) && !exceptions.Any(e => Covers(e, u)))];

    /// <summary>The exceptions that match no use in any scan, so that the file does not collect dead lines.</summary>
    public static IReadOnlyList<SourceException> Stale(IEnumerable<IlScan> scans, IReadOnlyList<SourceException> exceptions)
    {
        var uses = scans.SelectMany(s => s.Uses).ToList();
        return [.. exceptions.Where(e => !uses.Any(u => Covers(e, u)))];
    }

    private static bool Covers(SourceException exception, BannedUse use) =>
        exception.Assembly == use.Assembly && exception.Type == use.Type && exception.Member == use.Member;
}
