using Alexandria.Core;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Spec.Support;

// The fixture every specification test obtains its world through, and the vocabulary of the
// contract coverage's shorthand (docs/implementation/contract-coverage.md, "Notation"). Every
// member adds a name for contract calls; none decides anything a rule decides. A member whose
// name contains "Assert" asserts; no other member does.

/// <summary>
/// A world of the simulation contract with the names the coverage uses: sites <see cref="A"/> and
/// <see cref="B"/>, the bootstrap administrator, and one member per shorthand. Obtain one with
/// <see cref="TwoSites"/> or <see cref="Create"/> and dispose it with <c>await using</c>.
/// </summary>
public sealed class SpecWorld : IAsyncDisposable
{
    private SpecWorld(ISimulation simulation)
    {
        Sim = simulation;
    }

    /// <summary>A fixture over a given simulation, for the support library's own unit tests only.</summary>
    internal static SpecWorld ForSupportTests(ISimulation simulation) => new(simulation);

    /// <summary>The site whose identifier is the lower when a test chooses the order (finding M7).</summary>
    public static SiteId LowSiteId { get; } = new(Guid.Parse("00000000-0000-0000-0000-000000000001"));

    /// <summary>The site whose identifier is the higher when a test chooses the order.</summary>
    public static SiteId HighSiteId { get; } = new(Guid.Parse("ffffffff-0000-0000-0000-000000000001"));

    /// <summary>The world, for any contract call this class has no name for.</summary>
    public ISimulation Sim { get; }

    /// <summary>The first instance of site A.</summary>
    public SiteRef A { get; } = new("A");

    /// <summary>The first instance of site B.</summary>
    public SiteRef B { get; } = new("B");

    /// <summary>The bootstrap System Administrator, the actor of a write unless the test names another.</summary>
    public EntityRef Admin => Sim.Administrator;

    /// <summary>The administrator that acts at a site; another than <see cref="Admin"/> only at the second site of <see cref="TwoSitesApart"/>.</summary>
    public EntityRef AdminOf(SiteRef site) => Sim.AdministratorOf(site);

    /// <summary>The actor of background jobs.</summary>
    public EntityRef Jobs => Sim.Jobs;

    public ISimulationObserver Observe => Sim.Observe;

    // ---- Worlds ---------------------------------------------------------------------------

    /// <summary>A world from a spec, through the single entry point <see cref="Simulations.Factory"/>.</summary>
    public static async Task<SpecWorld> Create(WorldSpec spec) =>
        new(await Simulations.Factory.CreateAsync(spec));

    /// <summary>
    /// <c>w = TwoSites</c>: sites A and B, peers of each other, connected. B was seeded from A and
    /// holds changes A has not pulled yet (its adoption and its registration of A): a test that needs
    /// a converged start settles first. <paramref name="configure"/> may change the spec, as
    /// <c>w = TwoSites { RegisterPeers = false }</c> does.
    /// </summary>
    public static Task<SpecWorld> TwoSites(Func<WorldSpec, WorldSpec>? configure = null)
    {
        var spec = WorldSpec.TwoSites;
        return Create(configure is null ? spec : configure(spec));
    }

    /// <summary>
    /// Two sites whose identifiers are in the order the test names: <paramref name="lowerSite"/> ("A"
    /// or "B") has the lower identifier. A test whose outcome turns on the order runs both.
    /// </summary>
    public static Task<SpecWorld> TwoSitesWithLowerIdentifier(string lowerSite, Func<WorldSpec, WorldSpec>? configure = null)
    {
        if (lowerSite is not ("A" or "B"))
        {
            throw new ArgumentException("The lower site is A or B.", nameof(lowerSite));
        }

        var a = new SiteSpec("A") { Id = lowerSite == "A" ? LowSiteId : HighSiteId };
        var b = new SiteSpec("B") { Id = lowerSite == "B" ? LowSiteId : HighSiteId };
        var spec = WorldSpec.TwoSites with { Sites = new ValueList<SiteSpec>([a, b]) };
        return Create(configure is null ? spec : configure(spec));
    }

