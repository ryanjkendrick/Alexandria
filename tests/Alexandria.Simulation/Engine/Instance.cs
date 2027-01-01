using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Engine;

/// <summary>
/// One instance of a site as the engine keeps it: its host, database, machine and build. Whether it
/// runs and its build are read and written by both actions of a race when they run on two threads,
/// so each is published at once to every thread; a change of whether it runs is made under
/// <see cref="Lifecycle"/> there (SimulatedWorld.Lifecycle).
/// </summary>
internal sealed class Instance(
    SiteRef reference, SiteId site, MachineClock clock, SiteDatabase database, SiteBuild build, InstanceInterleaving interleaving)
{
    private volatile SiteBuild _build = build;
    private volatile bool _isRunning;
    private volatile bool _isStarting;

    public SiteRef Ref { get; } = reference;

    public SiteId Site { get; } = site;

    public MachineClock Clock { get; } = clock;

    public SiteDatabase Database { get; } = database;

    /// <summary>What the instance's host is given as its interleaving.</summary>
    public InstanceInterleaving Interleaving { get; } = interleaving;

    /// <summary>Set once, right after the instance is registered, so that disposal finds the database even if creating the host fails.</summary>
    public ISiteHost? Host { get; set; }

    public ISiteHost RequireHost => Host ?? throw new InvalidOperationException($"{Ref} has no host.");

    public SiteBuild Build
    {
        get => _build;
        set => _build = value;
    }

    public bool IsRunning
    {
        get => _isRunning;
        set => _isRunning = value;
    }

    /// <summary>
    /// The host is in its start. It may ask its peer then, as a loaded instance that attempts its adoption again does (T-5),
    /// and nothing reaches it before it runs.
    /// </summary>
    public bool IsStarting
    {
        get => _isStarting;
        set => _isStarting = value;
    }

    /// <summary>Held while the engine stops or starts the instance, when two actions can do it at once.</summary>
    public SemaphoreSlim Lifecycle { get; } = new(1, 1);

    public override string ToString() => Ref.ToString();
}

/// <summary>A link between two instances of different sites, up or down.</summary>
internal sealed class Link(SiteRef a, SiteRef b, bool isUp)
{
    public SiteRef A { get; } = a;

    public SiteRef B { get; } = b;

    public bool IsUp { get; set; } = isUp;

    public bool Joins(SiteRef x, SiteRef y) => (A == x && B == y) || (A == y && B == x);

    public bool Touches(SiteRef x) => A == x || B == x;

    public SiteRef Other(SiteRef x) => A == x ? B : A;
}

/// <summary>A backup the engine took: the snapshot and the instance it was taken from.</summary>
internal sealed record Backup(BackupRef Ref, DatabaseSnapshot Snapshot);

/// <summary>A seed export the engine holds for the test.</summary>
internal sealed record HeldSeed(SeedRef Ref, SeedFile File);
