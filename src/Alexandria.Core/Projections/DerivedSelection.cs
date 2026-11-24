using Alexandria.Core.Storage;

namespace Alexandria.Core.Projections;

// The selection rules of derived data as pure functions: the ranking of P-8, the embeddable
// predicate of G-5, the contests of G-3 and G-4, and the order of D-4's steps. Each takes what it
// reads and returns a value; the site gathers the inputs, from its rows at a rule, a job or an
// observation, and from its stored projections only where the stored and the recomputed agree (P-1).

/// <summary>What P-8 ranks a generation by: its configuration, tool-chain versions and identifier.</summary>
public sealed record GenerationKey(EntityId Generation, EntityId ConfigId, int ExtractorVersion, int ChunkerVersion)
{
    public static GenerationKey Of(DerivationGenerationRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new GenerationKey(row.Id, row.ConfigId, row.ExtractorVersion, row.ChunkerVersion);
    }
}

/// <summary>
/// P-8: for a source, the published generation ranking highest by (configuration is the active one,
/// extractor version, chunker version, configuration identifier). The versions compare as numbers and
/// the configuration as an identifier (N-1). The tuple is unique per source, the generation's
/// identifier being derived from it (G-1).
/// </summary>
public static class LexicalSelection
{
    /// <summary>The order of P-8: positive when <paramref name="a"/> ranks above <paramref name="b"/>.</summary>
    public static int Compare(GenerationKey a, GenerationKey b, EntityId? activeConfiguration)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var byActive = (a.ConfigId == activeConfiguration).CompareTo(b.ConfigId == activeConfiguration);
        if (byActive != 0)
        {
            return byActive;
        }

        var byExtractor = a.ExtractorVersion.CompareTo(b.ExtractorVersion);
        if (byExtractor != 0)
        {
            return byExtractor;
        }

        var byChunker = a.ChunkerVersion.CompareTo(b.ChunkerVersion);
        return byChunker != 0 ? byChunker : a.ConfigId.CompareTo(b.ConfigId);
    }

    /// <summary>The lexically active generation of a source among its published ones; null when it has none.</summary>
    public static EntityId? Active(IEnumerable<GenerationKey> generations, EntityId? activeConfiguration)
    {
        ArgumentNullException.ThrowIfNull(generations);
        GenerationKey? best = null;
        foreach (var candidate in generations)
        {
            if (best is null || Compare(candidate, best, activeConfiguration) > 0)
            {
                best = candidate;
            }
        }

        return best?.Generation;
    }

    /// <summary>
    /// The active configuration as the replicated register <c>ActiveChunkingConfigurationId</c> holds
    /// it (G-2): its value read as an identifier; none when the setting is absent or names nothing.
    /// </summary>
    public static EntityId? ActiveConfiguration(string? settingValue) =>
        Guid.TryParse(settingValue, out var id) && id != Guid.Empty ? new EntityId(id) : null;
}

/// <summary>A model profile as G-5 reads it: the space it embeds into and the registers that make it eligible.</summary>
public sealed record ProfileFacts(EntityId Profile, EntityId? Space, bool IsEmbedding, bool IsRetired, bool IdentityVerified)
{
    public static ProfileFacts Of(ModelProfileRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new ProfileFacts(row.Id, row.EmbeddingSpaceId, row.Role == ModelRole.Embedding, row.IsRetired, row.IdentityVerified);
    }
}

/// <summary>
/// A project's model policy as G-5 reads it: whether it is restricted, and the profiles its allow-list
/// admits. A source whose project has no policy row is unrestricted. An orphan (X-2) has no project
/// whose policy could allow a profile, and is embeddable in no space: its policy is
/// <see cref="Orphan"/>, which allows none (decision 44).
/// </summary>
public sealed record PolicyFacts(bool IsRestricted, IReadOnlySet<EntityId> Allowed)
{
    public static PolicyFacts Unrestricted { get; } = new(false, new HashSet<EntityId>());

    /// <summary>The policy of an orphan's source: restricted, with nothing allowed.</summary>
    public static PolicyFacts Orphan { get; } = new(true, new HashSet<EntityId>());

    public static PolicyFacts Of(ProjectModelPolicyRow? policy, IEnumerable<ProjectModelPolicyEntryRow> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return policy is null
            ? Unrestricted
            : new PolicyFacts(policy.IsRestricted, entries.Where(e => e.IsAllowed).Select(e => e.ProfileId).ToHashSet());
    }
}

/// <summary>
/// G-5. A source is embeddable in a space when it is current and live, its lexically active
/// generation has at least one chunk (by its output hash, ruling Q12), and its project's policy
/// allows an eligible profile of that space: one not retired and, for a restricted project, with a
/// verified identity. The policy and eligibility alone are what a site may hold vectors under,
/// whoever computed them; what a site may compute is narrower (<see cref="MayCompute"/>).
/// </summary>
public static class Embeddability
{
    /// <summary>Whether the profile is eligible for a project under the policy, and allowed by it.</summary>
    public static bool Allows(PolicyFacts policy, ProfileFacts profile)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(profile);
        if (!profile.IsEmbedding || profile.IsRetired)
        {
            return false;
        }

