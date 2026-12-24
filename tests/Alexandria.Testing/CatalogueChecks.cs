using System.Reflection;

namespace Alexandria.Testing;

/// <summary>
/// The checks that tie the tests to the rules document and, where a test is attached to a subject of a
/// package, to the decision log. With no log given, no decision exists. Given what makes the contract's world of
/// sites, they also hold the mark of a test that asks the product alone to what the test does (decision 121).
/// </summary>
public static class CatalogueChecks
{
    /// <summary>Scans the assemblies and runs the checks.</summary>
    public static CheckReport Run(
        RuleCatalogue catalogue,
        IEnumerable<Assembly> assemblies,
        PendingList pending,
        GateList gate,
        DecisionLog? decisions = null,
        Func<MemberInfo, bool>? contractWorld = null) =>
        Run(catalogue, TestScanner.Scan(assemblies), pending, gate, decisions, contractWorld);

    /// <summary>Runs the checks over tests already found.</summary>
    public static CheckReport Run(
        RuleCatalogue catalogue,
        IReadOnlyList<DeclaredTest> tests,
        PendingList pending,
        GateList gate,
        DecisionLog? decisions = null,
        Func<MemberInfo, bool>? contractWorld = null) =>
        Run(catalogue, new ScanResult(tests, []), pending, gate, decisions, contractWorld);

    /// <summary>Runs the checks over a scan.</summary>
    public static CheckReport Run(
        RuleCatalogue catalogue,
        ScanResult scan,
        PendingList pending,
        GateList gate,
        DecisionLog? decisions = null,
        Func<MemberInfo, bool>? contractWorld = null)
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

            // The mark is true both ways: no marked test uses the contract's world, which the model could answer for,
            // and no test of a subject passes for one compared with the model when it asks the product alone.
            if (contractWorld is not null && test.Method is not null && (test.ProductOnly || test.Subject is not null))
            {
                var world = TestReach.Find(test.Method, contractWorld);
                if (test.ProductOnly && world is not null)
                {
                    Fail(FindingKind.ProductOnlyReachesTheWorld, $"{test.Location} is marked as asking the product alone and reaches the contract's world of sites: {world}.");
                }
                else if (!test.ProductOnly && world is null)
                {
                    Fail(FindingKind.ProductOnlyNotMarked, $"{test.Location} reaches no world of the contract, so the reference model never answers it; mark it ProductOnly.");
                }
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

        // A case is convergence behaviour, which the model answers: the mark may stand on a case that waits, never on one that is closed.
        foreach (var group in tests.Where(t => t.CaseId is not null && t.Phase is not null).GroupBy(t => (CaseId: t.CaseId!, Phase: t.Phase!)))
        {
            if (group.All(t => t.ProductOnly) && !pending.IsPending(group.Key.CaseId, group.Key.Phase))
            {
                Fail(FindingKind.CaseProductOnly, $"Case {group.Key.CaseId} phase {group.Key.Phase} is not pending, and every test of it asks the product alone.");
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

        return new CheckReport(catalogue.Rules.Count, catalogue.Cases.Count, tests.Count, findings, gate, tests.Count(t => t.ProductOnly));
    }
}