    /// <summary>
    /// <c>w = TwoSites { SecondSiteInitialised }</c>: sites A and B, connected, each initialised by itself. Neither
    /// has registered the other or holds anything of it; B's writes are made by <see cref="AdminOf"/>.
    /// </summary>
    public static Task<SpecWorld> TwoSitesApart(Func<WorldSpec, WorldSpec>? configure = null) =>
        TwoSites(spec => (configure is null ? spec : configure(spec)) with { SecondSiteInitialised = true });

    public ValueTask DisposeAsync() => Sim.DisposeAsync();

    // ---- Acting ---------------------------------------------------------------------------

    /// <summary><c>X(A, ...)</c>: performs any action and returns its outcome, asserting nothing.</summary>
    public Task<T> Act<T>(SimulationAction<T> action) => Sim.Act(action);

    /// <summary><c>X(A, ...).ok</c> in a setup: performs a write and asserts that it committed.</summary>
    public async Task<WriteOutcome<T>> ActAssertCommitted<T>(SiteWrite<T> write)
    {
        var outcome = await Sim.Act(write);
        outcome.AssertCommitted(write.GetType().Name);
        return outcome;
    }

    /// <summary>
    /// The usual setup <c>P = CreateProject(A); p, r0 = CreatePage(A, P)</c>: a project with one page
    /// at a site, asserting that both writes committed. The key defaults to "ops"; a test of P-3, or
    /// one that creates several projects, passes its keys explicitly.
    /// </summary>
    public async Task<(EntityRef Project, EntityRef Page, EntityRef Revision)> CreateProjectWithPageAssertCommitted(
        SiteRef site, string key = "ops", string text = "Text")
    {
        var project = (await ActAssertCommitted(new CreateProject(site, Admin, key, key))).Value;
        var page = (await ActAssertCommitted(new CreatePage(site, Admin, project, "Page", text))).Value;
        return (project, page.Page, page.Revision);
    }

    // ---- Delivery -------------------------------------------------------------------------

    /// <summary><c>pull B&lt;-A</c>: one exchange in which <paramref name="puller"/> pulls everything from <paramref name="responder"/>.</summary>
    public Task<DeliveryReport> Pull(SiteRef puller, SiteRef responder) =>
        Sim.Act(Simulation.Pull.Everything(puller, responder));

    /// <summary><c>pull B&lt;-A sel</c>: one exchange with a selection and options of the test's choosing.</summary>
    public Task<DeliveryReport> Pull(SiteRef puller, SiteRef responder, PullSelection selection, Func<Pull, Pull>? options = null)
    {
        var pull = new Pull(puller, responder, selection);
        return Sim.Act(options is null ? pull : options(pull));
    }

    /// <summary><c>pull B&lt;-A InOrder([...])</c>: each named change in turn, each with whatever of its stream precedes it.</summary>
    public Task<DeliveryReport> PullInOrder(SiteRef puller, SiteRef responder, params ChangeRef[] changes) =>
        Pull(puller, responder, new PullSelection.InOrder(new ValueList<ChangeRef>(changes)));

    /// <summary><c>pull B&lt;-A Through(ch)</c>: the change's stream up to and including it.</summary>
    public Task<DeliveryReport> PullThrough(SiteRef puller, SiteRef responder, ChangeRef change) =>
        Pull(puller, responder, new PullSelection.Through(change));

    /// <summary><c>pull B&lt;-A Batch(stream, n)</c>: the next <paramref name="count"/> changes of one stream.</summary>
    public Task<DeliveryReport> PullBatch(SiteRef puller, SiteRef responder, OriginStream stream, int count) =>
        Pull(puller, responder, new PullSelection.Batch(stream, count));

    /// <summary><c>hs B&lt;-A</c>: the handshake only.</summary>
    public Task<DeliveryReport> Handshake(SiteRef puller, SiteRef responder) =>
        Pull(puller, responder, new PullSelection.HandshakeOnly());

    /// <summary><c>settle</c>.</summary>
    public Task<ValueList<DeliveryReport>> Settle() => Sim.Act(new Settle());

