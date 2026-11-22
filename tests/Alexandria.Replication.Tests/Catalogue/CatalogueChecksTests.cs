using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Catalogue;

public class CatalogueChecksTests
{
    private static readonly RuleCatalogue Catalogue = RuleCatalogue.Parse("""
        **A-1. First rule.** Text.

        **A-2. Second rule.** Text.

        **A-3. Third rule.** Text.

        ## Cases

        | Id | Case | Rules | Phase |
        |----|------|-------|-------|
        | C-001 | One | A-1 | 0 |
        | C-002 | Two | A-1, A-2 | 0, 1B |
        | C-003 | Three | A-3 | 1A |
        """);

    private static CheckReport Run(FakeAssembly assembly, PendingList? pending = null, GateList? gate = null) =>
        CatalogueChecks.Run(Catalogue, [assembly.Build()], pending ?? PendingList.Empty, gate ?? GateList.None);

    private static FakeAssembly Complete() => new FakeAssembly()
        .CaseFact("C-001", ["A-1"])
        .CaseFact("C-002", ["A-1", "A-2"])
        .CaseTheory("C-002", ["A-2"], "1B")
        .CaseFact("C-003", ["A-3"], "1A");

    [Fact]
    public void A_complete_assembly_has_no_findings_at_any_gate()
    {
        var report = Run(Complete(), gate: GateList.Of("0", "1A", "1B", "2", "3"));

        Assert.Equal(4, report.TestsFound);
        Assert.Empty(report.Failures);
        Assert.DoesNotContain(report.Findings, f => f.Phase is "0" or "1A" or "1B");
    }

    [Fact]
    public void A_test_naming_a_rule_that_does_not_exist_fails_even_without_a_gate()
    {
        var report = Run(new FakeAssembly().RuleFact("A-1", "Z-9"));

        Assert.Contains(report.Failures, f => f.Kind == FindingKind.UnknownRule && f.Message.Contains("Z-9"));
    }

    [Fact]
    public void A_test_naming_a_case_that_does_not_exist_fails()
    {
        var report = Run(new FakeAssembly().CaseFact("C-099", ["A-1"]));

        Assert.Contains(report.Failures, f => f.Kind == FindingKind.UnknownCase && f.Message.Contains("C-099"));
    }

    [Fact]
    public void A_case_test_naming_a_rule_its_case_does_not_list_fails()
    {
        var report = Run(new FakeAssembly().CaseTheory("C-001", ["A-1", "A-2"]));

        var failure = Assert.Single(report.Failures, f => f.Kind == FindingKind.RuleNotInCase);
        Assert.Contains("A-2", failure.Message);
    }

    [Fact]
    public void A_case_test_naming_a_phase_its_case_does_not_list_fails()
    {
        var report = Run(new FakeAssembly().CaseFact("C-001", ["A-1"], "2"));

        Assert.Contains(report.Failures, f => f.Kind == FindingKind.PhaseNotInCase);
    }

    [Fact]
    public void A_pending_entry_for_a_case_that_does_not_exist_fails()
    {
        var report = Run(Complete(), PendingList.Parse("C-099 0"));

        Assert.Contains(report.Failures, f => f.Kind == FindingKind.PendingUnknown);
    }

    [Fact]
    public void A_pending_entry_for_a_phase_the_case_does_not_list_fails()
    {
        var report = Run(Complete(), PendingList.Parse("C-001 1A"));

        Assert.Contains(report.Failures, f => f.Kind == FindingKind.PendingUnknown);
    }

    [Fact]
    public void A_pending_entry_with_no_test_fails()
    {
        var report = Run(new FakeAssembly().CaseFact("C-001", ["A-1"]), PendingList.Parse("C-002 1B"));

        Assert.Contains(report.Failures, f => f.Kind == FindingKind.PendingWithoutTest);
    }

    [Fact]
    public void A_pending_entry_that_matches_a_test_is_accepted()
    {
        var report = Run(Complete(), PendingList.Parse("C-002 1B"));

        Assert.Empty(report.Failures);
    }

