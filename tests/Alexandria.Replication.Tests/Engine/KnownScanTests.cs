using System.Reflection;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Simulation.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Alexandria.Replication.Tests.Engine;

// P0-19, part 3: a scan known and left is told by the whole text of its statement, and the text of a read of whole
// rows names every column. So a column added to the model makes the entry one of a statement nobody sends, and the
// scan it knew an offence, which only a run on PostgreSQL would show. The text is the provider's alone: it needs no
// server, and nothing is opened here.
public sealed class KnownScanTests
{
    private static readonly MethodInfo s_whole = typeof(KnownScanTests).GetMethod(nameof(Whole), BindingFlags.NonPublic | BindingFlags.Static)!;

    [Fact]
    public void Every_known_read_of_whole_rows_is_the_statement_the_model_gives_now()
    {
        using var context = new SiteDbContext(new DbContextOptionsBuilder<SiteDbContext>().UseNpgsql("Host=nowhere.invalid").Options);
        var reads = context.Model.GetEntityTypes()
            .ToDictionary(t => t.GetTableName()!, t => (string)s_whole.MakeGenericMethod(t.ClrType).Invoke(null, [context])!, StringComparer.Ordinal);

        // The others select some columns, by names of their own, or are no reads. A condition is the entry's own.
        var known = ScanGuard.KnownScans
            .Where(k => k.Shape.StartsWith("SELECT ", StringComparison.Ordinal) && !k.Shape.Contains("\" AS \"", StringComparison.Ordinal))
            .ToList();

        Assert.True(known.Count >= 10, $"Setup: reads of whole rows were expected among the known scans, and {known.Count} were found.");
        Assert.Contains(known, k => k.Shape.Contains(" WHERE ", StringComparison.Ordinal));
        Assert.All(known, k => Assert.Equal(reads[k.Table], k.Shape.Split(" WHERE ")[0]));
    }

    private static string Whole<T>(SiteDbContext context)
        where T : class =>
        context.Set<T>().AsNoTracking().ToQueryString().ReplaceLineEndings(" ");
}
