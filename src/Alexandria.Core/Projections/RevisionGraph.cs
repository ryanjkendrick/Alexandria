namespace Alexandria.Core.Projections;

// The projections of the rules (P-1 to P-7) as pure functions: each takes the registers, sets and
// graphs it reads, and the projections of other entities it is defined over, and returns a value.
// None reads a store, a clock or another projection than those it is given, and nothing here
// writes. The site keeps them up to date incrementally and recomputes them all from scratch (the
// re-projection of P-9, the oracle of P-1) through these same functions, so the two can differ only
// in what they are given.

/// <summary>
/// A revision or version as the graph projections read it (P-4, P-5): its identifier, its parent
/// and merged-from edges, its HLC, and whether it is purged, a stub that keeps the graph connected
/// and is otherwise transparent (X-6).
/// </summary>
public sealed record GraphNode(EntityId Id, EntityId? Parent, ValueSet<EntityId> MergedFrom, Hlc Hlc)
{
    public bool IsPurged { get; init; }

    /// <summary>The revisions this one names: its parent and those it merges from.</summary>
    public IEnumerable<EntityId> Edges => Parent is { } parent ? MergedFrom.Add(parent) : MergedFrom;
}

/// <summary>P-4 for one page or document: its effective heads, its current revision and whether it is in conflict.</summary>
public sealed record GraphProjection(ValueSet<EntityId> EffectiveHeads, EntityId? Current, bool IsInConflict)
{
    public static GraphProjection Empty { get; } = new(ValueSet<EntityId>.Empty, null, false);
}

/// <summary>
/// P-4: the effective heads are the unpurged revisions that have no unpurged descendant; the
/// current revision is the effective head with the highest HLC (the lower identifier where two
/// HLCs are equal, T-3); the entity is in conflict when it has more than one effective head. An
/// entity with no unpurged revision has no current revision.
/// </summary>
public static class RevisionGraph
{
    public static GraphProjection Project(IReadOnlyCollection<GraphNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        if (nodes.Count == 0)
        {
            return GraphProjection.Empty;
        }

        var byId = nodes.ToDictionary(n => n.Id);
        var children = nodes.ToDictionary(n => n.Id, _ => new List<EntityId>());
        foreach (var node in nodes)
        {
            foreach (var named in node.Edges)
            {
                if (children.TryGetValue(named, out var list))
                {
                    list.Add(node.Id);
                }
            }
        }

        // Whether each node has an unpurged descendant, computed without recursion: a node is
        // settled once every child of it is.
        var hasLiveDescendant = new Dictionary<EntityId, bool>();
        foreach (var start in nodes)
        {
            var stack = new Stack<(EntityId Id, bool Expanded)>();
            stack.Push((start.Id, false));
            while (stack.Count != 0)
            {
                var (id, expanded) = stack.Pop();
                if (hasLiveDescendant.ContainsKey(id))
                {
                    continue;
                }

                if (!expanded)
                {
                    stack.Push((id, true));
                    foreach (var child in children[id])
                    {
                        if (!hasLiveDescendant.ContainsKey(child))
                        {
                            stack.Push((child, false));
                        }
                    }

                    continue;
                }

                // A child still unsettled here lies on a cycle, which no correct graph has (a
                // revision's edges are dependencies of its change, D-3); it counts as live.
                hasLiveDescendant[id] = children[id].Any(c => !byId[c].IsPurged || hasLiveDescendant.GetValueOrDefault(c, true));
            }
        }

        var heads = nodes.Where(n => !n.IsPurged && !hasLiveDescendant[n.Id]).ToList();
        var current = heads
            .OrderByDescending(n => n.Hlc)
            .ThenBy(n => n.Id)
            .Select(n => (EntityId?)n.Id)
            .FirstOrDefault();
        return new GraphProjection(new ValueSet<EntityId>(heads.Select(h => h.Id)), current, heads.Count > 1);
    }

    /// <summary>
    /// The revisions the named ones cover: each of them and every ancestor of one, through parent
    /// and merged-from edges, stubs included (P-5, X-6). A named revision absent from the graph
    /// covers nothing: a delete's observed heads are its dependencies (D-3), so none is absent.
    /// </summary>
    public static IReadOnlySet<EntityId> AncestorsOrSelf(IEnumerable<EntityId> named, IReadOnlyCollection<GraphNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(named);
        ArgumentNullException.ThrowIfNull(nodes);
        var byId = nodes.ToDictionary(n => n.Id);
        var covered = new HashSet<EntityId>();
        var stack = new Stack<EntityId>(named.Where(byId.ContainsKey));
        while (stack.Count != 0)
        {
            var id = stack.Pop();
            if (!covered.Add(id))
            {
                continue;
            }

            foreach (var edge in byId[id].Edges)
            {
                if (byId.ContainsKey(edge) && !covered.Contains(edge))
                {
                    stack.Push(edge);
                }
            }
        }

        return covered;
    }
}
