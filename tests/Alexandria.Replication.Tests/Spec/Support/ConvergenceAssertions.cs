using System.Collections;
using System.Reflection;
using Alexandria.Core;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Spec.Support;

/// <summary>
/// Assertions that compare the snapshots the contract says are comparable (Semantics.cs, "Where to
/// assert a fact"), printing the paths at which they differ, and the "no content left" assertions.
/// Of a generation whose publication one of the compared instances rejected nothing is claimed (N-3), nor of
/// what is selected for its source while it is the lexically active one at either (G-6; decision 128): the
/// comparison leaves out the generation's row and that selection, and nothing else. The rejections are read in
/// the instances' logs, so one that was pruned is not known.
/// </summary>
public static class ConvergenceAssertions
{
    private static readonly ChangeType Publication = new(EntityKind.DerivationGeneration, OperationKind.PublishGeneration);

    /// <summary>
    /// <c>S(A) == S(B)</c>: the replicated state of the named instances is equal, registers and
    /// projections (P-1). There is no default: after a restore or seed the first instance of a site
    /// may be stopped, so the test names the instances it expects to agree, at least two distinct.
    /// It needs the projections of P0-12; a test of an earlier package asserts registers with
    /// <see cref="AssertRegistersEqual"/>.
    /// </summary>
    public static async Task AssertConverged(this SpecWorld world, SiteRef first, SiteRef second, params SiteRef[] more)
    {
        ArgumentNullException.ThrowIfNull(world);
        var sites = Distinct(first, second, more);
        var state = await world.State(sites[0]);
        foreach (var other in sites.Skip(1))
        {
            var (left, right) = await world.Comparable(sites[0], state, other, await world.State(other));
            AssertSame(left, right, $"S({sites[0]})", $"S({other})", "the replicated state (P-1)");
        }
    }

    /// <summary><c>S(A).R == S(B).R</c>: the registers, sets, graphs and purge set are equal, whatever the projections.</summary>
    public static async Task AssertRegistersEqual(this SpecWorld world, SiteRef a, SiteRef b)
    {
        ArgumentNullException.ThrowIfNull(world);
        var (left, right) = await world.Comparable(a, await world.State(a), b, await world.State(b));
        AssertSame(left.Registers, right.Registers, $"S({a}).R", $"S({b}).R", "the registers (P-9 keeps them equal)");
    }

    /// <summary>The two states without what decision 128 claims nothing of; as they are where they agree, or where neither instance rejected a publication.</summary>
    private static async Task<(ReplicatedState Left, ReplicatedState Right)> Comparable(
        this SpecWorld world, SiteRef a, ReplicatedState left, SiteRef b, ReplicatedState right)
    {
        if (left == right)
        {
            return (left, right);
        }

        var rejected = (await world.Log(a)).Changes.Concat((await world.Log(b)).Changes)
            .Where(c => c.Disposition is { Kind: DispositionKind.Rejected } && c.Envelope.Type == Publication)
            .Select(c => c.Envelope.EntityId)
            .ToHashSet();
        if (rejected.Count == 0)
        {
            return (left, right);
        }

        var unclaimed = Selecting(left).Concat(Selecting(right)).ToHashSet();
        return (Without(left), Without(right));

        IEnumerable<EntityId> Selecting(ReplicatedState state) =>
            state.Projections.Sources.Where(s => s.Value.LexicallyActiveGeneration is { } g && rejected.Contains(g.Id)).Select(s => s.Key);

        ReplicatedState Without(ReplicatedState state) => new(
            state.Registers with { Generations = new(state.Registers.Generations.Where(g => !rejected.Contains(g.Key))) },
            state.Projections with
            {
                Sources = new(state.Projections.Sources.Select(s =>
                    unclaimed.Contains(s.Key) ? KeyValuePair.Create(s.Key, s.Value with { LexicallyActiveGeneration = null }) : s)),
            });
    }

