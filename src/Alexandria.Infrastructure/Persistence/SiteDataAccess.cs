using System.Linq.Expressions;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Microsoft.EntityFrameworkCore;

namespace Alexandria.Infrastructure.Persistence;

/// <summary>
/// The persistence ports over one <see cref="SiteDbContext"/>: reads without tracking, and writes
/// that are kept until the context saves inside its transaction. <see cref="Flush"/> saves what has
/// been written so far, inside the transaction, so that the reads that follow see it.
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

    public Task<ChangeRow?> ChangeById(ChangeId id, CancellationToken cancellationToken) =>
        context.Set<ChangeRow>().AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, cancellationToken);

    public async Task<IReadOnlyList<ChangeRow>> ChangesOfStream(
        OriginStream stream, Sequence after, Sequence through, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        return await context.Set<ChangeRow>().AsNoTracking()
            .Where(c => c.OriginSite == stream.Site && c.OriginIncarnation == stream.Incarnation)
            .Where(c => c.Sequence > after && c.Sequence <= through)
            .OrderBy(c => c.Sequence)
            .Take(limit)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<OriginStream, Sequence>> LowestChanges(CancellationToken cancellationToken)
    {
        var lowest = await context.Set<ChangeRow>().AsNoTracking()
            .GroupBy(c => new { c.OriginSite, c.OriginIncarnation })
            .Select(g => new { g.Key.OriginSite, g.Key.OriginIncarnation, Lowest = g.Min(c => c.Sequence) })
            .ToListAsync(cancellationToken);
        return lowest.ToDictionary(l => new OriginStream(l.OriginSite, l.OriginIncarnation), l => l.Lowest);
    }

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

    public Task<ReplicationCursorRow?> Cursor(OriginStream stream, CancellationToken cancellationToken) =>
        context.Set<ReplicationCursorRow>().AsNoTracking().SingleOrDefaultAsync(
            c => c.OriginSite == stream.Site && c.OriginIncarnation == stream.Incarnation, cancellationToken);

    public async Task<IReadOnlyList<SiteRow>> Sites(CancellationToken cancellationToken)
    {
        var rows = await context.Set<SiteRow>().AsNoTracking().ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Id)];
    }

    public async Task<IReadOnlyList<ReplicatedRow>> ReplicatedRows(CancellationToken cancellationToken)
    {
        var rows = new List<ReplicatedRow>();
        foreach (var type in SiteDbContext.ReplicatedRowTypes)
        {
            rows.AddRange(await AllOf(type, cancellationToken));
        }

        return rows;
    }

    public Task<T?> Find<T>(EntityId key, CancellationToken cancellationToken)
        where T : ReplicatedRow =>
        context.Set<T>().AsNoTracking().SingleOrDefaultAsync(KeyIs<T>(key), cancellationToken);

    public async Task<IReadOnlyList<T>> All<T>(CancellationToken cancellationToken)
        where T : ReplicatedRow
    {
        var rows = await context.Set<T>().AsNoTracking().ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Entity)];
    }

    public async Task<IReadOnlyList<BufferedChangeRow>> Buffer(CancellationToken cancellationToken)
    {
        var rows = await context.Set<BufferedChangeRow>().AsNoTracking().ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Coordinates)];
    }

    public async Task<IReadOnlyList<ChangeId>> WaitingFor(EntityRef dependency, CancellationToken cancellationToken) =>
        await context.Set<BufferedDependencyRow>().AsNoTracking()
            .Where(d => d.Dependency == dependency)
            .Select(d => d.ChangeId)
            .ToListAsync(cancellationToken);

    public async Task<Sequence?> LowestBuffered(OriginStream stream, CancellationToken cancellationToken)
    {
        var lowest = await context.Set<BufferedChangeRow>().AsNoTracking()
            .Where(b => b.OriginSite == stream.Site && b.OriginIncarnation == stream.Incarnation)
            .OrderBy(b => b.Sequence)
            .Select(b => (Sequence?)b.Sequence)
            .FirstOrDefaultAsync(cancellationToken);
        return lowest;
    }

    public async Task<IReadOnlyList<AuditEventRow>> AuditEvents(string action, SiteId site, CancellationToken cancellationToken)
    {
        var rows = await context.Set<AuditEventRow>().AsNoTracking()
            .Where(a => a.Action == action && a.SiteId == site)
            .ToListAsync(cancellationToken);
        return [.. rows.OrderBy(a => a.Id)];
    }

    public async Task<IReadOnlyList<RejectedChangeRow>> Rejections(CancellationToken cancellationToken)
    {
        var rows = await context.Set<RejectedChangeRow>().AsNoTracking().ToListAsync(cancellationToken);
        return [.. rows.OrderBy(r => r.Coordinates).ThenBy(r => r.ChangeId)];
    }

    public Task<RejectedChangeRow?> Rejection(ChangeId change, CancellationToken cancellationToken) =>
        context.Set<RejectedChangeRow>().AsNoTracking().SingleOrDefaultAsync(r => r.ChangeId == change, cancellationToken);

    public async Task<IReadOnlyList<RowRemovalRow>> Removals(CancellationToken cancellationToken) =>
        await context.Set<RowRemovalRow>().AsNoTracking().OrderBy(r => r.Number).ToListAsync(cancellationToken);

    public void AddChange(ChangeRow change) => context.Add(change);

    public void ReplaceChange(ChangeRow change)
    {
        ArgumentNullException.ThrowIfNull(change);
        Detach(change);
        context.Update(change);
    }

    public void Add(ReplicatedRow row) => context.Add((object)row);

    public void Replace(ReplicatedRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        Detach(row);
        context.Update((object)row);
    }

    public void Remove(ReplicatedRow row, RemovalCause cause, EntityRef? purgedEntity)
    {
        ArgumentNullException.ThrowIfNull(row);
        Detach(row);
        context.Remove((object)row);
        context.DeclareRemoval(row, cause, purgedEntity);
    }

    public Task Put(ReplicationPeerRow peer, CancellationToken cancellationToken) =>
        Upsert(peer, p => p.Site == peer.Site, cancellationToken);

    public Task Put(ReplicationCursorRow cursor, CancellationToken cancellationToken) =>
        Upsert(cursor, c => c.OriginSite == cursor.OriginSite && c.OriginIncarnation == cursor.OriginIncarnation, cancellationToken);

    public Task Put(SiteStateRow state, CancellationToken cancellationToken) =>
        Upsert(state, s => s.Site == state.Site, cancellationToken);

    public async Task Put(BufferedChangeRow buffered, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(buffered);
        await Unbuffer(buffered.ChangeId, cancellationToken);
        context.Add(buffered);
        foreach (var dependency in buffered.MissingDependencies)
        {
            context.Add(new BufferedDependencyRow { ChangeId = buffered.ChangeId, Dependency = dependency });
        }
    }

    public async Task Unbuffer(ChangeId change, CancellationToken cancellationToken)
    {
        foreach (var entry in context.ChangeTracker.Entries<BufferedChangeRow>().Where(e => e.Entity.ChangeId == change).ToList())
        {
            entry.State = EntityState.Detached;
        }

        foreach (var entry in context.ChangeTracker.Entries<BufferedDependencyRow>().Where(e => e.Entity.ChangeId == change).ToList())
        {
            entry.State = EntityState.Detached;
        }

        await context.Set<BufferedDependencyRow>().Where(d => d.ChangeId == change).ExecuteDeleteAsync(cancellationToken);
        await context.Set<BufferedChangeRow>().Where(b => b.ChangeId == change).ExecuteDeleteAsync(cancellationToken);
    }

    public Task Put(RejectedChangeRow rejection, CancellationToken cancellationToken) =>
        Upsert(rejection, r => r.ChangeId == rejection.ChangeId, cancellationToken);

    public async Task RemoveRejection(ChangeId change, CancellationToken cancellationToken)
    {
        foreach (var entry in context.ChangeTracker.Entries<RejectedChangeRow>().Where(e => e.Entity.ChangeId == change).ToList())
        {
            entry.State = EntityState.Detached;
        }

        await context.Set<RejectedChangeRow>().Where(r => r.ChangeId == change).ExecuteDeleteAsync(cancellationToken);
    }

    public async Task Flush(CancellationToken cancellationToken)
    {
        await context.SaveChangesAsync(cancellationToken);
        context.ChangeTracker.Clear();
    }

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

    private async Task<IEnumerable<ReplicatedRow>> AllOf(Type type, CancellationToken cancellationToken)
    {
        var method = typeof(SiteDataAccess).GetMethod(nameof(All))!.MakeGenericMethod(type);
        var task = (Task)method.Invoke(this, [cancellationToken])!;
        await task;
        return (IEnumerable<ReplicatedRow>)task.GetType().GetProperty(nameof(Task<int>.Result))!.GetValue(task)!;
    }

    /// <summary>
    /// The predicate that a row's key, an entity identifier or a site's, is the given one. The key is
    /// a captured variable, so that the query is parameterised and compiled once per table.
    /// </summary>
    private Expression<Func<T, bool>> KeyIs<T>(EntityId key)
        where T : class
    {
        var entityType = context.Model.FindEntityType(typeof(T))
            ?? throw new InvalidOperationException($"{typeof(T).Name} is not in the model.");
        var keyProperty = entityType.FindPrimaryKey()!.Properties.Single();
        var name = keyProperty.Name;
        if (keyProperty.ClrType == typeof(SiteId))
        {
            var site = new SiteId(key.Value);
            return row => EF.Property<SiteId>(row, name) == site;
        }

        return row => EF.Property<EntityId>(row, name) == key;
    }

    private async Task Upsert<T>(T row, Expression<Func<T, bool>> sameKey, CancellationToken cancellationToken)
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
