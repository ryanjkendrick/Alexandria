using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Alexandria.Infrastructure.Persistence.Migrations;

/// <summary>
/// What a PostgreSQL database says of itself, read before a migration touches it. The provider has a question of its
/// own for whether there are tables, and that one counts the framework's history of migrations.
/// </summary>
internal sealed class PostgreSqlDatabase(DbContextOptions<PostgreSqlDatabase> options) : DbContext(options)
{
    /// <summary>The identifier of the catalogue of relations in itself, which is the same on every server.</summary>
    private const uint RelationsCatalogue = 1259;

    /// <summary>
    /// The tables that somebody made, and what else holds or shows rows as one does (views, foreign tables): in any schema
    /// but the server's own, none that an extension brought, and not the framework's history, which it makes
    /// before anything else, so that alone it says only that a migration began.
    /// </summary>
    public IQueryable<Relation> Tables =>
        from relation in Set<Relation>()
        join schema in Set<SchemaRow>() on relation.Schema equals schema.Id
        where (relation.Kind == 'r' || relation.Kind == 'p' || relation.Kind == 'f' || relation.Kind == 'v' || relation.Kind == 'm')
            && schema.Name != "pg_catalog" && schema.Name != "information_schema"
            && relation.Name != HistoryRepository.DefaultTableName
            && !Set<Dependency>().Any(d => d.Catalogue == RelationsCatalogue && d.Dependent == relation.Id && (d.Kind == 'e' || d.Kind == 'x'))
        select relation;

    public static async Task<bool> HasTables(SiteDatabaseSettings settings, CancellationToken cancellationToken)
    {
        await using var context = new PostgreSqlDatabase(new DbContextOptionsBuilder<PostgreSqlDatabase>().Use(settings, ConnectionUse.Migrate).Options);
        return await context.Tables.AnyAsync(cancellationToken);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<Relation>(r =>
        {
            r.HasNoKey().ToView("pg_class", "pg_catalog");
            r.Property(x => x.Id).HasColumnName("oid").HasColumnType("oid");
            r.Property(x => x.Name).HasColumnName("relname").HasColumnType("name");
            r.Property(x => x.Schema).HasColumnName("relnamespace").HasColumnType("oid");
            r.Property(x => x.Kind).HasColumnName("relkind").HasColumnType("\"char\"");
        });
        modelBuilder.Entity<SchemaRow>(s =>
        {
            s.HasNoKey().ToView("pg_namespace", "pg_catalog");
            s.Property(x => x.Id).HasColumnName("oid").HasColumnType("oid");
            s.Property(x => x.Name).HasColumnName("nspname").HasColumnType("name");
        });
        modelBuilder.Entity<Dependency>(d =>
        {
            d.HasNoKey().ToView("pg_depend", "pg_catalog");
            d.Property(x => x.Catalogue).HasColumnName("classid").HasColumnType("oid");
            d.Property(x => x.Dependent).HasColumnName("objid").HasColumnType("oid");
            d.Property(x => x.Kind).HasColumnName("deptype").HasColumnType("\"char\"");
        });
    }

    internal sealed class Relation
    {
        public required uint Id { get; init; }

        public required string Name { get; init; }

        public required uint Schema { get; init; }

        public required char Kind { get; init; }
    }

    internal sealed class SchemaRow
    {
        public required uint Id { get; init; }

        public required string Name { get; init; }
    }

    internal sealed class Dependency
    {
        public required uint Catalogue { get; init; }

        public required uint Dependent { get; init; }

        public required char Kind { get; init; }
    }
}