    /// <summary>
    /// <c>S(x).P == P'(x)</c>: the incremental projections equal a full recomputation (P-1). It needs
    /// the projections of P0-12; a test of an earlier package asserts registers with
    /// <see cref="AssertRegistersEqual"/>.
    /// </summary>
    public static async Task AssertProjectionsMatchRecomputation(this SpecWorld world, SiteRef instance)
    {
        ArgumentNullException.ThrowIfNull(world);
        AssertSame(
            await world.RecomputedProjections(instance),
            await world.Projections(instance),
            $"P'({instance})",
            $"S({instance}).P",
            "the incremental projections and their full recomputation (P-1)");
    }

    /// <summary>
    /// <c>fresh-ok</c>: settles the world first, then asserts that the named instances (at least two
    /// distinct) agree, and that at every running instance the projections equal their recomputation.
    /// It needs the projections of P0-12; a test of an earlier package settles and asserts registers
    /// with <see cref="AssertRegistersEqual"/>.
    /// </summary>
    public static async Task AssertFreshOk(this SpecWorld world, SiteRef first, SiteRef second, params SiteRef[] more)
    {
        ArgumentNullException.ThrowIfNull(world);
        var sites = Distinct(first, second, more);
        await world.Settle();
        await world.AssertConverged(sites[0], sites[1], [.. sites.Skip(2)]);
        foreach (var running in await world.RunningInstances())
        {
            await world.AssertProjectionsMatchRecomputation(running);
        }
    }

    /// <summary><c>txt(A, m) empty</c>: the marker is stored nowhere at that instance, in no row and no payload.</summary>
    public static async Task AssertNoText(this SpecWorld world, SiteRef instance, string marker)
    {
        ArgumentNullException.ThrowIfNull(world);
        AssertNoOccurrences(await world.FindText(instance, marker), marker, instance.ToString());
    }

    /// <summary><c>txt(*, m) empty</c>: the marker is stored nowhere at any running instance; there is at least one.</summary>
    public static async Task AssertNoTextAnywhere(this SpecWorld world, string marker)
    {
        ArgumentNullException.ThrowIfNull(world);
        var running = await world.RunningInstances();
        if (running.Count == 0)
        {
            Assert.Fail($"Expected to look for {marker} at every running instance, but no instance is running.");
        }

        foreach (var instance in running)
        {
            await world.AssertNoText(instance, marker);
        }
    }

    /// <summary><c>FindText(SeedExport(sd), m) empty</c>: a seed export holds no copy of the marker.</summary>
    public static async Task AssertNoTextInSeed(this SpecWorld world, SeedRef seed, string marker)
    {
        ArgumentNullException.ThrowIfNull(world);
        AssertNoOccurrences(await world.FindTextInSeed(seed, marker), marker, $"the seed export {seed.Number} of {seed.Exporter}");
    }

    private static IReadOnlyList<SiteRef> Distinct(SiteRef first, SiteRef second, SiteRef[] more)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        ArgumentNullException.ThrowIfNull(more);
        var sites = new[] { first, second }.Concat(more).Distinct().ToList();
        if (sites.Count < 2)
        {
            Assert.Fail($"A convergence assertion compares at least two instances, but only {string.Join(", ", sites)} was named.");
        }

        return sites;
    }

    private static void AssertNoOccurrences(TextOccurrences found, string marker, string where)
    {
        if (!found.IsEmpty)
        {
            Assert.Fail(
                $"Expected no copy of {marker} at {where}, but it is stored in: " +
                string.Join("; ", found.Found.Select(o => o.Place + (o.Row is { } row ? $" ({row})" : string.Empty)
                    + (o.Change is { } change ? $" (change at {change.Coordinates})" : string.Empty))) + ".");
        }
    }

    private static void AssertSame(object expected, object actual, string expectedName, string actualName, string what)
    {
        var differences = SnapshotDiff.Differences(expected, actual);
        if (differences.Count != 0)
        {
            Assert.Fail(
                $"Expected {expectedName} and {actualName} to agree on {what}, but they differ at:" + Environment.NewLine +
                string.Join(Environment.NewLine, differences.Select(d => "  " + d)));
        }
    }
}

