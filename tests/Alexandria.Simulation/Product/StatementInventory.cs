using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Alexandria.Simulation.Product;

/// <summary>
/// The inventory of the statements the product sends, by where they run (P0-19, part 3): under the counter
/// (in a writer's transaction, after the statement that takes it), in a writer's transaction before it, in a
/// consistent read, or outside any transaction. It is kept only when <see cref="Variable"/> names a directory,
/// and is then written there as one JSON file for each test process, rewritten as new shapes are met and as
/// the process ends. A statement's shape is its text with each parameter's name made the same and its spaces
/// made one, each statement of a batched command apart. For each shape it keeps how many times it was sent
/// and, the first time, the frames of the product on the stack (an async method's callers above its last
/// resumption are not on the stack, so the frames are a lower bound of the path). It reads nothing and changes
/// nothing of what is sent.
/// </summary>
public static partial class StatementInventory
{
    /// <summary>The environment variable that names the directory the inventory is written to; absent or empty, none is kept.</summary>
    public const string Variable = "ALEXANDRIA_TEST_STATEMENT_INVENTORY";

    /// <summary>Where a statement ran.</summary>
    public const string UnderTheCounter = "counter";
    public const string BeforeTheCounter = "writer-before-counter";
    public const string ConsistentRead = "consistent-read";
    public const string OtherTransaction = "other-transaction";
    public const string Outside = "outside";

