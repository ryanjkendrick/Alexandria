using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that seeds 1385, 2727 and 3120 of round eighteen showed and decision 80 settles (items M77 and M78), each with a plain case beside it where one
// shows the change is no wider than the ruling. These run on the model alone, whichever implementation the run selects.
public sealed class DecisionEightyModelTests
{
    private static readonly TimeSpan NinetyOneDays = TimeSpan.FromSeconds(7862400);

    // ---- M77: I-7, I-6 (decisions 80 and 146), a restore's check is of the handshake in front of it -------------------------------------------------------

    // I-7: "Nor, at the adoption or in the replay, does what an older instance of the peer has pruned of a stream ..., nor, at a restore, what it has pruned of any stream: the
    // peer's current incarnation may serve it, and shows it itself where it cannot. While only such an instance answers, the restore waits as for a peer out of reach." Seed 1385,
    // made smaller: A is backed up; B writes a page and the sites settle; B is restored beside its running instance (B#2), and A is restored in place from its backup (A#2), stopped
    // before its replay, so its mark needs B#1's page. A#2 learns from B#2's own stream that B#2 is B's current instance. 91 days on, B#1, an old instance, prunes the page; A#2
    // pulls B#1, whose answer shows the page pruned. The restore goes on replaying, and opens once B#2, which holds the page, has answered it and served it.
    // Decision 146 (1) changed what this test expects: under decision 80 the check was of whichever instance answered, and the restore stopped at pruned history.
    [RuleFact("I-7", "I-6", "X-3")]
    public async Task M77_what_an_old_instance_shows_pruned_at_its_handshake_stops_no_restore()
    {
        await using var w = await ModelWorld();
        var (a2, b2, page) = await RestoreAWhoseMarkNeedsAPagePrunedAtAnOldInstanceOfB(w);

        var pulled = await w.Pull(a2, w.B);

        AssertSetup(pulled.Result == ExchangeResult.Completed, "B#1 to answer A#2's pull");
        AssertSetup(!(await w.Registers(a2)).Pages.ContainsKey(page.Id), "A#2 to lack the page still");
        Assert.Equal(RestoreStep.Replaying, (await w.Act(new CompleteRestore(a2))).Step);

        (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed);
        await w.Act(new CompleteRestore(a2)); // takes the mark from B#2.
        (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);
        Assert.True((await w.Registers(a2)).Pages.ContainsKey(page.Id), "B#2 serves the page B#1 pruned.");
    }

