using System.Diagnostics;
using System.Runtime.InteropServices;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Npgsql;

namespace Alexandria.CounterLoad;

/// <summary>Who takes the exclusion and stops.</summary>
public enum HolderKind
{
    /// <summary>A session of the tool takes the counter in a transaction and says nothing more: a worker that idles in its transaction.</summary>
    Idle,

    /// <summary>A child process of the tool takes the counter, and the operating system suspends the whole process: a worker that freezes.</summary>
    Suspend,

    /// <summary>
    /// A transaction of the mechanism under test, run through its own allocator, stops inside its part
    /// under the exclusion until the server ends its session, as a worker whose call to the database
    /// is stuck does. For the committer this is the committer's own transaction.
    /// </summary>
    Stall,

    /// <summary>
    /// As <see cref="Stall"/>, but the transaction stops for good in the process, as code that never
    /// returns does, and is released only when the hold limit passes. The database cannot clear it.
    /// </summary>
    Hang,
}

/// <summary>What a fault run does.</summary>
public sealed record FaultOptions(
    HolderKind Holder,
    double OfferedPerSecond,
    TimeSpan FaultAfter,
    TimeSpan AfterResume,
    TimeSpan MaxWait,
    TimeSpan HoldLimit,
    TimeSpan Drain);

/// <summary>When a holder began to hold the exclusion, in ticks of <see cref="Stopwatch"/>, and the server's backend process of its session if it is known.</summary>
internal readonly record struct Held(long At, int? BackendPid);

internal abstract class Holder : IAsyncDisposable
{
    public abstract string Description { get; }

    /// <summary>Takes the exclusion and stops; returns once it is held, with the backend process of the holder's session if it is known.</summary>
    public abstract Task<Held> Start(CancellationToken cancellationToken);

    /// <summary>The server has ended the holder's session.</summary>
    public virtual void SessionEnded()
    {
    }

    /// <summary>Lets a holder that is stopped in the process go.</summary>
    public virtual void Release()
    {
    }

    /// <summary>Ends the holder and says what it learned about how it ended.</summary>
    public abstract Task<string?> Finish();

    public virtual ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>A session of the tool that takes the counter and idles.</summary>
internal sealed class IdleHolder(string connection) : Holder
{
    private NpgsqlConnection? _connection;
    private NpgsqlTransaction? _transaction;

    public override string Description =>
        "A session of the tool, connected as the product's writers are, takes the counter row in a transaction and sends nothing more.";

    public override async Task<Held> Start(CancellationToken cancellationToken)
    {
        _connection = new NpgsqlConnection(connection);
        await _connection.OpenAsync(cancellationToken);
        _transaction = await _connection.BeginTransactionAsync(cancellationToken);
        await HolderSql.TakeCounter(_connection, _transaction, cancellationToken);
        return new Held(Stopwatch.GetTimestamp(), _connection.ProcessID);
    }

    public override async Task<string?> Finish()
    {
        if (_transaction is null)
        {
            return null;
        }

        try
        {
            await _transaction.CommitAsync();
            return "The holder's commit succeeded: its session was never ended.";
        }
        catch (Exception e)
        {
            return Redaction.Scrub(ErrorKind.Of(e));
        }
    }

    public override async ValueTask DisposeAsync()
    {
        try
        {
            if (_connection is not null)
            {
                await _connection.DisposeAsync();
            }
        }
        catch (Exception)
        {
            // The session may be gone already.
        }
    }
}

/// <summary>A child process that takes the counter, suspended by the operating system.</summary>
internal sealed class SuspendHolder(string connection) : Holder
{
    private Process? _child;
    private bool _suspended;

    public override string Description =>
        "A child process of the tool, connected as the product's writers are, takes the counter row in a transaction; the tool then suspends the whole process through the operating system (" +
        (OperatingSystem.IsWindows() ? "NtSuspendProcess" : "SIGSTOP") + "). Its connection stays open and its kernel keeps answering the server, but nothing in it runs.";

    public override async Task<Held> Start(CancellationToken cancellationToken)
    {
        var (file, leading) = ChildCommand();
        var info = new ProcessStartInfo(file)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in leading)
        {
            info.ArgumentList.Add(argument);
        }

