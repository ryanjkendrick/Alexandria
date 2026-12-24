using System.Text.RegularExpressions;

namespace Alexandria.Testing;

/// <summary>
/// A subject of a work package: what a package's tests are attached to when they are about something
/// that is not convergence behaviour and so has no case in the rules document (decision 118). It is
/// written <c>P1A-1/sqlite-file</c>: the package, then the subject in lower case.
/// </summary>
public static partial class PackageSubject
{
    /// <summary>True when an entry of the pending list names a subject and not a case.</summary>
    public static bool IsSubject(string id) => id.Contains('/', StringComparison.Ordinal);

    /// <summary>The phase of the package a subject belongs to, or null when the text is not a subject.</summary>
    public static string? PhaseOf(string subject) =>
        SubjectRegex().Match(subject) is { Success: true } match && Phases.IsValid(match.Groups["phase"].Value)
            ? match.Groups["phase"].Value
            : null;

    // What a test holds is a decision when it is a number, and otherwise a rule, which must then exist.
    internal static IReadOnlyList<string> RulesOf(IEnumerable<string> holds) => [.. holds.Where(h => !IsDecision(h))];

    internal static IReadOnlyList<string> DecisionsOf(IEnumerable<string> holds) => [.. holds.Where(IsDecision)];

    private static bool IsDecision(string held) => held.Length > 0 && held.All(char.IsAsciiDigit);

    [GeneratedRegex(@"\AP(?<phase>[0-9][A-Z]?)-[0-9]+/[a-z0-9]+(-[a-z0-9]+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex SubjectRegex();
}
