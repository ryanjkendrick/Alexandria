using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// Retention driven by a randomised history, for what the scripted ones cannot reach: projects,
// pages, documents, revisions and attachments written at both sites, deleted and restored, now and
// then expunged; partitions; the retention job and the pruning of the change log run at either site
// at any moment; the peer deregistered and registered again; wall clocks jumped and put right,
// machines suspended, services restarted after downtime, and long idle periods past the minimum
// age. It is delivered in batches of one to three changes, the streams interleaved in an order drawn
// from the seed, at both sites, and at the end to a seeded and a restored observer.
//
// After every step, at every running instance: the incremental projections equal their full
// recomputation (P-1). Around every pruning, the instance's registers and projections are unchanged
// (N-4, K-1). Around every retention run, if the contract's own view says some registered peer is
// not current (X-3: not enabled, no completed pull within the window, reported heads not covered,
// something buffered that holds a watermark, or another rule version), nothing is purged; and what is
// purged was, just before, a deleted page or document that is neither delete-conflicted nor
// orphaned, or a deleted project without unseen content, or the content of one. After every round,
// healed and settled, the sites agree, so later changes still apply after any pruning. At the end, a
// seeded observer opens, and a restored observer either opens or is refused by the pruned-history
// check, and is never left replaying for good.
public sealed class RetentionHistoryTests
{
    private const int Rounds = 3;
    private const int StepsPerRound = 16;
    private static readonly TimeSpan Window = new ReplicationSettings().FreshnessWindow;

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public async Task A_random_history_with_retention_pruning_deregistration_and_clock_events_keeps_every_site_sound(int seed)
    {
        await using var w = await SpecWorld.Create(WorldSpec.TwoSites with { Seed = (ulong)seed });
        var history = new History(w, new Random(seed));
        await w.Settle();
        await history.Write(w.A, 0);
        await history.Write(w.B, 0);
        await w.Settle();
        var oldBackup = await w.TakeBackup(w.A);

        for (var round = 0; round < Rounds; round++)
        {
            var cut = history.Random.Next(2) == 0;
            if (cut)
            {
                await w.Cut(w.A, history.B);
            }

            var ageAt = history.Random.Next(StepsPerRound);
            for (var step = 0; step < StepsPerRound; step++)
            {
                await w.Elapse(TimeSpan.FromSeconds(1 + history.Random.Next(90)));
                if (step == ageAt)
                {
                    // Once a round the minimum age passes, and both sites prune and run retention.
                    await history.AgeAndRunJobs(cut);
                }
                else
                {
                    await history.RandomStep();
                }

                await history.AssertSound();
            }

            await w.Heal(w.A, history.B);
            await history.PutClocksRight();
            await history.Deliver(w.A, history.B);
            await history.Deliver(history.B, w.A);
            await history.Reseat();
            await w.AssertFreshOk(w.A, history.B);
            await history.AssertSound();
        }

        // A seeded observer: B is rebuilt from a seed of A, once A holds everything of B's; it
        // catches up in an order drawn from the seed and opens.
        await w.Pull(w.A, history.B);
        var seeded = await w.SeedFrom(w.A, history.B, stop: true);
        Assert.Equal(RestoreStep.Adopted, seeded.Step);
        history.B = seeded.Instance;
        await history.Deliver(history.B, w.A);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(history.B))).Step);
        await w.AssertFreshOk(w.A, history.B);

        // A restored observer of a recent backup of B, a few writes behind: it replays in an order
        // drawn from the seed and opens. Then one of A's first backup, which its peer has pruned
        // past: it opens, or the pruned-history check refuses it. Neither is left replaying.
        var recent = await w.TakeBackup(history.B);
        await history.Write(w.A, history.Random.Next(10));
        await history.Write(history.B, history.Random.Next(10));
        await w.Settle();
        var restoredB = await history.RestoredObserver(recent, w.A);
        Assert.Equal(RestoreStep.Open, restoredB.Step);
        history.B = restoredB.Instance;
        await w.AssertFreshOk(w.A, history.B);
        var restoredA = await history.RestoredObserver(oldBackup, history.B);
        if (restoredA.Step == RestoreStep.Open)
        {
            await w.AssertFreshOk(restoredA.Instance, history.B);
        }

        Assert.True(history.Pruned > 0, "Setup: the history pruned some change.");
        Assert.True(history.RetentionRuns > 0, "Setup: the history ran retention.");
    }

    // The randomised histories between them purge by retention: one that never did would check
    // nothing of what a purge may take.
    [Fact]
    public async Task The_random_histories_purge_by_retention()
    {
        var purged = 0;
        foreach (var seed in new[] { 1, 2, 3 })
        {
            await using var w = await SpecWorld.Create(WorldSpec.TwoSites with { Seed = (ulong)seed });
            var history = new History(w, new Random(seed));
            await w.Settle();
            for (var step = 0; step < StepsPerRound; step++)
            {
                await history.Write(step % 2 == 0 ? w.A : w.B, step % 10);
            }

            await history.AgeAndRunJobs();
            purged += history.Purged;
        }

        Assert.True(purged > 0, "Setup: some random history purged by retention.");
    }

    /// <summary>One random history: the world, its chance, the instance that is site B now, and what it counted.</summary>
    private sealed class History(SpecWorld w, Random random)
    {
        private static readonly string[] Keys = ["ops", "dev", "web", "docs"];

        /// <summary>Wall-clock offsets this history gave each site, to be put right before the sites settle.</summary>
        private readonly Dictionary<string, TimeSpan> _jumped = [];

        public Random Random { get; } = random;

        public SiteRef B { get; set; } = w.B;

        public int Pruned { get; private set; }

        public int RetentionRuns { get; private set; }

        public int Purged { get; private set; }

        /// <summary>
        /// The minimum age passes on every clock; then, healed and settled for the while, both sites
        /// prune and run retention, in an order drawn at random; a partition the round began with is
        /// taken up again after.
        /// </summary>
        public async Task AgeAndRunJobs(bool cut = false)
        {
            await w.Elapse(TimeSpan.FromDays(91));
            await w.Heal(w.A, B);
            await PutClocksRight();
            await w.Settle();
            var (first, second) = Random.Next(2) == 0 ? (w.A, B) : (B, w.A);
            await Prune(first);
            await Retention(first);
            await Retention(second);
            await Prune(second);
            if (cut)
            {
                await w.Cut(w.A, B);
            }
        }

        /// <summary>
        /// A restore of <paramref name="backup"/> rejoining <paramref name="peer"/>, stopped before its
        /// replay, which it then makes in an order drawn at random: it opens, or the pruned-history
        /// check refuses it, at its adoption or during the replay (restore step 3), and it is never
        /// left replaying once it has pulled everything its peer can serve it.
        /// </summary>
        public async Task<RestoreReport> RestoredObserver(BackupRef backup, SiteRef peer)
        {
            var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
            Assert.True(restored.Step is RestoreStep.Adopted or RestoreStep.PrunedHistory, $"The restore stood at {restored.Step}.");
            if (restored.Step != RestoreStep.Adopted)
            {
                return restored;
            }

            await Deliver(restored.Instance, peer);
            var completed = await w.Act(new CompleteRestore(restored.Instance));
            if (completed.Step == RestoreStep.Replaying)
            {
                await w.Pull(restored.Instance, peer);
                completed = await w.Act(new CompleteRestore(restored.Instance));
            }

            Assert.True(completed.Step is RestoreStep.Open or RestoreStep.PrunedHistory, $"Restore step 3: the restored observer is left at {completed.Step}.");
            return completed;
        }

        private SiteRef AnySite() => Random.Next(2) == 0 ? w.A : B;

        private T Pick<T>(IReadOnlyList<T> items) => items[Random.Next(items.Count)];

        public async Task RandomStep()
        {
            var site = AnySite();
            var other = site == w.A ? B : w.A;
            switch (Random.Next(20))
            {
                case < 8:
                    await Write(site, Random.Next(10));
                    return;
                case 8:
                case 9:
                    await Retention(site);
                    return;
                case 10:
                case 11:
                    await Prune(site);
                    return;
                case 12:
                    // A long idle period, past the minimum age now and then, both sites running.
                    await w.Elapse(TimeSpan.FromDays(Random.Next(3) == 0 ? 91 : 1 + Random.Next(40)));
                    return;
                case 13:
                    // The wall clock jumps alone, forward or back, to be put right later.
                    var offset = TimeSpan.FromDays(Random.Next(2) == 0 ? 100 : -30);
                    await w.Clock(site, new ClockStep.JumpWallClock(offset));
                    _jumped[site.Name] = _jumped.GetValueOrDefault(site.Name) + offset;
                    return;
                case 14:
                    var suspended = TimeSpan.FromDays(1 + Random.Next(60));
                    await w.Clock(site, new ClockStep.Suspend(suspended));
                    await w.Elapse(other, suspended);
                    return;
                case 15:
                    await w.RestartServiceWhileOtherRuns(site, other, TimeSpan.FromDays(1 + Random.Next(60)));
                    return;
                case 16:
                    await DeregisterAndRegisterAgain();
                    return;
                default:
                    await w.Settle();
                    return;
            }
        }

        /// <summary>One write drawn at random, of what the site holds; a refusal is an outcome like any other.</summary>
        public async Task Write(SiteRef site, int choice)
        {
            var registers = await w.Registers(site);
            var projections = await w.Projections(site);
            var projects = registers.Projects.Values.Select(p => p.Project).ToList();
            var pages = registers.Pages.Values.Select(p => p.Page).ToList();
            var documents = registers.Documents.Values.Select(d => d.Document).ToList();
            var attachments = registers.Attachments.Values.Select(a => a.Attachment).ToList();
            switch (choice)
            {
                case 0 or 1 when projects.Count == 0 || Random.Next(4) == 0:
                    await w.Act(new CreateProject(site, w.Admin, Pick(Keys), "Project"));
                    return;
                case 0 or 1:
                    var project = Pick(projects);
                    if (Random.Next(3) == 0)
                    {
                        await w.Act(new CreateDocument(site, w.Admin, project, "Document", "file.txt", "Bytes"));
                    }
                    else
                    {
                        await w.Act(new CreatePage(site, w.Admin, project, "Page", "Text"));
                    }

                    return;
                case 2 when pages.Count != 0:
                    var page = Pick(pages);
                    if (projections.Content.TryGetValue(page.Id, out var content) && content.CurrentRevision is { } current)
                    {
                        await w.Act(new AddRevision(site, w.Admin, page, current, "Edited") { ThroughEditor = Random.Next(2) == 0 });
                    }

                    return;
                case 3 when pages.Count != 0:
                    await w.Act(new AddAttachment(site, w.Admin, Pick(pages), "notes.txt", "Notes"));
                    return;
                case 4 or 5 or 6:
                    var deletable = pages.Concat(documents).Concat(attachments).Concat(Random.Next(3) == 0 ? projects : []).ToList();
                    if (deletable.Count != 0)
                    {
                        await w.Act(new Delete(site, w.Admin, Pick(deletable)));
                    }

                    return;
                case 7:
                    var restorable = pages.Concat(documents).Concat(projects).ToList();
                    if (restorable.Count != 0)
                    {
                        await w.Act(new Restore(site, w.Admin, Pick(restorable)));
                    }

                    return;
                case 8 when Random.Next(3) == 0:
                    var targets = pages.Concat(registers.Revisions.Values.Where(r => !r.IsStub).Select(r => r.Revision)).ToList();
                    if (targets.Count != 0)
                    {
                        await w.Act(new Expunge(site, w.Admin, ExpungeTarget.Of(Pick(targets)), "Removed"));
                    }

                    return;
                default:
                    if (pages.Count != 0)
                    {
                        await w.Act(new UpdatePage(site, w.Admin, Pick(pages)) { Title = "Renamed" });
                    }

                    return;
            }
        }

        /// <summary>
        /// A retention run at the site, around which X-3 is checked against the contract's view: no
        /// purge while some registered peer is not current there, and only entities X-3 allows.
        /// </summary>
        private async Task Retention(SiteRef site)
        {
            if (Random.Next(2) == 0)
            {
                await w.Settle();
            }

            var replication = await w.Replication(site);
            var before = await w.State(site);
            var report = await w.RunJob(site, SiteJob.Retention);
            RetentionRuns++;
            Purged += report.PurgesIssued.Count;
            if (report.PurgesIssued.Count == 0)
            {
                return;
            }

            foreach (var peer in replication.Peers.Where(p => p.Status != PeerStatus.Deregistered))
            {
                Assert.True(
                    IsCurrent(replication, peer),
                    $"X-3: {site} purged {string.Join(", ", report.PurgesIssued)} while its peer {peer.Peer} was not current: {peer}.");
            }

            var purgedProjects = report.PurgesIssued.Where(e => e.Kind == EntityKind.Project).Select(e => e.Id).ToHashSet();
            foreach (var entity in report.PurgesIssued)
            {
                Assert.True(
                    WasDue(before, entity, purgedProjects),
                    $"X-3: {site} purged {entity}, which was not a deleted page, document or project that retention may purge.");
            }
        }

        /// <summary>A pruning at the site, which changes none of its registers or projections (N-4, K-1).</summary>
        private async Task Prune(SiteRef site)
        {
            if (Random.Next(2) == 0)
            {
                await w.Settle();
            }

            var before = await w.State(site);
            Pruned += (await w.RunJob(site, SiteJob.ChangeLogPruning)).ChangesPruned.Count;
            Assert.Equal(before, await w.State(site));
        }

        /// <summary>
        /// A deregisters B and, later in the same step, registers it again (K-4): B's next pull is
        /// refused and fences it; once registered again its next completed exchange lifts the fence.
        /// Meanwhile A may prune and purge with B's holds released: the registration is then refused with
        /// what that did, and acknowledges it (decisions 91 and 122).
        /// </summary>
        private async Task DeregisterAndRegisterAgain()
        {
            var siteB = (await w.Replication(B)).Site;
            if ((await w.Replication(w.A)).PeerOf(siteB)?.Status is not PeerStatus.Enabled)
            {
                return;
            }

            await w.Act(new ConfigurePeer(w.A, w.Admin, B, PeerAction.Deregister));
            await w.Pull(B, w.A);
            if (Random.Next(2) == 0)
            {
                await Prune(w.A);
            }

            var again = await w.Act(new ConfigurePeer(w.A, w.Admin, B, PeerAction.Register));
            Assert.True(again.Refusal is null or { Kind: RefusalKind.Unacknowledged }, $"The registration was refused as {again.Refusal}.");
            if (again.Refusal is { } asked)
            {
                await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, B, PeerAction.Register)
                {
                    AcknowledgedPurges = asked.PurgedEntities,
                    AcknowledgedPrunedChanges = asked.PrunedChanges,
                });
            }

            await w.Pull(B, w.A);
        }

        /// <summary>Wall clocks set back where this history jumped them, so that the sites can settle.</summary>
        public async Task PutClocksRight()
        {
            foreach (var (name, offset) in _jumped.Where(j => j.Value != TimeSpan.Zero).ToList())
            {
                await w.Clock(name == w.A.Name ? w.A : B, new ClockStep.JumpWallClock(-offset));
                _jumped[name] = TimeSpan.Zero;
            }
        }

        /// <summary>
        /// Where B can no longer catch up with A, A having pruned what B lacks while B was deregistered
        /// (K-4: it returns only by a seed), B is seeded again from A, once A holds everything of B's.
        /// </summary>
        public async Task Reseat()
        {
            if ((await w.Report(B)).ActiveAlerts(AlertKind.PrunedHistory).Count == 0)
            {
                return;
            }

            await w.Pull(w.A, B);
            var seeded = await w.SeedFrom(w.A, B);
            if (seeded.Step != RestoreStep.Open)
            {
                await w.CompleteAssertOpen(seeded.Instance, w.A);
            }

            B = seeded.Instance;
            await w.Settle();
        }

        /// <summary>
        /// Pulls everything into <paramref name="puller"/> from <paramref name="responder"/>, in batches
        /// of one to three changes, the streams interleaved in an order drawn from the history's chance.
        /// </summary>
        public async Task Deliver(SiteRef puller, SiteRef responder)
        {
            var size = 1 + Random.Next(3);
            await w.Pull(puller, responder, new PullSelection.RandomOrder((ulong)Random.Next()), pull => pull with { BatchSize = size });
            await AssertSound();
            await w.Handshake(puller, responder);
        }

        /// <summary>What holds at every running instance after every step: P-1.</summary>
        public async Task AssertSound()
        {
            foreach (var instance in await w.RunningInstances())
            {
                await w.AssertProjectionsMatchRecomputation(instance);
            }
        }

        /// <summary>X-3's "current", from the contract's view of the site and its peer (the wall clock only; the product also reads running time).</summary>
        private static bool IsCurrent(ReplicationState site, PeerView peer)
        {
            if (peer.Status != PeerStatus.Enabled || site.Mode is SiteMode.OpenIsolated or SiteMode.Maintenance or SiteMode.Stopped
                || peer.LastSuccessAt is not { } at || site.Clocks.WallClock - at < TimeSpan.Zero || site.Clocks.WallClock - at > Window
                || site.Buffer.Any(b => b.Reason != BufferReason.AwaitingGeneration)
                || peer.ReportedRules?.Current != site.Rules.Current)
            {
                return false;
            }

            var own = new OriginStream(site.Site, site.CurrentIncarnation);
            return peer.ReportedHeads.All(h => h.Key == own || (site.Cursors.TryGetValue(h.Key, out var cursor) && cursor.Applied >= h.Value));
        }

        /// <summary>
        /// Whether X-3 allowed retention to purge <paramref name="entity"/> by what the site held just
        /// before: a deleted page or document, not delete-conflicted, whose project is not purged; a
        /// deleted project without unseen content; or a page or document of a project purged in the
        /// same run.
        /// </summary>
        private static bool WasDue(ReplicatedState before, EntityRef entity, IReadOnlySet<EntityId> purgedProjects)
        {
            var registers = before.Registers;
            var projections = before.Projections;
            if (entity.Kind == EntityKind.Project)
            {
                return projections.Projects.TryGetValue(entity.Id, out var project) && project is { IsDeleted: true, HasUnseenContent: false };
            }

            var projectOf = entity.Kind == EntityKind.Page
                ? registers.Pages.TryGetValue(entity.Id, out var page) ? page.ProjectId.Value.Id : (EntityId?)null
                : registers.Documents.TryGetValue(entity.Id, out var document) ? document.ProjectId.Value.Id : null;
            if (projectOf is not { } projectId || registers.PurgeSet.ContainsKey(projectId))
            {
                return false;
            }

            return purgedProjects.Contains(projectId)
                || (projections.Content.TryGetValue(entity.Id, out var content) && content is { IsDeleted: true, IsDeleteConflicted: false });
        }
    }
}
