using System.Reflection;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Sites;
using Alexandria.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// Goal 4 (decision 111): a local write to a replicated table goes through StampedWriter, and eight other
// writers are permitted, each by its rule. The compiled assemblies are read and every caller of a way to
// write a replicated table is compared, by type and member, with Architecture/named-writer-exceptions.txt.
// A caller that is not in the list fails, and so does a line that nothing matches.
public sealed class NamedWritersTests
{
    private static readonly string List =
        Path.Combine(RepoLayout.Tests, "Alexandria.Replication.Tests", "Spec", "P1A-1", "Architecture", "named-writer-exceptions.txt");

    private static readonly Assembly[] Product = [typeof(ISiteWriter).Assembly, typeof(EfSiteStore).Assembly, typeof(SiteService).Assembly];

    [SubjectFact(Subjects.NamedWritersHeld, "D-1", "I-9", "I-3", "I-5", "G-5", "G-6", "G-8", "K-3", "P-1", "P-9", "111", ProductOnly = true)]
    public void Nothing_but_the_one_path_and_the_named_writers_writes_a_replicated_table()
    {
        var found = Callers(Product.SelectMany(a => a.GetTypes()));
        var permitted = Permitted();
        var differences = found.Except(permitted).Select(f => $"not permitted: {f}").Concat(permitted.Except(found).Select(p => $"nothing matches the line: {p}"));
        Assert.True(found.SequenceEqual(permitted), string.Join(Environment.NewLine, differences));
    }

    [SubjectFact(Subjects.NamedWritersHeld, "111", ProductOnly = true)]
    public void Every_line_of_the_list_gives_its_rule() =>
        Assert.All(Lines(), l => Assert.True(l.Split('|') is [_, var why] && why.Trim().Length > 0, $"No rule or decision: {l}"));

    // The proof: each planted handler writes a row and logs no change, by another way, and each is seen.
    [SubjectFact(Subjects.NamedWritersHeld, "111", ProductOnly = true)]
    public void A_handler_that_writes_a_row_and_logs_no_change_is_seen()
    {
        var planted = Callers(typeof(PlantedHandlers).GetNestedTypes(BindingFlags.NonPublic).Append(typeof(PlantedHandlers)));
        Assert.Equal(
            [
                "ApplyContext.Add <- NamedWritersTests+PlantedHandlers.ThroughTheContext",
                "ApplyContext.Replace <- NamedWritersTests+PlantedHandlers.InALambdaOfAnAsyncMethod",
                "DbContext.Add <- NamedWritersTests+PlantedHandlers.RoundTheStore",
                "ISequenceAllocator.Run <- NamedWritersTests+PlantedHandlers.InATransactionOfItsOwn",
                "ISiteWriter.Remove <- NamedWritersTests+PlantedHandlers.ByADelegate",
            ],
            planted);
        Assert.Empty(planted.Intersect(Permitted()));
    }

    private static IReadOnlyList<string> Callers(IEnumerable<Type> types) =>
        [.. CallersOf.Find(types.Where(t => !IsTheStore(t)), IsAWayToWrite).Select(f => $"{f.Called} <- {f.Caller}").Distinct().Order(StringComparer.Ordinal)];

    private static bool IsAWayToWrite(MethodBase method)
    {
        var type = method.DeclaringType!;
        return type == typeof(ISiteWriter) ? method.Name is "Add" or "Replace" or "Remove" or "Store"
            : type == typeof(ISequenceAllocator) ? method.Name == "Run"
            : type == typeof(ApplyContext) || type == typeof(IRuleContext) ? method.Name is "Add" or "Replace" or "Remove" or "RemoveDerived"
            : type == typeof(StampedWriter) ? method.Name == "get_Context"

            // Round the port altogether.
            : IsOfTheContext(type) && method.Name.Replace("Async", string.Empty, StringComparison.Ordinal)
                is "Add" or "AddRange" or "Update" or "UpdateRange" or "Remove" or "RemoveRange" or "Attach" or "AttachRange" or "Entry";
    }

    // The port's implementation and the context are what the calls above end in.
    private static bool IsTheStore(Type type) =>
        typeof(ISiteWriter).IsAssignableFrom(type) || typeof(DbContext).IsAssignableFrom(type) || (type.IsNested && IsTheStore(type.DeclaringType!));

    private static bool IsOfTheContext(Type type) =>
        typeof(DbContext).IsAssignableFrom(type) || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(DbSet<>));

    private static IEnumerable<string> Lines() => File.ReadAllLines(List).Where(l => l.Trim().Length > 0 && !l.StartsWith('#'));

    private static IReadOnlyList<string> Permitted() => [.. Lines().Select(l => l.Split('|')[0].Trim()).Order(StringComparer.Ordinal)];

    // Never run: only its compiled form is read.
    private static class PlantedHandlers
    {
        public static void ThroughTheContext(ApplyContext context, ReplicatedRow row) => context.Add(row);

        public static async Task InALambdaOfAnAsyncMethod(ApplyContext context, IEnumerable<ReplicatedRow> rows)
        {
            await Task.Yield();
            rows.ToList().ForEach(r => context.Replace(r));
        }

        public static Action<ReplicatedRow, RemovalCause, EntityRef?> ByADelegate(ISiteWriter writer) => writer.Remove;

        public static Task<bool> InATransactionOfItsOwn(ISequenceAllocator transactions, ISiteTransaction<bool> work) => transactions.Run(work, default);

        public static EntityEntry RoundTheStore(SiteDbContext context, ReplicatedRow row) => context.Add((object)row);
    }
}