        info.ArgumentList.Add(Program.HolderChildVerb);
        info.Environment[Program.HolderChildVariable] = connection;
        _child = Process.Start(info) ?? throw new InvalidOperationException("The holder process could not be started.");
        var line = await ReadLine(_child, TimeSpan.FromSeconds(60), cancellationToken)
            ?? throw new InvalidOperationException("The holder process did not report that it holds the counter.");
        var heldAt = Stopwatch.GetTimestamp();
        if (!line.StartsWith("held ", StringComparison.Ordinal) || !int.TryParse(line.AsSpan(5), out var pid))
        {
            throw new InvalidOperationException("The holder process said: " + Redaction.Scrub(line));
        }

        ProcessControl.Suspend(_child);
        _suspended = true;
        return new Held(heldAt, pid);
    }

    public override async Task<string?> Finish()
    {
        if (_child is null)
        {
            return null;
        }

        if (_suspended)
        {
            ProcessControl.Resume(_child);
            _suspended = false;
        }

        await _child.StandardInput.WriteLineAsync("end");
        var line = await ReadLine(_child, TimeSpan.FromSeconds(30), CancellationToken.None);
        return line is null ? "The holder process did not report how its transaction ended." : Redaction.Scrub(line.StartsWith("ended ", StringComparison.Ordinal) ? line[6..] : line);
    }

    public override ValueTask DisposeAsync()
    {
        try
        {
            if (_child is { HasExited: false })
            {
                _child.Kill(entireProcessTree: true);
            }

            _child?.Dispose();
        }
        catch (Exception)
        {
            // Already gone.
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>The program to start for a copy of this tool, and the arguments that come before the verb.</summary>
    private static (string File, string[] Leading) ChildCommand()
    {
        var path = Environment.ProcessPath ?? throw new InvalidOperationException("The path of this program is not known.");
        var name = Path.GetFileNameWithoutExtension(path);
        return string.Equals(name, "dotnet", StringComparison.OrdinalIgnoreCase)
            ? (path, [Environment.GetCommandLineArgs()[0]])
            : (path, []);
    }

    private static async Task<string?> ReadLine(Process child, TimeSpan limit, CancellationToken cancellationToken)
    {
        try
        {
            return await child.StandardOutput.ReadLineAsync(cancellationToken).AsTask().WaitAsync(limit, cancellationToken);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }
}

/// <summary>Suspends and resumes a process by the means each operating system has.</summary>
internal static class ProcessControl
{
    public static void Suspend(Process process)
    {
        if (OperatingSystem.IsWindows())
        {
            Check(NtSuspendProcess(process.Handle), "NtSuspendProcess");
        }
        else if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            Check(Kill(process.Id, OperatingSystem.IsMacOS() ? 17 : 19), "kill(SIGSTOP)");
        }
        else
        {
            throw new PlatformNotSupportedException("This platform has no way to suspend a process that the tool knows.");
        }
    }

    public static void Resume(Process process)
    {
        if (OperatingSystem.IsWindows())
        {
            Check(NtResumeProcess(process.Handle), "NtResumeProcess");
        }
        else if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            Check(Kill(process.Id, OperatingSystem.IsMacOS() ? 19 : 18), "kill(SIGCONT)");
        }
    }

    private static void Check(int result, string call)
    {
        if (result != 0)
        {
            throw new InvalidOperationException($"{call} failed with {result}.");
        }
    }

    [DllImport("ntdll.dll", EntryPoint = "NtSuspendProcess")]
    private static extern int NtSuspendProcess(IntPtr processHandle);

    [DllImport("ntdll.dll", EntryPoint = "NtResumeProcess")]
    private static extern int NtResumeProcess(IntPtr processHandle);

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int Kill(int pid, int signal);
}

/// <summary>A transaction of the mechanism under test that stops inside its part under the exclusion.</summary>
internal sealed class StallingHolder(ISequenceAllocator allocator, bool releasedWhenSessionEnds) : Holder
{
    private readonly TaskCompletionSource _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task<bool>? _run;
    private long _heldAt;

    public override string Description => releasedWhenSessionEnds
        ? "A transaction run through the mechanism under test takes the counter and stops inside its part under the exclusion, as a worker whose call to the database is stuck does; it goes on when the server ends its session. Under the committer this is the committer's own transaction."
        : "A transaction run through the mechanism under test takes the counter and stops inside its part under the exclusion for good, as code that never returns does; it is let go only when the hold limit passes. Under the committer this is the committer's own transaction.";

