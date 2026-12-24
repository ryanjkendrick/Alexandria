using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Alexandria.Core;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Sites;
using Npgsql;

namespace Alexandria.CounterLoad;

public static class Program
{
    public const string HolderChildVerb = "holder-child";

    public const string HolderChildVariable = "COUNTER_LOAD_HOLDER_CONNECTION";

    private const int ExitFailed = 1;
    private const int ExitUsage = 2;

    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 1 && args[0] == HolderChildVerb)
        {
            return await HolderChild.Run();
        }

        if (args.Length == 0 || args[0] is "help" or "--help" or "-h" or "/?")
        {
            Console.Out.WriteLine(Usage.Text);
            return args.Length == 0 ? ExitUsage : 0;
        }

        Interrupt.Install();
        TimerResolution.Request();
        try
        {
            return await Execute(args);
        }
        catch (UsageException e)
        {
            Console.Error.WriteLine(e.Message);
            Console.Error.WriteLine("Run with --help for the options.");
            return ExitUsage;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Console.Error.WriteLine("The run failed: " + Redaction.Scrub(e.GetType().Name + ": " + e.Message));
            return ExitFailed;
        }
    }

    private static async Task<int> Execute(string[] args)
    {
        foreach (var arg in args)
        {
            var name = arg.TrimStart('-').Split('=')[0];
            if (arg.StartsWith("--", StringComparison.Ordinal) && name is "connection" or "connection-string" or "password" or "conn")
            {
                throw new UsageException("The connection is never taken from the command line. Set the environment variable ALEXANDRIA_LOAD_POSTGRES, or name a file with --connection-file.");
            }
        }

        var arguments = Arguments.Parse(args);
        if (arguments.Verb is not ("rate" or "max" or "fault"))
        {
            throw new UsageException($"'{arguments.Verb}' is not a mode; the modes are rate, max and fault.");
        }

        var mechanism = arguments.String("mechanism", string.Empty).ToLowerInvariant() switch
        {
            "rowlock" or "row-lock" => SequenceMechanism.RowLock,
            "committer" or "singlecommitter" or "single-committer" => SequenceMechanism.SingleCommitter,
            _ => throw new UsageException("Name the mechanism: --mechanism rowlock or --mechanism committer."),
        };
        var shape = new WorkloadShape(
            arguments.Double("bulky-share", 0.1, 0, 1),
            arguments.Int("chunks", 100, 1, 100_000),
            arguments.Int("chunk-characters", 600, 1, 1_000_000),
            arguments.Int("sources", 32, 1, 10_000),
            arguments.Int("seed", 1),
            arguments.Double("refused-share", 0, 0, 0.9));
        var settingsTemplate = new SiteDatabaseSettings(SiteDatabaseProviders.PostgreSql, string.Empty)
        {
            Mechanism = mechanism,
            CommitterBatchLimit = arguments.Int("batch-limit", 32, 1, 100_000),
            CounterLockTimeout = arguments.Duration("lock-timeout", TimeSpan.FromSeconds(5)),
            WriterStatementTimeout = arguments.Duration("statement-timeout", TimeSpan.FromSeconds(30)),
            IdleInTransactionTimeout = arguments.Duration("idle-timeout", TimeSpan.FromSeconds(30)),
        };
        var requestedPool = arguments.OptionalInt("connections", 2, 10_000);
        var isolation = arguments.String("isolation", "database").ToLowerInvariant() switch
        {
            "database" => Isolation.Database,
            "schema" => Isolation.Schema,
            _ => throw new UsageException("--isolation is database or schema."),
        };
        var label = arguments.OptionalString("label");
        var jsonPath = arguments.OptionalString("json");
        var verb = arguments.Verb;

        // What each mode reads, read now so that an unknown option is refused before anything is created.
        var rate = verb == "rate" ? arguments.Double("rate", 200, 0.1, 1_000_000) : 0;
        var warmup = arguments.Duration("warmup", verb == "max" ? TimeSpan.FromSeconds(3) : TimeSpan.FromSeconds(5));
        var duration = arguments.Duration("duration", verb == "max" ? TimeSpan.FromSeconds(15) : TimeSpan.FromSeconds(60));
        var drain = arguments.Duration("drain", TimeSpan.FromSeconds(30));
        var writers = verb == "max" ? arguments.Ints("writers", [1, 2, 4, 8, 16, 32]) : [];
        FaultOptions? fault = null;
        if (verb == "fault")
        {
            var holder = arguments.String("holder", "idle").ToLowerInvariant() switch
            {
                "idle" => HolderKind.Idle,
                "suspend" => HolderKind.Suspend,
                "stall" => HolderKind.Stall,
                "hang" => HolderKind.Hang,
                _ => throw new UsageException("--holder is idle, suspend, stall or hang."),
            };
            fault = new FaultOptions(
                holder,
                arguments.Double("rate", 20, 0.1, 1_000_000),
                arguments.Duration("fault-after", TimeSpan.FromSeconds(5)),
                arguments.Duration("after-resume", TimeSpan.FromSeconds(5)),
                arguments.Duration("max-wait", TimeSpan.FromSeconds(120)),
                arguments.Duration("hold-limit", TimeSpan.FromSeconds(90)),
                drain);
        }

        var connection = ConnectionSource.Read(arguments);
        arguments.RequireAllRead();
        Redaction.Register(connection);

        var report = new RunReport
        {
            Mode = verb,
            Mechanism = mechanism == SequenceMechanism.RowLock ? "rowlock" : "committer",
            Label = label,
            StartedAt = DateTimeOffset.UtcNow,
            Machine = MachineFacts.Read(),
            Parameters = arguments.Effective,
        };

        var limits = await ServerLimitsReader.Read(connection, Interrupt.Token);
        var poolSize = limits.PoolFor(requestedPool, out var connectionsNote);
        arguments.Set("connections", poolSize.ToString(CultureInfo.InvariantCulture));
        report.Parameters = arguments.Effective;
        if (connectionsNote is not null)
        {
            Console.Error.WriteLine(connectionsNote);
        }

        await using var database = await TestDatabase.Create(connection, isolation, poolSize, CancellationToken.None);
        report.Place = database.Name;
        report.PlaceKind = isolation.ToString().ToLowerInvariant();
        Console.Error.WriteLine($"Working in the {report.PlaceKind} {database.Name}, which is removed at the end and if the run is interrupted.");
        try
        {
            var settings = settingsTemplate with { ConnectionString = database.ConnectionString };
            report.Server = await ServerFacts.Read(settings, Interrupt.Token);
            await using var store = new MeasuredStore(new EfSiteStore(settings));

            // The tool works in a database it has just made, so it makes the schema itself: a site does not
            // make its own (decision 123).
            await store.CreateSchema(Interrupt.Token);
            var site = new SiteService(ToolEnvironment(), store);
            var workload = await Workload.Prepare(site, shape, Interrupt.Token);
            var changesBefore = (await ChangeLogReader.Read(store, long.MaxValue, Interrupt.Token)).Changes.Count;

            switch (verb)
            {
                case "rate":
                    report.Rate = await RunRate(workload, shape, rate, warmup, duration, drain);
                    report.Verdict = Interrupt.Token.IsCancellationRequested
                        ? new VerdictResult(Verdict.NotAMeasurement, ["The run was interrupted before it finished, so it measured less than it set out to."])
                        : shape.RefusedShare > 0
                            ? new VerdictResult(Verdict.NotAMeasurement, ["The run included writes the product refuses, which are not commits: it checks the order of the log and measures nothing against the target."])
                            : TargetVerdict.Evaluate(
                            new TargetCriteria(),
                            rate,
                            report.Rate.Window.CommitsPerSecond,
                            report.Rate.Window.Latency.WaitFromSchedule.P99,
                            report.Rate.Window.Commits,
                            report.Rate.Window.Failed,
                            report.Rate.Window.Unanswered,
                            report.Server.Setting("synchronous_commit"),
                            report.Server.Setting("fsync"));
                    break;
                case "max":
                    report.Max = await RunMax(workload, shape, writers, warmup, duration);
                    break;
                default:
                    report.Fault = await FaultRun.Run(fault!, workload, store, shape, settings, database.ConnectionString, Interrupt.Token);
                    if (!report.Fault.ResumedWithinBound)
                    {
                        report.Failed = true;
                        report.FailureReason = report.Fault.Resumed
                            ? $"Writes resumed, but after {report.Fault.FirstCommitAfterSeconds:0.#} s, not within the {report.Fault.BoundSeconds:0.#} s the timeouts allow."
                            : $"Writes did not resume within {fault!.MaxWait.TotalSeconds:0.#} s.";
                    }

                    break;
            }

            // Whatever the mode and whatever the figures: the log the run wrote must hold the order T-1 and
            // T-2 demand, and the number of changes the writes the run was told committed account for.
            report.Order = await ChangeLogReader.Check(store, workload, changesBefore, CancellationToken.None);
            if (!report.Order.Ok)
            {
                report.Failed = true;
                report.FailureReason = (report.FailureReason is null ? string.Empty : report.FailureReason + " ") + "The change log the run wrote broke the order: " + string.Join(' ', report.Order.Problems);
            }

            RunNotes.Add(report);
        }
        finally
        {
            report.FinishedAt = DateTimeOffset.UtcNow;
        }

        Console.Out.WriteLine(TextReport.Render(report));
        var path = jsonPath ?? $"counter-load-{report.Mode}-{report.Mechanism}-{report.StartedAt:yyyyMMddTHHmmssZ}.json";
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(report, RunReport.JsonOptions));
        Console.Out.WriteLine($"The same report, as JSON, is in {path}.");
        return report.Failed ? ExitFailed : 0;
    }

    private static async Task<RateResult> RunRate(Workload workload, WorkloadShape shape, double rate, TimeSpan warmup, TimeSpan duration, TimeSpan drain)
    {
        var total = warmup + duration;
        var arrivals = ArrivalSchedule.CountIn(total.TotalSeconds, rate);
        var (records, start) = await OpenLoop.Run(workload, rate, arrivals, shape, drain, OpenLoop.StartAhead(), Interrupt.Token);
        var runEnd = Stopwatch.GetTimestamp();
        var from = start + (long)(warmup.TotalSeconds * Stopwatch.Frequency);
        var to = start + (long)(total.TotalSeconds * Stopwatch.Frequency);
        return new RateResult
        {
            OfferedPerSecond = rate,
            WarmupSeconds = warmup.TotalSeconds,
            DurationSeconds = duration.TotalSeconds,
            Window = WindowResult.Of(records, from, to, runEnd),
        };
    }

    private static async Task<MaxResult> RunMax(Workload workload, WorkloadShape shape, IReadOnlyList<int> writers, TimeSpan warmup, TimeSpan duration)
    {
        var result = new MaxResult();
        foreach (var count in writers)
        {
            if (Interrupt.Token.IsCancellationRequested)
            {
                break;
            }

            var begun = Stopwatch.GetTimestamp();
            var records = await ClosedLoop.Run(workload, count, shape, warmup + duration, Interrupt.Token);
            var from = begun + (long)(warmup.TotalSeconds * Stopwatch.Frequency);
            var to = begun + (long)((warmup + duration).TotalSeconds * Stopwatch.Frequency);
            var level = new MaxLevel { Writers = count, Window = WindowResult.Of(records, from, to, Stopwatch.GetTimestamp()) };
            result.Levels.Add(level);
            if (level.Window.CommitsPerSecond > result.BestCommitsPerSecond)
            {
                (result.BestCommitsPerSecond, result.BestWriters) = (level.Window.CommitsPerSecond, count);
            }
        }

        return result;
    }

    private static SiteEnvironment ToolEnvironment()
    {
        var random = new ToolRandom();
        return new SiteEnvironment(
            new SiteId(Guid.NewGuid()), "counter-load", TimeProvider.System, new ToolMonotonicClock(), new AlwaysSynchronised(),
            new Version7IdentifierSource(TimeProvider.System, random), random)
        {
            PasswordIterations = 1_000,
        };
    }

    private sealed class ToolRandom : IRandomSource
    {
        public void Fill(Span<byte> destination) => System.Security.Cryptography.RandomNumberGenerator.Fill(destination);
    }

    private sealed class AlwaysSynchronised : IClockSynchronisation
    {
        public bool IsSynchronised => true;
    }

    private sealed class ToolMonotonicClock : IMonotonicClock
    {
        public BootId CurrentBoot { get; } = new(Guid.NewGuid());

        public TimeSpan SinceBootIncludingSuspend => TimeSpan.FromMilliseconds(System.Environment.TickCount64);

        public TimeSpan SinceBootAwake => TimeSpan.FromMilliseconds(System.Environment.TickCount64);
    }
}

