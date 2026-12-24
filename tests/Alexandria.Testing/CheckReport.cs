using System.Text;

namespace Alexandria.Testing;

/// <summary>What a check found wrong.</summary>
public enum FindingKind
{
    /// <summary>A test names a rule that is not in the document.</summary>
    UnknownRule,

    /// <summary>A test names a case that is not in the document.</summary>
    UnknownCase,

    /// <summary>A case test names a phase its case does not list.</summary>
    PhaseNotInCase,

    /// <summary>A case test names a rule its case does not list.</summary>
    RuleNotInCase,

    /// <summary>A pending entry names a case, or a phase of a case, that does not exist.</summary>
    PendingUnknown,

    /// <summary>A pending entry has no test to skip.</summary>
    PendingWithoutTest,

    /// <summary>A case lists a phase and has no test for it.</summary>
    CaseWithoutTest,

    /// <summary>A case lists a phase and its test for it is pending.</summary>
    CasePending,

    /// <summary>A subject of a package of the phase is pending.</summary>
    SubjectPending,

    /// <summary>A test names a subject that is not written as one, or whose phase does not exist.</summary>
    UnknownSubject,

    /// <summary>A test names a decision that is not in the log.</summary>
    UnknownDecision,

    /// <summary>A test is marked as asking the product alone and reaches the contract's world of sites.</summary>
    ProductOnlyReachesTheWorld,

    /// <summary>A test of a subject reaches no world of the contract and is not marked as asking the product alone.</summary>
    ProductOnlyNotMarked,

    /// <summary>A case is not pending and every test of it asks the product alone, so that the reference model never answers it.</summary>
    CaseProductOnly,

    /// <summary>A rule is due at a phase and has no test that is not pending.</summary>
    RuleWithoutTest,

    /// <summary>A test, or a live case, names a rule the document has withdrawn.</summary>
    WithdrawnRule,

    /// <summary>A test or a pending entry names a case the document has withdrawn.</summary>
    WithdrawnCase,

    /// <summary>A catalogue attribute names no rules, and a subject's no decision either.</summary>
    NoRules,

    /// <summary>A catalogue test, or one of its data rows, is skipped or made explicit by an argument; only the pending list may skip it.</summary>
    SkipDeclared,

    /// <summary>A catalogue attribute is on a method that no concrete, public, non-generic type exposes, so xUnit never runs it.</summary>
    UnreachableTest,
}

/// <summary>
/// One finding. A failure fails the meta-test; a reported finding is only counted. A repeat is a
/// rule finding at a phase after the rule's earliest one; the summary counts each rule once.
/// </summary>
public sealed record Finding(FindingKind Kind, string? Phase, bool IsFailure, string Message, bool Repeat = false)
{
    /// <inheritdoc />
    public override string ToString() => Message;
}

/// <summary>The outcome of <see cref="CatalogueChecks.Run"/>.</summary>
public sealed class CheckReport(
    int rulesRead,
    int casesRead,
    int testsFound,
    IReadOnlyList<Finding> findings,
    GateList gate,
    int productOnly = 0)
{
    /// <summary>Rules in the document.</summary>
    public int RulesRead { get; } = rulesRead;

    /// <summary>Cases in the document.</summary>
    public int CasesRead { get; } = casesRead;

    /// <summary>Tests found that name rules or a case.</summary>
    public int TestsFound { get; } = testsFound;

    /// <summary>Tests marked as asking the product alone, which a run against the reference model skips (decision 121).</summary>
    public int ProductOnly { get; } = productOnly;

    /// <summary>Every finding.</summary>
    public IReadOnlyList<Finding> Findings { get; } = findings;

    /// <summary>The findings that fail the build.</summary>
    public IReadOnlyList<Finding> Failures => [.. Findings.Where(f => f.IsFailure)];

    /// <summary>The findings that are only reported.</summary>
    public IReadOnlyList<Finding> Reported => [.. Findings.Where(f => !f.IsFailure)];

    /// <summary>Counts and, per phase, the findings, as text for the test output.</summary>
    public string Summarise()
    {
        var text = new StringBuilder();
        text.AppendLine($"{RulesRead} rules and {CasesRead} cases read; {TestsFound} tests name rules, a case or a subject.");
        text.AppendLine($"{ProductOnly} tests ask the product alone; a run against the reference model skips them.");
        text.AppendLine($"Gate enforced for: {(gate.Phases.Count == 0 ? "no phase" : string.Join(", ", gate.Phases))}.");
        text.AppendLine($"{Failures.Count} failures, {Reported.Count} reported.");
        foreach (var phase in Phases.All)
        {
            var enforced = gate.IsEnforced(phase);
            var inPhase = Findings.Where(f => f.Phase == phase).ToList();
            text.AppendLine(
                $"Phase {phase} ({(enforced ? "enforced" : "reported")}): " +
                $"{inPhase.Count(f => f.Kind == FindingKind.CaseWithoutTest)} cases without a test, " +
                $"{inPhase.Count(f => f.Kind == FindingKind.CasePending)} cases pending, " +
                $"{inPhase.Count(f => f.Kind == FindingKind.RuleWithoutTest && !f.Repeat)} rules first due here without a test that runs. " +
                $"{inPhase.Count(f => f.Kind == FindingKind.SubjectPending)} subjects of packages pending.");
        }

        foreach (var subject in Reported.Where(f => f.Kind == FindingKind.SubjectPending))
        {
            text.AppendLine($"REPORTED {subject.Kind}: {subject.Message}");
        }

        foreach (var failure in Failures)
        {
            text.AppendLine($"FAILURE {failure.Kind}: {failure.Message}");
        }

        return text.ToString();
    }
}