    /// <summary><c>cut A|B</c>.</summary>
    public Task Cut(SiteRef a, SiteRef b) => Sim.Act(SetLink.Partition(a, b));

    /// <summary><c>heal A|B</c>.</summary>
    public Task Heal(SiteRef a, SiteRef b) => Sim.Act(SetLink.Heal(a, b));

    /// <summary><c>StopInstance(x)</c>: stops an instance, as a crash or a shutdown does.</summary>
    public Task StopInstance(SiteRef instance) => Sim.Act(new StopInstance(instance));

    /// <summary><c>StartInstance(x)</c>: starts a stopped instance within the same boot.</summary>
    public Task StartInstance(SiteRef instance) => Sim.Act(new StartInstance(instance));

    /// <summary><c>DeliverForged(B, ch, forgery)</c>.</summary>
    public Task<DeliveryReport> DeliverForged(SiteRef receiver, ChangeRef original, Forgery forgery) =>
        Sim.Act(new DeliverForged(receiver, original, forgery));

    // ---- Clocks ---------------------------------------------------------------------------

    /// <summary><c>clock A step</c>: moves one instance's clocks only.</summary>
    public Task Clock(SiteRef site, ClockStep step) => Sim.Act(new ChangeClock(site, step));

    /// <summary><c>clock * step</c>: moves every instance's clocks, running or stopped.</summary>
    public Task ClockEverywhere(ClockStep step) => Sim.Act(new ChangeClock(null, step));

    /// <summary><c>clock * Elapse(d)</c>.</summary>
    public Task Elapse(TimeSpan duration) => ClockEverywhere(new ClockStep.Elapse(duration));

    /// <summary><c>clock A Elapse(d)</c>.</summary>
    public Task Elapse(SiteRef site, TimeSpan duration) => Clock(site, new ClockStep.Elapse(duration));

    /// <summary>
    /// <c>skew A +d</c>: <c>Reboot(TimeSpan.Zero, OperatingSystemSynchronised: true) { WallClockError = +d }</c>,
    /// a reboot with no downtime that leaves the site's wall clock <paramref name="ahead"/> of the
    /// other's (Semantics.cs, Clocks). Whether T-5 accepts it is the product's to decide.
    /// </summary>
    public Task Skew(SiteRef site, TimeSpan ahead) =>
        Clock(site, new ClockStep.Reboot(TimeSpan.Zero, OperatingSystemSynchronised: true) { WallClockError = ahead });

    /// <summary>
    /// <c>clock A Reboot(d, ..); clock B Elapse(d)</c>: one site reboots for <paramref name="downtime"/>
    /// while the other runs (Semantics.cs, Clocks).
    /// </summary>
    public async Task RebootWhileOtherRuns(
        SiteRef site, SiteRef other, TimeSpan downtime, bool operatingSystemSynchronised, TimeSpan wallClockError = default)
    {
        await Clock(site, new ClockStep.Reboot(downtime, operatingSystemSynchronised) { WallClockError = wallClockError });
        await Elapse(other, downtime);
    }

    /// <summary>
    /// <c>clock A RestartService(d); clock B Elapse(d)</c>: one site's service restarts within one boot
    /// while the other runs (Semantics.cs, Clocks).
    /// </summary>
    public async Task RestartServiceWhileOtherRuns(SiteRef site, SiteRef other, TimeSpan downtime)
    {
        await Clock(site, new ClockStep.RestartService(downtime));
        await Elapse(other, downtime);
    }

    // ---- Jobs, builds, peers ---------------------------------------------------------------

    /// <summary><c>job A kind</c>.</summary>
    public Task<JobReport> RunJob(SiteRef site, SiteJob job) => Sim.Act(new RunJob(site, job));

    /// <summary><c>SetBuild(A, build)</c>; see <see cref="Builds"/> for <c>Unknown</c>, <c>Removal</c> and <c>Rules</c>.</summary>
    public Task SetBuild(SiteRef site, SiteBuild build) => Sim.Act(new SetBuild(site, build));

