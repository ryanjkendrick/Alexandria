using Xunit;
using Xunit.v3;

namespace Alexandria.Testing;

/// <summary>What the checks read from a test that names rules or a case.</summary>
public interface ICatalogueTest : ITraitAttribute
{
    /// <summary>The case the test belongs to, or null for a test of rules alone.</summary>
    string? CaseId { get; }

    /// <summary>The rules the test exercises.</summary>
    IReadOnlyList<string> Rules { get; }

    /// <summary>The phase the test demonstrates, or null for a test of rules alone.</summary>
    string? Phase { get; }

    /// <summary>The subject of a package the test belongs to (<see cref="PackageSubject"/>), or null.</summary>
    string? Subject => null;

    /// <summary>The decisions of the log the test holds the product to, by number.</summary>
    IReadOnlyList<string> Decisions => [];

    /// <summary>Whether the test asks the product alone, so that a run against the reference model skips it (<see cref="ProductOnlyMark"/>).</summary>
    bool ProductOnly => false;
}

/// <summary>
/// The one sanctioned way to skip a catalogue test: listing its case and phase in the pending list.
/// </summary>
public static class PendingSkip
{
    /// <summary>Set to 1 to run pending case tests instead of skipping them.</summary>
    public const string IgnoreVariable = "ALEXANDRIA_IGNORE_PENDING";

    /// <summary>True when pending tests are to run, so that anyone can see which already pass.</summary>
    public static bool IgnoreRequested => Environment.GetEnvironmentVariable(IgnoreVariable) == "1";

    /// <summary>The skip reason for a case test the list marks as pending, or null (always null when pending tests are to run).</summary>
    public static string? Reason(PendingList pending, string caseId, string phase, bool ignorePending = false) =>
        !ignorePending && pending.IsPending(caseId, phase)
            ? $"Pending: {caseId} phase {phase} is listed in tests/pending-cases.txt; the work it needs is not yet implemented."
            : null;

    /// <summary>The skip reason from the repository's pending list, honouring <see cref="IgnoreVariable"/>.</summary>
    public static string? ForCurrent(string caseId, string phase) =>
        Reason(PendingList.Current, caseId, phase, IgnoreRequested);
}

internal static class CatalogueTraits
{
    public const string Case = "Case";
    public const string Rule = "Rule";
    public const string Phase = "Phase";
    public const string Subject = "Subject";
    public const string Decision = "Decision";

    public static IReadOnlyCollection<KeyValuePair<string, string>> BuildSubject(
        string subject, IReadOnlyList<string> rules, IReadOnlyList<string> decisions, string? phase) =>
    [
        new(Subject, subject),
        .. Build(null, rules, phase),
        .. decisions.Select(d => new KeyValuePair<string, string>(Decision, d)),
    ];

    public static IReadOnlyCollection<KeyValuePair<string, string>> Build(
        string? caseId, IReadOnlyList<string> rules, string? phase)
    {
        var traits = new List<KeyValuePair<string, string>>();
        if (caseId is not null)
        {
            traits.Add(new(Case, caseId));
        }

        traits.AddRange(rules.Select(r => new KeyValuePair<string, string>(Rule, r)));
        if (phase is not null)
        {
            traits.Add(new(Phase, phase));
        }

        return traits;
    }
}

/// <summary>
/// A fact that tests a case. Emits the Case, Rule and Phase traits; skipped while the case is pending.
/// It may not be skipped any other way: the checks fail on a Skip, Explicit or SkipWhen argument.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class CaseFactAttribute : FactAttribute, ICatalogueTest, IFactAttribute
{
    /// <summary>Declares a test of <paramref name="caseId"/> that exercises <paramref name="rules"/>.</summary>
    public CaseFactAttribute(string caseId, params string[] rules)
    {
        CaseId = caseId;
        Rules = rules;
    }

    /// <inheritdoc />
    public string CaseId { get; }

    /// <inheritdoc />
    public IReadOnlyList<string> Rules { get; }

    /// <summary>The phase this test demonstrates. Defaults to 0.</summary>
    public string Phase { get; set; } = "0";

    /// <inheritdoc />
    public bool ProductOnly { get; set; }

    // FactAttribute.Skip is not virtual, so the interface xUnit reads it through is re-implemented:
    // an explicit skip reason if one is set, otherwise that of a mark, otherwise the pending reason, otherwise null.
    string? IFactAttribute.Skip => Skip ?? ProductOnlyMark.ForCurrent(ProductOnly) ?? PendingSkip.ForCurrent(CaseId, Phase);

    /// <inheritdoc />
    public IReadOnlyCollection<KeyValuePair<string, string>> GetTraits() =>
        CatalogueTraits.Build(CaseId, Rules, Phase);
}

