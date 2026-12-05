using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Alexandria.Simulation.Product;

/// <summary>
/// Changes that take a race's mechanism away, made from test code and never in the product (P0-19, part 2,
/// item 6; engine.md, "Proofs that a race can fail"). Each is an interceptor added before the harness's own to
/// every store <see cref="ProductSite.SettingsOf"/> makes, and is chosen for a whole run by <see cref="Variable"/>:
/// a run of the suite with one set must fail the races whose mechanism it takes away. None is ever set in a run
/// that is meant to pass, and every test of a run with one set carries a warning that names it.
/// </summary>
public static partial class Mutations
{
    /// <summary>The environment variable that names the change a run makes; absent or empty, none.</summary>
    public const string Variable = "ALEXANDRIA_TEST_MUTATION";

    /// <summary>
    /// The counter's statement is not sent, and is reported as having found the counter: no writer locks
    /// anything before its work, so its reads and decisions run beside another writer's, and the first lock it
    /// takes is its store of the counter at its end.
    /// </summary>
    public const string CounterLocksNothing = "counter-locks-nothing";

    /// <summary>
    /// A writer's purge check finds nothing: the read of the purge set by a writer's transaction is rewritten to
    /// match no row, so a write or an application of a purged entity's change is not refused or made a no-op.
    /// </summary>
    public const string PurgeCheckDropped = "purge-check-dropped";

    /// <summary>
    /// A consistent read is not one snapshot: a transaction the product begins at repeatable read is begun at
    /// read committed instead, so each of its statements reads what is committed when it starts.
    /// </summary>
    public const string ConsistentReadAtReadCommitted = "consistent-read-at-read-committed";

    /// <summary>
    /// A writer's decisions read the purge set and the conversations as they were before it took the counter:
    /// its first statement copies both tables, as committed then, into tables of its own transaction, and then
    /// takes the counter; every later read of either table in that transaction reads the copy. The counter still
    /// locks, so writers are still one at a time and their sequences do not collide: only what a decision reads
    /// is moved before the exclusion. It sends a statement before the counter's, so the guard on a writer's order
    /// is off under it.
    /// </summary>
    public const string ReadsBeforeTheExclusion = "reads-before-the-exclusion";

    /// <summary>
    /// The tree the run was built from was changed by a script over a scratch copy (engine.md, "Proofs that
    /// a race can fail"); no interceptor is added. A script's change may break a writer's order, so the guard
    /// on it is off.
    /// </summary>
    public const string Script = "script";

    /// <summary>The names <see cref="Variable"/> may hold.</summary>
    public static IReadOnlyList<string> Names { get; } =
        [CounterLocksNothing, PurgeCheckDropped, ConsistentReadAtReadCommitted, ReadsBeforeTheExclusion, Script];

    /// <summary>The name <see cref="Variable"/> holds, checked; null when it holds none. An unknown name fails.</summary>
    public static string? ThisRun
    {
        get
        {
            var name = Environment.GetEnvironmentVariable(Variable)?.Trim();
            return string.IsNullOrEmpty(name)
                ? null
                : Names.Contains(name, StringComparer.Ordinal)
                    ? name
                    : throw new InvalidOperationException($"{Variable} is '{name}'; it names one of: {string.Join(", ", Names)}, or is not set.");
        }
    }

    /// <summary>
    /// Whether the guard on a writer's order is checked in this run: always, but under a change that itself
    /// sends a statement before the counter's (<see cref="ReadsBeforeTheExclusion"/>, <see cref="Script"/>).
    /// </summary>
    public static bool ChecksWriterOrder => ChecksWriterOrderUnder(ThisRun);

    /// <summary>Whether the guard on a writer's order is checked under the change named <paramref name="name"/>.</summary>
    public static bool ChecksWriterOrderUnder(string? name) => name?.Trim() is not (ReadsBeforeTheExclusion or Script);

