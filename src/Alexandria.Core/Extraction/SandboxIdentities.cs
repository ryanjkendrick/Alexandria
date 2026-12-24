namespace Alexandria.Core.Extraction;

/// <summary>
/// Whom the jobs of a sandbox run as: the fixed names they take turns with, such as slot accounts, or the
/// statement that every job has one of its own. The parent holds every child against it.
/// </summary>
public sealed class SandboxIdentities : IEquatable<SandboxIdentities>
{
    private SandboxIdentities(IReadOnlyList<string> names) => Names = names;

    /// <summary>
    /// Every job runs as an identity of its own: never the worker's, and never that of another job that runs
    /// at the same time.
    /// </summary>
    public static SandboxIdentities OneForEachJob { get; } = new([]);

    /// <summary>The fixed names, in the terms of <see cref="StartedChild.Identity"/>; none where every job has its own.</summary>
    public IReadOnlyList<string> Names { get; }

    public bool AreFixed => Names.Count > 0;

    /// <summary>How many the self-test has to try: every fixed one, or one that stands for all.</summary>
    public int ToTry => Math.Max(1, Names.Count);

    /// <summary>
    /// These and no others. One name alone says that all jobs run as the same, as they do where a launcher
    /// keeps the worker's own account and separates the jobs by other means; the self-test then shows whether it does.
    /// </summary>
    public static SandboxIdentities Fixed(params IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        string[] own = [.. names];
        if (own.Length == 0 || own.Any(string.IsNullOrWhiteSpace) || own.Distinct(StringComparer.Ordinal).Count() != own.Length)
        {
            throw new ArgumentException("There has to be a fixed identity, and each has a name of its own.", nameof(names));
        }

        return new(Array.AsReadOnly(own));
    }

    public bool Equals(SandboxIdentities? other) => other is not null && Names.SequenceEqual(other.Names, StringComparer.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as SandboxIdentities);

    public override int GetHashCode() => Names.Aggregate(Names.Count, HashCode.Combine);

    public override string ToString() => AreFixed ? string.Join(", ", Names) : "one for each job";
}
