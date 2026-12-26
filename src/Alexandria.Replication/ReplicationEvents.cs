using Alexandria.Core.Logging;

namespace Alexandria.Replication;

/// <summary>What the <c>accept-skew</c> override was doing when the store failed it, once its acceptance was committed (T-6).</summary>
public enum OverrideStage
{
    /// <summary>It judged the changes it had accepted.</summary>
    Judging,

    /// <summary>It counted those that are deferred still.</summary>
    Counting,
}

/// <summary>Every event the replication logs; its identifiers are 3000 to 3999.</summary>
public static class ReplicationEvents
{
    public static readonly ProductEvent OverrideInterrupted = new(
        3000,
        "OverrideInterrupted",
        EventSeverity.Warning,
        "The database failed while the accept-skew override for site {Origin} was at work after its acceptance was committed ({Stage}; {Failure}). The acceptance stands, and nothing is lost: what is still deferred is judged at the next exchange, or when the override is run again.");

    public static readonly ProductEvent SeedChunksAtFault = new(
        3001,
        "SeedChunksAtFault",
        EventSeverity.Warning,
        "The seed's chunks of generation {Generation} are not those its row records, so they were not stored. The site holds the generation as one whose chunks it lacks, and obtains them from a peer or derives them again.");
}
