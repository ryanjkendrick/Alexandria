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

    [Fact]
    public void A_reduced_test_carries_the_options_the_reduction_ran_with()
    {
        var report = new RunReport { History = new History(5UL, true, [new ConvergeStep(1)]) };
        var text = Reducer.AsTest(report, new OracleOptions { Comparisons = Comparisons.ProductAgainstModel | Comparisons.Invariants, StopAtFirst = true, Excuses = [] });
        Assert.Contains("Comparisons = Comparisons.ProductAgainstModel | Comparisons.Invariants, StopAtFirst = true, Excuses = []", text, StringComparison.Ordinal);
    }
}
