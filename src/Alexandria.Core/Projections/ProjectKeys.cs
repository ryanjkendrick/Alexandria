namespace Alexandria.Core.Projections;

/// <summary>A project's key register as P-3 reads it: the requested key and the HLC of the write it holds.</summary>
public sealed record KeyRequest(EntityId Project, string RequestedKey, Hlc KeyHlc) : IComparable<KeyRequest>
{
    /// <summary>The order of allocation: by the key register's HLC, ties by lowest project identifier (T-3).</summary>
    public int CompareTo(KeyRequest? other)
    {
        if (other is null)
        {
            return 1;
        }

        var byHlc = KeyHlc.CompareTo(other.KeyHlc);
        return byHlc != 0 ? byHlc : Project.CompareTo(other.Project);
    }
}

/// <summary>A project's allocated key in normalised form, and whether the key it requested was taken (P-3).</summary>
public sealed record KeyAllocation(string Key, bool Taken);

/// <summary>
/// P-3, project keys. A key is ASCII letters, digits and hyphens, and is compared in its normalised
/// form, its lower-case form, which is the form stored. Projects that are not purged, live or
/// deleted, are taken in the order of their key registers' HLCs; each receives its requested key if
/// no earlier allocation holds it, otherwise the first of <c>key-2</c>, <c>key-3</c>, ... that no
/// earlier allocation holds. Since an allocation depends only on the earlier ones, allocating a
/// suffix of the order given the keys the prefix holds gives what allocating the whole order would.
/// </summary>
public static class ProjectKeys
{
    /// <summary>Whether a requested key is a key: not empty, and only ASCII letters, digits and hyphens.</summary>
    public static bool IsValid(string? key) =>
        !string.IsNullOrEmpty(key) && key.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-');

    /// <summary>A key's normalised form: its lower-case form, ASCII only.</summary>
    public static string Normalise(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return string.Create(key.Length, key, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
            {
                var c = source[i];
                span[i] = c is >= 'A' and <= 'Z' ? (char)(c + ('a' - 'A')) : c;
            }
        });
    }

    /// <summary>
    /// Allocates the keys of <paramref name="requests"/> in their order, after the keys
    /// <paramref name="heldBefore"/> that earlier allocations hold.
    /// </summary>
    public static IReadOnlyDictionary<EntityId, KeyAllocation> Allocate(IEnumerable<KeyRequest> requests, IEnumerable<string>? heldBefore = null)
    {
        ArgumentNullException.ThrowIfNull(requests);
        var held = new HashSet<string>(heldBefore ?? [], StringComparer.Ordinal);
        var allocated = new Dictionary<EntityId, KeyAllocation>();
        foreach (var request in requests.Order())
        {
            var requested = Normalise(request.RequestedKey);
            if (held.Add(requested))
            {
                allocated[request.Project] = new KeyAllocation(requested, false);
                continue;
            }

            for (var n = 2L; ; n++)
            {
                var candidate = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{requested}-{n}");
                if (held.Add(candidate))
                {
                    allocated[request.Project] = new KeyAllocation(candidate, true);
                    break;
                }
            }
        }

        return allocated;
    }
}
