using Alexandria.Core;
using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// The reducer's test of sameness (R2 and R8 of the review): a candidate keeps the target's finding only with the same
/// comparison and signature, every one of the target's differing lines by its shape on its own side, and for an
/// exception the same message.
/// </summary>
public sealed class ReducerTests
{
    private static Finding Lines(string comparison, string signature, string[] product, string[] model) =>
        new(comparison, signature, 7, "detail") { Product = product, Model = model };

    [Fact]
    public void The_same_lines_with_other_numbers_are_the_same_finding()
    {
        var target = Lines("product-model", "State differs at Registers", ["Registers.Pages[#12] = page 3"], ["Registers.Pages[#12] = page 4"]);
        var found = Lines("product-model", "State differs at Registers", ["Registers.Pages[#5] = page 1", "Registers.Labels[#6] = x"], ["Registers.Pages[#5] = page 2"]);
        Assert.True(Reducer.SameFinding(target, found));
    }

    [Fact]
    public void Another_comparison_or_signature_is_not_the_same_finding()
    {
        var target = Lines("product-model", "State differs at Registers", ["a 1"], []);
        Assert.False(Reducer.SameFinding(target, Lines("site-site", "State differs at Registers", ["a 1"], [])));
        Assert.False(Reducer.SameFinding(target, Lines("product-model", "Log differs at Changes", ["a 1"], [])));
    }

    [Fact]
    public void A_candidate_that_keeps_only_part_of_the_difference_is_not_the_same_finding()
    {
        var target = Lines("product-model", "Log differs at Changes", ["Changes[] = purge 1", "Changes[] = audit 2"], []);
        Assert.False(Reducer.SameFinding(target, Lines("product-model", "Log differs at Changes", ["Changes[] = purge 1"], [])));
    }

    [Fact]
    public void A_line_on_the_other_side_is_not_the_same_finding()
    {
        var target = Lines("product-model", "Log differs at Changes", ["Changes[] = purge 1"], []);
        Assert.False(Reducer.SameFinding(target, Lines("product-model", "Log differs at Changes", [], ["Changes[] = purge 1"])));
    }

    [Fact]
    public void An_exception_with_another_message_is_not_the_same_finding()
    {
        var target = new Finding("exception", "model threw InvalidOperationException", 3, "x") { Message = "The step 12 found no row." };
        Assert.True(Reducer.SameFinding(target, target with { Step = 9, Message = "The step 40 found no row." }));
        Assert.False(Reducer.SameFinding(target, target with { Message = "Sequence contains no elements." }));
    }

    /// <summary>Seed 105,038 was read as the product's alone, because a run's summary ended with the product's first five findings.</summary>
    [Fact]
    public void A_summary_says_how_many_findings_it_leaves_out_and_whose_they_are()
    {
        var report = new RunReport { History = new History(5UL, true, [new ConvergeStep(1)]) };
        report.Findings.AddRange(Enumerable.Range(1, RunReport.Shown).Select(i => new Finding("ledger", "Product: lost", 1, $"change {i}")));
        Assert.Null(report.CutOff());
        Assert.DoesNotContain("not shown", report.Summary(), StringComparison.Ordinal);

        report.Findings.Add(new Finding("ledger", "Product: lost", 1, "change 6"));
        report.Findings.Add(new Finding("ledger", "Model: lost", 1, "change 1"));
        report.Findings.Add(new Finding("site-site", "Model sites differ after settling at Log", 1, "x"));
        report.Findings.Add(new Finding("product-model", "Log differs at Changes", 1, "x"));
        Assert.EndsWith("[cut off] 4 more finding(s) not shown: 1 of the product, 2 of the model, 1 of neither alone", report.Summary(), StringComparison.Ordinal);
    }

