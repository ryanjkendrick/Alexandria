using Alexandria.Core;
using Alexandria.Core.Storage;
using Microsoft.EntityFrameworkCore;

namespace Alexandria.Infrastructure.Persistence;

/// <summary>
/// The persistence ports over one <see cref="SiteDbContext"/>: reads without tracking, and writes
/// that are kept until the context saves inside its transaction.
/// </summary>
internal sealed class SiteDataAccess(SiteDbContext context) : ISiteWriter
{
    public Task<SiteCounter?> Counter(CancellationToken cancellationToken) =>
        context.Set<SiteCounter>().AsNoTracking().SingleOrDefaultAsync(cancellationToken);

    public Task<SiteStateRow?> State(CancellationToken cancellationToken) =>
        context.Set<SiteStateRow>().AsNoTracking().SingleOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<ChangeRow>> Changes(CancellationToken cancellationToken)
    {
        var rows = await context.Set<ChangeRow>().AsNoTracking().ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Coordinates)];
    }

    public Task<ChangeRow?> ChangeAt(Coordinates coordinates, CancellationToken cancellationToken) =>
        context.Set<ChangeRow>().AsNoTracking().SingleOrDefaultAsync(
            c => c.OriginSite == coordinates.Origin && c.OriginIncarnation == coordinates.Incarnation && c.Sequence == coordinates.Sequence,
            cancellationToken);

    public async Task<IReadOnlyList<ReplicationPeerRow>> Peers(CancellationToken cancellationToken)
    {
        var rows = await context.Set<ReplicationPeerRow>().AsNoTracking().ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Site)];
    }

    public async Task<IReadOnlyList<ReplicationCursorRow>> Cursors(CancellationToken cancellationToken)
    {
        var rows = await context.Set<ReplicationCursorRow>().AsNoTracking().ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Stream)];
    }

    public async Task<IReadOnlyList<SiteRow>> Sites(CancellationToken cancellationToken)
    {
        var rows = await context.Set<SiteRow>().AsNoTracking().ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Id)];
    }

    public async Task<IReadOnlyList<ReplicatedRow>> ReplicatedRows(CancellationToken cancellationToken)
    {
        var rows = new List<ReplicatedRow>();
        rows.AddRange(await Sites(cancellationToken));
        rows.AddRange(await Ordered<PrincipalRow>(cancellationToken));
        rows.AddRange(await Ordered<LocalCredentialRow>(cancellationToken));
        rows.AddRange(await Ordered<RoleAssignmentRow>(cancellationToken));
        rows.AddRange(await Ordered<ProjectRow>(cancellationToken));
        rows.AddRange(await Ordered<AuditEventRow>(cancellationToken));
        return rows;
    }

    public void AddChange(ChangeRow change) => context.Add(change);

    public void Add(ReplicatedRow row) => context.Add((object)row);

    public void Replace(ReplicatedRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        Detach(row);
        context.Update((object)row);
    }

    public Task Put(ReplicationPeerRow peer, CancellationToken cancellationToken) =>
        Upsert(peer, p => p.Site == peer.Site, cancellationToken);

    public Task Put(ReplicationCursorRow cursor, CancellationToken cancellationToken) =>
        Upsert(cursor, c => c.OriginSite == cursor.OriginSite && c.OriginIncarnation == cursor.OriginIncarnation, cancellationToken);

    public Task Put(SiteStateRow state, CancellationToken cancellationToken) =>
        Upsert(state, s => s.Site == state.Site, cancellationToken);

    /// <summary>Saves the counter as the transaction ends: an insert for the first, an update after.</summary>
    public void PutCounter(SiteCounter counter, bool exists)
    {
        Detach(counter);
        if (exists)
        {
            context.Update(counter);
        }
        else
        {
            context.Add(counter);
        }
    }

    private async Task<IReadOnlyList<T>> Ordered<T>(CancellationToken cancellationToken)
        where T : ReplicatedRow
    {
        var rows = await context.Set<T>().AsNoTracking().ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Entity)];
    }

    private async Task Upsert<T>(T row, System.Linq.Expressions.Expression<Func<T, bool>> sameKey, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(row);
        var tracked = Detach(row);
        var stored = tracked == EntityState.Modified || tracked == EntityState.Unchanged
            || (tracked != EntityState.Added && await context.Set<T>().AsNoTracking().AnyAsync(sameKey, cancellationToken));
        if (stored)
        {
            context.Update(row);
        }
        else
        {
            context.Add(row);
        }
    }

    /// <summary>Stops tracking another instance with the same key, and says in what state it was.</summary>
    private EntityState? Detach(object row)
    {
        var entityType = context.Model.FindEntityType(row.GetType())
            ?? throw new InvalidOperationException($"{row.GetType().Name} is not in the model.");
        var key = entityType.FindPrimaryKey()!;
        var values = key.Properties.Select(p => p.PropertyInfo!.GetValue(row)).ToArray();
        foreach (var entry in context.ChangeTracker.Entries().Where(e => e.Metadata == entityType).ToList())
        {
            if (key.Properties.Select(p => entry.Property(p.Name).CurrentValue).SequenceEqual(values))
            {
                var state = entry.State;
                entry.State = EntityState.Detached;
                return state;
            }
        }

        return null;
    }
}