/// <summary>The notes a report carries about what a reader must not conclude from it.</summary>
internal static class RunNotes
{
    public static void Add(RunReport report)
    {
        var server = report.Server!;
        if (string.Equals(server.Setting("synchronous_commit"), "off", StringComparison.OrdinalIgnoreCase))
        {
            report.Notes.Add("NOT A MEASUREMENT OF THE TARGET: synchronous_commit is off, so a commit does not wait for the flush that the target is about.");
        }

        if (string.Equals(server.Setting("fsync"), "off", StringComparison.OrdinalIgnoreCase))
        {
            report.Notes.Add("NOT A MEASUREMENT OF THE TARGET: fsync is off, so the server never flushes.");
        }

        if (server.ServerOnLoopback == true)
        {
            report.Notes.Add("The server is on the same machine as the tool: they share its processors and its disk, which a deployment does not.");
        }

        if (!string.IsNullOrEmpty(server.Setting("synchronous_standby_names")))
        {
            report.Notes.Add("synchronous_standby_names is set: a commit waits for a standby as well as for the local flush.");
        }

        if (report.Mode == "max")
        {
            report.Notes.Add("The max mode judges nothing against the target: with writers always waiting, the wait for the counter is the queue of all of them.");
        }

        if (report.Mode == "fault" && report.Mechanism == "committer" && report.Fault is { Holder: "hang" })
        {
            report.Notes.Add("A transaction that never returns stops the committer, which runs every transaction one after another; the server's timeouts end its session but cannot return its code.");
        }
    }
}

