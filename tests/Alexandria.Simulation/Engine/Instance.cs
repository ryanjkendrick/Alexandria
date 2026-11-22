using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Engine;

/// <summary>One instance of a site as the engine keeps it: its host, database, machine and build.</summary>
internal sealed class Instance(SiteRef reference, SiteId site, MachineClock clock, SiteDatabase database, SiteBuild build)
{
    public SiteRef Ref { get; } = reference;

    public SiteId Site { get; } = site;

    public MachineClock Clock { get; } = clock;

    public SiteDatabase Database { get; } = database;

    /// <summary>Set once, right after the instance is registered, so that disposal finds the database even if creating the host fails.</summary>
    public ISiteHost? Host { get; set; }

    public ISiteHost RequireHost => Host ?? throw new InvalidOperationException($"{Ref} has no host.");

    public SiteBuild Build { get; set; } = build;

    public bool IsRunning { get; set; }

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