    [Fact]
    public void An_enforced_phase_fails_on_a_case_without_a_test_and_on_a_rule_without_a_test()
    {
        var report = Run(new FakeAssembly().CaseFact("C-001", ["A-1"]), gate: GateList.Of("0"));

        var caseFailure = Assert.Single(report.Failures, f => f.Kind == FindingKind.CaseWithoutTest);
        Assert.Contains("C-002", caseFailure.Message);
        var ruleFailure = Assert.Single(report.Failures, f => f.Kind == FindingKind.RuleWithoutTest);
        Assert.Contains("A-2", ruleFailure.Message);
        Assert.DoesNotContain(report.Failures, f => f.Message.Contains("A-3"));
    }

    [Fact]
    public void An_enforced_phase_fails_on_a_pending_test()
    {
        var report = Run(Complete(), PendingList.Parse("C-001 0"), GateList.Of("0"));

        Assert.Contains(report.Failures, f => f.Kind == FindingKind.CasePending && f.Message.Contains("C-001"));
        Assert.DoesNotContain(report.Failures, f => f.Kind == FindingKind.RuleWithoutTest);
    }

    [Fact]
    public void A_rule_whose_only_test_is_pending_counts_as_untested_at_an_enforced_gate()
    {
        var report = Run(
            new FakeAssembly().CaseFact("C-003", ["A-3"], "1A"),
            PendingList.Parse("C-003 1A"),
            GateList.Of("1A"));

        Assert.Contains(report.Failures, f => f.Kind == FindingKind.RuleWithoutTest && f.Message.Contains("A-3"));
    }

    [Fact]
    public void A_later_phase_is_reported_with_counts_and_does_not_fail()
    {
        var report = Run(Complete().CaseFact("C-001", ["A-1"]).RuleFact("A-1"), gate: GateList.Of("0"));
        var empty = Run(new FakeAssembly(), gate: GateList.Of("0"));

        Assert.Empty(report.Failures);
        Assert.All(empty.Failures, f => Assert.Equal("0", f.Phase));
        Assert.Contains(empty.Reported, f => f.Phase == "1A" && f.Kind == FindingKind.CaseWithoutTest);
        Assert.Contains("Phase 1A (reported)", empty.Summarise());
        Assert.Contains("Phase 0 (enforced)", empty.Summarise());
    }

    [Fact]
    public void With_no_gate_everything_missing_is_reported_and_nothing_fails()
    {
        var report = Run(new FakeAssembly());

        Assert.Empty(report.Failures);
        Assert.Equal(3, report.CasesRead);
        Assert.Equal(3, report.RulesRead);
        Assert.Equal(2, report.Findings.Count(f => f.Kind == FindingKind.CaseWithoutTest && f.Phase == "0"));
        Assert.Equal(2, report.Findings.Count(f => f.Kind == FindingKind.RuleWithoutTest && f.Phase == "0"));
    }

    [Fact]
    public void The_checks_work_across_several_assemblies()
    {
        var first = new FakeAssembly().CaseFact("C-001", ["A-1"]).Build();
        var second = new FakeAssembly().CaseFact("C-002", ["A-1", "A-2"]).Build();

        var report = CatalogueChecks.Run(Catalogue, [first, second], PendingList.Empty, GateList.Of("0"));

        Assert.Empty(report.Failures);
        Assert.Equal(2, report.TestsFound);
    }

    [Fact]
    public void Rule_tests_and_rule_theories_count_for_their_rules()
    {
        var report = Run(new FakeAssembly().RuleFact("A-1").RuleTheory("A-2"), gate: GateList.Of("0"));

        Assert.DoesNotContain(report.Failures, f => f.Kind == FindingKind.RuleWithoutTest);
    }

    [Fact]
    public void Attributes_emit_the_case_rule_and_phase_traits()
    {
        var caseFact = new CaseFactAttribute("C-002", "A-1", "A-2") { Phase = "1B" };
        var ruleTheory = new RuleTheoryAttribute("A-1");

        Assert.Equal(
            [("Case", "C-002"), ("Rule", "A-1"), ("Rule", "A-2"), ("Phase", "1B")],
            caseFact.GetTraits().Select(t => (t.Key, t.Value)));
        Assert.Equal([("Rule", "A-1")], ruleTheory.GetTraits().Select(t => (t.Key, t.Value)));
        Assert.Equal("0", new CaseTheoryAttribute("C-001", "A-1").Phase);
        Assert.Null(caseFact.Skip);
    }
}
