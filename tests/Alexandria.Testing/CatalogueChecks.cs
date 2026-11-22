using System.Reflection;
using System.Text;

namespace Alexandria.Testing;

/// <summary>One test that names rules or a case, as found by <see cref="TestScanner"/>.</summary>
public sealed record DeclaredTest(string Location, string? CaseId, IReadOnlyList<string> Rules, string? Phase);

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

    /// <summary>A rule is due at a phase and has no test that is not pending.</summary>
    RuleWithoutTest,
}

/// <summary>One finding. A failure fails the meta-test; a reported finding is only counted.</summary>
public sealed record Finding(FindingKind Kind, string? Phase, bool IsFailure, string Message)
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
    GateList gate)
{
    /// <summary>Rules in the document.</summary>
    public int RulesRead { get; } = rulesRead;

    /// <summary>Cases in the document.</summary>
    public int CasesRead { get; } = casesRead;

    /// <summary>Tests found that name rules or a case.</summary>
    public int TestsFound { get; } = testsFound;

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
        text.AppendLine($"{RulesRead} rules and {CasesRead} cases read; {TestsFound} tests name rules or a case.");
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
                $"{inPhase.Count(f => f.Kind == FindingKind.RuleWithoutTest)} rules without a test that runs.");
        }

        foreach (var failure in Failures)
        {
            text.AppendLine($"FAILURE {failure.Kind}: {failure.Message}");
        }

        return text.ToString();
    }
}

/// <summary>Finds the tests of an assembly that name rules or a case.</summary>
public static class TestScanner
{
    /// <summary>Every method of the assemblies that carries a catalogue attribute.</summary>
    public static IReadOnlyList<DeclaredTest> Scan(IEnumerable<Assembly> assemblies)
    {
        var found = new List<DeclaredTest>();
        foreach (var assembly in assemblies)
        {
            foreach (var type in TypesOf(assembly))
            {
                const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic |
                    BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
                foreach (var method in type.GetMethods(all))
                {
                    foreach (var attribute in method.GetCustomAttributes(inherit: false).OfType<ICatalogueTest>())
                    {
                        found.Add(new DeclaredTest(
                            $"{type.FullName}.{method.Name}", attribute.CaseId, attribute.Rules, attribute.Phase));
                    }
                }
            }
        }

        return found;
    }

    private static Type[] TypesOf(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            throw new CatalogueException(
                $"Cannot read the types of {assembly.GetName().Name}: " +
                string.Join("; ", exception.LoaderExceptions.Select(e => e?.Message)));
        }
    }
}

/// <summary>The checks that tie the tests to the rules document.</summary>
public static class CatalogueChecks
{
    /// <summary>Scans the assemblies and runs the checks.</summary>
    public static CheckReport Run(
        RuleCatalogue catalogue,
        IEnumerable<Assembly> assemblies,
        PendingList pending,
        GateList gate) =>
        Run(catalogue, TestScanner.Scan(assemblies), pending, gate);

    /// <summary>Runs the checks over tests already found.</summary>
    public static CheckReport Run(
        RuleCatalogue catalogue,
        IReadOnlyList<DeclaredTest> tests,
        PendingList pending,
        GateList gate)
    {
        var findings = new List<Finding>();

        void Fail(FindingKind kind, string message, string? phase = null) =>
            findings.Add(new Finding(kind, phase, true, message));

        // Always failures: tests that name what does not exist.
        foreach (var test in tests)
        {
            foreach (var rule in test.Rules.Where(r => !catalogue.HasRule(r)))
            {
                Fail(FindingKind.UnknownRule, $"{test.Location} names rule {rule}, which does not exist.");
            }

            if (test.CaseId is null)
            {
                continue;
            }

            var definition = catalogue.FindCase(test.CaseId);
            if (definition is null)
            {
                Fail(FindingKind.UnknownCase, $"{test.Location} names case {test.CaseId}, which does not exist.");
                continue;
            }

            if (test.Phase is null || !definition.Phases.Contains(test.Phase))
            {
                Fail(
                    FindingKind.PhaseNotInCase,
                    $"{test.Location} names phase {test.Phase} of case {test.CaseId}, which lists {string.Join(", ", definition.Phases)}.");
            }

            foreach (var rule in test.Rules.Where(r => catalogue.HasRule(r) && !definition.Rules.Contains(r)))
            {
                Fail(
                    FindingKind.RuleNotInCase,
                    $"{test.Location} names rule {rule}, which case {test.CaseId} does not list.");
            }
        }

        // Always failures: pending entries that match nothing.
        foreach (var (caseId, phase) in pending.Entries.OrderBy(e => e.CaseId, StringComparer.Ordinal).ThenBy(e => Phases.Order(e.Phase)))
        {
            var definition = catalogue.FindCase(caseId);
            if (definition is null || !definition.Phases.Contains(phase))
            {
                Fail(FindingKind.PendingUnknown, $"The pending list names {caseId} phase {phase}, which does not exist.");
            }
            else if (!tests.Any(t => t.CaseId == caseId && t.Phase == phase))
            {
                Fail(FindingKind.PendingWithoutTest, $"The pending list names {caseId} phase {phase}, which has no test.");
            }
        }

        // Gate findings: failures for enforced phases, reported for the others.
        var running = tests.Where(t => t.CaseId is null || !pending.IsPending(t.CaseId, t.Phase ?? "0")).ToList();
        foreach (var phase in Phases.All)
        {
            var enforced = gate.IsEnforced(phase);
            void Gate(FindingKind kind, string message) =>
                findings.Add(new Finding(kind, phase, enforced, message));

            foreach (var definition in catalogue.Cases.Where(c => c.Phases.Contains(phase)))
            {
                var forPhase = tests.Where(t => t.CaseId == definition.Id && t.Phase == phase).ToList();
                if (forPhase.Count == 0)
                {
                    Gate(FindingKind.CaseWithoutTest, $"Case {definition.Id} has no test for phase {phase}.");
                }
                else if (pending.IsPending(definition.Id, phase))
                {
                    Gate(FindingKind.CasePending, $"Case {definition.Id} is pending for phase {phase}.");
                }
            }

            foreach (var rule in catalogue.Rules)
            {
                var earliest = catalogue.EarliestPhase(rule.Id);
                if (earliest is null || Phases.Order(earliest) > Phases.Order(phase))
                {
                    continue;
                }

                if (!running.Any(t => t.Rules.Contains(rule.Id)))
                {
                    Gate(FindingKind.RuleWithoutTest, $"Rule {rule.Id} is due by phase {phase} and has no test that runs.");
                }
            }
        }

        return new CheckReport(catalogue.Rules.Count, catalogue.Cases.Count, tests.Count, findings, gate);
    }
}