    // X-3: an answer from any other instance of the peer "still delivers its changes and records nothing of the peer" (M73, unchanged by decision 80). The sites settle; B writes a page A
    // has not pulled and is restored beside its running instance (B#2), which holds the page. B#1 deregisters A, prunes the page 91 days on, and registers A again. A learns
    // from B#2's own stream that B#2 is B's current instance, then pulls B#1, whose answer shows the page pruned. A is open, so there is no restore to stop.
    // Decision 102 (K-1) keeps one thing such an answer says: the page is at the start of the stream B#1 writes under itself, so A raises the alert of pruned history,
    // which stands while A needs anything B#1 pruned. B#2 holds the page and serves it, but not B#1's deregistration of A, which B#1 wrote after the backup and pruned
    // with the page: A needs that still, nobody serves it, and the alert stands.
    [RuleFact("X-3", "K-1", "I-7")]
    public async Task M77_an_old_instances_answer_that_shows_a_gap_records_only_what_it_has_pruned_of_its_own_stream()
    {
        await using var w = await ModelWorld();
        var project = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "p2", "ops"))).Value;
        await w.Settle();
        var page = await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g74", "before 74"));
        var backup = await w.TakeBackup(w.B);
        var b2 = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.Elapse(NinetyOneDays);
        var pruned = await w.RunJob(w.B, SiteJob.ChangeLogPruning);
        AssertSetup(pruned.ChangesPruned.Contains(page.Changes[0]), "B#1 to prune its page");
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register) { AcknowledgedPrunedChanges = 3 }); // K-4: the page, its revision and the deregistration.
        await LearnTheCurrentInstance(w, w.A, b2);

        var pulled = await w.Pull(w.A, w.B);

        AssertSetup(pulled.Result == ExchangeResult.Completed, "B#1 to answer A's pull");
        Assert.Contains((await w.Report(w.A)).Alerts, a => a.Kind == AlertKind.PrunedHistory && a.IsActive);

        (await w.Pull(w.A, b2.Instance)).AssertExchange(ExchangeResult.Completed);
        Assert.True((await w.Registers(w.A)).Pages.ContainsKey(page.Value.Page.Id), "B#2 serves the page B#1 pruned.");
        var streamB1 = page.Changes[0].Coordinates.Stream;
        var lowest = (await w.Log(w.B)).Changes.Where(c => c.Envelope.Coordinates.Stream == streamB1).Min(c => c.Envelope.Coordinates.Sequence.Value);
        AssertSetup((await w.Replication(w.A)).Cursors[streamB1].Received.Value + 1 < lowest, "A to lack something B#1 pruned that B#2 does not hold");
        Assert.Contains((await w.Report(w.A)).Alerts, a => a.Kind == AlertKind.PrunedHistory && a.IsActive);
    }

    // ---- M78: G-7 (decision 80), an origin deregistered, or never reached, is not waited for -------------------------------------------------------

    // G-7: "An origin the site has deregistered, or has never reached, has not been reached within the timeout, however lately it answered before: no exchange is
    // bringing its vectors, and the site embeds locally at once." Seed 3120: both sites serve a space; A writes a page and publishes a generation of it, and the sites
    // settle; B deregisters A and its reconciler runs. B queues the source at once. The model read the record of A whatever its status, found A reached lately, and waited.
    [RuleFact("G-7", "K-4")]
    public async Task M78_a_site_embeds_at_once_a_source_whose_origin_it_has_deregistered()
    {
        await using var w = await ModelWorld();
        var (space, page) = await PublishedAtAAndHeldAtB(w);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));

        var reconciled = await w.RunJob(w.B, SiteJob.EmbeddingReconciler);

        Assert.Contains(new SourceInSpace(page.Revision, space), reconciled.QueuedForLocalEmbedding);
    }

    // The plain case: with A still registered and reached within the timeout, and the grace period not run, B waits for A's vectors.
    [RuleFact("G-7")]
    public async Task M78_a_site_waits_for_an_origin_it_reached_lately()
    {
        await using var w = await ModelWorld();
        var (space, page) = await PublishedAtAAndHeldAtB(w);

        var reconciled = await w.RunJob(w.B, SiteJob.EmbeddingReconciler);

        Assert.DoesNotContain(new SourceInSpace(page.Revision, space), reconciled.QueuedForLocalEmbedding);
    }

    // The point raised after M69, settled by the same sentence: B deregisters A and registers it again, so it holds no reaching of A; its reconciler queues the source at
    // once. B then pulls from A and reaches it: the wait is re-decided at each pass (G-7), and with the grace period not run B waits again from then.
    [RuleFact("G-7", "K-4")]
    public async Task M78_a_site_embeds_at_once_for_an_origin_it_has_never_reached_and_waits_again_once_it_reaches_it()
    {
        await using var w = await ModelWorld();
        var (space, page) = await PublishedAtAAndHeldAtB(w);
        var key = new SourceInSpace(page.Revision, space);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));

        var neverReached = await w.RunJob(w.B, SiteJob.EmbeddingReconciler);
        AssertSetup((await w.Pull(w.B, w.A)).Result == ExchangeResult.Completed, "A to answer B's pull");
        var reached = await w.RunJob(w.B, SiteJob.EmbeddingReconciler);

        Assert.Contains(key, neverReached.QueuedForLocalEmbedding);
        Assert.DoesNotContain(key, reached.QueuedForLocalEmbedding);
    }

    // ---- M79: I-6, T-3 (decision 80), a seed does not adopt above another site's adoption HLC ------------------------------------------------------

    // I-6: "The adoption HLCs of another site's incarnations are not merged: another site's clock reaches this one only through changes that pass the skew check (T-4)".
    // Seed 3031, made smaller: A is restored beside its running instance with its wall clock an hour ahead (A#2), so A#2's adoption HLC is an hour above the others'
    // clocks. B pulls A#2 and holds its changes for skew; A#1, an old instance, pulls B and learns A#2's incarnation from B's report (I-5), so its site row for A holds
    // A#2's adoption HLC, above A#1's own last HLC. B is seeded from A#1: it adopts just above the exporter's last HLC, not above A#2's adoption HLC. The model took the
    // newest HLC anywhere in the seed's rows, that adoption HLC included.
    [RuleFact("I-6", "T-3", "T-5")]
    public async Task M79_a_seed_does_not_adopt_above_the_adoption_hlc_of_another_sites_incarnation()
    {
        await using var w = await ModelWorld();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true, WallClockOffset = TimeSpan.FromHours(1) });
        var ahead = (await w.Replication(restored.Instance)).Incarnations.Single(i => i.Incarnation == restored.Incarnation).AdoptionHlc!.Value;
        await w.Pull(w.B, restored.Instance);
        await w.Pull(w.A, w.B);
        var exporter = await w.Replication(w.A);
        AssertSetup(exporter.LastHlc < ahead, "A#1's last HLC to be below A#2's adoption HLC");
        AssertSetup(exporter.Incarnations.Any(i => i.Incarnation == restored.Incarnation && i.IsCurrent), "A#1 to have learned A#2's incarnation");
        var seed = await w.ExportSeed(w.A);

        var seeded = await w.SeedFrom(seed, w.B);

        Assert.True((await w.Replication(seeded.Instance)).LastHlc < ahead, "the seeded instance adopts below A#2's adoption HLC");
    }

    // ---- M80: the contract's RowRemoval, decision 58 (decision 80), a purge released from the buffer records what it removes as it happens -----------

    // The contract: "Each removal is recorded as it happens"; decision 58: each purge of a pulled batch is a transaction of its own for what it records. Seed 3148, made
    // smaller: A holds B's page, not its revision; B's clock runs an hour ahead and B expunges the revision and the page. A pulls B: the revision's creation comes as a stub
    // and the two purges and the audit event wait for skew. One acceptance of the skew releases them together: the revision's purge writes the stub row (X-6) and the
    // page's purge removes it with the page (X-5). A records the removal of the page and of the stub row. The model compared the rows held before the transaction with
    // those held after it, and recorded the page alone.
    [RuleFact("X-5", "X-6", "X-4")]
    public async Task M80_a_stub_row_written_and_removed_by_purges_released_together_is_recorded_as_removed()
    {
        await using var w = await ModelWorld();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p13", "docs"))).Value;
        await w.Settle();
        var created = await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g15", "late 15"));
        var page = created.Value;
        await w.Pull(w.A, w.B, new PullSelection.Through(created.Changes[0]));
        AssertSetup((await w.Registers(w.A)).Pages.ContainsKey(page.Page.Id) && !(await w.Registers(w.A)).Revisions.ContainsKey(page.Revision.Id), "A to hold the page and not its revision");
        await w.Skew(w.B, TimeSpan.FromHours(1));
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, new ExpungeTarget.Entities(new ValueList<EntityRef>([page.Revision, page.Page])), "reason 35"));
        await w.Pull(w.A, w.B);
        AssertSetup((await w.Replication(w.A)).Buffer.Count(b => b.Reason == BufferReason.ClockSkew) >= 2, "A to hold the purges for skew");

        (await w.Act(new AcceptSkew(w.A, w.Admin, w.B))).AssertCommitted();

        var removals = await w.Removals(w.A);
        Assert.Contains(removals, r => r.Row == page.Page && r.PurgedEntity == page.Page);
        Assert.Contains(removals, r => r.Row == page.Revision && r.PurgedEntity == page.Page);
    }

    // ---- M81: I-7, I-6 (decision 80), a restore's stop at pruned history needs no peer row -------------------------------------------------------

    // I-7: "The check is made at every handshake and the restore stops at the handshake that shows it"; I-6 takes the mark "whether or not the restore holds a row for
    // it (K-4)". Seed 2843, made smaller: the sites start unregistered (B, seeded from A, holds a row for A; A none for B). A is backed up; B writes a page; A is restored
    // in place from its backup (A#2), stopped before its replay, with no peer row, and its mark needs B's page. B deregisters A, prunes the page 91 days on, and registers
    // A again; A#2 pulls B, whose answer shows the page pruned. The restore stops at pruned history and its completion answers so with no refusal. The model required a
    // peer row for the stop. K-4 (decision 91): a restore that rejoins now registers the peer it was pointed at when that peer first answers, so B is out of reach while
    // A is restored, and A#2 holds no peer row until B answers the pull that shows the page pruned: the check is made on that answer, before anything else of it.
    [RuleFact("I-7", "I-6", "K-4")]
    public async Task M81_a_restore_with_no_peer_row_stops_at_a_handshake_that_shows_what_its_replay_needs_pruned()
    {
        await using var w = await ModelWorld(WorldSpec.TwoSites with { RegisterPeers = false });
        var project = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "p7", "ops"))).Value;
        var backup = await w.TakeBackup(w.A);
        var page = await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g9", "late 9"));
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true });
        AssertSetup(restored.Step == RestoreStep.Adopted, "A#2 to adopt");
        var a2 = restored.Instance;
        await w.Heal(a2, w.B);
        AssertSetup((await w.Replication(a2)).Peers.Count == 0, "A#2 to hold no peer row");
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.Elapse(NinetyOneDays);
        var pruned = await w.RunJob(w.B, SiteJob.ChangeLogPruning);
        AssertSetup(pruned.ChangesPruned.Contains(page.Changes[0]), "B to prune its page");

        // K-4: A has acknowledged nothing: the three changes of B's adoption, the project, the page, its revision and the deregistration.
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register) { AcknowledgedPrunedChanges = 7 });

        AssertSetup((await w.Pull(a2, w.B)).Result == ExchangeResult.Completed, "B to answer A#2's pull");

        var completed = await w.Act(new CompleteRestore(a2));
        Assert.Equal(RestoreStep.PrunedHistory, completed.Step);
        Assert.Null(completed.Refusal);
    }

    // ---- M82: G-3 (decision 80), the alert is read from what the site holds, after pruning too ---------------------------------------------------

    // G-3: the alert "is read from what the site holds and not from the log, so pruning the changes does not end it". Seed 3439, made smaller: B writes a page and A
    // pulls it; B, the origin, publishes a generation of it and A, before it has B's, publishes the same generation with other chunks; A pulls B, so B learns that A
    // holds its changes. 91 days on, B prunes its log, its own publication with it. B then pulls A: A's publication, the loser, arrives and is superseded. Two
    // publications of different text have met at B, and B alerts. The model read the publications the log held, and kept from the log at pruning only what it held then.
    [RuleFact("G-3")]
    public async Task M82_a_losing_publication_that_arrives_after_the_site_pruned_its_own_raises_the_alert()
    {
        await using var w = await ModelWorld();
        var (page, generation) = await PublishedAtBothWithOtherText(w);
        await w.Elapse(NinetyOneDays);
        var pruned = await w.RunJob(w.B, SiteJob.ChangeLogPruning);
        AssertSetup(pruned.ChangesPruned.Any(c => c.Id == generation.B.Changes[0].Id), $"B to prune its own publication: {pruned.ChangesPruned.Count}");

        await w.Pull(w.B, w.A);

        Assert.Contains((await w.Report(w.B)).AssertAlertActive(AlertKind.GenerationOutputDiffers), a => a.Subjects.Contains(page.Revision));
    }

    // The other order of the same class: the arriving publication is the winner. A publishes first and prunes its own publication (B holds A's changes, so A may);
    // then B's, the origin's, arrives at A and replaces the row. Two texts have met at A, and A alerts. The model's log held the winner alone.
    [RuleFact("G-3")]
    public async Task M82_a_winning_publication_that_arrives_after_the_site_pruned_its_own_raises_the_alert()
    {
        await using var w = await ModelWorld();
        var (page, generation) = await PublishedAtBothWithOtherText(w, aPullsB: false);
        await w.Pull(w.B, w.A, new PullSelection.Through(generation.A.Changes[0]));
        await w.Pull(w.B, w.A, new PullSelection.HandshakeOnly()); // A learns from B's request that B holds its publication (K-1).
        await w.Elapse(NinetyOneDays);
        var pruned = await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        AssertSetup(pruned.ChangesPruned.Any(c => c.Id == generation.A.Changes[0].Id), $"A to prune its own publication: {pruned.ChangesPruned.Count}");

        await w.Pull(w.A, w.B);

        AssertSetup((await w.Registers(w.A)).Generations[generation.B.Value.Generation.Id].OutputHash == generation.B.Value.OutputHash, "B's publication to win at A");
        Assert.Contains((await w.Report(w.A)).AssertAlertActive(AlertKind.GenerationOutputDiffers), a => a.Subjects.Contains(page.Revision));
    }

    // ---- M83: G-7 (decision 81), a restore does not erase when the site last reached the origin --------------------------------------------------

    // Decision 81: "A site restored from a backup takes both measures from the backup, as it takes the counter (K-2): the restore neither starts either wait anew nor
    // ends it." Seed 2556: both sites serve a space; A writes a page and publishes a generation of it, and the sites settle; the link goes down; B is backed up and
    // restored in place, stopped before its replay, and adopts with no peer answer. Its reconciler waits for A's vectors: A was reached within the timeout, as the backup
    // records. The model cleared that reading at an adoption with no peer answer, and since M78 read it as never reached.
    [RuleFact("G-7", "K-2")]
    public async Task M83_a_restored_site_keeps_when_it_last_reached_the_origin()
    {
        await using var w = await ModelWorld();
        var (space, page) = await PublishedAtAAndHeldAtB(w);
        var restored = await RestoreBWithTheLinkDown(w);

        var reconciled = await w.RunJob(restored, SiteJob.EmbeddingReconciler);

        Assert.DoesNotContain(new SourceInSpace(page.Revision, space), reconciled.QueuedForLocalEmbedding);
    }

    // The plain case: the wait is not started anew either. Once the timeout has run on the restored site's counter from the reach the backup records, the site embeds
    // locally. This passed before the change too.
    [RuleFact("G-7", "K-2")]
    public async Task M83_a_restored_site_embeds_once_the_timeout_has_run_from_the_reach_the_backup_records()
    {
        await using var w = await ModelWorld();
        var (space, page) = await PublishedAtAAndHeldAtB(w);
        var restored = await RestoreBWithTheLinkDown(w);
        await w.Elapse(TimeSpan.FromHours(1));

        var reconciled = await w.RunJob(restored, SiteJob.EmbeddingReconciler);

        Assert.Contains(new SourceInSpace(page.Revision, space), reconciled.QueuedForLocalEmbedding);
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------------------------------------------

    /// <summary>The link goes down; B is backed up and restored in place, stopped before its replay, adopting with no peer answer.</summary>
    private static async Task<SiteRef> RestoreBWithTheLinkDown(SpecWorld w)
    {
        await w.Cut(w.B, w.A);
        var backup = await w.TakeBackup(w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true });
        AssertSetup(restored.Step == RestoreStep.Adopted && restored.Refusal is null, "B#2 to adopt with no peer answer");
        return restored.Instance;
    }

    /// <summary>
    /// Seed 3439's history, made smaller: A creates a project and a configuration and the sites settle; B writes a page and A pulls it; B, the page's origin, publishes a
    /// generation of it, and A, holding none of B's, publishes the same generation with other chunks; with <paramref name="aPullsB"/>, A then pulls B.
    /// </summary>
    private static async Task<(PageCreated Page, (WriteOutcome<GenerationPublished> A, WriteOutcome<GenerationPublished> B) Generation)> PublishedAtBothWithOtherText(SpecWorld w, bool aPullsB = true)
    {
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.A);
        await w.Settle();
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g35", "shape 35"))).Value;
        await w.Pull(w.A, w.B);
        var atB = await PublishAssertCommitted(w, w.B, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk two"));
        var atA = await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk one", "other two"));
        AssertSetup(atA.Changes.Count == 1 && atB.Changes.Count == 1 && atA.Value.OutputHash != atB.Value.OutputHash, "both sites to publish the generation, with other text");
        if (aPullsB)
        {
            await w.Pull(w.A, w.B);
            await w.Pull(w.A, w.B, new PullSelection.HandshakeOnly()); // B learns from A's request that A holds its publication (K-1).
        }

        return (page, (atA, atB));
    }

    /// <summary>
    /// Seed 3120's history up to the deregistration: A creates a project, a configuration, a space and its profile, takes the space, and the sites settle; B takes the
    /// space; A writes a page and publishes a generation of it, and the sites settle.
    /// </summary>
    private static async Task<(EntityRef Space, PageCreated Page)> PublishedAtAAndHeldAtB(SpecWorld w)
    {
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.A);
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "embedder");
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g14", "derived 14"))).Value;
        await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk three"), 2, 1);
        await w.Settle();
        return (space, page);
    }

    /// <summary>
    /// A is backed up; B writes a page and the sites settle; B is restored beside its running instance (B#2); A is restored in place, stopped before its replay (A#2), and
    /// learns from B#2's own stream that B#2 is current; 91 days on, B#1 prunes the page A#2's mark still needs.
    /// </summary>
    private static async Task<(SiteRef A, SiteRef CurrentB, EntityRef Page)> RestoreAWhoseMarkNeedsAPagePrunedAtAnOldInstanceOfB(SpecWorld w)
    {
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        await w.Settle();
        var backupA = await w.TakeBackup(w.A);
        var page = await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g125", "shape 125"));
        await w.Settle();
        var backupB = await w.TakeBackup(w.B);
        var b2 = await w.Restore(new RestoreBackup(backupB) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        var restored = await w.Restore(new RestoreBackup(backupA) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true });
        AssertSetup(restored.Step != RestoreStep.PrunedHistory && restored.Refusal is null, "A#2 to adopt");
        var a2 = restored.Instance;
        await LearnTheCurrentInstance(w, a2, b2);
        await w.Elapse(NinetyOneDays);
        var pruned = await w.RunJob(w.B, SiteJob.ChangeLogPruning);
        AssertSetup(pruned.ChangesPruned.Contains(page.Changes[0]), "B#1 to prune its page");
        return (a2, b2.Instance, page.Value.Page);
    }

    /// <summary><paramref name="puller"/> pulls the restored instance's own stream alone, and so holds its site row: it knows that instance as its site's current one.</summary>
    private static async Task LearnTheCurrentInstance(SpecWorld w, SiteRef puller, RestoreReport restored)
    {
        var stream = new OriginStream((await w.Replication(restored.Instance)).Site, restored.Incarnation!.Value);
        await w.Pull(puller, restored.Instance, new PullSelection.Batch(stream, 100));
        AssertSetup((await w.Replication(puller)).Incarnations.Any(i => i.Incarnation == restored.Incarnation && i.IsCurrent), $"{puller} to know {restored.Instance} as current");
    }

    private static async Task<SpecWorld> ModelWorld(WorldSpec? spec = null) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(spec ?? WorldSpec.TwoSites, TestContext.Current.CancellationToken));
}