    // ---- Races ----------------------------------------------------------------------------

    /// <summary>
    /// <c>Race(prepare: ..., First = ..., Second = ...) xN; verify ...</c>: the contract's race, with
    /// the preparation and the verification given this world. <paramref name="prepare"/> runs before
    /// each repetition and may act; <paramref name="verify"/> runs after each and must only observe.
    /// </summary>
    public Task<RaceReport<TFirst, TSecond>> Race<TFirst, TSecond>(
        string name,
        Func<SpecWorld, int, Task<RacePair<TFirst, TSecond>>> prepare,
        Func<SpecWorld, RaceRun<TFirst, TSecond>, Task>? verify = null,
        int repetitions = 100,
        ulong seed = 1)
    {
        ArgumentNullException.ThrowIfNull(prepare);
        return Sim.Race(new RaceSpec<TFirst, TSecond>(name, (_, repetition) => prepare(this, repetition))
        {
            Repetitions = repetitions,
            Seed = seed,
            Verify = verify is null ? null : (_, run) => verify(this, run),
        });
    }

    // ---- Backup, restore, seed ------------------------------------------------------------

    /// <summary><c>bk = TakeBackup(A)</c>.</summary>
    public Task<BackupRef> TakeBackup(SiteRef site) => Sim.Act(new TakeBackup(site));

    /// <summary>
    /// <c>PutBack(bk)</c>: puts the database of the instance the backup was taken of back, in place, to
    /// what the backup holds, and starts its service again; no restore (I-10).
    /// </summary>
    public Task PutBack(BackupRef backup) => Sim.Act(new PutBack(backup));

    /// <summary>
    /// <c>A#2 = Restore(bk){..}</c>: runs the restore as configured and returns its report, whose
    /// <c>Instance</c> is <c>A#2</c>. "stop" in the coverage is <c>StopBeforeReplay = true</c>.
    /// </summary>
    public Task<RestoreReport> Restore(RestoreBackup restore) => Sim.Act(restore);

    /// <summary>
    /// <c>complete X</c>: pulls everything into <paramref name="instance"/> from <paramref name="from"/>,
    /// then completes the restore and asserts that it opened. The high-water mark is the peer's
    /// sequences and fences when the restore stopped, and a fence another instance reported can
    /// exceed what <paramref name="from"/> holds; this helper holds only when <paramref name="from"/>
    /// holds everything up to the mark. Otherwise the restore is correctly still replaying, and the
    /// test first pulls from the instance that holds the rest.
    /// </summary>
    public async Task<RestoreReport> CompleteAssertOpen(SiteRef instance, SiteRef from)
    {
        await Pull(instance, from);
        var report = await Sim.Act(new CompleteRestore(instance));
        if (report.Step != RestoreStep.Open)
        {
            Assert.Fail(
                $"Expected {instance} to open once its replay reached the high-water mark captured when it stopped " +
                $"(restore step 5), but CompleteRestore reported {report.Step}" +
                (report.Refusal is null ? "." : $", refused as {report.Refusal.Kind}."));
        }

        return report;
    }

    /// <summary><c>sd = ExportSeed(A)</c>: a seed export taken now.</summary>
    public Task<SeedRef> ExportSeed(SiteRef exporter) => Sim.Act(new ExportSeed(exporter));

    /// <summary>
    /// <c>SeedSite(sd, Rebuild: B)</c>: rebuilds <paramref name="rebuild"/>'s site from a seed exported
    /// earlier; with <paramref name="stop"/> it stops before catching up. Returns the report, whose
    /// <c>Instance</c> is <c>B#2</c>.
    /// </summary>
    public Task<RestoreReport> SeedFrom(SeedRef seed, SiteRef rebuild, bool stop = false) =>
        Sim.Act(new SeedSite(seed, rebuild) { StopBeforeReplay = stop });

