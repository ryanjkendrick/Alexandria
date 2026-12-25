using Alexandria.Core;
using Alexandria.Core.Clocks;
using Alexandria.Core.Logging;

namespace Alexandria.Replication.Sites;

/// <summary>
/// What one instance of a site is given by its composition root: who it is, the injected sources of
/// its machine (principle 10), and the configured bounds the rules name.
/// </summary>
public sealed record SiteEnvironment(
    SiteId Site,
    string Name,
    TimeProvider WallClock,
    IMonotonicClock Monotonic,
    IClockSynchronisation Synchronisation,
    IIdentifierSource Identifiers,
    IRandomSource Random)
{
    /// <summary>The product's log; none unless the composition gives one, as it gives the store its own.</summary>
    public IProductLog Log { get; init; } = ProductLog.None;

    /// <summary>T-4, T-5, T-8 (60 seconds by default).</summary>
    public TimeSpan SkewBound { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>The iterations of PBKDF2 with SHA-256 a local password is hashed with.</summary>
    public int PasswordIterations { get; init; } = 600_000;

    /// <summary>X-3, K-1, G-6: the minimum age of a removal, measured on both clocks of K-2 (90 days by default).</summary>
    public TimeSpan MinimumAge { get; init; } = TimeSpan.FromDays(90);

    /// <summary>
    /// K-1: the most rows of one stream one transaction of the pruning of the change log removes (10,000
    /// by default). A long prefix is pruned by several transactions, one after another, each judging
    /// from the facts as they stand in it, so that none holds the counter for long.
    /// </summary>
    public int PruneTransactionRows { get; init; } = 10_000;

    /// <summary>
    /// K-3: the most activity audit events one transaction of retention removes (2,000 by default). The
    /// events due in a pass are removed by several transactions, one after another, each judging from
    /// the facts as they stand in it, so that none holds the counter for long.
    /// </summary>
    public int ActivityAuditTransactionEvents { get; init; } = 2_000;

    /// <summary>G-7: how long an embeddable source may lack vectors once its origin's backlog has passed it (one hour by default).</summary>
    public TimeSpan EmbeddingGracePeriod { get; init; } = TimeSpan.FromHours(1);

    /// <summary>G-7: how long an origin that cannot be reached is waited for before embedding locally (one hour by default).</summary>
    public TimeSpan OriginUnreachableTimeout { get; init; } = TimeSpan.FromHours(1);

    /// <summary>
    /// X-3: a registered peer is current only when a pull from it completed within this window (five
    /// minutes by default), on both clocks of K-2, so that neither a wall clock set back nor time
    /// spent switched off makes a stale pull look fresh.
    /// </summary>
    public TimeSpan FreshnessWindow { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>D-10: how long a change may wait for a missing dependency, in running time, before it is lost history (24 hours by default).</summary>
    public TimeSpan LostHistoryBound { get; init; } = TimeSpan.FromHours(24);

    /// <summary>
    /// K-3: how long activity audit events are kept, on both clocks of K-2, before each site removes
    /// them once its peers have acknowledged them (two years by default, never less than the backup
    /// retention period). Administrative events are kept indefinitely.
    /// </summary>
    public TimeSpan ActivityAuditPeriod { get; init; } = TimeSpan.FromDays(730);

    /// <summary>The clocks as the guard reads them now.</summary>
    public ClockNow Now() => new(WallClock.GetUtcNow(), new MonotonicReading(Monotonic.CurrentBoot, Monotonic.SinceBootIncludingSuspend));

    public EntityId NewId() => new(Identifiers.NewVersion7());

    public ChangeId NewChangeId() => new(Identifiers.NewVersion7());
}
