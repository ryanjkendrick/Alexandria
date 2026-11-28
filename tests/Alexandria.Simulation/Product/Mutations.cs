using System.Data.Common;
using System.Text.RegularExpressions;
using Alexandria.Simulation.Hosting;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Alexandria.Simulation.Product;

/// <summary>
/// Changes that take a race's mechanism away, made from test code and never in the product (P0-19, part 2,
/// item 6; engine.md, "Proofs that a race can fail"). Each is an interceptor added to every instance's store
/// before the harness's own (<see cref="ProductSite.Mutation"/>), and is chosen for a whole run by
/// <see cref="Variable"/>: a run of the suite with one set must fail the races whose mechanism it takes away.
/// None is ever set in a run that is meant to pass.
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
    /// The tree the run was built from was changed by a script over a scratch copy (engine.md, "Proofs that
    /// a race can fail"); no interceptor is added.
    /// </summary>
    public const string Script = "script";

    /// <summary>The names <see cref="Variable"/> may hold.</summary>
    public static IReadOnlyList<string> Names { get; } = [CounterLocksNothing, PurgeCheckDropped, ConsistentReadAtReadCommitted, Script];

    /// <summary>The interceptors of the change <see cref="Variable"/> names, for every store of the run; none when it names none.</summary>
    public static IReadOnlyList<IInterceptor> ForThisRun() => Interceptors(Environment.GetEnvironmentVariable(Variable));

    /// <summary>
    /// Whether the run makes a change. The guard on a writer's order is not checked in such a run: it proves
    /// the race tests, and a change may itself break the order the guard checks.
    /// </summary>
    public static bool Active => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable));

    /// <summary>The interceptors of the change named <paramref name="name"/>; none for none or a script; an unknown name fails.</summary>
    public static IReadOnlyList<IInterceptor> Interceptors(string? name) => name?.Trim() switch
    {
        null or "" or Script => [],
        CounterLocksNothing => [new DropCounterStatement()],
        PurgeCheckDropped => [new DropPurgeCheck()],
        ConsistentReadAtReadCommitted => [new ReadCommittedForConsistentReads()],
        var other => throw new InvalidOperationException(
            $"{Variable} is '{other}'; it names one of: {string.Join(", ", Names)}, or is not set."),
    };

    [GeneratedRegex("""FROM\s+"PurgedEntity"\s+AS\s+(?<alias>"?\w+"?)\s+WHERE\s""", RegexOptions.CultureInvariant)]
    private static partial Regex PurgeCheck();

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
}
