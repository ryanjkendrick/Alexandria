using System.Reflection;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Hosting;
using Alexandria.Testing;
using Xunit.v3;

namespace Alexandria.Replication.Tests.Catalogue;

/// <summary>
/// The mark of a test that asks the product alone (decision 121): a run against the reference model skips it, and
/// the meta-test holds it to what the test's code does.
/// </summary>
public class ProductOnlyTests
{
    private static readonly RuleCatalogue Catalogue = RuleCatalogue.Parse("""
        **A-1. First rule.** Text.

        ## Cases

        | Id | Case | Rules | Phase |
        |----|------|-------|-------|
        | C-001 | One | A-1 | 0 |
        """);

    [Theory]
    [InlineData("reference", true)]
    [InlineData(" Reference ", true)]
    [InlineData("sqlite", false)]
    [InlineData("postgres", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_a_run_against_the_reference_model_skips_a_marked_test_and_never_another(string? provider, bool skips)
    {
        Assert.Equal(skips ? ProductOnlyMark.SkipReason : null, ProductOnlyMark.Reason(marked: true, provider));
        Assert.Null(ProductOnlyMark.Reason(marked: false, provider));
    }

    // In whichever run this is, and whether or not that run ignores the pending list, which names neither.
    [Fact]
    public void Every_attribute_that_takes_the_mark_is_skipped_for_it_in_a_run_against_the_reference_model()
    {
        Assert.Equal(TestDatabases.ProviderVariable, ProductOnlyMark.ProviderVariable);
        var expected = TestDatabases.Selected == "reference" ? ProductOnlyMark.SkipReason : null;
        IFactAttribute[] marked =
        [
            new CaseFactAttribute("C-000", "A-1") { ProductOnly = true },
            new CaseTheoryAttribute("C-000", "A-1") { ProductOnly = true },
            new SubjectFactAttribute("P1A-1/on-no-list", "A-1") { ProductOnly = true },
            new SubjectTheoryAttribute("P1A-1/on-no-list", "A-1") { ProductOnly = true },
        ];
        Assert.All(marked, a => Assert.Equal(expected, a.Skip));
        Assert.Null(((IFactAttribute)new SubjectFactAttribute("P1A-1/on-no-list", "A-1")).Skip);
    }

    [Theory]
    [InlineData(nameof(Samples.Directly))]
    [InlineData(nameof(Samples.AfterAnAwait))]
    [InlineData(nameof(Samples.InALambda))]
    [InlineData(nameof(Samples.ByAHelper))]
    [InlineData(nameof(Samples.ByAStaticField))]
    [InlineData(nameof(Samples.ThroughAnInterface))]
    public void A_marked_test_that_reaches_the_contracts_world_fails_and_one_not_marked_does_not(string sample)
    {
        Assert.Equal(FindingKind.ProductOnlyReachesTheWorld, Assert.Single(Check(sample, marked: true).Failures).Kind);
        Assert.Empty(Check(sample, marked: false).Failures);
    }

    [Fact]
    public void A_test_of_a_subject_that_asks_the_product_alone_fails_where_it_is_not_marked()
    {
        Assert.Equal(FindingKind.ProductOnlyNotMarked, Assert.Single(Check(nameof(Samples.TheProductAlone), marked: false).Failures).Kind);
        var report = Check(nameof(Samples.TheProductAlone), marked: true);
        Assert.Empty(report.Failures);
        Assert.Contains("1 tests ask the product alone", report.Summarise(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_case_every_test_of_which_asks_the_product_alone_may_only_be_pending()
    {
        var marked = new DeclaredTest("Marked", "C-001", ["A-1"], "0") { ProductOnly = true };
        var other = new DeclaredTest("Other", "C-001", ["A-1"], "0");

        Assert.Equal(FindingKind.CaseProductOnly, Assert.Single(Run([marked], "")).Kind);
        Assert.Empty(Run([marked], "C-001 0"));
        Assert.Empty(Run([marked, other], ""));

        static IReadOnlyList<Finding> Run(IReadOnlyList<DeclaredTest> tests, string pending) =>
            CatalogueChecks.Run(Catalogue, tests, PendingList.Parse(pending), GateList.None).Failures;
    }

    private static CheckReport Check(string sample, bool marked) =>
        CatalogueChecks.Run(
            Catalogue,
            [
                new DeclaredTest(sample, null, ["A-1"], "1A")
                {
                    Subject = "P1A-1/a-file",
                    ProductOnly = marked,
                    Method = typeof(Samples).GetMethod(sample, BindingFlags.Public | BindingFlags.Instance)!,
                },
            ],
            PendingList.Parse(""),
            GateList.None,
            contractWorld: ContractWorld.Holds);

    /// <summary>Tests as they could be written, never run: only their compiled code is read.</summary>
    private sealed class Samples
    {
        private interface IAsks
        {
            Task Ask();
        }

        public void TheProductAlone() => Assert.NotNull(TestDatabases.Provider);

        public void Directly() => Assert.NotNull(Simulations.Factory);

        public async Task AfterAnAwait()
        {
            await Task.Yield();
            await using var w = await SpecWorld.TwoSites();
        }

        public void InALambda()
        {
            Func<Task> asks = async () => await SpecWorld.TwoSites();
            Assert.NotNull(asks);
        }

        public Task ByAHelper() => Helper(null!);

        public void ByAStaticField() => Assert.NotNull(Holder.World);

        public Task ThroughAnInterface()
        {
            IAsks asks = new Asks();
            return asks.Ask();
        }

        private static async Task Helper(ISimulation world) => await world.Act(new Settle());

        private static class Holder
        {
            public static readonly Task<SpecWorld> World = SpecWorld.TwoSites();
        }

        private sealed class Asks : IAsks
        {
            public Task Ask() => SpecWorld.TwoSites();
        }
    }
}
