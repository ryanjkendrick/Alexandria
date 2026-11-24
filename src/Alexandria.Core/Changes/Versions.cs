namespace Alexandria.Core;

/// <summary>
/// The convergence rule version (P-9), exchanged on every replication handshake. A change to a
/// rule that alters what a site computes from the same replicated rows raises it.
/// </summary>
public readonly record struct RuleVersion(int Value) : IComparable<RuleVersion>
{
    public int Value { get; } = Value >= 1
        ? Value
        : throw new ArgumentOutOfRangeException(nameof(Value), Value, "Rule versions start at 1.");

    public static RuleVersion One { get; } = new(1);

    public int CompareTo(RuleVersion other) => Value.CompareTo(other.Value);

    public static bool operator <(RuleVersion left, RuleVersion right) => left.Value < right.Value;

    public static bool operator >(RuleVersion left, RuleVersion right) => left.Value > right.Value;

    public static bool operator <=(RuleVersion left, RuleVersion right) => left.Value <= right.Value;

    public static bool operator >=(RuleVersion left, RuleVersion right) => left.Value >= right.Value;

    public override string ToString() => Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// What a release states on the handshake (P-9): the rule version it implements and the lowest
/// rule version it can safely replicate with.
/// </summary>
public readonly record struct RuleVersions
{
    public RuleVersions(RuleVersion current, RuleVersion minimumCompatible)
    {
        if (minimumCompatible > current)
        {
            throw new ArgumentException("The minimum compatible rule version cannot exceed the current one.");
        }

        Current = current;
        MinimumCompatible = minimumCompatible;
    }

    public RuleVersion Current { get; }

    public RuleVersion MinimumCompatible { get; }
}

/// <summary>
/// The removal version a <c>Purge</c> carries for its entity type (D-9). A receiver that
/// implements a lower one treats the purge as an unknown operation.
/// </summary>
public readonly record struct RemovalVersion(int Value) : IComparable<RemovalVersion>
{
    public int Value { get; } = Value >= 1
        ? Value
        : throw new ArgumentOutOfRangeException(nameof(Value), Value, "Removal versions start at 1.");

    public int CompareTo(RemovalVersion other) => Value.CompareTo(other.Value);

    public static bool operator <(RemovalVersion left, RemovalVersion right) => left.Value < right.Value;

    public static bool operator >(RemovalVersion left, RemovalVersion right) => left.Value > right.Value;

    public static bool operator <=(RemovalVersion left, RemovalVersion right) => left.Value <= right.Value;

    public static bool operator >=(RemovalVersion left, RemovalVersion right) => left.Value >= right.Value;

    public override string ToString() => Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Why a received change is held in the buffer (<c>BufferedChange.Reason</c>; D-1, D-4, D-9, T-4).</summary>
public enum BufferReason
{
    /// <summary>
    /// An entity the change requires does not exist here, live, tombstoned or purged (D-1, D-2), or
    /// D-4 step 2. A change waiting for an entity named by a purge buffered as unknown keeps this
    /// reason; that it waits on such a purge is worked out when it is reported (D-10).
    /// </summary>
    MissingDependencies,

    /// <summary>An unknown entity type or operation, or a purge of a higher removal version (D-9).</summary>
    UnknownOperation,

    /// <summary>The change's physical time is beyond the skew bound of the reference time (T-4).</summary>
    ClockSkew,

    /// <summary>
    /// An embedding set buffered under D-4 step 9 (ruling Q7). Never reported as lost history; it
    /// ends under D-4's own re-judging, and it does not hold its stream's applied watermark (D-5).
    /// </summary>
    AwaitingGeneration,
}
