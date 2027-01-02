using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Alexandria.Fuzzing;

/// <summary>
/// Shrinks a failing history to a small one that still fails the same comparison with the same
/// signature (deliverable 3), by removing steps: halves, then quarters, and so on down to single
/// steps, keeping each removal after which the history still fails the same way (delta debugging).
/// A step that names a symbol a removed step made is skipped as unresolved, so any subset is a
/// history. The result prints as a test that can be pasted into the suite.
/// </summary>
public static partial class Reducer
{
    public static async Task<RunReport> Reduce(RunReport failing, OracleOptions options, TimeSpan budget)
    {
        if (!failing.Failed)
        {
            throw new ArgumentException("Only a failing history is reduced.", nameof(failing));
        }

        // An exception is the one finding a later difference cannot hide, so it is the target when there is one.
        var target = failing.Findings.FirstOrDefault(f => f.Comparison == "exception") ?? failing.Findings[0];
        var anyFinding = target != failing.Findings[0];
        var clock = Stopwatch.StartNew();
        var best = failing;
        var steps = failing.History.Steps.ToList();
        var granularity = 2;
        while (steps.Count >= 2 && clock.Elapsed < budget)
        {
            var chunk = Math.Max(1, steps.Count / granularity);
            var reduced = false;
            for (var start = 0; start < steps.Count && clock.Elapsed < budget; start += chunk)
            {
                var candidate = steps.Take(start).Concat(steps.Skip(start + chunk)).ToList();
                if (candidate.Count == 0)
                {
                    continue;
                }

                var report = await Oracle.Run(failing.History.WithSteps(candidate), options with { StopAtFirst = !anyFinding });
                if ((anyFinding ? report.Findings.FirstOrDefault(f => SameFinding(target, f)) : report.Findings.FirstOrDefault()) is { } found && SameFinding(target, found))
                {
                    steps = candidate;
                    best = report;
                    reduced = true;
                    granularity = Math.Max(granularity - 1, 2);
                    break;
                }
            }

            if (!reduced)
            {
                if (chunk == 1)
                {
                    break;
                }

                granularity = Math.Min(steps.Count, granularity * 2);
            }
        }

        return best;
    }

    /// <summary>
    /// Whether a candidate's finding is the target's (R8 of the review): the same comparison and signature;
    /// every one of the target's differing lines, by its shape (numbers masked, so paired names and
    /// ordinals may differ), among the candidate's lines of the same side, the product's among the
    /// product's and the model's among the model's; and for an exception, the same message by its shape.
    /// The signature alone names only the first differing path: the first round reduced one history
    /// (finding 18) to another difference at the same path, and one line in common (round thirteen's rule)
    /// let a reduction keep part of a difference and lose the rest.
    /// </summary>
    public static bool SameFinding(Finding target, Finding found)
    {
        if (found.Comparison != target.Comparison || found.Signature != target.Signature)
        {
            return false;
        }

        if (target.Message is not null && (found.Message is null || Shape(found.Message) != Shape(target.Message)))
        {
            return false;
        }

        var product = found.Product.Select(Shape).ToHashSet(StringComparer.Ordinal);
        var model = found.Model.Select(Shape).ToHashSet(StringComparer.Ordinal);
        return target.Product.All(l => product.Contains(Shape(l))) && target.Model.All(l => model.Contains(Shape(l)));
    }

    private static string Shape(string line) => Digits().Replace(Guid().Replace(line, "G"), "N");

    [System.Text.RegularExpressions.GeneratedRegex("[0-9]+")]
    private static partial System.Text.RegularExpressions.Regex Digits();

