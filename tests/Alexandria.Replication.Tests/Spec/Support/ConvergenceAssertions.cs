using System.Collections;
using System.Reflection;
using Alexandria.Core;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Spec.Support;

/// <summary>
/// Assertions that compare the snapshots the contract says are comparable (Semantics.cs, "Where to
/// assert a fact"), printing the paths at which they differ, and the "no content left" assertions.
/// </summary>
public static class ConvergenceAssertions
{
    /// <summary>
    /// <c>S(A) == S(B)</c>: the replicated state of the instances is equal, registers and projections
    /// (P-1). Pass the instances to compare; a test that restored or seeded names the instances it
    /// expects to agree.
    /// </summary>
    public static async Task AssertConverged(this SpecWorld world, params SiteRef[] instances)
    {
        ArgumentNullException.ThrowIfNull(world);
        var sites = instances.Length == 0 ? [world.A, world.B] : instances;
        var first = await world.State(sites[0]);
        foreach (var other in sites.Skip(1))
        {
            AssertSame(first, await world.State(other), $"S({sites[0]})", $"S({other})", "the replicated state (P-1)");
        }
    }

    /// <summary><c>S(A).R == S(B).R</c>: the registers, sets, graphs and purge set are equal, whatever the projections.</summary>
    public static async Task AssertRegistersEqual(this SpecWorld world, SiteRef a, SiteRef b)
    {
        ArgumentNullException.ThrowIfNull(world);
        AssertSame(await world.Registers(a), await world.Registers(b), $"S({a}).R", $"S({b}).R", "the registers (P-9 keeps them equal)");
    }

    /// <summary><c>S(x).P == P'(x)</c>: the incremental projections equal a full recomputation (P-1).</summary>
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
    /// <c>fresh-ok</c>: <c>settle</c>; the named instances (A and B when none are named) agree; and at
    /// every running instance the projections equal their recomputation.
    /// </summary>
    public static async Task AssertFreshOk(this SpecWorld world, params SiteRef[] instances)
    {
        ArgumentNullException.ThrowIfNull(world);
        await world.Settle();
        await world.AssertConverged(instances);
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

    /// <summary><c>txt(*, m) empty</c>: the marker is stored nowhere at any running instance.</summary>
    public static async Task AssertNoTextAnywhere(this SpecWorld world, string marker)
    {
        ArgumentNullException.ThrowIfNull(world);
        foreach (var instance in await world.RunningInstances())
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
            foreach (var key in leftMap.Keys.Union(rightMap.Keys))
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
