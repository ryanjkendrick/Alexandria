namespace Alexandria.Core;

/// <summary>
/// One write against the registers of a row (R-1, R-2): a field takes the write when the write's
/// HLC is higher than the one the field holds, or the field holds none; a field that holds exactly
/// the write's HLC already holds this write, since no two transactions share an HLC (T-3), and is
/// left as it is. Pure: the caller asks field by field and reads the field clocks after.
/// </summary>
public sealed class FieldMerge
{
    private readonly SortedDictionary<string, Hlc> _hlcs;
    private readonly Hlc _write;

    public FieldMerge(IEnumerable<KeyValuePair<string, Hlc>> fieldHlcs, Hlc write)
    {
        ArgumentNullException.ThrowIfNull(fieldHlcs);
        _hlcs = new SortedDictionary<string, Hlc>(StringComparer.Ordinal);
        foreach (var (field, hlc) in fieldHlcs)
        {
            _hlcs[field] = hlc;
        }

        _write = write;
    }

    /// <summary>True when some field the write names already held its HLC: the same write arriving again (R-1).</summary>
    public bool HeldThisWrite { get; private set; }

    /// <summary>The field clocks after the fields taken so far.</summary>
    public ValueMap<string, Hlc> FieldHlcs => new(_hlcs);

    /// <summary>The highest of the field clocks: the row's <c>UpdatedHlc</c>.</summary>
    public Hlc Highest => _hlcs.Count == 0 ? _write : _hlcs.Values.Aggregate(Hlc.Max);

    /// <summary>Whether the write wins the field; when it does, the field's clock becomes the write's.</summary>
    public bool Takes(string field)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (_hlcs.TryGetValue(field, out var held))
        {
            if (_write == held)
            {
                HeldThisWrite = true;
                return false;
            }

            if (_write < held)
            {
                return false;
            }
        }

        _hlcs[field] = _write;
        return true;
    }

    /// <summary>
    /// The same comparison for a row with one register, whose clock is its <c>UpdatedHlc</c>: whether
    /// a write wins it, and whether it held exactly that write already.
    /// </summary>
    public static (bool Takes, bool HeldThisWrite) Single(Hlc held, Hlc write) => (write > held, write == held);
}

/// <summary>
/// Which of two creations of one row wins its coordinates and its fields that are not registers
/// (N-2, N-3): the creation from the lowest site id, and between two creations from one site, under
/// two of its incarnations, the one with the lowest HLC. Two creations with the same site and HLC
/// cannot both be genuine (T-3); the lower coordinates then decide, so that the order is total.
/// </summary>
public static class CreationOrder
{
    /// <summary>True when the creation at <paramref name="first"/> precedes the one at <paramref name="second"/>.</summary>
    public static bool Precedes(Coordinates first, Hlc firstHlc, Coordinates second, Hlc secondHlc)
    {
        var bySite = first.Origin.CompareTo(second.Origin);
        if (bySite != 0)
        {
            return bySite < 0;
        }

        var byHlc = firstHlc.CompareTo(secondHlc);
        return byHlc != 0 ? byHlc < 0 : first.CompareTo(second) < 0;
    }
}
