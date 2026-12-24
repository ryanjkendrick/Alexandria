namespace Alexandria.Core.Extraction;

/// <summary>
/// The environment variables that the platform sets for a confined child whatever the launcher asks, name and
/// value. Each is stated, so that the block a child finally sees can be compared whole. What is not stated is not
/// allowed, and what is stated has to be there.
/// </summary>
public sealed class PlatformVariables : IEquatable<PlatformVariables>
{
    private static readonly StringComparer Names = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly SortedDictionary<string, string> _variables;

    /// <param name="variables">In a value, <see cref="SelfTestOrders.ScratchPlaceholder"/> stands for the job's scratch directory as the child sees it.</param>
    public PlatformVariables(IReadOnlyDictionary<string, string> variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        _variables = new SortedDictionary<string, string>(Names);
        foreach (var (name, value) in variables)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Contains('=', StringComparison.Ordinal) || value is null || !_variables.TryAdd(name, value))
            {
                throw new ArgumentException("A variable has a name of its own and a value.", nameof(variables));
            }
        }
    }

    /// <summary>The platform sets none, or the launcher removes them all.</summary>
    public static PlatformVariables None { get; } = new(new Dictionary<string, string>());

    /// <summary>
    /// The block that a child sees when it was given <paramref name="given"/>: a stated variable takes the place of
    /// one of the same name, or is added.
    /// </summary>
    public IReadOnlyDictionary<string, string> Change(IReadOnlyDictionary<string, string> given)
    {
        ArgumentNullException.ThrowIfNull(given);
        var seen = new Dictionary<string, string>(given, Names);
        foreach (var (name, value) in _variables)
        {
            seen.Remove(name);
            seen.Add(name, value);
        }

        return seen;
    }

    public bool Equals(PlatformVariables? other) => other is not null && _variables.SequenceEqual(other._variables);

    public override bool Equals(object? obj) => Equals(obj as PlatformVariables);

    public override int GetHashCode() => _variables.Aggregate(_variables.Count, HashCode.Combine);

    /// <summary>The names alone: a value may be long, and tells nobody anything.</summary>
    public override string ToString() => string.Join(", ", _variables.Keys);
}
