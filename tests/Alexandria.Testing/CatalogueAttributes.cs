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

    public static string? SkipReason(string caseId, string phase) =>
        PendingList.Current.IsPending(caseId, phase)
            ? $"Pending: {caseId} phase {phase} is listed in tests/pending-cases.txt; the work it needs is not yet implemented."
            : null;
}

/// <summary>A fact that tests a case. Emits the Case, Rule and Phase traits; skipped while the case is pending.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class CaseFactAttribute : FactAttribute, ICatalogueTest
{
    /// <summary>Declares a test of <paramref name="caseId"/> that exercises <paramref name="rules"/>.</summary>
    public CaseFactAttribute(string caseId, params string[] rules)
    {
        CaseId = caseId;
        Rules = rules;
        Skip = CatalogueTraits.SkipReason(caseId, Phase);
    }

    /// <inheritdoc />
    public string CaseId { get; }

    /// <inheritdoc />
    public IReadOnlyList<string> Rules { get; }

    /// <summary>The phase this test demonstrates. Defaults to 0.</summary>
    public string Phase
    {
        get;
        set
        {
            field = value;
            Skip = CatalogueTraits.SkipReason(CaseId, value);
        }
    } = "0";

    /// <inheritdoc />
    public IReadOnlyCollection<KeyValuePair<string, string>> GetTraits() =>
        CatalogueTraits.Build(CaseId, Rules, Phase);
}

/// <summary>A theory that tests a case. Emits the Case, Rule and Phase traits; skipped while the case is pending.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class CaseTheoryAttribute : TheoryAttribute, ICatalogueTest
{
    /// <summary>Declares a test of <paramref name="caseId"/> that exercises <paramref name="rules"/>.</summary>
    public CaseTheoryAttribute(string caseId, params string[] rules)
    {
        CaseId = caseId;
        Rules = rules;
        Skip = CatalogueTraits.SkipReason(caseId, Phase);
    }

    /// <inheritdoc />
    public string CaseId { get; }

    /// <inheritdoc />
    public IReadOnlyList<string> Rules { get; }

    /// <summary>The phase this test demonstrates. Defaults to 0.</summary>
    public string Phase
    {
        get;
        set
        {
            field = value;
            Skip = CatalogueTraits.SkipReason(CaseId, value);
        }
    } = "0";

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
