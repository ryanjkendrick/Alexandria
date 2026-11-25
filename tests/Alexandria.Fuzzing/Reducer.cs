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
public static class Reducer
{
    public static async Task<RunReport> Reduce(RunReport failing, OracleOptions options, TimeSpan budget)
    {
        if (!failing.Failed)
        {
            throw new ArgumentException("Only a failing history is reduced.", nameof(failing));
        }

        var target = failing.Findings[0];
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

                var report = await Oracle.Run(failing.History.WithSteps(candidate), options with { StopAtFirst = true });
                if (report.Findings.FirstOrDefault() is { } found && found.Comparison == target.Comparison && found.Signature == target.Signature)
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

    /// <summary>The history as a test of the fixed suite, which fails while the disagreement stands.</summary>
    public static string AsTest(RunReport report)
    {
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

        text.AppendLine("        ]);");
        text.AppendLine("        var report = await Oracle.Run(history);");
        text.AppendLine("        Assert.False(report.Failed, report.Summary());");
        text.AppendLine("    }");
        return text.ToString();
    }

    /// <summary>A C# expression for a step or one of its arguments.</summary>
    public static string Literal(object? value) => value switch
    {
        null => "null",
        string s => "\"" + s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"",
        bool b => b ? "true" : "false",
        int i => i.ToString(CultureInfo.InvariantCulture),
        long l => l.ToString(CultureInfo.InvariantCulture) + "L",
        Enum e => e.GetType().Name + "." + e,
        string[] items => "[" + string.Join(", ", items.Select(Literal)) + "]",
        Step step => StepLiteral(step),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "null",
    };

    private static string StepLiteral(Step step)
    {
        var type = step.GetType();
        var constructor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var arguments = constructor.GetParameters()
            .Select(p => Literal(type.GetProperty(p.Name!, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)!.GetValue(step)));
        return $"new {type.Name}({string.Join(", ", arguments)})";
    }
}
