using Alexandria.Core;

namespace Alexandria.Replication.Apply;

/// <summary>
/// What the running build implements: its rule versions (P-9), the change types it does not know
/// although this code has rules for them (an older build, D-9), and the removal version it
/// implements per entity type (D-9; one where the map has none). A composition root gives the
/// current build; a test of an upgrade gives an older one.
/// </summary>
public sealed record BuildProfile(RuleVersions Rules)
{
    public ValueSet<ChangeType> UnknownChangeTypes { get; init; } = ValueSet<ChangeType>.Empty;

    public ValueMap<EntityKind, RemovalVersion> RemovalVersions { get; init; } = ValueMap<EntityKind, RemovalVersion>.Empty;

    /// <summary>This build: rule version 1, compatible with 1, knowing every change type it has a rule for.</summary>
    public static BuildProfile Current { get; } = new(new RuleVersions(RuleVersion.One, RuleVersion.One));

    /// <summary>The rule this build applies a change type by, or null when it does not know the type (D-9).</summary>
    public ChangeRule? RuleOf(ChangeEnvelope change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (UnknownChangeTypes.Contains(change.Type))
        {
            return null;
        }

        // A purge of a removal version above the one this build implements is unknown (D-9); purges
        // arrive with package P0-13, which applies this check to them.
        if (change.RemovalVersion is { } version
            && version > (RemovalVersions.TryGetValue(change.EntityType, out var implemented) ? implemented : new RemovalVersion(1)))
        {
            return null;
        }

        return ChangeRules.Find(change.Type);
    }
}