    /// <summary>
    /// The interceptors of the change <see cref="Variable"/> names, for every store of the run; none when it names
    /// none. When it names one, the test that made the store carries a warning naming it and saying whether the
    /// guard on a writer's order is on.
    /// </summary>
    public static IReadOnlyList<IInterceptor> ForThisRun()
    {
        var name = ThisRun;
        if (name is not null)
        {
            Xunit.TestContext.Current.AddWarning(
                $"{Variable}={name}: this run makes a change that takes a race's mechanism away; the guard on a writer's order is "
                + (ChecksWriterOrder ? "on." : "off."));
        }

        return Interceptors(name);
    }

    /// <summary>The interceptors of the change named <paramref name="name"/>; none for none or a script; an unknown name fails.</summary>
    public static IReadOnlyList<IInterceptor> Interceptors(string? name) => name?.Trim() switch
    {
        null or "" or Script => [],
        CounterLocksNothing => [new DropCounterStatement()],
        PurgeCheckDropped => [new DropPurgeCheck()],
        ConsistentReadAtReadCommitted => [new ReadCommittedForConsistentReads()],
        ReadsBeforeTheExclusion => [new ReadBeforeTheCounter()],
        var other => throw new InvalidOperationException(
            $"{Variable} is '{other}'; it names one of: {string.Join(", ", Names)}, or is not set."),
    };

    [GeneratedRegex("""FROM\s+"PurgedEntity"\s+AS\s+(?<alias>"?\w+"?)\s+WHERE\s""", RegexOptions.CultureInvariant)]
    private static partial Regex PurgeCheck();

    [GeneratedRegex("""(?<keyword>\b(?:FROM|JOIN)\s+)"(?<table>PurgedEntity|Conversation)"(?=\s)""", RegexOptions.CultureInvariant)]
    private static partial Regex CopiedTableRead();

    private sealed class DropCounterStatement : DbCommandInterceptor
    {
        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result) =>
            Takes(command) ? InterceptionResult<int>.SuppressWithResult(1) : result;

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Takes(command) ? InterceptionResult<int>.SuppressWithResult(1) : result);

        private static bool Takes(DbCommand command) => command.Transaction is not null && CounterStatement.Takes(command.CommandText);
    }

    private sealed class ReadCommittedForConsistentReads : DbTransactionInterceptor
    {
        public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default) =>
            eventData.IsolationLevel == System.Data.IsolationLevel.RepeatableRead
                ? InterceptionResult<DbTransaction>.SuppressWithResult(await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, cancellationToken))
                : result;
    }

    private sealed class DropPurgeCheck : DbCommandInterceptor
    {
        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Rewrite(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Rewrite(command);
            return ValueTask.FromResult(result);
        }

        private static void Rewrite(DbCommand command)
        {
            if (command.Transaction is not null && PurgeCheck().IsMatch(command.CommandText))
            {
                command.CommandText = PurgeCheck().Replace(command.CommandText, m => m.Value + "FALSE AND ", 1);
            }
        }
    }

    /// <summary><see cref="ReadsBeforeTheExclusion"/>: PostgreSQL only (temporary tables dropped at commit).</summary>
    private sealed class ReadBeforeTheCounter : DbCommandInterceptor
    {
        private const string Copies =
            """CREATE TEMP TABLE "PurgedEntity_before" ON COMMIT DROP AS SELECT * FROM "PurgedEntity"; """
            + """CREATE TEMP TABLE "Conversation_before" ON COMMIT DROP AS SELECT * FROM "Conversation"; """;

        private readonly ConditionalWeakTable<DbTransaction, object> _copied = [];

        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            Rewrite(command);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Rewrite(command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Rewrite(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Rewrite(command);
            return ValueTask.FromResult(result);
        }

        private void Rewrite(DbCommand command)
        {
            if (command.Transaction is not { } transaction)
            {
                return;
            }

            if (CounterStatement.Takes(command.CommandText))
            {
                // Read committed: each copy reads what is committed as it starts, before the counter's wait.
                command.CommandText = Copies + command.CommandText;
                _copied.AddOrUpdate(transaction, new object());
            }
            else if (_copied.TryGetValue(transaction, out _) && command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            {
                command.CommandText = CopiedTableRead().Replace(command.CommandText, m => m.Groups["keyword"].Value + "\"" + m.Groups["table"].Value + "_before\"");
            }
        }
    }
}
