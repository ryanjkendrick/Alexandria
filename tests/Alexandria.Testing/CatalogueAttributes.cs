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

    // FactAttribute.Skip is not virtual, so the interface xUnit reads it through is re-implemented:
    // an explicit skip reason if one is set, otherwise the pending reason, otherwise null.
    string? IFactAttribute.Skip => Skip ?? PendingSkip.ForCurrent(CaseId, Phase);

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

    // FactAttribute.Skip is not virtual, so the interface xUnit reads it through is re-implemented:
    // an explicit skip reason if one is set, otherwise the pending reason, otherwise null.
    string? IFactAttribute.Skip => Skip ?? PendingSkip.ForCurrent(CaseId, Phase);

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
