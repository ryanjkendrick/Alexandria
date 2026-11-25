using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Alexandria.Fuzzing;

/// <summary>
/// The fuzzer's own entry points, which tools/fuzz/ calls with the environment set. In the ordinary
/// suite, with nothing set, each runs one short history, so that the entry point itself is exercised.
/// <list type="bullet">
/// <item><c>ALEXANDRIA_FUZZ_MODE</c>: <c>long</c> (the long run) or <c>fault</c> (one seeded fault).</item>
/// <item><c>ALEXANDRIA_FUZZ_SEEDS</c>: the first seed and how many, as <c>first+count</c>.</item>
/// <item><c>ALEXANDRIA_FUZZ_SECONDS</c>: a budget of time; the run stops at the first of the two.</item>
/// <item><c>ALEXANDRIA_FUZZ_COMPARISONS</c>: the comparisons to make (names of <see cref="Comparisons"/>, comma separated).</item>
/// <item><c>ALEXANDRIA_FUZZ_OUT</c>: a directory for the report, the failing history and the reduced test.</item>
/// <item><c>ALEXANDRIA_FUZZ_WEIGHTS</c>: see <see cref="Weights.FromEnvironment"/>.</item>
/// <item><c>ALEXANDRIA_FUZZ_HISTORY</c>: a saved history (JSON) to replay instead of drawing.</item>
/// </list>
/// </summary>
public sealed class EntryPoints
{
    [Fact]
    public async Task Long_run()
    {
        var mode = Text("ALEXANDRIA_FUZZ_MODE") ?? "smoke";
        var seeds = Seeds(mode == "smoke" ? FixedSeedRuns.Seeds[0].ToString(CultureInfo.InvariantCulture) + "+1" : "1+1000000");
        var seconds = Number("ALEXANDRIA_FUZZ_SECONDS") ?? 1800;
        var comparisons = ComparisonsFromEnvironment();
        var weights = Weights.FromEnvironment(mode is "smoke" or "fault" ? FixedSeedRuns.Weights : new Weights());
        var output = Text("ALEXANDRIA_FUZZ_OUT");
        var replay = Text("ALEXANDRIA_FUZZ_HISTORY");

        var log = new StringBuilder();
        var clock = Stopwatch.StartNew();
        var coverage = new Coverage();
        RunReport? failed = null;
        var ran = 0;
        foreach (var seed in seeds)
        {
            if (clock.Elapsed.TotalSeconds >= seconds)
            {
                break;
            }

            var history = replay is not null ? History.FromJson(await File.ReadAllTextAsync(replay, TestContext.Current.CancellationToken)) : Generator.Draw(seed, weights);
            var report = await Oracle.Run(history, new OracleOptions { Comparisons = comparisons, StopAtFirst = mode == "fault" });
            ran++;
            coverage.Add(report.Coverage);
            log.AppendLine(report.Summary());
            if (report.Failed)
            {
                failed ??= report;
                if (mode != "survey")
                {
                    break;
                }
            }

            if (replay is not null)
            {
                break;
            }
        }

        log.AppendLine(CultureInfo.InvariantCulture, $"{ran} histories in {clock.Elapsed.TotalSeconds:0} s");
        log.AppendLine(coverage.Describe());
        if (failed is not null)
        {
            log.AppendLine("FAILED at seed " + failed.History.Seed.ToString(CultureInfo.InvariantCulture));
            log.AppendLine(failed.History.ToJson());
        }

        if (output is not null)
        {
            Directory.CreateDirectory(output);
            await File.WriteAllTextAsync(Path.Combine(output, $"fuzz-{mode}.txt"), log.ToString(), TestContext.Current.CancellationToken);
            if (failed is not null)
            {
                await File.WriteAllTextAsync(Path.Combine(output, "failing-history.json"), failed.History.ToJson(), TestContext.Current.CancellationToken);
                if (Environment.GetEnvironmentVariable("ALEXANDRIA_FUZZ_REDUCE") == "1")
                {
                    var reduced = await Reducer.Reduce(failed, new OracleOptions { Comparisons = comparisons, StopAtFirst = true }, TimeSpan.FromMinutes(20));
                    await File.WriteAllTextAsync(Path.Combine(output, "reduced-history.json"), reduced.History.ToJson(), TestContext.Current.CancellationToken);
                    await File.WriteAllTextAsync(Path.Combine(output, "reduced-test.cs"), Reducer.AsTest(reduced), TestContext.Current.CancellationToken);
                }
            }
        }

        Assert.True(failed is null, log.ToString());
    }

    /// <summary>The seeds: <c>first+count</c>, <c>fixed</c> for the fixed seeds, or a comma-separated list.</summary>
    internal static IEnumerable<ulong> Seeds(string fallback)
    {
        var text = Text("ALEXANDRIA_FUZZ_SEEDS") ?? fallback;
        if (text == "fixed")
        {
            return FixedSeedRuns.Seeds;
        }

        if (text.Contains(',', StringComparison.Ordinal))
        {
            return text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(s => ulong.Parse(s, CultureInfo.InvariantCulture)).ToList();
        }

        var parts = text.Split('+');
        var first = ulong.Parse(parts[0], CultureInfo.InvariantCulture);
        var count = parts.Length > 1 ? ulong.Parse(parts[1], CultureInfo.InvariantCulture) : 1;
        return Range(first, count);
    }

    private static IEnumerable<ulong> Range(ulong first, ulong count)
    {
        for (var i = 0UL; i < count; i++)
        {
            yield return first + i;
        }
    }

    internal static string? Text(string variable) => Environment.GetEnvironmentVariable(variable) is { Length: > 0 } text ? text : null;

    internal static double? Number(string variable) =>
        Environment.GetEnvironmentVariable(variable) is { Length: > 0 } text ? double.Parse(text, CultureInfo.InvariantCulture) : null;

    internal static Comparisons ComparisonsFromEnvironment()
    {
        var text = Environment.GetEnvironmentVariable("ALEXANDRIA_FUZZ_COMPARISONS");
        if (string.IsNullOrWhiteSpace(text))
        {
            return Comparisons.All;
        }

        return text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Aggregate(Comparisons.None, (all, name) => all | Enum.Parse<Comparisons>(name));
    }
}
