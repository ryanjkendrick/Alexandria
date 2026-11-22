using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Catalogue;

public class RuleCatalogueTests
{
    private const string Document = """
        # Rules

        **A-1. First rule.** Text.

        **A-2. Second rule.** More text.

        ## Cases

        Prose.

        | Id | Case | Rules | Phase |
        |----|------|-------|-------|
        | C-001 | One | A-1 | 0 |
        | C-002 | Two | A-1, A-2 | 0, 1B |
        | C-003 | Three | A-2 | 0, then every phase |
        """;

    [Fact]
    public void Reads_rules_and_cases_with_their_phases()
    {
        var catalogue = RuleCatalogue.Parse(Document);

        Assert.Equal(["A-1", "A-2"], catalogue.Rules.Select(r => r.Id));
        Assert.Equal("First rule.", catalogue.Rules[0].Title);
        Assert.Equal(["C-001", "C-002", "C-003"], catalogue.Cases.Select(c => c.Id));
        Assert.Equal(["A-1", "A-2"], catalogue.FindCase("C-002")!.Rules);
        Assert.Equal(["0", "1B"], catalogue.FindCase("C-002")!.Phases);
        Assert.Equal(["0", "1A", "1B", "2", "3"], catalogue.FindCase("C-003")!.Phases);
        Assert.Null(catalogue.FindCase("C-999"));
    }

    [Fact]
    public void The_earliest_phase_of_a_rule_comes_from_its_cases()
    {
        var catalogue = RuleCatalogue.Parse(Document.Replace("| 0 |", "| 1A |").Replace("| 0, 1B |", "| 1B, 2 |"));

        Assert.Equal("1A", catalogue.EarliestPhase("A-1"));
        Assert.Equal("0", catalogue.EarliestPhase("A-2"));
        Assert.Null(catalogue.EarliestPhase("A-9"));
    }

    [Fact]
    public void Reads_the_real_document_from_the_assembly()
    {
        var catalogue = RuleCatalogue.Load();

        Assert.Equal(71, catalogue.Rules.Count);
        Assert.Equal(114, catalogue.Cases.Count);
        Assert.Equal(110, catalogue.Cases.Count(c => c.Phases.Contains("0")));
    }

    [Theory]
    [InlineData("| C-001 | One | A-1 | 0 |", "| C-001 | One | A-1 | 0 | extra |")]
    [InlineData("| C-001 | One | A-1 | 0 |", "| C-1 | One | A-1 | 0 |")]
    [InlineData("| C-001 | One | A-1 | 0 |", "| C-001 | One | A-1 | 4 |")]
    [InlineData("| C-001 | One | A-1 | 0 |", "| C-001 | One | A-1 |  |")]
    [InlineData("| C-001 | One | A-1 | 0 |", "| C-001 | One |  | 0 |")]
    [InlineData("| C-001 | One | A-1 | 0 |", "| C-001 | One | A-1, A-1 | 0 |")]
    [InlineData("| C-001 | One | A-1 | 0 |", "| C-001 | One | a1 | 0 |")]
    public void Fails_on_a_case_row_it_cannot_parse(string original, string replacement)
    {
        var exception = Assert.Throws<CatalogueException>(() => RuleCatalogue.Parse(Document.Replace(original, replacement)));

        Assert.Contains("Line", exception.Message);
    }

    [Fact]
    public void Fails_on_a_duplicate_case_identifier()
    {
        var document = Document.Replace("| C-002 |", "| C-001 |");

        var exception = Assert.Throws<CatalogueException>(() => RuleCatalogue.Parse(document));

        Assert.Contains("duplicate case identifier C-001", exception.Message);
    }

    [Fact]
    public void Fails_on_a_duplicate_rule_identifier()
    {
        var document = Document.Replace("**A-2. Second", "**A-1. Second");

        var exception = Assert.Throws<CatalogueException>(() => RuleCatalogue.Parse(document));

        Assert.Contains("duplicate rule identifier A-1", exception.Message);
    }

    [Fact]
    public void Fails_on_a_case_that_names_a_rule_that_does_not_exist()
    {
        var document = Document.Replace("| C-001 | One | A-1 |", "| C-001 | One | A-7 |");

        var exception = Assert.Throws<CatalogueException>(() => RuleCatalogue.Parse(document));

        Assert.Contains("C-001 names rule A-7, which does not exist", exception.Message);
    }

    [Fact]
    public void Fails_on_a_rule_heading_it_cannot_parse()
    {
        var document = Document.Replace("**A-2. Second rule.**", "**A-2 Second rule.**");

        Assert.Throws<CatalogueException>(() => RuleCatalogue.Parse(document));
    }

    [Fact]
    public void Fails_when_the_document_has_no_cases()
    {
        Assert.Throws<CatalogueException>(() => RuleCatalogue.Parse("**A-1. Only rule.** Text."));
    }

    [Fact]
    public void Pending_list_ignores_comments_and_blank_lines()
    {
        var list = PendingList.Parse("# heading\n\nC-001 0  # trailing\nC-002 1B\n");

        Assert.True(list.IsPending("C-001", "0"));
        Assert.True(list.IsPending("C-002", "1B"));
        Assert.False(list.IsPending("C-002", "0"));
    }

    [Theory]
    [InlineData("C-001")]
    [InlineData("C-001 9")]
    [InlineData("C-001 0 extra")]
    [InlineData("C-001 0\nC-001 0")]
    public void Pending_list_fails_on_a_bad_line(string text)
    {
        Assert.Throws<CatalogueException>(() => PendingList.Parse(text));
    }

    [Fact]
    public void Gate_file_lists_phases_and_rejects_unknown_ones()
    {
        Assert.Empty(GateList.Parse("# nothing\n").Phases);
        Assert.Equal(["0", "1B"], GateList.Parse("1B, 0 # both\n").Phases);
        Assert.Throws<CatalogueException>(() => GateList.Parse("4"));
        Assert.Throws<CatalogueException>(() => GateList.Parse("0\n0"));
    }

    [Fact]
    public void The_repository_files_parse()
    {
        Assert.Empty(PendingList.Load().Entries);
        Assert.Empty(GateList.Load().Phases);
    }
}
