using System.Reflection;

namespace Alexandria.Testing;

/// <summary>
/// The checks that tie the tests to the rules document and, where a test is attached to a subject of a
/// package, to the decision log. With no log given, no decision exists.
/// </summary>
public static class CatalogueChecks
{
    /// <summary>Scans the assemblies and runs the checks.</summary>
    public static CheckReport Run(
        RuleCatalogue catalogue,
        IEnumerable<Assembly> assemblies,
        PendingList pending,
        GateList gate,
        DecisionLog? decisions = null) =>
        Run(catalogue, TestScanner.Scan(assemblies), pending, gate, decisions);

    /// <summary>Runs the checks over tests already found.</summary>
    public static CheckReport Run(
        RuleCatalogue catalogue,
        IReadOnlyList<DeclaredTest> tests,
        PendingList pending,
        GateList gate,
        DecisionLog? decisions = null) =>
        Run(catalogue, new ScanResult(tests, []), pending, gate, decisions);

    /// <summary>Runs the checks over a scan.</summary>
    public static CheckReport Run(
        RuleCatalogue catalogue,
        ScanResult scan,
        PendingList pending,
        GateList gate,
        DecisionLog? decisions = null)
    {
        var tests = scan.Tests;
        var log = decisions ?? DecisionLog.Empty;
        var findings = new List<Finding>();

        void Fail(FindingKind kind, string message) =>
            findings.Add(new Finding(kind, null, true, message));

        foreach (var problem in scan.Problems)
        {
            Fail(problem.Kind, problem.Message);
        }

        // Always failures: tests that name what does not exist or is withdrawn.
        foreach (var test in tests)
        {
            foreach (var rule in test.Rules)
            {
                if (!catalogue.HasRule(rule))
                {
                    Fail(FindingKind.UnknownRule, $"{test.Location} names rule {rule}, which does not exist.");
                }
                else if (catalogue.IsWithdrawnRule(rule))
                {
                    Fail(FindingKind.WithdrawnRule, $"{test.Location} names rule {rule}, which is withdrawn.");
                }
            }

            foreach (var decision in test.Decisions.Where(d => !log.Has(d)))
            {
                Fail(FindingKind.UnknownDecision, $"{test.Location} names decision {decision}, which is not in the log.");
            }

            if (test.Subject is not null && PackageSubject.PhaseOf(test.Subject) is null)
            {
                Fail(FindingKind.UnknownSubject, $"{test.Location} names subject {test.Subject}; a subject is 'package/subject', as P1A-1/sqlite-file.");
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

            if (definition.IsWithdrawn)
            {
                Fail(FindingKind.WithdrawnCase, $"{test.Location} names case {test.CaseId}, which is withdrawn.");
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
            if (PackageSubject.IsSubject(caseId))
            {
                if (PackageSubject.PhaseOf(caseId) != phase)
                {
                    Fail(FindingKind.PendingUnknown, $"The pending list names {caseId} phase {phase}, which is not a subject of a package of that phase.");
                }
                else if (!tests.Any(t => t.Subject == caseId))
                {
                    Fail(FindingKind.PendingWithoutTest, $"The pending list names {caseId} phase {phase}, which has no test.");
                }
                else
                {
                    findings.Add(new Finding(FindingKind.SubjectPending, phase, gate.IsEnforced(phase), $"Subject {caseId} is pending for phase {phase}."));
                }

                continue;
            }

            var definition = catalogue.FindCase(caseId);
            if (definition is { IsWithdrawn: true })
            {
                Fail(FindingKind.WithdrawnCase, $"The pending list names {caseId} phase {phase}, but {caseId} is withdrawn.");
            }
            else if (definition is null || !definition.Phases.Contains(phase))
            {
                Fail(FindingKind.PendingUnknown, $"The pending list names {caseId} phase {phase}, which does not exist.");
            }
            else if (!tests.Any(t => t.CaseId == caseId && t.Phase == phase))
            {
                Fail(FindingKind.PendingWithoutTest, $"The pending list names {caseId} phase {phase}, which has no test.");
            }
        }

        // Gate findings: failures for enforced phases, reported for the others. Withdrawn rules and
        // cases are required by nothing.
        var running = tests.Where(t => (t.CaseId ?? t.Subject) is not { } id || !pending.IsPending(id, t.Phase ?? "0")).ToList();
        foreach (var phase in Phases.All)
        {
            var enforced = gate.IsEnforced(phase);

            foreach (var definition in catalogue.LiveCases.Where(c => c.Phases.Contains(phase)))
            {
                var forPhase = tests.Where(t => t.CaseId == definition.Id && t.Phase == phase).ToList();
                if (forPhase.Count == 0)
                {
                    findings.Add(new Finding(FindingKind.CaseWithoutTest, phase, enforced, $"Case {definition.Id} has no test for phase {phase}."));
                }
                else if (pending.IsPending(definition.Id, phase))
                {
                    findings.Add(new Finding(FindingKind.CasePending, phase, enforced, $"Case {definition.Id} is pending for phase {phase}."));
                }
            }

            foreach (var rule in catalogue.LiveRules)
            {
                var earliest = catalogue.EarliestPhase(rule.Id) ?? Phases.All[0];
                if (Phases.Order(earliest) > Phases.Order(phase))
                {
                    continue;
                }

                if (!running.Any(t => t.Rules.Contains(rule.Id)))
                {
                    findings.Add(new Finding(
                        FindingKind.RuleWithoutTest,
                        phase,
                        enforced,
                        $"Rule {rule.Id} is due by phase {phase} and has no test that runs.",
                        Repeat: earliest != phase));
                }
            }
        }

        return new CheckReport(catalogue.Rules.Count, catalogue.Cases.Count, tests.Count, findings, gate);
    }
}
