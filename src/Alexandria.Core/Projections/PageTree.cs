namespace Alexandria.Core.Projections;

/// <summary>A page as P-2 reads it: its project, and its requested parent with the HLC of that register's write.</summary>
public sealed record TreeNode(EntityId Id, EntityId ProjectId, EntityId? RequestedParent, Hlc RequestedParentHlc);

/// <summary>What P-2 reads of a requested parent: its project, and whether it is live (neither deleted nor purged).</summary>
public sealed record ParentFacts(EntityId ProjectId, bool IsLive);

/// <summary>A page's place in the tree (P-2): its effective parent, null for its project's root, and whether it is displaced.</summary>
public sealed record TreePlacement(EntityId? Parent, bool IsDisplaced)
{
    public static TreePlacement Root { get; } = new(null, false);
}

/// <summary>
/// P-2, the page tree. A requested parent is effective only if it exists, is live (a
/// delete-conflicted page is live), is not purged and is in the same project as the page; otherwise
/// the page is placed at its project's root and flagged. A page that requests no parent is at its
/// project's root and not flagged. Walking up the effective parents, a cycle is broken at the member
/// whose parent register has the highest HLC (ties by lowest page identifier), which is placed at
/// the root and flagged; every page has one parent, so cycles are disjoint and breaking one makes no
/// other. A flagged page keeps its register.
/// </summary>
public static class PageTree
{
    /// <summary>
    /// Places every page given. The pages of a project are placed together: give all of a
    /// project's pages, since a cycle runs through pages of one project only.
    /// <paramref name="parentOf"/> answers for any requested parent, null when it does not exist.
    /// </summary>
    public static IReadOnlyDictionary<EntityId, TreePlacement> Place(IReadOnlyCollection<TreeNode> pages, Func<EntityId, ParentFacts?> parentOf)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(parentOf);
        var byId = pages.ToDictionary(p => p.Id);
        var placement = new Dictionary<EntityId, TreePlacement>();
        foreach (var page in pages)
        {
            if (page.RequestedParent is not { } requested)
            {
                placement[page.Id] = TreePlacement.Root;
                continue;
            }

            var facts = parentOf(requested);
            placement[page.Id] = facts is { IsLive: true } && facts.ProjectId == page.ProjectId
                ? new TreePlacement(requested, false)
                : new TreePlacement(null, true);
        }

        // Walk up the effective parents from each page; a walk that comes back to a page it is
        // still on has found a cycle, which is broken at its newest parent register.
        var state = new Dictionary<EntityId, int>();
        foreach (var start in pages.OrderBy(p => p.Id))
        {
            var path = new List<EntityId>();
            var current = (EntityId?)start.Id;
            while (current is { } id && byId.ContainsKey(id) && state.GetValueOrDefault(id) == 0)
            {
                state[id] = 1;
                path.Add(id);
                current = placement[id].Parent;
            }

            if (current is { } reached && byId.ContainsKey(reached) && state.GetValueOrDefault(reached) == 1)
            {
                var cycle = path.Skip(path.IndexOf(reached)).Select(i => byId[i]).ToList();
                var broken = cycle.OrderByDescending(p => p.RequestedParentHlc).ThenBy(p => p.Id).First();
                placement[broken.Id] = new TreePlacement(null, true);
            }

            foreach (var id in path)
            {
                state[id] = 2;
            }
        }

        return placement;
    }
}