    /// <summary>
    /// The fields a step names beside its parameters (P1A-1) are saved, read back and printed as C#, whatever characters they hold,
    /// and a step that names none is saved and printed as it was before there were any.
    /// </summary>
    [Fact]
    public void A_step_with_the_fields_of_P1A_1_is_saved_read_and_printed_with_them()
    {
        var history = new History(5UL, true,
        [
            new CreateDocumentStep(1, "A", "d1", "v1", "p1", "\"a\"\r\n") { Line = "caf\u00e9 \ud834\udd1e", MediaType = "text/plain" },
            new SetCredentialStep(2, "A", "u1", null, null, null, null) { SignInName = string.Empty },
            new SetCredentialStep(3, "A", "u1", "pw3", null, null, null),
        ]);
        var json = history.ToJson();
        Assert.Equal(json, History.FromJson(json).ToJson());
        Assert.Equal(history.Steps[0], History.FromJson(json).Steps[0]);
        Assert.Single(json.Split("SignInName").Skip(1));

        Assert.Equal(
            """new CreateDocumentStep(1, "A", "d1", "v1", "p1", "\"a\"\u000d\u000a") { Line = "caf\u00e9 \ud834\udd1e", MediaType = "text/plain" }""",
            Reducer.Literal(history.Steps[0]));
        Assert.Equal("""new SetCredentialStep(2, "A", "u1", null, null, null, null) { SignInName = "" }""", Reducer.Literal(history.Steps[1]));
        Assert.Equal("""new SetCredentialStep(3, "A", "u1", "pw3", null, null, null)""", Reducer.Literal(history.Steps[2]));
    }

    [Fact]
    public void A_reduced_test_carries_the_options_the_reduction_ran_with()
    {
        var report = new RunReport { History = new History(5UL, true, [new ConvergeStep(1)]) };
        var text = Reducer.AsTest(report, new OracleOptions { Comparisons = Comparisons.ProductAgainstModel | Comparisons.Invariants, StopAtFirst = true, Excuses = [] });
        Assert.Contains("Comparisons = Comparisons.ProductAgainstModel | Comparisons.Invariants, StopAtFirst = true, Excuses = []", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Parting", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// What a history is given by its name goes to the reduced test as it was given: an excuse with its step and its instance, one of a step's own answer with the step, and the parting. Taken out by: decision 122, part B, step 2b.
    /// </summary>
    [Fact]
    public void A_reduced_test_carries_what_its_history_is_given_by_name()
    {
        var report = new RunReport { History = new History(5UL, true, [new ConvergeStep(1)]) };
        var text = Reducer.AsTest(report, new OracleOptions
        {
            Excuses = [.. KnownDisagreements.All, KnownDisagreements.MarkLoweredWithoutTheRow.At(17, "A", 2), KnownDisagreements.EnablingRefusedWherePrunedHistoryStopped.AtTheOutcomeOf(14)],
            Parting = new Parting("parts", 9, ["at \"A\""], ["b", "c"]),
        });
        Assert.Contains(
            "Excuses = [.. KnownDisagreements.Named(\"D122B-pull-under-another-rule-version-counted\"), KnownDisagreements.Named(\"D122B-mark-lowered-without-the-row\")[0].At(17, \"A\", 2), "
                + "KnownDisagreements.Named(\"D122B-enabling-refused-where-pruned-history-stopped\")[0].AtTheOutcomeOf(14)], "
                + "Parting = new Parting(\"parts\", 9, [\"at \\\"A\\\"\"], [\"b\", \"c\"]) }",
            text, StringComparison.Ordinal);
    }

    /// <summary>
    /// The reducer runs its candidates with the parting: a failure planted in the history whose two worlds are known to part is reduced to that failure, and never to the parting. Taken out by:
    /// decision 122, part B, step 2b.
    /// </summary>
    [Fact]
    public async Task A_failure_in_a_history_that_parts_is_not_reduced_to_the_parting()
    {
        const string Name = "d146-a-peer-registered-in-the-exchange-that-lifts-the-fence";
        var history = FixedSeedRuns.Histories.Single(h => h.Name == Name).History;
        var options = new OracleOptions { StopAtFirst = true, Excuses = FixedSeedRuns.ExcusesOf(Name), Parting = FixedSeedRuns.PartingOf(Name) };

        // The history is sound with what it is given, so it can be reduced only where something else fails; without the parting it fails at the step where the worlds part.
        Assert.False((await Oracle.Run(history, options)).Failed);
        Assert.Equal(options.Parting!.Step, (await Oracle.Run(history, options with { Parting = null })).Findings[0].Step);

        var planted = options with
        {
            Plant = (implementation, inner) => implementation != Implementation.Model ? inner : new PlantedWorld(inner)
            {
                Replication = (site, state) => site == new SiteRef("A", 2) ? state with { Cursors = ValueMap<OriginStream, StreamCursor>.Empty } : state,
            },
        };
        var failing = await Oracle.Run(history, planted);
        Assert.True(failing.Failed);
        var reduced = await Reducer.Reduce(failing, planted, TimeSpan.FromMinutes(2));
        Assert.Equal(failing.Findings[0].Signature, reduced.Findings[0].Signature);
        Assert.True(reduced.History.Steps.Count < history.Steps.Count);
    }
}