    /// <summary>
    /// <c>seed B from A</c>: exports a seed at <paramref name="exporter"/> at this moment and rebuilds
    /// <paramref name="rebuild"/>'s site from it. A test that writes between the export and the
    /// seeding uses <see cref="ExportSeed"/> and <see cref="SeedFrom(SeedRef, SiteRef, bool)"/>.
    /// </summary>
    public async Task<RestoreReport> SeedFrom(SiteRef exporter, SiteRef rebuild, bool stop = false) =>
        await SeedFrom(await ExportSeed(exporter), rebuild, stop);

    // ---- Observations ---------------------------------------------------------------------

    /// <summary><c>S(A)</c>.</summary>
    public Task<ReplicatedState> State(SiteRef site) => Observe.State(site);

    /// <summary><c>S(A).R</c>.</summary>
    public async Task<RegisterState> Registers(SiteRef site) => (await Observe.State(site)).Registers;

    /// <summary><c>S(A).P</c>.</summary>
    public async Task<ProjectionState> Projections(SiteRef site) => (await Observe.State(site)).Projections;

    /// <summary><c>P'(A)</c>.</summary>
    public Task<ProjectionState> RecomputedProjections(SiteRef site) => Observe.RecomputedProjections(site);

    /// <summary><c>R(A)</c>.</summary>
    public Task<ReplicationState> Replication(SiteRef site) => Observe.Replication(site);

    /// <summary><c>D(A)</c>.</summary>
    public Task<DerivedDataState> Derived(SiteRef site) => Observe.Derived(site);

    /// <summary><c>L(A)</c>.</summary>
    public Task<ChangeLogState> Log(SiteRef site) => Observe.Log(site);

    /// <summary><c>Rep(A)</c>.</summary>
    public Task<SiteReport> Report(SiteRef site) => Observe.Report(site);

    /// <summary><c>Seed(sd)</c>: what a seed export holds, its registers and starting cursors.</summary>
    public Task<SeedContents> SeedContents(SeedRef seed) => Observe.Seed(seed);

    /// <summary><c>Removals(A)</c>: every removal of a replicated row at an instance, with its cause.</summary>
    public Task<ValueList<RowRemoval>> Removals(SiteRef site) => Observe.Removals(site);

    /// <summary><c>Model()</c>: the replicated model, read from the product, for the schema checks.</summary>
    public Task<ReplicatedModelDescription> Model() => Observe.Model();

    /// <summary><c>txt(A, m)</c>.</summary>
    public Task<TextOccurrences> FindText(SiteRef site, string marker) =>
        Observe.FindText(new TextScope.Site(site), marker);

    /// <summary><c>FindText(SeedExport(sd), m)</c>.</summary>
    public Task<TextOccurrences> FindTextInSeed(SeedRef seed, string marker) =>
        Observe.FindText(new TextScope.SeedExport(seed), marker);

    /// <summary>The row of a change in an instance's log, or null if the instance stores none.</summary>
    public async Task<StoredChange?> StoredChange(SiteRef site, ChangeRef change) =>
        (await Observe.Log(site)).Changes.FirstOrDefault(c => c.Ref.Id == change.Id);

    /// <summary><c>disp(A, ch)</c>: the disposition of a change's row in an instance's log, or null.</summary>
    public async Task<ChangeDisposition?> Disposition(SiteRef site, ChangeRef change) =>
        (await StoredChange(site, change))?.Disposition;

    /// <summary><c>A's stream</c>: the origin incarnation an instance currently writes.</summary>
    public async Task<OriginStream> CurrentStream(SiteRef site)
    {
        var replication = await Observe.Replication(site);
        return new OriginStream(replication.Site, replication.CurrentIncarnation);
    }

    /// <summary>
    /// The instances that are running, that is every instance of the world whose mode is not
    /// <see cref="SiteMode.Stopped"/>: "every running instance" in the coverage.
    /// </summary>
    public async Task<IReadOnlyList<SiteRef>> RunningInstances()
    {
        var running = new List<SiteRef>();
        foreach (var site in Sim.Sites)
        {
            if ((await Observe.Replication(site)).Mode != SiteMode.Stopped)
            {
                running.Add(site);
            }
        }

        return running;
    }
}