    private static readonly string? Directory = Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } d ? d : null;
    private static readonly ConcurrentDictionary<(string Provider, string Where, string Shape), Entry> Entries = new();
    private static readonly Lock WriteLock = new();
    private static int _unwritten;
    private static int _hooked;

    /// <summary>Whether the inventory is kept in this process.</summary>
    public static bool Enabled => Directory is not null;

    /// <summary>The interceptors that keep it for one store, or none when it is not kept.</summary>
    public static IInterceptor[] For(string provider)
    {
        if (Directory is null)
        {
            return [];
        }

        if (Interlocked.Exchange(ref _hooked, 1) == 0)
        {
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Write();
        }

        var tracker = new Tracker(provider);
        return [new Transactions(tracker), new Commands(tracker)];
    }

    /// <summary>The shapes of the statements in one command.</summary>
    public static IEnumerable<string> Shapes(string commandText)
    {
        ArgumentNullException.ThrowIfNull(commandText);
        foreach (var statement in Split(commandText))
        {
            var shape = Spaces().Replace(Parameter().Replace(statement, "@p"), " ").Trim();
            if (shape.Length > 0)
            {
                yield return shape;
            }
        }
    }

    /// <summary>The statements of a command, split at the semicolons that end them outside quotes.</summary>
    public static IEnumerable<string> Split(string commandText)
    {
        ArgumentNullException.ThrowIfNull(commandText);
        var current = new StringBuilder();
        var quote = '\0';
        foreach (var c in commandText)
        {
            if (quote != '\0')
            {
                current.Append(c);
                if (c == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            if (c is '\'' or '"')
            {
                quote = c;
                current.Append(c);
            }
            else if (c == ';')
            {
                yield return current.ToString();
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.ToString().Trim().Length > 0)
        {
            yield return current.ToString();
        }
    }

    private static void Record(string provider, string where, string commandText)
    {
        var isNew = false;
        foreach (var shape in Shapes(commandText))
        {
            var entry = Entries.GetOrAdd((provider, where, shape), _ =>
            {
                isNew = true;
                return new Entry(ProductFrames());
            });
            Interlocked.Increment(ref entry.Count);
        }

        if (isNew || Interlocked.Increment(ref _unwritten) % 5000 == 0)
        {
            Write();
        }
    }

    private static string[] ProductFrames()
    {
        var frames = new List<string>();
        foreach (var frame in new StackTrace(false).GetFrames())
        {
            var method = frame.GetMethod();
            var type = method?.DeclaringType;
            if (type is null)
            {
                continue;
            }

            // An async method runs as the MoveNext of a nested type named after it.
            var name = method!.Name;
            if (type.Name.StartsWith('<') && type.DeclaringType is { } outer)
            {
                name = type.Name[1..type.Name.IndexOf('>', StringComparison.Ordinal)];
                type = outer;
            }

            while (type.Name.StartsWith('<') && type.DeclaringType is { } enclosing)
            {
                type = enclosing;
            }

            var ns = type.Namespace ?? string.Empty;
            if (ns.StartsWith("Alexandria.", StringComparison.Ordinal)
                && !ns.StartsWith("Alexandria.Simulation", StringComparison.Ordinal)
                && !ns.StartsWith("Alexandria.Testing", StringComparison.Ordinal)
                && !ns.EndsWith(".Tests", StringComparison.Ordinal)
                && !ns.Contains(".Tests.", StringComparison.Ordinal))
            {
                var text = $"{type.Name}.{name}";
                if (frames.Count == 0 || frames[^1] != text)
                {
                    frames.Add(text);
                }
            }
        }

        return [.. frames];
    }

    private static void Write()
    {
        if (Directory is null)
        {
            return;
        }

        lock (WriteLock)
        {
            // Copied first: a statement of another test may add an entry while these are sorted, and the sort
            // of a dictionary that grows under it throws into the test whose statement asked for the file.
            var rows = Entries.ToArray()
                .OrderBy(e => e.Key.Provider, StringComparer.Ordinal)
                .ThenBy(e => e.Key.Where, StringComparer.Ordinal)
                .ThenBy(e => e.Key.Shape, StringComparer.Ordinal)
                .Select(e => new
                {
                    provider = e.Key.Provider,
                    where = e.Key.Where,
                    count = Interlocked.Read(ref e.Value.Count),
                    frames = e.Value.Frames,
                    statement = e.Key.Shape,
                })
                .ToList();
            // The file is written from inside a statement's interceptor: a failure to write it must never
            // reach the product's statement. One that fails is written again with the next new shape.
            try
            {
                System.IO.Directory.CreateDirectory(Directory);
                var path = Path.Combine(Directory, $"inventory-{Environment.ProcessId}.json");
                File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(rows, Indented));
                File.Move(path + ".tmp", path, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"The statement inventory could not be written: {e.Message}");
            }
        }
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    [GeneratedRegex("""(?<![\w@])@\w+""", RegexOptions.CultureInvariant)]
    private static partial Regex Parameter();

    [GeneratedRegex("""\s+""", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();

    private sealed class Entry(string[] frames)
    {
        public long Count;

        public string[] Frames { get; } = frames;
    }

    /// <summary>What one store's transactions are, as their statements are sent.</summary>
    private sealed class Tracker(string provider)
    {
        private readonly ConditionalWeakTable<DbConnection, StrongBox<IsolationLevel>> _asked = [];
        private readonly ConditionalWeakTable<DbTransaction, StrongBox<string>> _where = [];

        public void Asking(DbConnection connection, IsolationLevel level) => _asked.AddOrUpdate(connection, new StrongBox<IsolationLevel>(level));

        public void Began(DbConnection connection, DbTransaction transaction)
        {
            var level = _asked.TryGetValue(connection, out var asked) ? asked.Value : IsolationLevel.Unspecified;
            var where = level switch
            {
                IsolationLevel.ReadCommitted => BeforeTheCounter,
                IsolationLevel.RepeatableRead or IsolationLevel.Serializable => ConsistentRead,
                _ => OtherTransaction,
            };
            _where.AddOrUpdate(transaction, new StrongBox<string>(where));
        }

        public void Sending(DbCommand command)
        {
            var where = Outside;
            if (command.Transaction is { } transaction && _where.TryGetValue(transaction, out var box))
            {
                where = box.Value ?? OtherTransaction;
                if (where == BeforeTheCounter && CounterStatement.EndsWithIt(command.CommandText))
                {
                    // The counter's own statement is recorded as before it; all after it, under it.
                    Record(provider, where, command.CommandText);
                    box.Value = UnderTheCounter;
                    return;
                }
            }

            Record(provider, where, command.CommandText);
        }
    }

    private sealed class Transactions(Tracker tracker) : DbTransactionInterceptor
    {
        public override InterceptionResult<DbTransaction> TransactionStarting(
            DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result)
        {
            tracker.Asking(connection, eventData.IsolationLevel);
            return result;
        }

        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            tracker.Asking(connection, eventData.IsolationLevel);
            return ValueTask.FromResult(result);
        }

        public override DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
        {
            tracker.Began(connection, result);
            return result;
        }

        public override ValueTask<DbTransaction> TransactionStartedAsync(
            DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
        {
            tracker.Began(connection, result);
            return ValueTask.FromResult(result);
        }
    }

    private sealed class Commands(Tracker tracker) : DbCommandInterceptor
    {
        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            tracker.Sending(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            tracker.Sending(command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            tracker.Sending(command);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            tracker.Sending(command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
        {
            tracker.Sending(command);
            return result;
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            tracker.Sending(command);
            return ValueTask.FromResult(result);
        }
    }
}
