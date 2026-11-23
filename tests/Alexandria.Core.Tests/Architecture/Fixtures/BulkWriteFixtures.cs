using System.Data.Common;
using Microsoft.EntityFrameworkCore;

namespace Alexandria.Core.Tests.Architecture.Fixtures;

// Compiled code that writes in bulk or by hand, for BulkWriteTests to scan. Nothing here runs: the
// scan reads the IL. ReplicatedThing stands for a replicated entity type and LocalThing for a site-local
// one; the tests say so by name, since these types are not part of the product's model.

public sealed class ReplicatedThing
{
    public int Value { get; set; }
}

public sealed class LocalThing
{
    public int Value { get; set; }
}

public static class BulkDeleteReplicated
{
    public static int Run(IQueryable<ReplicatedThing> things) => things.Where(t => t.Value > 0).ExecuteDelete();
}

public static class BulkUpdateReplicatedAsync
{
    public static Task<int> Run(IQueryable<ReplicatedThing> things, CancellationToken token) =>
        things.ExecuteUpdateAsync(s => s.SetProperty(t => t.Value, 1), token);
}

public static class BulkDeleteLocal
{
    public static Task<int> Run(IQueryable<LocalThing> things, CancellationToken token) =>
        things.Where(t => t.Value > 0).ExecuteDeleteAsync(token);
}

public static class BulkUpdateLocal
{
    public static int Run(IQueryable<LocalThing> things) => things.ExecuteUpdate(s => s.SetProperty(t => t.Value, 1));
}

public static class BulkDeleteUnresolved
{
    public static int Run<T>(IQueryable<T> things)
        where T : class => things.ExecuteDelete();
}

public static class RawSqlOnFacade
{
    public static int Run(DbContext context) => context.Database.ExecuteSqlRaw("DELETE FROM Thing");
}

public static class RawSqlInterpolated
{
    public static Task<int> Run(DbContext context, int value) => context.Database.ExecuteSqlAsync($"DELETE FROM Thing WHERE Value = {value}");
}

public static class RawSqlQuery
{
    public static object Run(DbContext context) => context.Set<LocalThing>().FromSqlRaw("SELECT * FROM Thing");
}

public static class HandBuiltCommand
{
    public static int Run(DbConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM Thing";
        return command.ExecuteNonQuery();
    }
}

public static class ProviderCommand
{
    public static object Run() => new Microsoft.Data.Sqlite.SqliteCommand("DELETE FROM Thing");
}

public static class OrdinaryQueries
{
    public static object Run(DbContext context) => new object[]
    {
        context.Set<ReplicatedThing>().Where(t => t.Value > 0).ToList(),
        context.Set<LocalThing>().Count(),
    };
}
