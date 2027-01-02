using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// The ledger's own tests (P1A-0, part D), on worlds of the reference model driven action by action. For each name, a world where
/// the name is due and counted with nothing found; and for each name a planted case where the instance's own state is made to
/// look like the name (an instance replaced, a fence below the change, a stub, a put back) while the ledger's record says the change
/// could still be given or was never lost: the ledger must object. A plant changes only what the model's world reports
/// (<see cref="PlantedWorld"/>); nothing in the product or the model is touched.
/// </summary>
public sealed class LedgerTests(ITestOutputHelper output)
{
    private static readonly SiteRef A = new("A");
    private static readonly SiteRef B = new("B");

    /// <summary>What a plant hides or changes at one instance: rows by coordinates, with the received cursor lowered below them.</summary>
    private sealed class Lie
    {
        public SiteRef? At { get; set; }

        public HashSet<Coordinates> Hidden { get; } = [];

        public HashSet<Coordinates> ShownAsStubs { get; } = [];

        public (OriginStream Stream, Sequence Fence)? Fence { get; set; }

        public ChangeEnvelope? Extra { get; set; }

        /// <summary>Hidden rows leave the received cursor where it is.</summary>
        public bool KeepCursor { get; init; }

        /// <summary>The site an alert of pruned history shown at <see cref="At"/> names.</summary>
        public SiteId? PrunedAt { get; set; }

        public ISimulation Wrap(Implementation implementation, ISimulation inner) => new PlantedWorld(inner)
        {
            Report = (site, report) => site != At || PrunedAt is not { } named ? report : report with
            {
                Alerts = new ValueList<Alert>([.. report.Alerts, new Alert(AlertKind.PrunedHistory, true) { Origin = named }]),
            },
            Log = (site, log) => site != At ? log : new ChangeLogState(new ValueList<StoredChange>(
                log.Changes.Where(c => !Hidden.Contains(c.Envelope.Coordinates))
                    .Select(c => ShownAsStubs.Contains(c.Envelope.Coordinates) ? new StoredChange(c.Envelope, StoredForm.Stub, c.StoredAt, c.StoredRunTime) { Disposition = c.Disposition } : c)
                    .Concat(Extra is { } extra && log.Changes.Count > 0 ? [new StoredChange(extra, StoredForm.Whole, log.Changes[0].StoredAt, log.Changes[0].StoredRunTime)] : []))),
            Replication = (site, state) => site != At ? state : KeepCursor ? state : state with
            {
                Cursors = new ValueMap<OriginStream, StreamCursor>(state.Cursors.Select(kv =>
                {
                    var below = Hidden.Where(h => h.Stream == kv.Key).Select(h => h.Sequence.Value).DefaultIfEmpty(long.MaxValue).Min();
                    return KeyValuePair.Create(kv.Key, kv.Value.Received.Value >= below ? new StreamCursor(new Sequence(below - 1), new Sequence(Math.Min(kv.Value.Applied.Value, below - 1))) : kv.Value);
                })),
                Incarnations = Fence is not { } fence ? state.Incarnations : new ValueList<KnownIncarnation>(state.Incarnations.Select(i =>
                    i.Site == fence.Stream.Site && i.Incarnation == fence.Stream.Incarnation ? i with { IsCurrent = false, Fence = fence.Fence } : i)),
            },
        };
    }

    private static async Task<WorldRun> World(Lie? lie = null) =>
        await WorldRun.Create(Implementation.Model, new History(3UL, false, []), lie is null ? null : lie.Wrap, ledger: true);

    /// <summary>A world with several plants, each at its own instance.</summary>
    private static async Task<WorldRun> World(params Lie[] lies) =>
        await WorldRun.Create(Implementation.Model, new History(3UL, false, []), (implementation, inner) => lies.Aggregate(inner, (world, lie) => lie.Wrap(implementation, world)), ledger: true);

    private static async Task<ValueList<ChangeRef>> Write<T>(WorldRun world, SiteWrite<T> write)
    {
        var outcome = (WriteOutcome<T>)(await world.Perform(write))!;
        Assert.True(outcome.IsCommitted, $"{write.GetType().Name} at {write.Site} was refused: {outcome.Refusal}");
        return outcome.Changes;
    }

    private static async Task<EntityRef> Project(WorldRun world)
    {
        await Write(world, new CreateProject(A, world.Sim.Administrator, "ops", "Ops"));
        var state = await world.Observe.State(A);
        return state.Registers.Projects.Keys.Select(k => new EntityRef(EntityKind.Project, k)).Single();
    }

    private static Task<ValueList<ChangeRef>> Page(WorldRun world, SiteRef site, EntityRef project, string title) =>
        Write(world, new CreatePage(site, world.Sim.Administrator, project, title, "text of " + title));

    private static Task Settle(WorldRun world) => world.Perform(new Settle());

    private async Task<(List<Finding> Findings, Coverage Coverage)> Judge(WorldRun world)
    {
        var coverage = new Coverage();
        var findings = await world.Ledger!.Judge(1, coverage);
        output.WriteLine(coverage.Describe());
        foreach (var finding in findings)
        {
            output.WriteLine(finding.ToString());
        }

        return (findings, coverage);
    }

    private static void Objects(List<Finding> findings, string signature) =>
        Assert.Contains(findings, f => f.Comparison == "ledger" && f.Signature == "Model: " + signature);

    // ---- Each name, where it is due --------------------------------------------------------------

    /// <summary>A change its writer was put back from before any other instance received it is lost with its instance.</summary>
    [Fact]
    public async Task A_change_whose_only_holder_was_put_back_is_lost_with_its_instance()
    {
        await using var world = await World();
        await Settle(world);
        var project = await Project(world);
        await Settle(world);
        var backup = (BackupRef)(await world.Perform(new TakeBackup(A)))!;
        await Page(world, A, project, "lost");
        await world.Perform(new PutBack(backup));
        await Settle(world);
        var (findings, coverage) = await Judge(world);
        Assert.Empty(findings);
        Assert.True(coverage[Ledger.LostWithItsInstance] > 0, "the change was not named lost with its instance");
        Assert.Equal(0, coverage[Ledger.AboveAFence] + coverage[Ledger.AfterGoingBack]);
    }

    /// <summary>A change its writer never reported before a restore replaced it is above the fence the restore set (I-8).</summary>
    [Fact]
    public async Task A_change_never_reported_before_its_instance_was_replaced_is_above_a_fence()
    {
        await using var world = await World();
        await Settle(world);
        var project = await Project(world);
        await Settle(world);
        var backup = (BackupRef)(await world.Perform(new TakeBackup(A)))!;
        await Page(world, A, project, "unreported");
        await world.Perform(new RestoreBackup(backup) { Rejoin = true });
        await Settle(world);
        var (findings, coverage) = await Judge(world);
        Assert.Empty(findings);
        Assert.True(coverage[Ledger.AboveAFence] > 0, "the change was not named above a fence");
        Assert.Equal(0, coverage[Ledger.LostWithItsInstance] + coverage[Ledger.AfterGoingBack]);
    }

    /// <summary>A change written at a sequence the peer already holds another change at, after a put back, is written after going back (I-10).</summary>
    [Fact]
    public async Task A_change_written_after_its_instance_went_back_is_named_so()
    {
        await using var world = await World();
        await Settle(world);
        var project = await Project(world);
        await Settle(world);
        var backup = (BackupRef)(await world.Perform(new TakeBackup(A)))!;
        await Page(world, A, project, "first");
        await Settle(world);
        await world.Perform(new PutBack(backup));
        await Page(world, A, project, "second");
        await Settle(world);
        Assert.Equal(SiteMode.GoneBack, (await world.Observe.Replication(A)).Mode);
        var (findings, coverage) = await Judge(world);
        Assert.Empty(findings);
        Assert.True(coverage[Ledger.AfterGoingBack] > 0, "the change was not named written after going back");
        Assert.True(coverage["Ledger: a newest instance not judged (GoneBack)"] > 0, "the instance gone back was judged");
    }