/// <summary>
/// The paths at which two snapshots differ, for a readable failure: maps by key, lists by index,
/// the contract's records by property, anything else as a value.
/// </summary>
public static class SnapshotDiff
{
    private const int MaxDifferences = 40;
    private const int MaxDepth = 10;

    public static IReadOnlyList<string> Differences(object? left, object? right)
    {
        var found = new List<string>();
        Compare(left, right, string.Empty, 0, found);
        if (found.Count == 0 && !Equals(left, right))
        {
            found.Add("(the snapshots are not equal, but no differing member was found)");
        }

        return found;
    }

    private static void Compare(object? left, object? right, string path, int depth, List<string> found)
    {
        if (found.Count >= MaxDifferences || Equals(left, right))
        {
            return;
        }

        if (left is null || right is null || depth >= MaxDepth || IsLeaf(left.GetType()) || left.GetType() != right.GetType())
        {
            found.Add($"{Path(path)}: {Show(left)} against {Show(right)}");
            return;
        }

        if (AsMap(left) is { } leftMap && AsMap(right) is { } rightMap)
        {
            foreach (var key in leftMap.Keys.Union(rightMap.Keys).OrderBy(k => k.ToString(), StringComparer.Ordinal))
            {
                var item = $"{path}[{key}]";
                if (!rightMap.TryGetValue(key, out var r))
                {
                    found.Add($"{Path(item)}: present on the left only, {Show(leftMap[key])}");
                }
                else if (!leftMap.TryGetValue(key, out var l))
                {
                    found.Add($"{Path(item)}: present on the right only, {Show(r)}");
                }
                else
                {
                    Compare(l, r, item, depth + 1, found);
                }
            }

            return;
        }

        if (left is IEnumerable leftItems && right is IEnumerable rightItems)
        {
            var l = leftItems.Cast<object?>().ToList();
            var r = rightItems.Cast<object?>().ToList();
            if (l.Count != r.Count)
            {
                found.Add($"{Path(path)}: {l.Count} items against {r.Count}: {Show(left)} against {Show(right)}");
                return;
            }

            for (var i = 0; i < l.Count; i++)
            {
                Compare(l[i], r[i], $"{path}[{i}]", depth + 1, found);
            }

            return;
        }

        foreach (var property in left.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length == 0 && property.Name != "EqualityContract")
            {
                Compare(property.GetValue(left), property.GetValue(right), $"{path}.{property.Name}", depth + 1, found);
            }
        }
    }

    private static bool IsLeaf(Type type) =>
        type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal)
        || (type.Namespace != typeof(ReplicatedState).Namespace && !IsCollection(type) && !IsRegister(type));

    private static bool IsCollection(Type type) =>
        type.IsGenericType && type.Namespace == typeof(ValueSet<>).Namespace && type.Name.StartsWith("Value", StringComparison.Ordinal);

    private static bool IsRegister(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Register<>);

    private static Dictionary<object, object?>? AsMap(object value)
    {
        var type = value.GetType();
        if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(ValueMap<,>))
        {
            return null;
        }

        var map = new Dictionary<object, object?>();
        foreach (var entry in (IEnumerable)value)
        {
            var entryType = entry!.GetType();
            map[entryType.GetProperty("Key")!.GetValue(entry)!] = entryType.GetProperty("Value")!.GetValue(entry);
        }

        return map;
    }

    private static string Path(string path) => path.Length == 0 ? "(the snapshot)" : path.TrimStart('.');

    private static string Show(object? value)
    {
        var text = value?.ToString() ?? "null";
        return text.Length > 200 ? text[..200] + "..." : text;
    }
}
