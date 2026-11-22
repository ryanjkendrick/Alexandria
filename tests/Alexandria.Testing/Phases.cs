namespace Alexandria.Testing;

/// <summary>The phases of the roadmap in which a case can be demonstrated.</summary>
public static class Phases
{
    /// <summary>Every phase, in roadmap order.</summary>
    public static IReadOnlyList<string> All { get; } = ["0", "1A", "1B", "2", "3"];

    /// <summary>True when <paramref name="phase"/> is one of <see cref="All"/>.</summary>
    public static bool IsValid(string? phase) => phase is not null && All.Contains(phase);

    /// <summary>The position of a phase in roadmap order.</summary>
    public static int Order(string phase)
    {
        var index = All.ToList().IndexOf(phase);
        return index >= 0 ? index : throw new ArgumentException($"Unknown phase '{phase}'.", nameof(phase));
    }
}
