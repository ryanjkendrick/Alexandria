using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Catalogue;

/// <summary>
/// Tests attached to a subject of a package (decision 118): checked, listed as pending and held to the
/// gate as tests of a case are.
/// </summary>
public class PackageSubjectTests
{
    private const string Subject = "P1A-1/a-file";

    private static readonly RuleCatalogue Catalogue = RuleCatalogue.Parse("""
        **A-1. First rule.** Text.

        ## Cases

        | Id | Case | Rules | Phase |
        |----|------|-------|-------|
        | C-001 | One | A-1 | 0 |
        """);

    private static readonly DecisionLog Log = DecisionLog.Parse("""
        | No. | Date | Decision | Why |
        |-----|------|----------|-----|
        | 7 | 2026-01-01 | Something. | Because |
        """);

    private static CheckReport Run(FakeAssembly assembly, string pending = "", GateList? gate = null) =>
        CatalogueChecks.Run(Catalogue, [assembly.Build()], PendingList.Parse(pending), gate ?? GateList.None, Log);

    [Fact]
    public void A_subject_test_that_names_a_rule_or_a_decision_that_exists_is_accepted()
    {
        var report = Run(new FakeAssembly().SubjectFact(Subject, ["A-1"]).SubjectFact(Subject, ["7"]));

        Assert.Equal(2, report.TestsFound);
        Assert.Empty(report.Failures);
    }

    [Fact]
    public void A_pending_subject_with_no_test_fails()
    {
        var report = Run(new FakeAssembly().SubjectFact("P1A-1/another", ["7"]), Subject + " 1A");

        var failure = Assert.Single(report.Failures);
        Assert.Equal(FindingKind.PendingWithoutTest, failure.Kind);
        Assert.Contains(Subject, failure.Message);
    }

    [Theory]
    [InlineData("P1A-1/a-file 0")]
    [InlineData("P1A-1/A_File 1A")]
    [InlineData("P1A/a-file 1A")]
    [InlineData("P1A-1 1A")]
    public void A_pending_line_that_is_no_subject_of_a_package_of_its_phase_fails(string line)
    {
        var report = Run(new FakeAssembly().SubjectFact(Subject, ["7"]), line);

        Assert.Equal(FindingKind.PendingUnknown, Assert.Single(report.Failures).Kind);
    }

    [Fact]
    public void A_subject_test_naming_a_rule_that_does_not_exist_fails()
    {
        var report = Run(new FakeAssembly().SubjectFact(Subject, ["7", "Z-9"]));

        var failure = Assert.Single(report.Failures);
        Assert.Equal(FindingKind.UnknownRule, failure.Kind);
        Assert.Contains("Z-9", failure.Message);
    }

    [Fact]
    public void A_subject_test_naming_a_decision_that_is_not_in_the_log_fails()
    {
        var report = Run(new FakeAssembly().SubjectFact(Subject, ["A-1", "8"]));

        var failure = Assert.Single(report.Failures);
        Assert.Equal(FindingKind.UnknownDecision, failure.Kind);
        Assert.Contains("decision 8", failure.Message);
    }

    [Fact]
    public void A_subject_test_that_holds_nothing_fails()
    {
        var report = Run(new FakeAssembly().SubjectFact(Subject, []));

        Assert.Equal(FindingKind.NoRules, Assert.Single(report.Failures).Kind);
    }

    [Fact]
    public void A_subject_that_is_not_written_as_one_fails()
    {
        var report = Run(new FakeAssembly().SubjectFact("the file", ["7"]));

        Assert.Equal(FindingKind.UnknownSubject, Assert.Single(report.Failures).Kind);
    }

    [Fact]
    public void A_subject_test_skipped_by_anything_but_the_list_fails()
    {
        var report = Run(new FakeAssembly().SubjectFact(Subject, ["7"], ("Skip", "not today")));

        Assert.Equal(FindingKind.SkipDeclared, Assert.Single(report.Failures).Kind);
    }

    [Fact]
    public void A_pending_subject_is_reported_before_its_phases_gate_and_fails_from_it_on()
    {
        var assembly = new FakeAssembly().SubjectFact(Subject, ["7"]).CaseFact("C-001", ["A-1"]);

        var before = Run(assembly, Subject + " 1A", GateList.Of("0"));
        Assert.Empty(before.Failures);
        Assert.Equal("1A", Assert.Single(before.Reported, f => f.Kind == FindingKind.SubjectPending).Phase);
        Assert.Contains(Subject, before.Summarise());

        var after = Run(assembly, Subject + " 1A", GateList.Of("0", "1A"));
        Assert.Equal(FindingKind.SubjectPending, Assert.Single(after.Failures).Kind);
        Assert.Empty(Run(assembly, gate: GateList.Of("0", "1A")).Failures);
    }

    [Fact]
    public void A_pending_subject_test_does_not_count_for_its_rule()
    {
        var report = Run(new FakeAssembly().SubjectFact(Subject, ["A-1"]), Subject + " 1A");

        Assert.Contains(report.Findings, f => f.Kind == FindingKind.RuleWithoutTest);
        Assert.DoesNotContain(Run(new FakeAssembly().SubjectFact(Subject, ["A-1"])).Findings, f => f.Kind == FindingKind.RuleWithoutTest);
    }

    [Fact]
    public void A_subject_test_runs_unless_its_own_subject_is_on_the_list()
    {
        var pending = PendingList.Parse(Subject + " 1A");

        Assert.StartsWith("Pending: " + Subject, PendingSkip.Reason(pending, Subject, "1A"), StringComparison.Ordinal);
        Assert.Null(PendingSkip.Reason(pending, "P1A-1/another", "1A"));
        Assert.Null(((Xunit.v3.IFactAttribute)new SubjectFactAttribute("P1A-1/on-no-list", "7")).Skip);
        Assert.Null(((Xunit.v3.IFactAttribute)new SubjectTheoryAttribute("P1A-1/on-no-list", "7")).Skip);
    }

    [Fact]
    public void Subject_attributes_emit_the_subject_rule_decision_and_phase_traits()
    {
        (string, string)[] expected = [("Decision", "7"), ("Phase", "1A"), ("Rule", "A-1"), ("Subject", Subject)];

        Assert.Equal(expected, new SubjectFactAttribute(Subject, "A-1", "7").GetTraits().Select(t => (t.Key, t.Value)).Order());
        Assert.Equal(expected, new SubjectTheoryAttribute(Subject, "A-1", "7").GetTraits().Select(t => (t.Key, t.Value)).Order());
    }

    [Fact]
    public void Reads_the_real_decision_log()
    {
        var log = DecisionLog.Load();

        Assert.True(log.Has("1"));
        Assert.True(log.Has("118"));
        Assert.False(log.Has("0"));
        Assert.Throws<CatalogueException>(() => DecisionLog.Parse("no table"));
    }
}
