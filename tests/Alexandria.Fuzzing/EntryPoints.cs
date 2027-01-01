using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Alexandria.Fuzzing;

/// <summary>
/// The fuzzer's own entry points, which tools/fuzz/ calls with the environment set. In the ordinary
/// suite, with nothing set, each runs one short history, so that the entry point itself is exercised.
/// <list type="bullet">
/// <item><c>ALEXANDRIA_FUZZ_MODE</c>: <c>long</c> (the long run) or <c>fault</c> (one seeded fault).</item>
/// <item><c>ALEXANDRIA_FUZZ_SEEDS</c>: the first seed and how many, as <c>first+count</c>; or <c>history:name,name</c>, the fixed
/// histories named, alone, each with the facts it watches.</item>
/// <item><c>ALEXANDRIA_FUZZ_SECONDS</c>: a budget of time; the run stops at the first of the two, and says so where seeds or histories were left.</item>
/// <item><c>ALEXANDRIA_FUZZ_COMPARISONS</c>: the comparisons to make (names of <see cref="Comparisons"/>, comma separated).</item>
/// <item><c>ALEXANDRIA_FUZZ_OUT</c>: a directory for the report, the failing history and the reduced test.</item>
/// <item><c>ALEXANDRIA_FUZZ_WEIGHTS</c>: see <see cref="Weights.FromEnvironment"/>.</item>
/// <item><c>ALEXANDRIA_FUZZ_HISTORY</c>: a saved history (JSON) to replay instead of drawing.</item>
/// <item><c>ALEXANDRIA_FUZZ_REDUCE_MINUTES</c>: the reducer's budget, 20 minutes by default.</item>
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
        var weights = Weights.FromEnvironment(mode is "smoke" or "fault" or "draw" ? FixedSeedRuns.Weights : new Weights());
        var output = Text("ALEXANDRIA_FUZZ_OUT");
        var replay = Text("ALEXANDRIA_FUZZ_HISTORY");

        var log = new StringBuilder();
        if (mode == "draw")
        {
            // The step types each history draws, without running it: for choosing seeds.
            foreach (var seed in seeds.Take(2000))
            {
                var drawn = Generator.Draw(seed, weights);
                var counts = string.Join(" ", drawn.Steps.GroupBy(s => s.GetType().Name.Replace("Step", string.Empty, StringComparison.Ordinal))
                    .OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => string.Create(CultureInfo.InvariantCulture, $"{g.Key}={g.Count()}")));
                log.Append("seed ").Append(seed.ToString(CultureInfo.InvariantCulture)).Append(": ").AppendLine(counts);
            }

            if (output is not null)
            {
                Directory.CreateDirectory(output);
                await File.WriteAllTextAsync(Path.Combine(output, "draw.txt"), log.ToString(), TestContext.Current.CancellationToken);
            }

            return;
        }

        var clock = Stopwatch.StartNew();
        var coverage = new Coverage();
        RunReport? failed = null;
        string? failedName = null;
        string? cutShort = null;
        var ran = 0;
        var clean = 0;
        var toTheEnd = 0;
        var stopped = new List<string>();
        // Round fifteen: "fixed" runs the fixed histories built by hand after the fixed seeds.
        var named = Text("ALEXANDRIA_FUZZ_SEEDS") is { } list && list.StartsWith("history:", StringComparison.Ordinal)
            ? list["history:".Length..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : null;
        var runs = seeds.Select(seed => (Seed: seed, Name: (string?)null, Given: (History?)null))
            .Concat(replay is null && Text("ALEXANDRIA_FUZZ_SEEDS") == "fixed" ? FixedSeedRuns.Histories.Select(h => (h.History.Seed, Name: (string?)h.Name, Given: (History?)h.History)) : [])
            .Concat(named is null ? [] : FixedSeedRuns.Histories.Where(h => named.Contains(h.Name)).Select(h => (h.History.Seed, Name: (string?)h.Name, Given: (History?)h.History)));
        foreach (var (seed, name, given) in runs)
        {
            if (clock.Elapsed.TotalSeconds >= seconds)
            {
                // A run cut short is no clean run: run-seeded-faults.ps1 reads this line, and a survey's report shows it.
                cutShort = string.Create(CultureInfo.InvariantCulture,
                    $"[stopped at its budget] of {seconds} s after {ran} histories; not run: {(name is null ? $"seed {seed}" : "the fixed history " + name)} and what follows it");
                break;
            }

            if (name is not null)
            {
                log.AppendLine("the fixed history " + name + ":");
            }

            var history = given ?? (replay is not null ? History.FromJson(await File.ReadAllTextAsync(replay, TestContext.Current.CancellationToken)) : Generator.Draw(seed, weights));
            var report = await Oracle.Run(history, new OracleOptions
            {
                Comparisons = comparisons,
                StopAtFirst = mode == "fault",
                Trace = Text("ALEXANDRIA_FUZZ_TRACE") == "1",
                Watch = named is not null && name is not null ? FixedSeedRuns.WatchOf(name) : null,
                Excuses = FixedSeedRuns.ExcusesOf(name),
                Parting = FixedSeedRuns.PartingOf(name),
            });
            foreach (var (step, facts) in report.Facts.OrderBy(f => f.Key))
            {
                log.AppendLine(CultureInfo.InvariantCulture, $"  step {step}: {string.Join(" | ", facts)}");
            }

            if (report.Trace.Length > 0 && output is not null)
            {
                Directory.CreateDirectory(output);
                await File.WriteAllTextAsync(Path.Combine(output, $"trace-{seed}.txt"), report.Trace.ToString(), TestContext.Current.CancellationToken);
            }

            ran++;
            clean += report.Failed ? 0 : 1;
            if (report.CrossStopped is null && report.EndedAt is { } endedAt)
            {
                stopped.Add($"seed {history.Seed} at step {endedAt} (the run ended with {report.Findings.Count} finding(s))");
            }
            else if (report.CrossStopped is null)
            {
                toTheEnd++;
            }
            else
            {
                stopped.Add($"seed {history.Seed} at {report.CrossStopped}");
            }

            coverage.Add(report.Coverage);
            log.AppendLine(report.Summary());
            if (mode == "survey")
            {
                // Every counter the history reached but the plain step and mode counts, for choosing fixed seeds.
                log.AppendLine("  reached: " + string.Join("; ", report.Coverage.Counts.Keys.Where(k =>
                    !k.StartsWith("Step ", StringComparison.Ordinal) && !k.StartsWith("Mode ", StringComparison.Ordinal) && !k.StartsWith("Read-only ", StringComparison.Ordinal)
                    || k is "Step SeedSite" or "Step RestoreBackup" or "Step TakeBackup" or "Step EnableReplication" or "Step CompleteRestore" or "Step ExportSeed"
                    or "Mode OpenIsolated" or "Mode OpenDegraded")));
            }

            if (report.Failed)
            {
                failedName ??= failed is null ? name : null;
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

        // R1 of the review: how many histories stopped comparing product and model, and where; the clean share beside the share compared to the end.
        log.AppendLine(CultureInfo.InvariantCulture, $"{ran} histories in {clock.Elapsed.TotalSeconds:0} s; {clean} clean, {toTheEnd} compared to the end");
        if (cutShort is not null)
        {
            log.AppendLine(cutShort);
        }

        foreach (var where in stopped)
        {
            log.AppendLine("  stopped comparing: " + where);
        }

        log.AppendLine(coverage.Describe());
        if (failed is not null)
        {
            log.AppendLine("FAILED at seed " + failed.History.Seed.ToString(CultureInfo.InvariantCulture) + (failedName is null ? string.Empty : $" (the fixed history {failedName})"));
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
                    // The reducer's budget, 20 minutes unless ALEXANDRIA_FUZZ_REDUCE_MINUTES says less or more: when it runs out
                    // the smallest history found so far is written.
                    var minutes = Number("ALEXANDRIA_FUZZ_REDUCE_MINUTES") ?? 20;
                    var reduced = await Reducer.Reduce(failed, new OracleOptions { Comparisons = comparisons, StopAtFirst = true, Excuses = FixedSeedRuns.ExcusesOf(failedName) }, TimeSpan.FromMinutes(minutes));
                    await File.WriteAllTextAsync(Path.Combine(output, "reduced-history.json"), reduced.History.ToJson(), TestContext.Current.CancellationToken);
                    await File.WriteAllTextAsync(Path.Combine(output, "reduced-test.cs"), Reducer.AsTest(reduced, new OracleOptions { Comparisons = comparisons, StopAtFirst = true, Excuses = FixedSeedRuns.ExcusesOf(failedName) }), TestContext.Current.CancellationToken);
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
            // The core set of the suite and the extended set the faults script runs besides (round eight).
            return FixedSeedRuns.Seeds.Concat(FixedSeedRuns.ExtendedSeeds);
        }

        if (text.StartsWith("history:", StringComparison.Ordinal))
        {
            return [];
        }

        if (text == "core")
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