    [System.Text.RegularExpressions.GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial System.Text.RegularExpressions.Regex Guid();

    /// <summary>The history as a test of the fixed suite, which fails while the disagreement stands.</summary>
    public static string AsTest(RunReport report, OracleOptions? options = null)
    {
        options ??= new OracleOptions();
        var finding = report.Findings.FirstOrDefault();
        var text = new StringBuilder();
        text.AppendLine("    // Reduced by the fuzzer's reducer (tests/Alexandria.Fuzzing/Reducer.cs).");
        if (finding is not null)
        {
            foreach (var line in finding.ToString().Split(Environment.NewLine).Take(24))
            {
                text.AppendLine("    // " + line);
            }
        }

        text.AppendLine("    [Fact]");
        text.AppendLine(CultureInfo.InvariantCulture, $"    public async Task Reduced_history_of_seed_{report.History.Seed}()");
        text.AppendLine("    {");
        text.AppendLine(CultureInfo.InvariantCulture, $"        var history = new History({report.History.Seed}UL, {Literal(report.History.LowerSiteIsA)},");
        text.AppendLine("        [");
        foreach (var step in report.History.Steps)
        {
            text.Append("            ").Append(Literal(step)).AppendLine(",");
        }

        text.AppendLine(report.History.Unregistered ? "        ]) { Unregistered = true };" : "        ]);");
        // R8 of the review: the test runs with the options the reduction ran with.
        var comparisons = options.Comparisons == Comparisons.All ? "Comparisons.All"
            : string.Join(" | ", Enum.GetValues<Comparisons>().Where(c => c is not (Comparisons.None or Comparisons.All) && options.Comparisons.HasFlag(c)).Select(c => "Comparisons." + c));
        // The excuses that stand for every place together, and each of the others with the step and the instance, or the step's own answer, it is bound to.
        string Named(IEnumerable<KnownDisagreement> named) => "KnownDisagreements.Named(" + string.Join(", ", named.Select(e => Literal(e.Name))) + ")";
        var bound = options.Excuses.Where(e => e.Only is { } only && only != default).ToList();
        var anywhere = options.Excuses.Except(bound).ToList();
        var excuses = options.Excuses.Count == 0 ? "[]"
            : bound.Count == 0 ? Named(anywhere)
            : "[" + string.Join(", ", new[] { ".. " + Named(anywhere) }.Where(_ => anywhere.Count > 0).Concat(bound.Select(e => Named([e]) + "[0]." + (e.Only!.Value is { Site: { } at } place
                ? $"At({Literal(place.Step)}, {Literal(at.Name)}, {Literal(at.Instance)})" : $"AtTheOutcomeOf({Literal(e.Only.Value.Step)})")))) + "]";
        var parting = options.Parting is not { } parted ? string.Empty
            : $", Parting = new Parting({Literal(parted.Name)}, {Literal(parted.Step)}, {Literal(parted.Product)}, {Literal(parted.Model)})";
        text.AppendLine(CultureInfo.InvariantCulture,
            $"        var report = await Oracle.Run(history, new OracleOptions {{ Comparisons = {(comparisons.Length == 0 ? "Comparisons.None" : comparisons)}, StopAtFirst = {Literal(options.StopAtFirst)}, Excuses = {excuses}{parting} }});");
        text.AppendLine("        Assert.False(report.Failed, report.Summary());");
        text.AppendLine("    }");
        return text.ToString();
    }

    /// <summary>A C# expression for a step or one of its arguments.</summary>
    public static string Literal(object? value) => value switch
    {
        null => "null",
        string s => "\"" + string.Concat(s.Select(Escaped)) + "\"",
        bool b => b ? "true" : "false",
        int i => i.ToString(CultureInfo.InvariantCulture),
        long l => l.ToString(CultureInfo.InvariantCulture) + "L",
        Enum e => e.GetType().Name + "." + e,
        string[] items => "[" + string.Join(", ", items.Select(Literal)) + "]",
        Step step => StepLiteral(step),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "null",
    };

    /// <summary>A character of a string literal; whatever is not printable ASCII by its code unit, so that a line end, a mark or half a pair stays what it is.</summary>
    private static string Escaped(char c) => c switch
    {
        '\\' => "\\\\",
        '"' => "\\\"",
        < ' ' or > '~' => "\\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture),
        _ => c.ToString(),
    };

    private static string StepLiteral(Step step)
    {
        var type = step.GetType();
        var constructor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var parameters = constructor.GetParameters();
        var arguments = parameters
            .Select(p => Literal(type.GetProperty(p.Name!, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)!.GetValue(step)));

        // What a step names beside its parameters (the fields of P1A-1), where it names it.
        var named = type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(p => p.SetMethod is not null && parameters.All(a => a.Name != p.Name) && p.GetValue(step) is not null)
            .OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => p.Name + " = " + Literal(p.GetValue(step))).ToList();
        return $"new {type.Name}({string.Join(", ", arguments)})" + (named.Count == 0 ? string.Empty : " { " + string.Join(", ", named) + " }");
    }
}