    public override async Task<Held> Start(CancellationToken cancellationToken)
    {
        _run = allocator.Run(new Stall(this, _held, _release.Task), CancellationToken.None);
        await _held.Task.WaitAsync(TimeSpan.FromSeconds(60), cancellationToken);
        return new Held(_heldAt, null);
    }

    public override void SessionEnded()
    {
        if (releasedWhenSessionEnds)
        {
            _release.TrySetResult();
        }
    }

    public override void Release() => _release.TrySetResult();

    public override async Task<string?> Finish()
    {
        if (_run is null)
        {
            return null;
        }

        _release.TrySetResult();
        try
        {
            await _run.WaitAsync(TimeSpan.FromSeconds(30));
            return "The held transaction committed: its session was never ended.";
        }
        catch (TimeoutException)
        {
            return "The held transaction did not return.";
        }
        catch (Exception e)
        {
            return Redaction.Scrub(ErrorKind.Of(e));
        }
    }

    private sealed class Stall(StallingHolder owner, TaskCompletionSource held, Task release) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            owner._heldAt = Stopwatch.GetTimestamp();
            held.TrySetResult();
            await release;

            // After the pause the transaction reads, which a session the server ended cannot do.
            await writer.Counter(cancellationToken);
            return TransactionEnd<bool>.Committed(true, null);
        }
    }
}