    /// <summary>The changes of an expunged page are held as stubs, with the purge held there: a stub or purged.</summary>
    [Fact]
    public async Task A_change_held_as_a_stub_where_its_purge_is_held_is_named_so()
    {
        await using var world = await World();
        await Settle(world);
        var project = await Project(world);
        var page = (await Page(world, A, project, "expunged"))[0];
        await Settle(world);
        var entity = (await world.Observe.Log(A)).Changes.Single(c => c.Envelope.Id == page.Id).Envelope.Entity;
        await Write(world, new Expunge(A, world.Sim.Administrator, new ExpungeTarget.Entities(new ValueList<EntityRef>([entity])), "a test"));
        await Settle(world);
        var (findings, coverage) = await Judge(world);
        Assert.Empty(findings);
        Assert.True(coverage[Ledger.StubOrPurged] > 0, "no change was named a stub or purged");
    }

    // ---- Each name used wrongly: the ledger objects ------------------------------------------------

    /// <summary>
    /// Its writer was replaced, so the change looks lost with its instance; but the peer received it before, and still answers.
    /// The restored instance is planted without it.
    /// </summary>
    [Fact]
    public async Task A_change_is_not_lost_with_its_instance_while_an_instance_that_answers_holds_it()
    {
        foreach (var planted in new[] { false, true })
        {
            var lie = new Lie();
            await using var world = await World(lie);
            await Settle(world);
            var project = await Project(world);
            await Settle(world);
            var backup = (BackupRef)(await world.Perform(new TakeBackup(A)))!;
            var written = await Page(world, A, project, "given");
            await Settle(world);
            if (planted)
            {
                lie.At = new SiteRef("A", 2);
                lie.Hidden.UnionWith(written.Select(c => c.Coordinates));
            }

            await world.Perform(new RestoreBackup(backup) { Rejoin = true });
            await Settle(world);
            var (findings, coverage) = await Judge(world);
            if (!planted)
            {
                Assert.Empty(findings);
                Assert.Equal(0, coverage[Ledger.LostWithItsInstance]);
                continue;
            }

            Objects(findings, "a committed change not received while an instance that answers holds it");
            Assert.Equal(0, coverage[Ledger.LostWithItsInstance]);
        }
    }

    /// <summary>The restored instance is planted with the old incarnation's fence below the change; but the peer holds it and answers.</summary>
    [Fact]
    public async Task A_change_is_not_above_a_fence_when_it_was_reported_and_an_instance_that_answers_holds_it()
    {
        var lie = new Lie();
        await using var world = await World(lie);
        await Settle(world);
        var project = await Project(world);
        await Settle(world);
        var backup = (BackupRef)(await world.Perform(new TakeBackup(A)))!;
        var written = await Page(world, A, project, "reported");
        await Settle(world);
        lie.At = new SiteRef("A", 2);
        lie.Hidden.UnionWith(written.Select(c => c.Coordinates));
        lie.Fence = (written[0].Coordinates.Stream, new Sequence(written[0].Coordinates.Sequence.Value - 1));
        await world.Perform(new RestoreBackup(backup) { Rejoin = true });
        await Settle(world);
        var (findings, coverage) = await Judge(world);
        Objects(findings, "a committed change not received while an instance that answers holds it");
        Assert.Equal(0, coverage[Ledger.AboveAFence]);
    }

    /// <summary>A change shown as a stub where nothing of its scope is purged.</summary>
    [Fact]
    public async Task A_change_is_not_a_stub_or_purged_where_its_purge_is_not_held()
    {
        var lie = new Lie();
        await using var world = await World(lie);
        await Settle(world);
        var project = await Project(world);
        var written = await Page(world, A, project, "whole");
        await Settle(world);
        lie.At = B;
        lie.ShownAsStubs.UnionWith(written.Select(c => c.Coordinates));
        var (findings, coverage) = await Judge(world);
        Objects(findings, "a change held in another form where its purge is not held");
        Assert.Equal(0, coverage[Ledger.StubOrPurged]);
    }

    /// <summary>Its writer was put back, but to the state it had: nothing went back, and the peer is planted without the change.</summary>
    [Fact]
    public async Task A_change_is_not_written_after_going_back_where_nothing_went_back()
    {
        var lie = new Lie();
        await using var world = await World(lie);
        await Settle(world);
        var project = await Project(world);
        await Settle(world);
        var backup = (BackupRef)(await world.Perform(new TakeBackup(A)))!;
        await world.Perform(new PutBack(backup));
        lie.At = B;
        var written = await Page(world, A, project, "after");
        lie.Hidden.UnionWith(written.Select(c => c.Coordinates));
        await Settle(world);
        var (findings, coverage) = await Judge(world);
        Objects(findings, "a committed change not received while an instance that answers holds it");
        Assert.Equal(0, coverage[Ledger.AfterGoingBack]);
    }

    /// <summary>
    /// A change written at A and not yet received at B, while A answers: owed to B and not lost. Planted: A, newest and open, no
    /// longer shows the row it once held, which X-3 removes only once the peer has received it.
    /// </summary>
    [Fact]
    public async Task A_change_not_received_whose_row_was_removed_where_it_was_held_is_found()
    {
        foreach (var planted in new[] { false, true })
        {
            var lie = new Lie();
            await using var world = await World(lie);
            await Settle(world);
            var project = await Project(world);
            await Settle(world);
            var written = await Page(world, A, project, "removed");
            if (planted)
            {
                lie.At = A;
                lie.Hidden.UnionWith(written.Select(c => c.Coordinates));
            }
            else
            {
                await Settle(world);
            }

            var (findings, coverage) = await Judge(world);
            if (!planted)
            {
                Assert.Empty(findings);
                continue;
            }

            Objects(findings, "a committed change not received, its row removed where it was held");
            Assert.Equal(0, coverage[Ledger.LostWithItsInstance] + coverage[Ledger.AboveAFence]);
        }
    }

    /// <summary>
    /// A change written at A, which is then stopped before B receives it: lost with its instance. Planted: B shown holding A's
    /// incarnation retired with a fence at the change: still lost with its instance (I-7: a mark set there falls with what the
    /// peer reports), and counted apart as at or below a fence.
    /// </summary>
    [Fact]
    public async Task A_change_at_or_below_a_fence_with_nothing_left_to_give_it_is_lost_with_its_instance()
    {
        foreach (var planted in new[] { false, true })
        {
            var lie = new Lie();
            await using var world = await World(lie);
            await Settle(world);
            var project = await Project(world);
            await Settle(world);
            var written = await Page(world, A, project, "owed");
            await world.Perform(new StopInstance(A));
            if (planted)
            {
                lie.At = B;
                lie.Fence = (written[^1].Coordinates.Stream, written[^1].Coordinates.Sequence);
            }

            var (findings, coverage) = await Judge(world);
            if (!planted)
            {
                Assert.Empty(findings);
                Assert.True(coverage[Ledger.LostWithItsInstance] > 0, "the change was not named lost with its instance");
                continue;
            }

            Assert.Empty(findings);
            Assert.True(coverage[Ledger.LostWithItsInstance] > 0, "the change was not named lost with its instance");
            Assert.True(coverage[Ledger.LostAtOrBelowAFence] > 0, "the change was not counted at or below a fence");
        }
    }

