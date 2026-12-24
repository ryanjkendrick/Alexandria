using Alexandria.Testing;

namespace Alexandria.Replication.Tests;

/// <summary>
/// Ties the tests to the rules document and the decision log: every test names rules, cases and decisions that exist, and the gate
/// of each enforced phase has a passing test for everything due.
/// </summary>
public class CatalogueMetaTests
{
    [Fact]
    public void Tests_cover_the_rules_document_as_far_as_the_gate_requires()
    {
        var catalogue = RuleCatalogue.Load();
        var report = CatalogueChecks.Run(catalogue, TestAssemblies.All, PendingList.Load(), GateList.Load(), DecisionLog.Load(), Catalogue.ContractWorld.Holds);

        var summary = report.Summarise();
        TestContext.Current.TestOutputHelper?.WriteLine(summary);

        Assert.True(report.Failures.Count == 0, summary);
    }
}