internal static class HolderSql
{
    /// <summary>The statement that takes the counter, as the product's does: an update that changes nothing.</summary>
    public static async Task TakeCounter(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "update \"SiteCounter\" set \"NextSequence\" = \"NextSequence\"";
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

/// <summary>
/// The fault mode: writers run at a modest rate; a holder takes the exclusion and stops; the run
/// reports what each waiting writer got and after how long, how long no write committed, what ended
/// the holder, and whether writes resumed within the timeouts.
/// </summary>
internal static class FaultRun
{
    public static async Task<FaultResult> Run(
        FaultOptions options,
        Workload workload,
        ISiteStore store,
        WorkloadShape shape,
        SiteDatabaseSettings settings,
        string monitorConnection,
        CancellationToken interrupt)
    {
        var writerConnection = new NpgsqlConnectionStringBuilder(SiteDatabaseProviders.PostgreSqlConnection(settings, forWriters: true))
        {
            Pooling = false,
            ApplicationName = "counter-load-holder",
        }.ConnectionString;
        await using Holder holder = options.Holder switch
        {
            HolderKind.Idle => new IdleHolder(writerConnection),
            HolderKind.Suspend => new SuspendHolder(writerConnection),
            HolderKind.Stall => new StallingHolder(store.Transactions, releasedWhenSessionEnds: true),
            HolderKind.Hang => new StallingHolder(store.Transactions, releasedWhenSessionEnds: false),
            _ => throw new ArgumentOutOfRangeException(nameof(options)),
        };

        var result = new FaultResult
        {
            Holder = options.Holder.ToString().ToLowerInvariant(),
            HolderDescription = holder.Description,
            OfferedPerSecond = options.OfferedPerSecond,
            BoundSeconds = (settings.IdleInTransactionTimeout + settings.CounterLockTimeout).TotalSeconds + 1,
        };

        using var stopIssuing = CancellationTokenSource.CreateLinkedTokenSource(interrupt);
        var start = OpenLoop.StartAhead();
        var load = OpenLoop.Run(workload, options.OfferedPerSecond, null, shape, options.Drain, start, stopIssuing.Token);

        await using var monitor = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(monitorConnection) { Pooling = false, ApplicationName = "counter-load-monitor" }.ConnectionString);
        await monitor.OpenAsync(CancellationToken.None);

        try
        {
            await Delay(options.FaultAfter, interrupt);
            var started = await holder.Start(interrupt);
            var held = started.At;
            var pid = started.BackendPid;
            result.HolderHeldAtSeconds = Seconds(held - start);
            if (pid is null)
            {
                pid = await FindIdleInTransaction(monitor, interrupt);
            }

            result.HolderBackendPid = pid;

            var sessionEnded = false;
            var resumed = false;
            long resumedAt = 0;
            while (!interrupt.IsCancellationRequested)
            {
                var now = Stopwatch.GetTimestamp();
                if (pid is { } backend && !sessionEnded && !await SessionExists(monitor, backend))
                {
                    sessionEnded = true;
                    result.SessionEndedAfterSeconds = Seconds(now - held);
                    holder.SessionEnded();
                }

                if (!resumed && workload.LastCommitScheduled >= held)
                {
                    resumed = true;
                    resumedAt = now;
                }

                if (options.Holder == HolderKind.Hang && now - held >= options.HoldLimit.TotalSeconds * Stopwatch.Frequency)
                {
                    holder.Release();
                }

                if (resumed && now - resumedAt >= options.AfterResume.TotalSeconds * Stopwatch.Frequency)
                {
                    break;
                }

                if (!resumed && now - held >= options.MaxWait.TotalSeconds * Stopwatch.Frequency)
                {
                    break;
                }

                await Delay(TimeSpan.FromMilliseconds(100), interrupt);
            }

            result.Resumed = resumed;
        }
        finally
        {
            await stopIssuing.CancelAsync();
            result.HolderEnd = await holder.Finish();
        }

        var (records, _) = await load;
        Analyse(result, records, start);
        return result;
    }

    private static void Analyse(FaultResult result, IReadOnlyList<WriteRecord> records, long start)
    {
        var held = start + (long)(result.HolderHeldAtSeconds * Stopwatch.Frequency);
        var runEnd = Stopwatch.GetTimestamp();

        // A commit that is answered within a tenth of a second of the holder taking the counter may be
        // the write that held it before, being told: it is not one that got past the holder.
        var guard = held + (Stopwatch.Frequency / 10);
        var committed = records.Where(r => r.Outcome == WriteOutcome.Committed).ToList();
        var firstAfter = committed.Where(r => r.Completed > guard).OrderBy(r => r.Completed).FirstOrDefault();
        var end = records.Count == 0 ? held : records.Max(r => Math.Max(r.Scheduled, r.Completed)) + 1;
        var resumedAt = firstAfter?.Completed ?? end;
        if (firstAfter is not null)
        {
            result.FirstCommitAfterSeconds = Seconds(firstAfter.Completed - held);
            var before = committed.Where(r => r.Completed <= guard).Select(r => r.Completed).DefaultIfEmpty(held).Max();
            result.NoCommitSeconds = Seconds(firstAfter.Completed - before);
            result.ResumedWithinBound = result.FirstCommitAfterSeconds <= result.BoundSeconds;
        }

        // The writes in flight while the exclusion was held, those the holder could have delayed; the
        // others ran before it or after the writes resumed.
        var inFlight = records.Where(r => r.Scheduled < resumedAt && (r.Outcome == WriteOutcome.Pending || r.Completed > held)).ToList();
        var inFlightSet = inFlight.ToHashSet();
        result.BeforeFault = WindowResult.OfGroup([.. records.Where(r => r.Scheduled < held && !inFlightSet.Contains(r))], Seconds(held - start), runEnd);
        result.DuringFault = WindowResult.OfGroup(inFlight, Seconds(resumedAt - held), runEnd);
        if (firstAfter is not null)
        {
            result.AfterFault = WindowResult.OfGroup([.. records.Where(r => r.Scheduled >= resumedAt)], Seconds(end - resumedAt), runEnd);
        }
    }

    private static double Seconds(long ticks) => ticks / (double)Stopwatch.Frequency;

    private static async Task Delay(TimeSpan span, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(span, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // An interrupt ends the wait, and the run unwinds.
        }
    }

    private static async Task<bool> SessionExists(NpgsqlConnection monitor, int pid)
    {
        await using var command = monitor.CreateCommand();
        command.CommandText = "select count(*) from pg_stat_activity where pid = $1";
        command.Parameters.AddWithValue(pid);
        return Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    /// <summary>The backend of the session that has sat idle in a transaction the longest: the one a stalled holder left.</summary>
    private static async Task<int?> FindIdleInTransaction(NpgsqlConnection monitor, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 30 && !cancellationToken.IsCancellationRequested; attempt++)
        {
            await using var command = monitor.CreateCommand();
            command.CommandText =
                "select pid from pg_stat_activity where application_name = 'counter-load' and state = 'idle in transaction' order by xact_start limit 1";
            if (await command.ExecuteScalarAsync(CancellationToken.None) is int pid)
            {
                return pid;
            }

            await Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
        }

        return null;
    }
}