        return !policy.IsRestricted || (profile.IdentityVerified && policy.Allowed.Contains(profile.Profile));
    }

    /// <summary>Whether the policy allows some eligible profile of the space (D-4 step 4's third condition).</summary>
    public static bool AllowsSpace(PolicyFacts policy, IEnumerable<ProfileFacts> profiles, EntityId space)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        return profiles.Any(p => p.Space == space && Allows(policy, p));
    }

    /// <summary>The spaces a source is embeddable in, among <paramref name="spaces"/>, the spaces this site holds rows of.</summary>
    public static IReadOnlySet<EntityId> Spaces(
        bool isCurrent, bool isLive, ContentHash? lexicallyActiveOutput, PolicyFacts policy, IEnumerable<ProfileFacts> profiles, IReadOnlySet<EntityId> spaces)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(spaces);
        if (!isCurrent || !isLive || lexicallyActiveOutput is not { } output || !GenerationOutput.HasChunks(output))
        {
            return new HashSet<EntityId>();
        }

        return profiles
            .Where(p => p.Space is { } space && spaces.Contains(space) && Allows(policy, p))
            .Select(p => p.Space!.Value)
            .ToHashSet();
    }

    /// <summary>
    /// Whether a site may compute a source's vectors with the exact profile it runs for the space: the
    /// project's policy must allow that profile (G-5). Text is sent to no other profile.
    /// </summary>
    public static bool MayCompute(PolicyFacts policy, ProfileFacts running) => Allows(policy, running);
}

/// <summary>
/// G-3 and G-4: between two publications of one generation, or two vectors of one chunk in one
/// space, the one from the origin site of the source wins; otherwise the one from the lowest site
/// id; and between two from one site, under two of its incarnations, the one with the lowest HLC
/// (N-2, N-3). Both sites therefore end with the same winner, whichever arrived first.
/// </summary>
public static class OriginContest
{
    /// <summary>Whether the publication at <paramref name="incoming"/> wins over the one at <paramref name="held"/>.</summary>
    public static bool Wins(Coordinates incoming, Hlc incomingHlc, Coordinates held, Hlc heldHlc, SiteId sourceOrigin)
    {
        var incomingFromOrigin = incoming.Origin == sourceOrigin;
        var heldFromOrigin = held.Origin == sourceOrigin;
        if (incomingFromOrigin != heldFromOrigin)
        {
            return incomingFromOrigin;
        }

        return CreationOrder.Precedes(incoming, incomingHlc, held, heldHlc);
    }
}

/// <summary>What D-4 reads of the site, in the order its steps read it, after its steps 1 and 2.</summary>
/// <param name="SpaceServed">The space is active or warming at this site (step 3).</param>
/// <param name="SourceAllowed">The source is current and live and its project's policy allows an eligible profile of the space (step 4).</param>
/// <param name="HigherRankedFullyEmbedded">A generation of the source ranking above the set's is fully embedded in the space here (step 5).</param>
/// <param name="RowHash">The output hash the generation row records; null when there is no row.</param>
/// <param name="RowPublishedByOrigin">The row was published by the origin site of the source (step 7).</param>
/// <param name="ChunksHeld">This site holds the generation's chunks (steps 6 and 8).</param>
/// <param name="LexicallyActive">The generation is the lexically active one of its source (step 8).</param>
public sealed record SetFacts(
    bool SpaceServed,
    bool SourceAllowed,
    bool HigherRankedFullyEmbedded,
    ContentHash? RowHash,
    bool RowPublishedByOrigin,
    bool ChunksHeld,
    bool LexicallyActive);

/// <summary>What D-4 decides of an embedding set after its steps 1 and 2.</summary>
public enum SetDecision
{
    /// <summary>Step 6: applied, its vectors then decided against those held by G-4.</summary>
    Apply,

    /// <summary>Step 9: buffered with reason <c>AwaitingGeneration</c>.</summary>
    Await,

    DiscardedAt3,
    DiscardedAt4,
    DiscardedAt5,
    DiscardedAt7,
    DiscardedAt8,
}

/// <summary>
/// D-4, steps 3 to 9, in their order, for a set carrying the output hash <c>h</c>: steps 1 and 2 are
/// the purge check and the dependency check every change passes first (D-7).
/// </summary>
public static class EmbeddingSetJudgement
{
    public static SetDecision Decide(SetFacts facts, ContentHash setHash)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (!facts.SpaceServed)
        {
            return SetDecision.DiscardedAt3;
        }

        if (!facts.SourceAllowed)
        {
            return SetDecision.DiscardedAt4;
        }

        if (facts.HigherRankedFullyEmbedded)
        {
            return SetDecision.DiscardedAt5;
        }

        if (facts.RowHash is { } held)
        {
            if (held == setHash && facts.ChunksHeld)
            {
                return SetDecision.Apply;
            }

            if (held != setHash && facts.RowPublishedByOrigin)
            {
                return SetDecision.DiscardedAt7;
            }

            if (held == setHash && !facts.LexicallyActive)
            {
                return SetDecision.DiscardedAt8;
            }
        }

        return SetDecision.Await;
    }

    /// <summary>The step of D-4 a discarding decision names.</summary>
    public static int? DiscardStep(SetDecision decision) => decision switch
    {
        SetDecision.DiscardedAt3 => 3,
        SetDecision.DiscardedAt4 => 4,
        SetDecision.DiscardedAt5 => 5,
        SetDecision.DiscardedAt7 => 7,
        SetDecision.DiscardedAt8 => 8,
        _ => null,
    };
}
