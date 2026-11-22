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

    private static string Message(string document) =>
        Assert.Throws<CatalogueException>(() => RuleCatalogue.Parse(document)).Message;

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
    public void A_rule_that_no_case_names_is_held_from_phase_zero()
    {
        var catalogue = RuleCatalogue.Parse(Document.Replace("| C-002 | Two | A-1, A-2 | 0, 1B |", "| C-002 | Two | A-1 | 1B |")
            .Replace("| C-003 | Three | A-2 |", "| C-003 | Three | A-1 |"));

        Assert.Equal("0", catalogue.EarliestPhase("A-2"));
    }

    [Fact]
    public void Reads_the_real_document_from_the_assembly()
    {
        var catalogue = RuleCatalogue.Load();

        // What protects against a dropped row or rule in the middle is the parser: it fails on any line that
        // looks like a row or a heading but is not read, on gaps in the numbering, and on a rule-shaped
        // token that no rule defines. A deleted last row or last rule of a letter leaves no gap, and these
        // pinned counts are the catch for it: change them with the document, on purpose.
        Assert.Equal(71, catalogue.Rules.Count);
        Assert.Equal(117, catalogue.Cases.Count);
        Assert.Equal(112, catalogue.Cases.Count(c => c.Phases.Contains("0")));
    }

    [Theory]
    [InlineData("| C-001 | One | A-1 | 0 |", "| C-001 | One | A-1 | 0 | extra |", "Line 13", "four cells")]
    [InlineData("| C-001 | One | A-1 | 0 |", "| C-1 | One | A-1 | 0 |", "Line 13", "not a case identifier")]
    [InlineData("| C-001 | One | A-1 | 0 |", "| C-001 | One | A-1 | 4 |", "Line 13", "unreadable phase cell '4'")]
    [InlineData("| C-001 | One | A-1 | 0 |", "| C-001 | One | A-1 |  |", "Line 13", "unreadable phase cell")]
    [InlineData("| C-001 | One | A-1 | 0 |", "| C-001 | One |  | 0 |", "Line 13", "unreadable rule list")]
    [InlineData("| C-001 | One | A-1 | 0 |", "| C-001 | One | A-1, A-1 | 0 |", "Line 13", "lists a rule twice")]
    [InlineData("| C-001 | One | A-1 | 0 |", "| C-001 | One | a1 | 0 |", "Line 13", "unreadable rule list")]
    [InlineData("| C-002 | Two | A-1, A-2 | 0, 1B |", "| C-002 | Two | A-1, A-2 | 1B, 0 |", "Line 14", "out of roadmap order")]
    [InlineData("| C-002 | Two | A-1, A-2 | 0, 1B |", "| C-002 | Two | A-1, A-2 | 0, 0 |", "Line 14", "out of roadmap order, or twice")]
    public void Fails_on_a_case_row_it_cannot_parse_and_names_the_line_and_the_problem(
        string original, string replacement, string line, string problem)
    {
        var message = Message(Document.Replace(original, replacement));

        Assert.Contains(line, message);
        Assert.Contains(problem, message);
    }

    [Fact]
    public void Fails_on_a_duplicate_case_identifier()
    {
        var message = Message(Document.Replace("| C-002 |", "| C-001 |"));

        Assert.Contains("Line 14", message);
        Assert.Contains("duplicate case identifier C-001", message);
    }

    [Fact]
    public void Fails_on_a_duplicate_rule_identifier()
    {
        var message = Message(Document.Replace("**A-2. Second", "**A-1. Second"));

        Assert.Contains("Line 5", message);
        Assert.Contains("duplicate rule identifier A-1", message);
    }

    [Fact]
    public void Fails_on_a_case_that_names_a_rule_that_does_not_exist()
    {
        var message = Message(Document.Replace("| C-001 | One | A-1 |", "| C-001 | One | A-7 |"));

        Assert.Contains("C-001 names rule A-7, which does not exist", message);
    }

    [Fact]
    public void Fails_on_a_rule_heading_it_cannot_parse()
    {
        var message = Message(Document.Replace("**A-2. Second rule.**", "**A-2.Second rule.**"));

        Assert.Contains("Line 5", message);
        Assert.Contains("cannot parse the rule heading", message);
    }

    [Fact]
    public void Fails_when_the_document_has_no_cases()
    {
        Assert.Contains("no Cases section", Message("**A-1. Only rule.** Text."));
    }

    [Theory]
    [InlineData("  | C-004 | Four | A-1 | 0 |", "Line 17")]
    [InlineData("| C-004 | Four | A-1 | 0 |", "Line 17")]
    public void An_extra_row_is_read_or_fails_never_dropped(string row, string line)
    {
        var catalogue = RuleCatalogue.Parse(Document + "\n" + row);

        Assert.Equal("C-004", catalogue.Cases[^1].Id);
        Assert.NotNull(line);
    }

    [Fact]
    public void Fails_on_a_row_without_a_leading_pipe_inside_cases()
    {
        var message = Message(Document + "\nC-004 | Four | A-1 | 0 |");

        Assert.Contains("does not start with a pipe", message);
    }

    [Fact]
    public void Fails_on_a_case_row_outside_the_cases_section()
    {
        var document = Document.Replace("## Cases", "| C-004 | Four | A-1 | 0 |\n\n## Cases");

        var message = Message(document);

        Assert.Contains("outside the Cases section", message);
    }

    [Fact]
    public void Fails_on_a_case_row_in_a_later_section()
    {
        var message = Message(Document + "\n\n## Appendix\n\n| C-004 | Four | A-1 | 0 |");

        Assert.Contains("outside the Cases section", message);
    }

    [Theory]
    [InlineData("\n\n**A-3. Late rule.** Text.", "inside the Cases section")]
    [InlineData("\n\n## Appendix\n\n**A-3. Late rule.** Text.", "after the Cases section")]
    public void Fails_on_a_rule_heading_after_the_cases(string tail, string problem)
    {
        Assert.Contains(problem, Message(Document + tail));
    }

    [Fact]
    public void Fails_on_a_rule_heading_inside_the_cases_section()
    {
        Assert.Contains("inside the Cases section", Message(Document.Replace("Prose.", "**A-3. Inner rule.** Text.")));
    }

    [Theory]
    [InlineData("  **A-3. Indented rule.** Text.")]
    [InlineData("- **A-3. Listed rule.** Text.")]
    [InlineData("**XY-3. Two letters.** Text.")]
    [InlineData("**a-3. Lower case.** Text.")]
    public void Fails_on_a_rule_shaped_heading_the_rule_pattern_does_not_accept(string heading)
    {
        var message = Message(Document.Replace("**A-2. Second rule.** More text.", heading + "\n\n**A-2. Second rule.** More text."));

        Assert.Contains("cannot parse the rule heading", message);
    }

    [Fact]
    public void Fails_on_a_gap_in_case_numbering()
    {
        var message = Message(Document.Replace("| C-003 |", "| C-004 |"));

        Assert.Contains("C-003 is missing", message);
    }

    [Fact]
    public void Fails_on_a_gap_in_rule_numbering_within_a_letter()
    {
        var message = Message(Document.Replace("**A-2. Second", "**A-3. Second").Replace("A-2", "A-3"));

        Assert.Contains("A-2 is missing", message);
    }

    [Fact]
    public void Fails_on_a_rule_shaped_token_that_no_rule_defines()
    {
        var message = Message(Document.Replace("More text.", "More text, see Z-9."));

        Assert.Contains("Line 5", message);
        Assert.Contains("Z-9", message);
    }

    [Fact]
    public void Tokens_inside_longer_words_are_not_rule_identifiers()
    {
        var catalogue = RuleCatalogue.Parse(Document.Replace("More text.", "More text with UTF-8 and SHA-256 and X-ray-9."));

        Assert.Equal(2, catalogue.Rules.Count);
    }

    [Fact]
    public void A_withdrawn_rule_and_a_withdrawn_case_keep_their_numbers_and_are_required_by_nothing()
    {
        var document = Document
            .Replace("**A-2. Second rule.** More text.", "**A-2. Withdrawn.** Replaced by A-1.")
            .Replace("| C-002 | Two | A-1, A-2 | 0, 1B |", "| C-002 | Two | A-1 | withdrawn |")
            .Replace("| C-003 | Three | A-2 | 0, then every phase |", "| C-003 | Three | A-1 | 1A |");

        var catalogue = RuleCatalogue.Parse(document);

        Assert.True(catalogue.IsWithdrawnRule("A-2"));
        Assert.False(catalogue.IsWithdrawnRule("A-1"));
        Assert.True(catalogue.FindCase("C-002")!.IsWithdrawn);
        Assert.Empty(catalogue.FindCase("C-002")!.Phases);
        Assert.Equal(["A-1"], catalogue.LiveRules.Select(r => r.Id));
        Assert.Equal(["C-001", "C-003"], catalogue.LiveCases.Select(c => c.Id));
        Assert.Null(catalogue.EarliestPhase("A-2"));
        Assert.Equal("0", catalogue.EarliestPhase("A-1"));
    }

    [Fact]
    public void A_live_case_naming_a_withdrawn_rule_fails_the_parse_but_a_withdrawn_case_may()
    {
        var withdrawnRule = Document.Replace("**A-2. Second rule.** More text.", "**A-2. Withdrawn.** Gone.");

        Assert.Contains("C-002 names rule A-2, which is withdrawn", Message(withdrawnRule));

        var fixedUp = withdrawnRule
            .Replace("| C-002 | Two | A-1, A-2 | 0, 1B |", "| C-002 | Two | A-1, A-2 | withdrawn |")
            .Replace("| C-003 | Three | A-2 | 0, then every phase |", "| C-003 | Three | A-1 | 0 |");
        Assert.True(RuleCatalogue.Parse(fixedUp).FindCase("C-002")!.IsWithdrawn);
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
    [InlineData("C-001", "line 1")]
    [InlineData("C-001 9", "line 1")]
    [InlineData("C-001 0 extra", "line 1")]
    [InlineData("C-001 0\nC-001 0", "line 2")]
    public void Pending_list_fails_on_a_bad_line_and_names_it(string text, string line)
    {
        var message = Assert.Throws<CatalogueException>(() => PendingList.Parse(text)).Message;

        Assert.Contains(line, message);
    }

    [Fact]
    public void A_pending_entry_produces_the_skip_reason()
    {
        var pending = PendingList.Parse("C-001 0\nC-002 1B");

        Assert.Contains("Pending: C-001 phase 0", PendingSkip.Reason(pending, "C-001", "0"));
        Assert.Contains("pending-cases.txt", PendingSkip.Reason(pending, "C-002", "1B"));
        Assert.Null(PendingSkip.Reason(pending, "C-001", "1B"));
        Assert.Null(PendingSkip.Reason(PendingList.Empty, "C-001", "0"));
    }

    [Fact]
    public void Gate_file_lists_phases_in_a_prefix_of_roadmap_order()
    {
        Assert.Empty(GateList.Parse("# nothing\n").Phases);
        Assert.Equal(["0", "1A"], GateList.Parse("1A, 0 # both\n").Phases);
        Assert.Throws<CatalogueException>(() => GateList.Parse("4"));
        Assert.Throws<CatalogueException>(() => GateList.Parse("0\n0"));
        Assert.Contains("prefix", Assert.Throws<CatalogueException>(() => GateList.Parse("1B")).Message);
        Assert.Contains("prefix", Assert.Throws<CatalogueException>(() => GateList.Parse("0, 1B")).Message);
    }

    [Fact]
    public void The_repository_files_parse()
    {
        // Only that they parse: the first specification tests will make both non-empty.
        _ = PendingList.Load();
        _ = GateList.Load();
    }

    [Fact]
    public void Pending_tests_run_instead_of_skipping_when_asked_to_ignore_the_list()
    {
        var pending = PendingList.Parse("C-001 0");

        Assert.NotNull(PendingSkip.Reason(pending, "C-001", "0", ignorePending: false));
        Assert.Null(PendingSkip.Reason(pending, "C-001", "0", ignorePending: true));
    }

    [Fact]
    public void A_rule_heading_that_starts_with_withdrawn_must_be_exactly_the_marker()
    {
        Assert.Contains("not exactly", Message(Document.Replace("**A-2. Second rule.**", "**A-2. Withdrawn**")));
        Assert.Contains("not exactly", Message(Document.Replace("**A-2. Second rule.**", "**A-2. Withdrawn. Old title.**")));
        Assert.Contains("not exactly", Message(Document.Replace("**A-2. Second rule.**", "**A-2. withdrawn.**")));
    }

    [Fact]
    public void The_letter_C_is_not_a_rule_letter()
    {
        var document = Document.Replace("**A-1. First rule.**", "**C-1. First rule.**").Replace("A-1", "C-1");

        Assert.Contains("letter C", Message(document));
    }

    [Fact]
    public void Nothing_in_a_fenced_block_is_read()
    {
        var fenced = string.Join((char)10, "```", "**Z-1. Not a rule.** Z-9 and | C-050 | not | A-1 | 0 |", "```", string.Empty);
        var inCases = Document.Replace("Prose.", fenced);
        var beforeCases = Document.Replace("## Cases", fenced + (char)10 + "## Cases");

        Assert.Equal(3, RuleCatalogue.Parse(inCases).Cases.Count);
        Assert.Equal(2, RuleCatalogue.Parse(beforeCases).Rules.Count);
    }

    [Fact]
    public void Inline_code_spans_are_still_read()
    {
        Assert.Contains("Z-9", Message(Document.Replace("More text.", "More `Z-9` text.")));
    }
}