/// <summary>The process a fault run starts to hold the counter and be suspended.</summary>
internal static class HolderChild
{
    public static async Task<int> Run()
    {
        var connection = System.Environment.GetEnvironmentVariable(Program.HolderChildVariable);
        if (string.IsNullOrEmpty(connection))
        {
            return 2;
        }

        await using var open = new NpgsqlConnection(connection);
        await open.OpenAsync();
        await using var transaction = await open.BeginTransactionAsync();
        await HolderSql.TakeCounter(open, transaction, CancellationToken.None);
        await Console.Out.WriteLineAsync($"held {open.ProcessID}");
        await Console.Out.FlushAsync();

        // Nothing more is sent until the parent says the run is over; then the commit shows how the session ended.
        await Console.In.ReadLineAsync();
        try
        {
            await transaction.CommitAsync();
            await Console.Out.WriteLineAsync("ended The holder's commit succeeded: its session was never ended.");
        }
        catch (Exception e)
        {
            await Console.Out.WriteLineAsync("ended " + ErrorKind.Of(e));
        }

        return 0;
    }
}

internal static class Usage
{
    public const string Text = """
        counter-load: measures the two mechanisms that allocate a site's sequences and HLC (the row lock and the single committer) on PostgreSQL.

        counter-load <mode> --mechanism rowlock|committer [options]

        Modes
          rate    An open loop at --rate writes a second for --duration, after --warmup. Reports the commits achieved a second,
                  the wait for the counter and the whole write (50th, 99th, 99.9th percentile, maximum), errors by kind, and a verdict
                  against the target of 200 commits a second with the 99th percentile of the wait under 50 ms.
          max     A closed loop of each number of --writers in turn, for the highest sustained rate.
          fault   Writers run at --rate; a holder takes the counter and stops (--holder idle|suspend|stall|hang). Reports what each
                  waiting writer got and after how long, how long no write committed, what ended the holder, and whether writes
                  resumed within the timeouts. Exits 1 if they did not.

        The connection
          Set the environment variable ALEXANDRIA_LOAD_POSTGRES (or the one --connection-env names), or name a file with
          --connection-file. It is never read from the command line and never printed. The role must be able to create a database
          (or, with --isolation schema, a schema); the run works only in one it creates with a random name and removes at the end.

        Options (defaults in brackets)
          --rate 200                writes a second offered (rate, fault: 20)
          --duration 60s            measured time (max: 15s per level)       --warmup 5s (max: 3s)      --drain 30s
          --writers 1,2,4,8,16,32   writers of each level (max)
          --bulky-share 0.1         share of writes that publish a generation with its chunks; the rest are audit events
          --refused-share 0         share of writes the product refuses, to undo a transaction as often (CI only; not a measurement)
          --chunks 100              chunks in a bulky write                  --chunk-characters 600     --sources 32
          --lock-timeout 5s         lock_timeout of the writer connections   --statement-timeout 30s    --idle-timeout 30s
          --batch-limit 32          the committer's bound on a batch         --connections auto         bound of each of the two pools
          --isolation database      or schema
          --holder idle             fault: idle | suspend | stall | hang     --fault-after 5s           --after-resume 5s
          --max-wait 120s           fault: give up waiting for writes to resume   --hold-limit 90s      fault hang: when it lets go
          --seed 1  --label text    --json path (default counter-load-<mode>-<mechanism>-<time>.json)

        A duration is a number with ms, s, m or h. The report lists every parameter of the run.
        """;
}
