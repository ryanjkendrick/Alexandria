using Alexandria.Core.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Alexandria.Infrastructure.Persistence;

/// <summary>
/// The site's model as the schema checks read it (C-059, C-068): every table EF Core maps, whether
/// it replicates, how its rows are identified, and every column with the role declared where it is
/// mapped. Nothing is listed here by hand: a column added to a replicated table without a role is
/// reported without one, which the checks fail on.
/// </summary>
public static class SiteModel
{
    internal const string ReplicatedAnnotation = "Alexandria:Replicated";
    internal const string IdentityAnnotation = "Alexandria:Identity";
    internal const string RelationAnnotation = "Alexandria:Relation";
    internal const string RoleAnnotation = "Alexandria:Role";
    internal const string GrantsAnnotation = "Alexandria:Grants";

    /// <summary>Every table of the model, by name.</summary>
    public static IReadOnlyList<TableModel> Describe()
    {
        // The model is built from the context's configuration; no connection is opened.
        var options = new DbContextOptionsBuilder<SiteDbContext>().UseSqlite("Data Source=:memory:").Options;
        using var context = new SiteDbContext(options);
        var model = context.GetService<IDesignTimeModel>().Model;
        return [.. model.GetEntityTypes().Select(Describe).OrderBy(t => t.Name, StringComparer.Ordinal)];
    }

    private static TableModel Describe(IEntityType entity)
    {
        var table = entity.GetTableName() ?? entity.ClrType.Name;
        var store = StoreObjectIdentifier.Table(table, entity.GetSchema());
        var columns = entity.GetProperties()
            .Select(p => new ColumnModel(
                p.GetColumnName(store) ?? p.Name,
                p.FindAnnotation(RoleAnnotation)?.Value as ColumnRole?,
                p.FindAnnotation(GrantsAnnotation)?.Value is true))
            .OrderBy(c => c.Name, StringComparer.Ordinal)
            .ToList();
        return new TableModel(
            table,
            entity.FindAnnotation(ReplicatedAnnotation)?.Value is true,
            entity.FindAnnotation(IdentityAnnotation)?.Value as RowIdentity?,
            columns)
        {
            Relation = entity.FindAnnotation(RelationAnnotation)?.Value as RelationModel,
        };
    }
}
