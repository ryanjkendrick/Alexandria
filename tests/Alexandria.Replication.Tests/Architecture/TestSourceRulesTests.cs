using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Architecture;

public class TestSourceRulesTests
{
    private static string ExceptionsPath =>
        Path.Combine(RepoLayout.Tests, "Alexandria.Replication.Tests", "Architecture", "skip-exceptions.txt");

    [Fact]
    public void No_test_skips_itself_at_run_time()
    {
        var exceptions = ExceptionList.Parse(File.ReadAllText(ExceptionsPath), 2, "skip-exceptions.txt");
        var hits = TestSourceRules.Files()
            .SelectMany(f => TestSourceRules.FindRuntimeSkips(f.Relative, f.Text)
                .Concat(TestSourceRules.ProjectOf(f.Relative) == "Alexandria.Testing"
                    ? []
                    : TestSourceRules.FindOtherSkipMechanisms(f.Relative, f.Text)))
            .ToList();

        var unexcused = hits.Where(h => !exceptions.Any(e => e[0] == h.File)).ToList();
        Assert.True(
            unexcused.Count == 0,
            string.Join(Environment.NewLine, unexcused.Select(h => $"tests/{h.File}({h.Line}): {h.What} skips or disables tests in a way reflection cannot see; list the case in pending-cases.txt instead, or list the file in skip-exceptions.txt with a reason.")));

        var stale = exceptions.Where(e => !hits.Any(h => h.File == e[0])).ToList();
        Assert.True(
            stale.Count == 0,
            string.Join(Environment.NewLine, stale.Select(e => $"skip-exceptions.txt lists {e[0]}, which no longer skips at run time.")));
    }

    [Fact]
    public void Every_project_that_uses_a_catalogue_attribute_is_in_the_meta_tests_assembly_list()
    {
        var listed = TestAssemblies.All.Select(a => a.GetName().Name).ToHashSet();

        var offenders = TestSourceRules.Files()
            .Where(f => TestSourceRules.ProjectOf(f.Relative) != "Alexandria.Testing")
            .SelectMany(f => TestSourceRules.FindCatalogueAttributeUses(f.Relative, f.Text))
            .Where(h => !listed.Contains(TestSourceRules.ProjectOf(h.File)))
            .ToList();

        Assert.True(
            offenders.Count == 0,
            string.Join(
                Environment.NewLine,
                offenders.Select(h => $"tests/{h.File}({h.Line}) uses {h.What}, but {TestSourceRules.ProjectOf(h.File)} is not in TestAssemblies, so the meta-test never sees it.")));
    }

    [Theory]
    [InlineData("Assert.Skip(\"later\");", "Assert.Skip")]
    [InlineData("Assert.SkipWhen(x, \"later\");", "Assert.SkipWhen")]
    [InlineData("Xunit.Assert.SkipUnless(x, \"later\");", "Assert.SkipUnless")]
    [InlineData("Assert\n    .Skip(\"later\");", "Assert.Skip")]
    [InlineData("using static Xunit.Assert;", "using static Xunit.Assert")]
    public void Finds_a_run_time_skip(string code, string what)
    {
        var hit = Assert.Single(TestSourceRules.FindRuntimeSkips("P/X.cs", code));

        Assert.Equal(what, hit.What);
    }

    [Theory]
    [InlineData("// Assert.Skip(\"later\");")]
    [InlineData("var s = \"Assert.Skip\";")]
    [InlineData("items.Skip(3);")]
    [InlineData("var x = MyAssert.Skip();")]
    public void Ignores_comments_strings_and_lookalikes(string code)
    {
        Assert.Empty(TestSourceRules.FindRuntimeSkips("P/X.cs", code));
    }

    [Theory]
    [InlineData("[CaseFact(\"C-001\", \"A-1\")]", "CaseFact")]
    [InlineData("[Alexandria.Testing.CaseTheory(\"C-001\", \"A-1\")]", "CaseTheory")]
    [InlineData("[RuleFact]", "RuleFact")]
    [InlineData("[Fact, RuleTheoryAttribute(\"A-1\")]", "RuleTheory")]
    public void Finds_a_catalogue_attribute_use(string code, string name)
    {
        var hit = Assert.Single(TestSourceRules.FindCatalogueAttributeUses("P/X.cs", code));

        Assert.Equal(name, hit.What);
    }

    [Theory]
    [InlineData("// [CaseFact(\"C-001\")]")]
    [InlineData("var t = typeof(CaseFactAttribute);")]
    [InlineData("var s = \"[RuleFact(1)]\";")]
    [InlineData("[Fact]")]
    public void Ignores_comments_strings_and_type_references(string code)
    {
        Assert.Empty(TestSourceRules.FindCatalogueAttributeUses("P/X.cs", code));
    }

    [Fact]
    public void A_file_belongs_to_the_first_directory_under_tests()
    {
        Assert.Equal("Alexandria.Core.Tests", TestSourceRules.ProjectOf("Alexandria.Core.Tests/Architecture/X.cs"));
    }

    [Theory]
    [InlineData("throw new SkipException(\"later\");", "SkipException")]
    [InlineData("catch (Xunit.Sdk.SkipException) { }", "SkipException")]
    [InlineData("var r = new TheoryDataRow(1) { Skip = \"later\" };", "TheoryDataRow file with Skip =")]
    [InlineData("var r = new TheoryDataRow(1) { Explicit = true };", "TheoryDataRow file with Explicit =")]
    [InlineData("[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]", "[assembly: Xunit.CollectionBehavior]")]
    [InlineData("[assembly: InternalsVisibleTo(\"X\"), Custom]", "[assembly: Custom]")]
    [InlineData("public sealed class Mine : BeforeAfterTestAttribute { }", "class deriving from BeforeAfterTestAttribute")]
    [InlineData("class Mine : Xunit.v3.BeforeAfterTestAttribute, IDisposable { }", "class deriving from BeforeAfterTestAttribute")]
    public void Finds_other_ways_a_test_can_be_disabled(string code, string what)
    {
        var hit = Assert.Single(TestSourceRules.FindOtherSkipMechanisms("P/X.cs", code));

        Assert.Equal(what, hit.What);
    }

    [Fact]
    public void Finds_the_dynamic_skip_marker_in_the_raw_text_even_inside_a_string()
    {
        var code = "var reason = \"" + TestSourceRules.DynamicSkipMarker + " later\";";

        var hit = Assert.Single(TestSourceRules.FindOtherSkipMechanisms("P/X.cs", code));

        Assert.Equal(TestSourceRules.DynamicSkipMarker, hit.What);
    }

    [Theory]
    [InlineData("[assembly: InternalsVisibleTo(\"X\")]")]
    [InlineData("[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"X\")]")]
    [InlineData("[assembly: InternalsVisibleToAttribute(\"X\")]")]
    [InlineData("// throw new SkipException();")]
    [InlineData("var r = new SkipLater(); var skip = 1;")]
    [InlineData("var x = new Row { Skip = 1 };")]
    [InlineData("class Mine : Base { }")]
    public void Ignores_allowed_attributes_comments_and_lookalikes(string code)
    {
        Assert.Empty(TestSourceRules.FindOtherSkipMechanisms("P/X.cs", code));
    }
}