    /// <summary>
    /// Seeds 100,477 and 100,561 (I-7, K-1): B writes three pages; the peer A is shown holding what B wrote only up to a cursor, and
    /// B restored beside (stopped before its replay) leaves the older B running with the rows A lacks. The older B serves a stream
    /// only from where it holds it without a gap. Where it holds the stream from the sequence A needs next it can serve, and not
    /// receiving is a finding; where its lowest row of the stream is above that (the row A needs was pruned), it cannot, nobody
    /// owes the change, and it is counted under a name of its own.
    /// </summary>
    [Fact]
    public async Task A_change_held_only_by_an_instance_that_has_pruned_the_rows_before_it_is_counted_apart_and_one_that_can_serve_is_found()
    {
        // Rows of the older B's stream it shows: all (it can serve); from the sequence A needs next (it can serve); from the one above (it cannot).
        foreach (var shows in new[] { "all", "from the next", "above the next" })
        {
            var peer = new Lie { At = A };
            var holder = new Lie { At = new SiteRef("B", 1) };
            await using var world = await World(peer, holder);
            await Settle(world);
            var project = await Project(world);
            await Settle(world);
            var backup = (BackupRef)(await world.Perform(new TakeBackup(B)))!;
            await Page(world, B, project, "one");
            await Page(world, B, project, "two");
            await Page(world, B, project, "three");
            var replication = await world.Observe.Replication(B);
            var own = new OriginStream(replication.Site, replication.CurrentIncarnation);
            var rows = (await world.Observe.Log(B)).Changes.Where(c => c.Envelope.Coordinates.Stream == own).Select(c => c.Envelope.Coordinates).OrderBy(c => c.Sequence).ToList();
            Assert.True(rows.Count >= 3, "B wrote too few rows");
            var next = rows[^2].Sequence;

            // A shows B's stream received up to just below the last two rows.
            peer.Hidden.UnionWith(rows.Where(c => c.Sequence >= next));
            holder.Hidden.UnionWith(shows switch
            {
                "from the next" => rows.Where(c => c.Sequence < next),
                "above the next" => rows.Where(c => c.Sequence <= next),
                _ => Array.Empty<Coordinates>(),
            });
            await Settle(world);
            await world.Perform(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, StopBeforeReplay = true });
            await Settle(world);
            var (findings, coverage) = await Judge(world);
            output.WriteLine($"older B shows {shows}");
            if (shows == "above the next")
            {
                Assert.Empty(findings);
                Assert.True(coverage[Ledger.HeldWhereNoneCanServe] > 0, "the change was not counted as held where none can serve it");
                continue;
            }

            Objects(findings, "a committed change not received while an instance that answers holds it");
            Assert.Equal(0, coverage[Ledger.HeldWhereNoneCanServe]);
        }
    }

    /// <summary>
    /// Seed 103,109 under decision 106 (I-7, K-1): what an older instance of B holds without a gap, while it has pruned what A needs of
    /// another stream and so turns A away, is not owed where A shows PrunedHistory naming B.
    /// </summary>
    [Fact]
    public async Task A_change_held_only_where_the_asker_is_turned_away_for_pruned_history_is_counted_apart()
    {
        var (findings, coverage) = await TurnedAway(alert: true);
        Assert.Empty(findings);
        Assert.True(coverage[Ledger.TurnedAwayReported] > 0, "the change was not counted as held only where A is turned away");
    }

    /// <summary>The same with no alert at A: A lacks the change with no notice, a finding as before.</summary>
    [Fact]
    public async Task A_change_held_only_where_the_asker_is_turned_away_is_found_without_the_alert_of_pruned_history()
    {
        var (findings, coverage) = await TurnedAway(alert: false);
        Objects(findings, "a committed change not received while an instance that answers holds it");
        Assert.Equal(0, coverage[Ledger.TurnedAwayReported]);
    }

    /// <summary>
    /// The same where the only holder that answers is an older instance of the judged instance's own site, which never exchanges with
    /// it. A writes two pages that B#1 receives; B#2, restored beside B#1 from before them, is shown without their last two rows. A is
    /// shown with only the last row of its stream, as if it had pruned the rest, and is the only instance of A that answers (A#2 is
    /// stopped before its replay), so B#2 is turned away. Excluded with the alert at B#2 naming A; without it, a finding.
    /// </summary>
    [Fact]
    public async Task A_change_held_only_by_an_older_instance_of_the_askers_own_site_is_counted_apart_only_where_PrunedHistory_reports_it()
    {
        foreach (var alert in new[] { true, false })
        {
            var asker = new Lie { At = new SiteRef("B", 2) };
            var turnsAway = new Lie { At = new SiteRef("A", 1), KeepCursor = true };
            await using var world = await World(asker, turnsAway);
            await Settle(world);
            var project = await Project(world);
            await Settle(world);
            var first = await world.Observe.Replication(A);
            var backupA = (BackupRef)(await world.Perform(new TakeBackup(A)))!;
            var backupB = (BackupRef)(await world.Perform(new TakeBackup(B)))!;
            await Page(world, A, project, "one");
            await Page(world, A, project, "two");
            var rows = await RowsOf(world, A, first);
            await Settle(world);
            asker.Hidden.UnionWith(rows.TakeLast(2));
            await world.Perform(new RestoreBackup(backupB) { Rejoin = true, ReplaceInstance = false });
            await Settle(world);
            Assert.Equal(SiteMode.Open, (await world.Observe.Replication(new SiteRef("B", 2))).Mode);
            turnsAway.Hidden.UnionWith(rows.SkipLast(1));
            await world.Perform(new RestoreBackup(backupA) { Rejoin = true, ReplaceInstance = false, StopBeforeReplay = true });
            await Settle(world);
            asker.PrunedAt = alert ? first.Site : null;
            var (findings, coverage) = await Judge(world);
            output.WriteLine($"alert shown: {alert}");
            if (alert)
            {
                Assert.Empty(findings);
                Assert.True(coverage[Ledger.TurnedAwayReported] > 0, "the change was not counted as held only where B is turned away");
                continue;
            }

            Assert.Contains(findings, f => f.Signature == "Model: a committed change not received while an instance that answers holds it"
                && f.Detail.EndsWith("held by B", StringComparison.Ordinal));
            Assert.Equal(0, coverage[Ledger.TurnedAwayReported]);
        }
    }

    /// <summary>
    /// B#1 writes two pages and is replaced by B#2, restored from a backup taken after them; B#2 writes one more, and B#3, restored
    /// beside it and stopped before its replay, leaves B#2 the only instance of B that answers. A is shown without B#1's last two
    /// rows and without the page of B#2; B#2 is shown without the first of B#1's two, as if pruned, and with all of its own stream.
    /// </summary>
    private async Task<(List<Finding> Findings, Coverage Coverage)> TurnedAway(bool alert)
    {
        var peer = new Lie { At = A };
        var holder = new Lie { At = new SiteRef("B", 2), KeepCursor = true };
        await using var world = await World(peer, holder);
        await Settle(world);
        var project = await Project(world);
        await Settle(world);
        var first = await world.Observe.Replication(B);
        await Page(world, B, project, "one");
        await Page(world, B, project, "two");

        // The plants are set before A receives anything, since the ledger notes what an instance shows it holds.
        var old = await RowsOf(world, B, first);
        peer.Hidden.UnionWith(old.TakeLast(2));
        holder.Hidden.UnionWith(old.SkipLast(1));
        await Settle(world);
        var backup = (BackupRef)(await world.Perform(new TakeBackup(B)))!;
        await world.Perform(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = true });
        await Settle(world);
        var second = new SiteRef("B", 2);
        var older = await world.Observe.Replication(second);
        Assert.Equal(SiteMode.Open, older.Mode);
        var written = await Page(world, second, project, "three");
        peer.Hidden.UnionWith((await RowsOf(world, second, older)).TakeLast(written.Count));
        await Settle(world);
        await world.Perform(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, StopBeforeReplay = true });
        await Settle(world);
        peer.PrunedAt = alert ? first.Site : null;
        return await Judge(world);
    }

    /// <summary>The rows an instance shows of the stream it wrote under at <paramref name="then"/>, in order.</summary>
    private static async Task<List<Coordinates>> RowsOf(WorldRun world, SiteRef site, ReplicationState then) =>
        [.. (await world.Observe.Log(site)).Changes.Select(c => c.Envelope.Coordinates)
            .Where(c => c.Stream == new OriginStream(then.Site, then.CurrentIncarnation)).OrderBy(c => c.Sequence)];

    /// <summary>
    /// Seed 100,372: a change held as a stub whose purge was committed and never reached the peer, which the ledger names lost with
    /// its instance (A, the purge's writer, is stopped and nobody else holds it): not a fault of the stub. Where the purge is held by
    /// an instance that answers, the peer is owed it, and the stub where its purge is not held is a finding as before.
    /// </summary>
    [Fact]
    public async Task A_change_held_as_a_stub_whose_purge_is_lost_is_counted_apart_and_one_whose_purge_is_owed_is_found()
    {
        foreach (var stopped in new[] { true, false })
        {
            var lie = new Lie();
            await using var world = await World(lie);
            await Settle(world);
            var project = await Project(world);
            var written = await Page(world, A, project, "expunged");
            await Settle(world);
            var entity = (await world.Observe.Log(A)).Changes.Single(c => c.Envelope.Id == written[0].Id).Envelope.Entity;
            lie.At = B;
            lie.ShownAsStubs.UnionWith(written.Select(c => c.Coordinates));
            await Write(world, new Expunge(A, world.Sim.Administrator, new ExpungeTarget.Entities(new ValueList<EntityRef>([entity])), "a test"));
            if (stopped)
            {
                await world.Perform(new StopInstance(A));
            }

            var (findings, coverage) = await Judge(world);
            if (stopped)
            {
                Assert.Empty(findings);
                Assert.True(coverage[Ledger.StubWhosePurgeIsLost] > 0, "the stub was not counted as one whose purge is lost");
                Assert.Equal(0, coverage[Ledger.StubOrPurged]);
                continue;
            }

            Objects(findings, "a change held in another form where its purge is not held");
            Assert.Equal(0, coverage[Ledger.StubWhosePurgeIsLost]);
        }
    }

    /// <summary>
    /// Decision 98 (C-140, seeds 100,190 and 100,403): in the fixed history c136-older-peer-instance the older B holds what A wrote after
    /// going back, the stream has parted between it and the newest instances, and the new A raises StreamParted for it. The product's
    /// world alone, under the ledger's comparison: unplanted, the change is named parted and reported; with the alert hidden it is owed,
    /// and with the alert moved above everything the older instance holds its divergence no longer explains the change: both are findings.
    /// </summary>
    [Fact]
    public async Task A_change_held_only_by_an_older_instance_from_which_its_stream_parted_is_named_so_only_where_the_alert_reports_it()
    {
        var history = FixedSeedRuns.Histories.Single(h => h.Name == "c136-older-peer-instance").History;
        var plain = await Oracle.Run(history, new OracleOptions { Comparisons = Comparisons.Ledger });
        output.WriteLine(plain.Summary());
        Assert.False(plain.Failed, plain.Summary());
        Assert.True(plain.Coverage[Ledger.PartedAndReported] > 0, "the change was not named parted and reported");

        foreach (var (lie, what) in new (Func<Alert, Alert?>, string)[]
        {
            (_ => null, "the alert hidden"),
            (a => a with { Position = a.Position!.Value with { Sequence = new Sequence(a.Position.Value.Sequence.Value + 1000) } }, "the alert above what the older instance holds"),
        })
        {
            var planted = await Oracle.Run(history, new OracleOptions
            {
                Comparisons = Comparisons.Ledger,
                MaxFindings = 50,
                Plant = (_, inner) => new PlantedWorld(inner)
                {
                    Report = (_, report) => report with
                    {
                        Alerts = new ValueList<Alert>([.. report.Alerts.Select(a => a.Kind == AlertKind.StreamParted ? lie(a) : a).OfType<Alert>()]),
                    },
                },
            });
            output.WriteLine($"{what}: {planted.Summary()}");
            Assert.Contains(planted.Findings, f => f.Comparison == "ledger" && f.Signature.StartsWith("Product: a committed change not received while an instance that answers holds it", StringComparison.Ordinal));
            Assert.Equal(0, planted.Coverage[Ledger.PartedAndReported]);
        }
    }

    /// <summary>
    /// Decision 100 (seed 100,403): a change written before its writer went back, above the state it was put back to, held only by
    /// an older instance of the other site, is named reported by the writer's GoneBack; with that alert hidden it is owed, a finding.
    /// </summary>
    [Fact]
    public async Task A_change_written_before_going_back_held_only_by_an_older_instance_is_named_so_only_where_GoneBack_reports_it()
    {
        var history = FixedSeedRuns.Histories.Single(h => h.Name == "s100403-written-before-going-back-and-two-after").History;
        var plain = await Oracle.Run(history, new OracleOptions { Comparisons = Comparisons.Ledger });
        output.WriteLine(plain.Summary());
        Assert.False(plain.Failed, plain.Summary());
        Assert.True(plain.Coverage[Ledger.BeforeGoingBackReported] > 0, "the change was not named reported by GoneBack");

        var planted = await Oracle.Run(history, new OracleOptions
        {
            Comparisons = Comparisons.Ledger,
            MaxFindings = 50,
            Plant = (_, inner) => new PlantedWorld(inner)
            {
                Report = (_, report) => report with
                {
                    Alerts = new ValueList<Alert>([.. report.Alerts.Where(a => a.Kind != AlertKind.GoneBack)]),
                },
            },
        });
        output.WriteLine($"GoneBack hidden: {planted.Summary()}");
        Assert.Contains(planted.Findings, f => f.Comparison == "ledger" && f.Signature.StartsWith("Product: a committed change not received while an instance that answers holds it", StringComparison.Ordinal));
        Assert.Equal(0, planted.Coverage[Ledger.BeforeGoingBackReported]);
    }

    /// <summary>
    /// Seeds 110,076, 110,315 and 110,419 (I-10, K-1): a change its writer lost at a put back, held only by an older instance, the parting below the log start, is named
    /// reported by the peer's alert of pruned history. With that alert hidden, or shown naming another site, it is owed, a finding.
    /// </summary>
    [Fact]
    public async Task A_change_lost_at_a_put_back_below_the_log_start_is_named_so_only_where_PrunedHistory_reports_it()
    {
        var history = FixedSeedRuns.Histories.Single(h => h.Name == "s110315-parted-below-the-log-start").History;
        var plain = await Oracle.Run(history, new OracleOptions { Comparisons = Comparisons.Ledger });
        output.WriteLine(plain.Summary());
        Assert.False(plain.Failed, plain.Summary());
        Assert.True(plain.Coverage[Ledger.PartedBelowTheLogStartReported] > 0, "the change was not named reported by PrunedHistory");

        foreach (var (plant, what) in new (Func<ISimulation, PlantedWorld>, string)[]
        {
            (inner => new PlantedWorld(inner)
            {
                Report = (_, report) => report with { Alerts = new ValueList<Alert>([.. report.Alerts.Where(a => a.Kind != AlertKind.PrunedHistory)]) },
            }, "PrunedHistory hidden"),
            (inner => new PlantedWorld(inner)
            {
                Report = (_, report) => report with
                {
                    Alerts = new ValueList<Alert>([.. report.Alerts.Select(a => a.Kind == AlertKind.PrunedHistory ? a with { Origin = new SiteId(Guid.CreateVersion7()) } : a)]),
                },
            }, "PrunedHistory shown naming another site"),
        })
        {
            var planted = await Oracle.Run(history, new OracleOptions { Comparisons = Comparisons.Ledger, MaxFindings = 50, Plant = (_, inner) => plant(inner) });
            output.WriteLine($"{what}: {planted.Summary()}");
            Assert.Contains(planted.Findings, f => f.Comparison == "ledger" && f.Signature.StartsWith("Product: a committed change not received while an instance that answers holds it", StringComparison.Ordinal)
                && f.Detail.Contains("held by B", StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// Seed 109,412 (I-10, K-1): the same below a log start that a seed brought. With the alert of pruned history hidden, or naming another site, the change is owed. So it is where the
    /// older instance of B, which takes what was written since and then meets the holder, does not show that the stream parted; and where a pull that found the writer out
    /// of reach is shown as answered, since the writer should have stopped there.
    /// </summary>
    [Theory]
    [InlineData("nothing", true)]
    [InlineData("PrunedHistory hidden", false)]
    [InlineData("PrunedHistory naming another site", false)]
    [InlineData("StreamParted hidden", false)]
    [InlineData("an answered exchange with the writer", false)]
    public async Task A_change_lost_at_a_put_back_below_a_log_start_that_a_seed_brought_is_named_so_only_where_nothing_should_have_shown_it(string plant, bool named)
    {
        var history = new History(109412UL, false,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "B", "b2"),
            new RestoreBackupStep(3, "b2", true, false, false, false, null),
            new PullStep(4, "B", "A", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(5, "B"),
            new SettleStep(6, 20),
            new TakeBackupStep(7, "A", "b7"),
            new TakeBackupStep(8, "B", "b8"),
            new CreateLabelStep(9, "B", "l9", "first"),
            new PullStep(10, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new PutBackStep(11, "b8"),
            new CreateLabelStep(12, "B", "l12", "second"),
            new CreateLabelStep(13, "B", "l13", "third"),
            new LinkStep(14, "A", "B", false),
            new PullStep(15, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new LinkStep(16, "A", "B", true),
            new RestoreBackupStep(17, "b7", true, false, false, false, null),
            new PullStep(18, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(19, "A"),
            new ExportSeedStep(20, "A", "e20"),
            new SeedSiteStep(21, "e20", "B", false, null),
            new ConvergeStep(22),
        ]);
        ValueList<Alert> Shown(ValueList<Alert> alerts) => plant switch
        {
            "PrunedHistory hidden" => new([.. alerts.Where(a => a.Kind != AlertKind.PrunedHistory)]),
            "PrunedHistory naming another site" => new([.. alerts.Select(a => a.Kind == AlertKind.PrunedHistory ? a with { Origin = new SiteId(Guid.CreateVersion7()) } : a)]),
            "StreamParted hidden" => new([.. alerts.Where(a => a.Kind != AlertKind.StreamParted)]),
            _ => alerts,
        };
        var report = await Oracle.Run(history, new OracleOptions
        {
            Comparisons = Comparisons.Ledger,
            MaxFindings = 50,
            Plant = (_, inner) => new PlantedWorld(inner)
            {
                Report = (_, shown) => shown with { Alerts = Shown(shown.Alerts) },
                Outcome = (_, outcome) => plant == "an answered exchange with the writer" && outcome is DeliveryReport { Result: ExchangeResult.Unreachable } pull
                    ? pull with { Result = ExchangeResult.Completed } : outcome,
            },
        });
        output.WriteLine($"{plant}: {report.Summary()}");
        Assert.Equal(named, !report.Failed);
        Assert.Equal(named, report.Coverage[Ledger.PartedBelowASeededLogStartReported] > 0);
        if (!named)
        {
            Assert.Contains(report.Findings, f => f.Comparison == "ledger" && f.Signature.StartsWith("Product: a committed change not received while an instance that answers holds it", StringComparison.Ordinal)
                && f.Detail.Contains("held by A", StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// The same where the second of three instances of A holds the earlier of two changes that B lost. It asks B while B is out of its reach, and is replaced from a backup of before either, so that the
    /// first instance alone is left to hold them. Shown as answered, that pull should have stopped B as gone back, whose alert would be the notice of both: I-10 has whichever instance of the
    /// peer shows it stop the writer. So both are owed again.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_change_lost_below_a_log_start_that_a_seed_brought_is_owed_where_any_instance_of_the_peer_should_have_stopped_the_writer(bool answered)
    {
        var history = new History(109413UL, false,
        [
            new SettleStep(1, 20),
            new TakeBackupStep(2, "A", "b2"),
            new TakeBackupStep(3, "B", "b3"),
            new CreateLabelStep(4, "B", "l4", "first"),
            new PullStep(5, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new TakeBackupStep(6, "A", "b6"),
            new CreateLabelStep(7, "B", "l7", "second"),
            new PullStep(8, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new PutBackStep(9, "b3"),
            new CreateLabelStep(10, "B", "l10", "first again"),
            new CreateLabelStep(11, "B", "l11", "second again"),
            new CreateLabelStep(12, "B", "l12", "third"),
            new StopInstanceStep(13, "B"),
            new RestoreBackupStep(14, "b6", true, false, false, false, null),
            new LinkStep(15, "A", "B", false),
            new StartInstanceStep(16, "B"),
            new PullStep(17, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new StopInstanceStep(18, "B"),
            new RestoreBackupStep(19, "b2", true, false, true, false, null),
            new StartInstanceStep(20, "B"),
            new LinkStep(21, "A", "B", true),
            new PullStep(22, "A", "B", "Everything", [], 0, 0L, null, false, null),
            new CompleteRestoreStep(23, "A"),
            new ExportSeedStep(24, "A", "e24"),
            new SeedSiteStep(25, "e24", "B", false, null),
            new ConvergeStep(26),
        ]);
        var report = await Oracle.Run(history, new OracleOptions
        {
            Comparisons = Comparisons.Ledger,
            MaxFindings = 50,
            Plant = (_, inner) => new PlantedWorld(inner)
            {
                Outcome = (_, outcome) => answered && outcome is DeliveryReport { Result: ExchangeResult.Unreachable, Puller: { Name: "A", Instance: 2 } } pull
                    ? pull with { Result = ExchangeResult.Completed } : outcome,
            },
            Watch = new Dictionary<int, Func<WorldRun, StepResult, Task<string>>> { [17] = Facts.Outcome("A"), [26] = Facts.Instances() },
        });
        output.WriteLine(report.Summary());
        output.WriteLine(string.Join(Environment.NewLine, report.Facts.SelectMany(f => f.Value)));
        Assert.Equal(0, report.StepsSkipped);
        Assert.Equal(answered ? 0 : 4, report.Coverage[Ledger.PartedBelowASeededLogStartReported]);
        Assert.Equal(answered ? 4 : 0, report.Findings.Count(f => f.Signature == "Product: a committed change not received while an instance that answers holds it" && f.Detail.Contains("held by A", StringComparison.Ordinal)));
        Assert.Equal(answered, report.Failed);
    }

    /// <summary>
    /// I-10, K-1: where the seed's log start is at the very sequence the holder has received, the two are compared there, and the alert of a parted stream at the newest instance of the writer's site is
    /// the notice. With it hidden there the change is owed: the excuse of a parting below that log start does not take its place.
    /// </summary>
    [Fact]
    public async Task A_change_parted_at_a_log_start_that_a_seed_brought_is_owed_where_StreamParted_does_not_report_it()
    {
        var history = FixedSeedRuns.Histories.Single(h => h.Name == "i10-parted-at-the-log-start-a-seed-brought").History;
        var report = await Oracle.Run(history, new OracleOptions
        {
            Comparisons = Comparisons.Ledger,
            MaxFindings = 50,
            Plant = (_, inner) => new PlantedWorld(inner)
            {
                Report = (site, shown) => site is { Name: "B", Instance: 2 } ? shown with { Alerts = new ValueList<Alert>([.. shown.Alerts.Where(a => a.Kind != AlertKind.StreamParted)]) } : shown,
            },
        });
        output.WriteLine(report.Summary());
        Assert.Contains(report.Findings, f => f.Signature == "Product: a committed change not received while an instance that answers holds it" && f.Detail.Contains("held by A", StringComparison.Ordinal));
        Assert.Equal(0, report.Coverage[Ledger.PartedBelowASeededLogStartReported]);
    }

    /// <summary>
    /// The same, driven action by action (K-1, K-4, I-10). It is so named only where the writer pruned past the peer's position while it held the peer deregistered: with the
    /// peer shown registered while it prunes, what it prunes would have to be acknowledged. And only where no answered exchange between the writer and any instance of B went before
    /// while they could still be compared: with a pull that found the peer out of reach shown as completed, the writer should have stopped there. And only where the instance judged has received the
    /// stream past the change's own sequence, where it holds another change: shown to have received less, it may still ask for this one. The change is judged at the writer, which has lost it, and at the newest instance of B: <paramref name="named"/> is at how many of them it is named so.
    /// </summary>
    [Theory]
    [InlineData("nothing", 2)]
    [InlineData("the peer registered while the writer prunes", 0)]
    [InlineData("an answered exchange before the prune", 0)]
    [InlineData("an answered exchange of another instance of B before the prune", 0)]
    [InlineData("the instance judged below the change", 1)]
    public async Task A_change_lost_at_a_put_back_below_the_log_start_is_owed_after_a_prune_or_an_exchange_that_was_not_right(string plant, int named)
    {
        var pruning = false;
        var judging = false;

        // The label is A's 8th change. The older instance of B is shown at 6 and the one judged at 7, so that this condition alone tells them from a parting below the log start.
        ReplicationState Below(SiteRef site, ReplicationState state) => state with
        {
            Cursors = new ValueMap<OriginStream, StreamCursor>(state.Cursors.Select(kv => kv.Key.Site == state.Site ? kv
                : new KeyValuePair<OriginStream, StreamCursor>(kv.Key, new StreamCursor(new Sequence(site == B ? 6 : 7), new Sequence(site == B ? 6 : 7))))),
        };
        await using var world = await WorldRun.Create(Implementation.Model, new History(3UL, false, []), (_, inner) => new PlantedWorld(inner)
        {
            Replication = (site, state) => judging && site.Name == "B" ? Below(site, state) : !pruning || site != A || plant != "the peer registered while the writer prunes" ? state
                : state with { Peers = new ValueList<PeerView>(state.Peers.Select(p => p with { Status = PeerStatus.Enabled })) },
            Outcome = (_, outcome) => outcome is DeliveryReport { Result: ExchangeResult.Unreachable } report
                && plant == (report.Puller == B ? "an answered exchange before the prune" : "an answered exchange of another instance of B before the prune")
                ? report with { Result = ExchangeResult.Completed } : outcome,
        }, ledger: true);
        await Settle(world);
        var older = (BackupRef)(await world.Perform(new TakeBackup(B)))!;
        var backup = (BackupRef)(await world.Perform(new TakeBackup(A)))!;
        await Write(world, new CreateLabel(A, world.Sim.Administrator, "first"));
        await world.Perform(Pull.Everything(B, A));
        var holding = (BackupRef)(await world.Perform(new TakeBackup(B)))!;
        await world.Perform(new PutBack(backup));
        await Write(world, new CreateLabel(A, world.Sim.Administrator, "second"));
        await world.Perform(new SetLink(A, B, false));
        await world.Perform(Pull.Everything(B, A));
        if (plant == "an answered exchange of another instance of B before the prune")
        {
            // Another instance of B holds the lost label too, asks A while A is out of its reach, and is stopped. Any instance of the peer that shows A its going back should have stopped it (I-10).
            await world.Perform(new StopInstance(A));
            await world.Perform(new RestoreBackup(holding) { Rejoin = true, ReplaceInstance = false });
            var another = world.Site("B")!;
            await world.Perform(new SetLink(A, another, false));
            await world.Perform(new StartInstance(A));
            await world.Perform(Pull.Everything(another, A));
            await world.Perform(new StopInstance(another));
        }

        await world.Perform(new SetLink(A, B, true));
        await Write(world, new ConfigurePeer(A, world.Sim.Administrator, B, PeerAction.Deregister));
        await world.Perform(new ChangeClock(null, new ClockStep.Elapse(TimeSpan.FromDays(91))));
        pruning = true;
        await world.Perform(new RunJob(A, SiteJob.ChangeLogPruning));
        pruning = false;
        var register = new ConfigurePeer(A, world.Sim.Administrator, B, PeerAction.Register);
        var refused = (WriteOutcome<PeerResult>)(await world.Perform(register))!;
        await Write(world, register with { AcknowledgedPrunedChanges = refused.Refusal!.PrunedChanges });
        await Settle(world);

        // B is restored beside itself, and that instance, stopped at pruned history, is seeded from A: only the first instance of B still holds the label.
        await world.Perform(new RestoreBackup(older) { Rejoin = true, ReplaceInstance = false });
        await world.Perform(new SeedSite((SeedRef)(await world.Perform(new ExportSeed(A)))!, world.Site("B")!));
        await world.Perform(Pull.Everything(world.Site("B")!, A));
        await world.Perform(new CompleteRestore(world.Site("B")!));
        judging = plant == "the instance judged below the change";
        await Settle(world);
        var (findings, coverage) = await Judge(world);
        Assert.Equal(2 - named, findings.Count(f => f.Signature.StartsWith("Model: a committed change not received while an instance that answers holds it", StringComparison.Ordinal)));
        Assert.Equal(named, coverage[Ledger.PartedBelowTheLogStartReported]);
    }

    /// <summary>
    /// Seed 104,136 (the lead's ruling; decision 100 (3)): a change written before its writer went back, where only an older instance of
    /// the writer's own site still answers with it, is named reported by the writer's GoneBack. With that alert hidden it is owed, a finding; and so it is
    /// where the newest instances are shown to have received nothing of the writer's stream, so that they would still ask for it.
    /// </summary>
    [Fact]
    public async Task A_change_written_before_going_back_held_only_at_the_writers_own_site_is_named_so_only_where_GoneBack_reports_it()
    {
        var history = FixedSeedRuns.Histories.Single(h => h.Name == "s104136-written-before-going-back-held-at-the-writers-site").History;
        var plain = await Oracle.Run(history, new OracleOptions { Comparisons = Comparisons.Ledger });
        output.WriteLine(plain.Summary());
        Assert.False(plain.Failed, plain.Summary());
        Assert.True(plain.Coverage[Ledger.BeforeGoingBackAtTheWritersSiteReported] > 0, "the change was not named reported by GoneBack");

        foreach (var (plant, what) in new (Func<ISimulation, PlantedWorld>, string)[]
        {
            (inner => new PlantedWorld(inner)
            {
                Report = (_, report) => report with { Alerts = new ValueList<Alert>([.. report.Alerts.Where(a => a.Kind != AlertKind.GoneBack)]) },
            }, "GoneBack hidden"),
            (inner => new PlantedWorld(inner)
            {
                Replication = (site, state) => site != new SiteRef("A", 4) && site != new SiteRef("B", 2) ? state : state with
                {
                    Cursors = new ValueMap<OriginStream, StreamCursor>(state.Cursors.Select(kv =>
                        KeyValuePair.Create(kv.Key, new StreamCursor(new Sequence(0), new Sequence(0))))),
                },
            }, "the newest instances shown to have received nothing"),
        })
        {
            var planted = await Oracle.Run(history, new OracleOptions { Comparisons = Comparisons.Ledger, MaxFindings = 50, Plant = (_, inner) => plant(inner) });
            output.WriteLine($"{what}: {planted.Summary()}");
            Assert.Contains(planted.Findings, f => f.Comparison == "ledger" && f.Signature.StartsWith("Product: a committed change not received while an instance that answers holds it", StringComparison.Ordinal)
                && f.Detail.Contains("held by A", StringComparison.Ordinal));
            Assert.Equal(0, planted.Coverage[Ledger.BeforeGoingBackAtTheWritersSiteReported]);
        }
    }

    /// <summary>
    /// Seed 105,038 (ruling F-8): what only an older instance of its own site holds is not owed to a newest instance only where that
    /// instance is retired and no instance of the other site is open. With the instance shown as not retired, or the peer's restore shown
    /// open, it is owed, a finding; and an instance in that state is still judged for the rest: a cursor shown past a change it never stored
    /// is a finding.
    /// </summary>
    [Fact]
    public async Task A_change_held_only_at_the_site_of_the_instance_judged_is_not_owed_only_where_it_is_retired_and_no_instance_of_its_peer_is_open()
    {
        var history = FixedSeedRuns.Histories.Single(h => h.Name == "s105038-the-newest-fenced-beside-a-restore-left-to-f8").History;
        var plain = await Oracle.Run(history, new OracleOptions { Comparisons = Comparisons.Ledger });
        output.WriteLine(plain.Summary());
        Assert.False(plain.Failed, plain.Summary());
        Assert.True(plain.Coverage[Ledger.RetiredWhereNoPeerAnswers] > 0, "the change was not named");

        foreach (var (shown, what) in new (Func<SiteRef, ReplicationState, ReplicationState>, string)[]
        {
            ((site, state) => site == new SiteRef("B", 3) ? state with { ReadOnly = null } : state, "B#3 shown not retired"),
            ((site, state) => site == new SiteRef("A", 2) ? state with { Mode = SiteMode.Open } : state, "A's restore shown open"),
        })
        {
            var planted = await Oracle.Run(history, new OracleOptions
            {
                Comparisons = Comparisons.Ledger,
                MaxFindings = 50,
                Plant = (_, inner) => new PlantedWorld(inner) { Replication = shown },
            });
            output.WriteLine($"{what}: {planted.Summary()}");
            Assert.Contains(planted.Findings, f => f.Comparison == "ledger" && f.Signature.StartsWith("Product: a committed change not received while an instance that answers holds it", StringComparison.Ordinal)
                && f.Detail.Contains("at B#3", StringComparison.Ordinal));
            Assert.Equal(0, planted.Coverage[Ledger.RetiredWhereNoPeerAnswers]);
        }

        var past = await Oracle.Run(history, new OracleOptions
        {
            Comparisons = Comparisons.Ledger,
            MaxFindings = 50,
            Plant = (_, inner) => new PlantedWorld(inner)
            {
                Replication = (site, state) => site != new SiteRef("B", 3) ? state : state with
                {
                    Cursors = new ValueMap<OriginStream, StreamCursor>(state.Cursors.Select(kv =>
                        KeyValuePair.Create(kv.Key, new StreamCursor(new Sequence(1000), new Sequence(1000))))),
                },
            },
        });
        output.WriteLine($"B#3's cursors shown past what it stored: {past.Summary()}");
        Assert.Contains(past.Findings, f => f.Comparison == "ledger" && f.Signature.StartsWith("Product: the received cursor passed a committed change the instance never stored", StringComparison.Ordinal)
            && f.Detail.Contains("at B#3", StringComparison.Ordinal));
    }

    /// <summary>
    /// Seed 107,598 (I-7, D-10; the state recorded with seed 103,109): what only instances of its own site answer with is not owed to a newest
    /// instance only while the peer has nothing open and lost history keeps its newest in replay. With the peer's newest shown open, shown
    /// not replaying, or shown waiting for skew and not for a dependency, it is owed, a finding.
    /// </summary>
    [Fact]
    public async Task A_change_held_at_its_own_site_is_not_owed_only_where_lost_history_keeps_the_peer_in_replay()
    {
        var history = FixedSeedRuns.Histories.Single(h => h.Name == "s107598-each-site-to-be-seeded-from-the-other").History;
        var plain = await Oracle.Run(history, new OracleOptions { Comparisons = Comparisons.Ledger });
        output.WriteLine(plain.Summary());
        Assert.False(plain.Failed, plain.Summary());
        Assert.True(plain.Coverage[Ledger.PeerInReplayByLostHistory] > 0, "the change was not named");

        var peer = new SiteRef("A", 3);
        foreach (var (plant, what) in new (Func<ISimulation, PlantedWorld>, string)[]
        {
            (inner => new PlantedWorld(inner) { Replication = (site, state) => site == peer && state.Mode == SiteMode.Maintenance ? state with { Mode = SiteMode.Open } : state }, "A's newest shown open"),
            (inner => new PlantedWorld(inner) { Replication = (site, state) => site == peer && state.RestoreStep == RestoreStep.Replaying ? state with { RestoreStep = RestoreStep.Adopted } : state }, "A's newest shown not replaying"),
            (inner => new PlantedWorld(inner)
            {
                Replication = (site, state) => site != peer ? state
                    : state with { Buffer = new ValueList<BufferEntry>(state.Buffer.Select(b => b with { Reason = BufferReason.ClockSkew })) },
            }, "A's newest shown waiting for skew"),
        })
        {
            var planted = await Oracle.Run(history, new OracleOptions { Comparisons = Comparisons.Ledger, MaxFindings = 50, Plant = (_, inner) => plant(inner) });
            output.WriteLine($"{what}: {planted.Summary()}");
            Assert.Contains(planted.Findings, f => f.Step == 22 && f.Comparison == "ledger" && f.Signature.StartsWith("Product: a committed change not received while an instance that answers holds it", StringComparison.Ordinal)
                && f.Detail.Contains("at B#4", StringComparison.Ordinal));
            Assert.Equal(0, planted.Coverage[Ledger.PeerInReplayByLostHistory]);
        }
    }

    /// <summary>
    /// I-10 (decision 98; seeds 100,382, 101,200, 101,468): a change written by an instance that went back, held only by an older
    /// instance of the other site that the newest instance of the writer's site may not ask for that stream, is named reported by
    /// the writer's GoneBack. With that alert hidden it is owed, a finding; and so it is where the newest instance of the writer's
    /// site is shown to have received less of the stream than the other site's newest has, so that it may ask the older one.
    /// </summary>
    [Fact]
    public async Task A_change_held_by_an_older_instance_the_newest_may_not_ask_is_named_so_only_where_GoneBack_reports_it()
    {
        var history = FixedSeedRuns.Histories.Single(h => h.Name == "s100382-written-after-going-back-held-by-an-older-instance").History;
        var plain = await Oracle.Run(history, new OracleOptions { Comparisons = Comparisons.Ledger });
        output.WriteLine(plain.Summary());
        Assert.False(plain.Failed, plain.Summary());
        Assert.True(plain.Coverage[Ledger.NotAskedReportedByGoneBack] > 0, "the change was not named held where the newest may not ask");

        foreach (var (plant, what) in new (Func<ISimulation, PlantedWorld>, string)[]
        {
            (inner => new PlantedWorld(inner)
            {
                Report = (_, report) => report with { Alerts = new ValueList<Alert>([.. report.Alerts.Where(a => a.Kind != AlertKind.GoneBack)]) },
            }, "GoneBack hidden"),
            (inner => new PlantedWorld(inner)
            {
                // A's newest shown past every stream of B's, so B's newest has received less of B's old stream and may ask.
                Replication = (site, state) => site != new SiteRef("A", 3) ? state : state with
                {
                    Cursors = new ValueMap<OriginStream, StreamCursor>(state.Cursors.Select(kv =>
                        KeyValuePair.Create(kv.Key, kv.Key.Site != state.Site ? new StreamCursor(new Sequence(1000), new Sequence(1000)) : kv.Value))),
                },
            }, "the newest of the writer's site shown behind the other's"),
        })
        {
            var planted = await Oracle.Run(history, new OracleOptions { Comparisons = Comparisons.Ledger, MaxFindings = 50, Plant = (_, inner) => plant(inner) });
            output.WriteLine($"{what}: {planted.Summary()}");
            Assert.Contains(planted.Findings, f => f.Comparison == "ledger" && f.Signature.StartsWith("Product: a committed change not received while an instance that answers holds it", StringComparison.Ordinal));
            Assert.Equal(0, planted.Coverage[Ledger.NotAskedReportedByGoneBack]);
        }
    }

    /// <summary>
    /// Decision 101 (seed 101,100): what an instance wrote before it learned it is retired, never having registered its peer, is
    /// named reported by its SelfFenced. With that alert hidden it is owed, a finding.
    /// </summary>
    [Fact]
    public async Task A_change_held_by_its_writer_retired_before_it_registered_its_peer_is_named_so_only_where_SelfFenced_reports_it()
    {
        var history = FixedSeedRuns.Histories.Single(h => h.Name == "s101100-retired-before-registering-its-peer").History;
        var plain = await Oracle.Run(history, new OracleOptions { Comparisons = Comparisons.Ledger });
        output.WriteLine(plain.Summary());
        Assert.False(plain.Failed, plain.Summary());
        Assert.True(plain.Coverage[Ledger.RetiredBeforeRegistering] > 0, "the change was not named held by a writer retired before registering");

        var planted = await Oracle.Run(history, new OracleOptions
        {
            Comparisons = Comparisons.Ledger,
            MaxFindings = 50,
            Plant = (_, inner) => new PlantedWorld(inner)
            {
                Report = (_, report) => report with { Alerts = new ValueList<Alert>([.. report.Alerts.Where(a => a.Kind != AlertKind.SelfFenced)]) },
            },
        });
        output.WriteLine($"SelfFenced hidden: {planted.Summary()}");
        Assert.Contains(planted.Findings, f => f.Comparison == "ledger" && f.Signature.StartsWith("Product: a committed change not received while an instance that answers holds it", StringComparison.Ordinal));
        Assert.Equal(0, planted.Coverage[Ledger.RetiredBeforeRegistering]);
    }

    /// <summary>
    /// Decision 102 (1), C-142 (seed 101,559): what an older instance of B pruned of its own stream, and wrote past the gap, held by
    /// nobody else, is named reported only where A shows PrunedHistory naming B. With that alert hidden it is a finding: the
    /// convergence point no longer seeds A for it, and A lacks it with no notice.
    /// </summary>
    [Fact]
    public async Task A_change_an_older_instance_pruned_of_its_own_stream_is_named_so_only_where_PrunedHistory_reports_it()
    {
        var history = FixedSeedRuns.Histories.Single(h => h.Name == "c142-retired-instance-pruned-its-own-stream").History;
        var plain = await Oracle.Run(history, new OracleOptions { Comparisons = Comparisons.Ledger });
        output.WriteLine(plain.Summary());
        Assert.False(plain.Failed, plain.Summary());
        Assert.True(plain.Coverage[Ledger.OlderInstancePrunedReported] > 0, "the change was not named pruned by an older instance of its own stream");

        var planted = await Oracle.Run(history, new OracleOptions
        {
            Comparisons = Comparisons.Ledger,
            MaxFindings = 50,
            Plant = (_, inner) => new PlantedWorld(inner)
            {
                Report = (_, report) => report with { Alerts = new ValueList<Alert>([.. report.Alerts.Where(a => a.Kind != AlertKind.PrunedHistory)]) },
            },
        });
        output.WriteLine($"PrunedHistory hidden: {planted.Summary()}");
        Assert.Contains(planted.Findings, f => f.Comparison == "ledger"
            && f.Signature.StartsWith("Product: a committed change an older instance pruned of its own stream, not received, and no alert of pruned history names its site", StringComparison.Ordinal));
        Assert.Equal(0, planted.Coverage[Ledger.OlderInstancePrunedReported]);
    }

    /// <summary>
    /// Seed 101,259 (X-2, T-4): a stub whose purge waits in the same instance's buffer is held, not lost. With the buffered entries
    /// hidden the stub has no purge there, a finding.
    /// </summary>
    [Fact]
    public async Task A_stub_whose_purge_waits_in_its_own_buffer_is_held_and_without_the_entry_is_a_finding()
    {
        var history = FixedSeedRuns.Histories.Single(h => h.Name == "s101259-stub-whose-purge-waits-in-the-buffer").History;
        var plain = await Oracle.Run(history, new OracleOptions { Comparisons = Comparisons.Ledger });
        output.WriteLine(plain.Summary());
        Assert.False(plain.Failed, plain.Summary());
        Assert.True(plain.Coverage[Ledger.StubWhosePurgeIsBuffered] > 0, "the stub was not named held with its purge buffered");

        var planted = await Oracle.Run(history, new OracleOptions
        {
            Comparisons = Comparisons.Ledger,
            MaxFindings = 50,
            Plant = (_, inner) => new PlantedWorld(inner)
            {
                Replication = (_, state) => state with { Buffer = new ValueList<BufferEntry>([.. state.Buffer.Where(b => b.Reason != BufferReason.ClockSkew)]) },
            },
        });
        output.WriteLine($"buffered entries hidden: {planted.Summary()}");
        Assert.Contains(planted.Findings, f => f.Comparison == "ledger" && f.Signature.StartsWith("Product: a change held in another form where its purge is not held", StringComparison.Ordinal));
        Assert.Equal(0, planted.Coverage[Ledger.StubWhosePurgeIsBuffered]);
    }

    // ---- What is received is what was committed ---------------------------------------------------

    /// <summary>The peer's cursor passes the change, and its rows are planted away from the start, its cursor left as it is: never stored.</summary>
    [Fact]
    public async Task A_cursor_past_a_change_never_stored_is_found()
    {
        var lie = new Lie { KeepCursor = true };
        await using var world = await World(lie);
        await Settle(world);
        var project = await Project(world);
        var written = await Page(world, A, project, "skipped");
        lie.At = B;
        lie.Hidden.UnionWith(written.Select(c => c.Coordinates));
        await Settle(world);
        var (findings, _) = await Judge(world);
        Objects(findings, "the received cursor passed a committed change the instance never stored");
    }

    /// <summary>A row the peer shows that no instance committed.</summary>
    [Fact]
    public async Task A_change_stored_that_no_instance_committed_is_found()
    {
        var lie = new Lie();
        await using var world = await World(lie);
        await Settle(world);
        var project = await Project(world);
        var written = await Page(world, A, project, "copied");
        await Settle(world);
        var original = (await world.Observe.Log(B)).Changes.Single(c => c.Envelope.Id == written[0].Id).Envelope;
        lie.At = B;
        lie.Extra = new ChangeEnvelope(new ChangeId(Guid.NewGuid()), original.Coordinates with { Sequence = new Sequence(original.Coordinates.Sequence.Value + 1000) }, original.Hlc,
            original.CreatedAt, original.EntityType, original.EntityId, original.PurgeScope, original.Operation, original.Payload, original.Dependencies,
            original.ActorId, original.BlobHashes, original.IsStub, original.RevisionGraph);
        var (findings, _) = await Judge(world);
        Objects(findings, "a change stored that no instance committed");
    }
}
