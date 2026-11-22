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
            GateList.Of("0", "1A"));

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

    private static readonly RuleCatalogue WithWithdrawn = RuleCatalogue.Parse("""
        **A-1. First rule.** Text.

        **A-2. Withdrawn.** Gone.

        **A-3. Third rule.** Text.

        ## Cases

        | Id | Case | Rules | Phase |
        |----|------|-------|-------|
        | C-001 | One | A-1 | 0 |
        | C-002 | Two | A-2 | withdrawn |
        | C-003 | Three | A-3 | 1A |
        """);

    [Fact]
    public void A_test_naming_a_withdrawn_rule_fails()
    {
        var tests = new List<DeclaredTest> { new("X.T", null, ["A-2"], null) };

        var report = CatalogueChecks.Run(WithWithdrawn, tests, PendingList.Empty, GateList.None);

        var failure = Assert.Single(report.Failures, f => f.Kind == FindingKind.WithdrawnRule);
        Assert.Contains("A-2", failure.Message);
    }

    [Fact]
    public void A_test_or_a_pending_entry_naming_a_withdrawn_case_fails()
    {
        var tests = new List<DeclaredTest> { new("X.T", "C-002", ["A-2"], "0") };

        var report = CatalogueChecks.Run(WithWithdrawn, tests, PendingList.Parse("C-002 0"), GateList.None);

        Assert.Equal(2, report.Failures.Count(f => f.Kind == FindingKind.WithdrawnCase));
    }

    [Fact]
    public void Withdrawn_rules_and_cases_are_required_by_no_gate()
    {
        var tests = new List<DeclaredTest>
        {
            new("X.One", "C-001", ["A-1"], "0"),
            new("X.Three", "C-003", ["A-3"], "1A"),
        };

        var report = CatalogueChecks.Run(WithWithdrawn, tests, PendingList.Empty, GateList.Of("0", "1A", "1B", "2", "3"));

        Assert.Empty(report.Failures);
    }

    [Fact]
    public void A_rule_with_no_case_is_held_from_phase_zero()
    {
        var catalogue = RuleCatalogue.Parse("""
            **A-1. Covered.** Text.

            **A-2. Alone.** Text.

            ## Cases

            | Id | Case | Rules | Phase |
            |----|------|-------|-------|
            | C-001 | One | A-1 | 1B |
            """);

        var report = CatalogueChecks.Run(
            catalogue, new List<DeclaredTest> { new("X.T", "C-001", ["A-1"], "1B") }, PendingList.Empty, GateList.Of("0"));

        var failure = Assert.Single(report.Failures);
        Assert.Equal(FindingKind.RuleWithoutTest, failure.Kind);
        Assert.Contains("A-2", failure.Message);
    }

    [Fact]
    public void The_summary_counts_each_rule_once_at_its_earliest_phase()
    {
        var report = Run(new FakeAssembly());

        var summary = report.Summarise();

        Assert.Contains("Phase 0 (reported): 2 cases without a test, 0 cases pending, 2 rules first due here", summary);
        Assert.Contains("Phase 1A (reported): 1 cases without a test, 0 cases pending, 1 rules first due here", summary);
        Assert.Contains("Phase 3 (reported): 0 cases without a test, 0 cases pending, 0 rules first due here", summary);
        Assert.Equal(3, report.Findings.Count(f => f.Kind == FindingKind.RuleWithoutTest && f.Phase == "1A"));
    }

    [Fact]
    public void A_catalogue_test_with_a_skipping_argument_is_a_failure_and_does_not_count()
    {
        foreach (var (name, value) in new (string, object)[]
        {
            ("Skip", "later"), ("SkipWhen", "Anything"), ("SkipUnless", "Anything"), ("SkipType", typeof(string)),
            ("Explicit", true), ("SkipExceptions", new[] { typeof(Exception) }),
        })
        {
            var report = Run(new FakeAssembly().CaseFact("C-001", ["A-1"], named: (name, value)), gate: GateList.Of("0"));

            Assert.Contains(report.Failures, f => f.Kind == FindingKind.SkipDeclared && f.Message.Contains(name));
            Assert.Contains(report.Failures, f => f.Kind == FindingKind.CaseWithoutTest && f.Message.Contains("C-001"));
            Assert.Equal(0, report.TestsFound);
        }
    }

    [Fact]
    public void A_theory_that_skips_without_data_or_skips_a_data_row_is_a_failure()
    {
        var withoutData = Run(new FakeAssembly().CaseTheory("C-001", ["A-1"], named: ("SkipTestWithoutData", true)));
        var skippedRow = Run(new FakeAssembly().CaseTheory("C-001", ["A-1"], skippedDataRow: true));

        Assert.Contains(withoutData.Failures, f => f.Kind == FindingKind.SkipDeclared);
        Assert.Contains(skippedRow.Failures, f => f.Kind == FindingKind.SkipDeclared && f.Message.Contains("data row"));
        Assert.Equal(0, skippedRow.TestsFound);
    }

    [Theory]
    [InlineData(Host.Abstract)]
    [InlineData(Host.OpenGeneric)]
    [InlineData(Host.NonPublic)]
    public void A_catalogue_attribute_that_no_runnable_class_exposes_is_a_failure(Host host)
    {
        var report = Run(new FakeAssembly().CaseFact("C-001", ["A-1"], host: host), gate: GateList.Of("0"));

        Assert.Contains(report.Failures, f => f.Kind == FindingKind.UnreachableTest);
        Assert.Contains(report.Failures, f => f.Kind == FindingKind.CaseWithoutTest && f.Message.Contains("C-001"));
    }

    [Fact]
    public void A_catalogue_attribute_in_an_abstract_class_a_concrete_class_inherits_is_run()
    {
        var report = Run(new FakeAssembly().CaseFact("C-001", ["A-1"], host: Host.InheritedByConcrete));

        Assert.DoesNotContain(report.Failures, f => f.Kind == FindingKind.UnreachableTest);
        Assert.Equal(1, report.TestsFound);
    }

    [Fact]
    public void A_catalogue_attribute_with_no_rules_is_a_failure()
    {
        var report = Run(new FakeAssembly().RuleFact().CaseFact("C-001", []));

        Assert.Equal(2, report.Failures.Count(f => f.Kind == FindingKind.NoRules));
    }

    [Fact]
    public void Setting_a_phase_does_not_replace_an_explicit_skip_and_pending_is_read_at_the_interface()
    {
        var attribute = new CaseFactAttribute("C-001", "A-1") { Skip = "by hand", Phase = "1B" };

        Assert.Equal("by hand", attribute.Skip);
        Assert.Equal("by hand", ((Xunit.v3.IFactAttribute)attribute).Skip);
        Assert.Equal("1B", attribute.Phase);
    }

    [Theory]
    [InlineData(Host.OverriddenWithoutAttribute)]
    [InlineData(Host.OverriddenWithAttribute)]
    public void An_override_is_run_by_xunit_whether_or_not_it_repeats_the_attribute(Host host)
    {
        var report = Run(new FakeAssembly().CaseFact("C-001", ["A-1"], host: host), gate: GateList.Of("0"));

        Assert.DoesNotContain(report.Failures, f => f.Kind == FindingKind.UnreachableTest);
        Assert.DoesNotContain(report.Failures, f => f.Kind == FindingKind.CaseWithoutTest && f.Message.Contains("C-001"));
        Assert.Equal(1, report.TestsFound);
    }

    [Fact]
    public void A_skip_argument_on_an_overridden_attribute_is_still_found()
    {
        var report = Run(new FakeAssembly().CaseFact("C-001", ["A-1"], host: Host.OverriddenWithoutAttribute, named: ("Skip", "later")));

        Assert.Contains(report.Failures, f => f.Kind == FindingKind.SkipDeclared);
    }
}