/// <summary>
/// A theory that tests a case. Emits the Case, Rule and Phase traits; skipped while the case is pending.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class CaseTheoryAttribute : TheoryAttribute, ICatalogueTest, IFactAttribute
{
    /// <summary>Declares a test of <paramref name="caseId"/> that exercises <paramref name="rules"/>.</summary>
    public CaseTheoryAttribute(string caseId, params string[] rules)
    {
        CaseId = caseId;
        Rules = rules;
    }

    /// <inheritdoc />
    public string CaseId { get; }

    /// <inheritdoc />
    public IReadOnlyList<string> Rules { get; }

    /// <summary>The phase this test demonstrates. Defaults to 0.</summary>
    public string Phase { get; set; } = "0";

    /// <inheritdoc />
    public bool ProductOnly { get; set; }

    // FactAttribute.Skip is not virtual, so the interface xUnit reads it through is re-implemented:
    // an explicit skip reason if one is set, otherwise that of a mark, otherwise the pending reason, otherwise null.
    string? IFactAttribute.Skip => Skip ?? ProductOnlyMark.ForCurrent(ProductOnly) ?? PendingSkip.ForCurrent(CaseId, Phase);

    /// <inheritdoc />
    public IReadOnlyCollection<KeyValuePair<string, string>> GetTraits() =>
        CatalogueTraits.Build(CaseId, Rules, Phase);
}

/// <summary>A fact that tests rules with no case of their own. Emits the Rule trait.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class RuleFactAttribute(params string[] rules) : FactAttribute, ICatalogueTest
{
    /// <inheritdoc />
    public IReadOnlyList<string> Rules { get; } = rules;

    string? ICatalogueTest.CaseId => null;

    string? ICatalogueTest.Phase => null;

    /// <inheritdoc />
    public IReadOnlyCollection<KeyValuePair<string, string>> GetTraits() =>
        CatalogueTraits.Build(null, Rules, null);
}

/// <summary>A theory that tests rules with no case of their own. Emits the Rule trait.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class RuleTheoryAttribute(params string[] rules) : TheoryAttribute, ICatalogueTest
{
    /// <inheritdoc />
    public IReadOnlyList<string> Rules { get; } = rules;

    string? ICatalogueTest.CaseId => null;

    string? ICatalogueTest.Phase => null;

    /// <inheritdoc />
    public IReadOnlyCollection<KeyValuePair<string, string>> GetTraits() =>
        CatalogueTraits.Build(null, Rules, null);
}

/// <summary>
/// A fact about something a package builds that is not convergence behaviour, and so has no case: a schema,
/// a migration, how a file is opened (decision 118). It is attached to a subject of its package and names what
/// it holds: rules of the rules document, by identifier, and decisions of the log, by number. Skipped while the
/// subject is on the pending list, and in no other way.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class SubjectFactAttribute(string subject, params string[] holds) : FactAttribute, ICatalogueTest, IFactAttribute
{
    /// <inheritdoc />
    public string Subject { get; } = subject;

    /// <inheritdoc />
    public IReadOnlyList<string> Rules { get; } = PackageSubject.RulesOf(holds);

    /// <inheritdoc />
    public IReadOnlyList<string> Decisions { get; } = PackageSubject.DecisionsOf(holds);

    /// <summary>The phase of the subject's package.</summary>
    public string? Phase => PackageSubject.PhaseOf(Subject);

    /// <inheritdoc />
    public bool ProductOnly { get; set; }

    string? ICatalogueTest.CaseId => null;

    string? IFactAttribute.Skip => Skip ?? ProductOnlyMark.ForCurrent(ProductOnly) ?? PendingSkip.ForCurrent(Subject, Phase ?? string.Empty);

    /// <inheritdoc />
    public IReadOnlyCollection<KeyValuePair<string, string>> GetTraits() =>
        CatalogueTraits.BuildSubject(Subject, Rules, Decisions, Phase);
}

/// <summary>A theory attached to a subject of a package, as <see cref="SubjectFactAttribute"/> is a fact.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class SubjectTheoryAttribute(string subject, params string[] holds) : TheoryAttribute, ICatalogueTest, IFactAttribute
{
    /// <inheritdoc />
    public string Subject { get; } = subject;

    /// <inheritdoc />
    public IReadOnlyList<string> Rules { get; } = PackageSubject.RulesOf(holds);

    /// <inheritdoc />
    public IReadOnlyList<string> Decisions { get; } = PackageSubject.DecisionsOf(holds);

    /// <summary>The phase of the subject's package.</summary>
    public string? Phase => PackageSubject.PhaseOf(Subject);

    /// <inheritdoc />
    public bool ProductOnly { get; set; }

    string? ICatalogueTest.CaseId => null;

    string? IFactAttribute.Skip => Skip ?? ProductOnlyMark.ForCurrent(ProductOnly) ?? PendingSkip.ForCurrent(Subject, Phase ?? string.Empty);

    /// <inheritdoc />
    public IReadOnlyCollection<KeyValuePair<string, string>> GetTraits() =>
        CatalogueTraits.BuildSubject(Subject, Rules, Decisions, Phase);
}
