using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the twelfth round of the fuzzer of P0-17 showed wrong, one test for each, through the contract only. The histories are the fuzzer's own (reduced), step for
// step where the contract can express them, or the shapes it built; the seed and the set (n round nine's generator, c this round's) are named at each test.
public sealed class FuzzRoundTwelveModelTests
{
    private static readonly TimeSpan NinetyOneDays = TimeSpan.FromSeconds(7862400);

    // ---- n2 and its group: G-8 ------------------------------------------------------------------------

    // Seed n2: A publishes a generation of its page; each site adds a revision; 91 days on both collect the generation's chunks; A derives it again with other text and the sites
    // settle, B unable to supply the chunks, so the alert stands at A. A then publishes a newer generation of the same revision. The alert concerns only the lexically active
    // generation of its source, and a newer generation, the remedy, ends it, as it ends the alert of G-3 (decision 59).
    [RuleFact("G-8", "G-3", "P-8")]
    public async Task Fn2_a_newer_generation_ends_the_alert_of_unsupplied_chunks()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings))).Value;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g24", "shape 24"))).Value;
        await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk ex"));
        await w.Settle();
        await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page.Page, page.Revision, "at the origin 30"));
        await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page.Page, page.Revision, "at the other 31"));
        await w.Elapse(NinetyOneDays);
        await w.RunJob(w.A, SiteJob.ChunkCollection);
        await w.RunJob(w.B, SiteJob.ChunkCollection);
        var again = (await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk zed"))).Value;
        AssertSetup(!again.ChunksStored, "A's derivation of other text to store nothing");
        await w.Settle();
        AssertSetup((await w.Report(w.A)).Alerts.Any(a => a.Kind == AlertKind.NoChunksWithRecordedHash && a.IsActive), "the alert to stand at A");

        var newer = (await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk three"), 2, 1)).Value;

        AssertSetup(newer.ChunksStored, "A's newer generation to be published");
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.NoChunksWithRecordedHash);
    }

    // ---- c146 and the shape "nopeer": K-4, I-6, I-7 -----------------------------------------------------

    // The fuzzer's shape "nopeer", built for seed c146, in the unregistered world: A, which holds no peer row, writes, is backed up, and is restored with the link to B down, so its
    // mark is pending. The link comes up and A#2 pulls from B. A site that holds no peer row asks the peer its restore was pointed at (decision 58); when that peer answers, the
    // restore takes its mark from the answer and goes on as any restore does (decision 59): the next completion opens it.
    [RuleFact("K-4", "I-6", "I-7")]
    public async Task Fc146_a_restore_that_holds_no_peer_row_takes_its_mark_when_the_peer_it_was_pointed_at_answers()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("A", spec => spec with { RegisterPeers = false });
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"));
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = true });
        AssertSetup(restored.Step == RestoreStep.Replaying && (await w.Replication(restored.Instance)).HighWaterMark.Count == 0, "the mark to be pending with the link down");
        await w.Heal(restored.Instance, w.B);
        await w.Act(new CompleteRestore(restored.Instance));

        (await w.Pull(restored.Instance, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(restored.Instance, w.B)).AssertExchange(ExchangeResult.Completed); // I-10 (decision 98): one exchange more once B's row has arrived.
        var completed = await w.Act(new CompleteRestore(restored.Instance));

        Assert.Equal(RestoreStep.Open, completed.Step);
        Assert.NotEmpty((await w.Replication(restored.Instance)).HighWaterMark);
    }

    // ---- The shapes "crash1" to "crash6": X-4 ----------------------------------------------------------

    // The fuzzer's shapes "crash2" and "crash3": A adds a revision to a page B holds, expunges it and creates another page; B pulls everything and its instance stops after
    // applying two or three changes of the batch (the revision, its purge, the expunge's audit event, the page). Each purge is a transaction of its own (X-4): what the batch
    // applied before the purge is committed before it, and the purge alone after it, so a crash rolls back only to the last purge's boundary (decision 59). Stopped after the
    // purge was applied but before it committed, B keeps the revision; stopped after the audit event, it keeps the purge too, and not the page.
    [RuleTheory("X-4", "D-7")]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Fshape_crash_a_crash_inside_a_pulled_batch_rolls_back_only_to_the_last_purges_boundary(int stopAfter)
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("A");
        await w.Elapse(TimeSpan.FromSeconds(1));
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        await w.Settle();
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g12", "shape 12"))).Value;
        await w.Settle();
        var second = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page.Page, page.Revision, "second 20"));
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(second.Value), "reason 21"));
        var after = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g22", "after 22"))).Value;

        (await w.Pull(w.B, w.A, new PullSelection.Everything(), p => p with { StopAfterApplying = stopAfter })).AssertExchange(ExchangeResult.PullerStopped);
        await w.StartInstance(w.B);

        Assert.NotNull(await w.StoredChange(w.B, second.Changes[0]));
        var rows = await w.Registers(w.B);
        Assert.Equal(stopAfter >= 3, rows.PurgeSet.ContainsKey(second.Value.Id));
        Assert.False(rows.Pages.ContainsKey(after.Page.Id));
    }

    // ---- n61: D-5, T-4 -----------------------------------------------------------------------------------

    // Seed n61, made smaller: B is the lower site and is restored beside, so B#1 is an old instance. A and B#2 run an hour ahead. B#1 receives a project A writes, held for
    // skew; then B#2's page and attachment, held too; then A's expunge of the attachment, held behind A's project. When the hour has passed, B#1 judges its buffer again in
    // the order a pull takes changes, ascending site, incarnation and sequence (decision 59), not in the order the streams first came: B#2's creation is applied first and A's
    // purge then removes it, and the removal is recorded.
    [RuleFact("D-5", "T-4", "X-4")]
    public async Task Fn61_a_buffer_is_judged_again_in_ascending_order_of_site_incarnation_and_sequence()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("B");
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        await w.Settle();
        var b1 = w.B;
        var backup = await w.TakeBackup(w.B);
        var b2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = false, OpenDegradedIfUnreachable = true })).Instance;
        await w.Pull(b1, w.A);
        await w.Skew(w.A, TimeSpan.FromHours(1));
        await w.Skew(b2, TimeSpan.FromHours(1));
        var early = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p92", "OPS"))).Changes[0];
        (await w.PullThrough(b1, w.A, early)).Got(early).AssertBuffered(BufferReason.ClockSkew);
        var page = (await w.ActAssertCommitted(new CreatePage(b2, w.Admin, project, "Page g66", "purged 66"))).Value;
        var attachment = await w.ActAssertCommitted(new AddAttachment(b2, w.Admin, page.Page, "t67.bin", "file"));
        await w.Pull(w.A, b2);
        (await w.PullThrough(b1, w.A, attachment.Changes[0])).Got(attachment.Changes[0]).AssertBuffered(BufferReason.ClockSkew);
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(attachment.Value), "reason 70"));
        var purge = (await w.Log(w.A)).Changes.Single(c => c.Envelope.Operation == OperationKind.Purge && c.Envelope.EntityId == attachment.Value.Id).Ref;
        (await w.PullThrough(b1, w.A, purge)).Got(purge).AssertBuffered(BufferReason.ClockSkew);

        await w.Elapse(TimeSpan.FromHours(2));
        await w.Handshake(b1, w.A);

        (await w.Disposition(b1, attachment.Changes[0])).AssertDisposition(ChangeDisposition.Applied, "B#2's creation of the attachment, at B#1");
        Assert.Contains(await w.Removals(b1), r => r.Row == attachment.Value && r.Cause == RemovalKind.Purge && r.PurgedEntity == attachment.Value);
    }

    // ---- n101: I-6, I-7, K-1 -----------------------------------------------------------------------------

    // Seed n101: A is backed up; A writes and the sites settle; B writes; A is restored, stopped, so its mark asks for B's stream as B then reported it; A#2's first pull
    // crashes; A#2 exports a seed and B is rebuilt from it, so B's current instance holds less of B's old stream than the mark asks for. A mark is what the peer's current
    // incarnation reports, and it falls with that report: the changes above it existed only at the peer's lost instance and no exchange can bring them. The restore completes
    // (decision 59).
    [RuleFact("I-6", "I-7", "K-1")]
    public async Task Fn101_a_mark_falls_with_the_report_of_the_peers_current_incarnation()
    {
        await using var w = await SpecWorld.TwoSites();
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"));
        await w.Settle();
        var project = (await w.Registers(w.B)).Projects.Values.Single().Project;
        await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g7", "at B"));
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;
        await w.Pull(a2, w.B, new PullSelection.Everything(), p => p with { StopAfterApplying = 1 });
        await w.StartInstance(a2);
        var b2 = (await w.SeedFrom(a2, w.B)).Instance;

        (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed); // I-10 (decision 98): one exchange more once B#2's row has arrived.
        var completed = await w.Act(new CompleteRestore(a2));

        Assert.Equal(RestoreStep.Open, completed.Step);
    }

    // ---- e10, e77: I-7 -----------------------------------------------------------------------------------

    // Seed e10: B disables A, so it pulls nothing from A in a settle; B is backed up and writes a page; it is restored beside, rejoining, stopped, before A has pulled the
    // page, so B#2's mark asks for B's old stream only as far as the backup holds it. A then pulls the page, 91 days pass and A prunes B's old stream. A restore stops at
    // pruned history only where the peer has pruned what its replay still needs (I-7): the page is above B#2's mark, so its pull does not stop it, and it completes. Seeds
    // e77 and e85 are the same path, at a retired instance whose mark is reached.
    [RuleFact("I-7")]
    public async Task Fe10_pruning_above_a_restores_mark_does_not_stop_its_replay()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("B");
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Disable));
        await w.Pull(w.B, w.A);
        var backup = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g30", "before 30"));
        var b2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true })).Instance;
        await w.Settle();
        await w.Elapse(NinetyOneDays);
        AssertSetup((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned.Count > 0, "A to prune");

        await w.Pull(b2, w.A);

        Assert.NotEqual(RestoreStep.PrunedHistory, (await w.Replication(b2)).RestoreStep);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(b2))).Step);
    }

    // ---- n107, c60, c100: D-5 ------------------------------------------------------------------------------

    // Seed n107: B, the origin of a page, and A each publish its generation in the same millisecond while the link is down, with other texts, and each embeds its own. A is
    // restored beside from a backup older than the page, and its replay takes A's old stream first: A's publication and set wait for the page. B's stream then brings the
    // page, B's publication and B's set in one batch. A waiting change is judged again at the end of the transaction that brings what it waits for, after every change of the
    // batch (decision 59): B's publication is applied first, then A's is superseded and its set, of the losing text, is discarded at step 7 of D-4. No vector is stored for
    // A's set, and none is removed.
    [RuleFact("D-5", "G-3", "D-4")]
    public async Task Fn107_a_waiting_publication_is_judged_after_the_rest_of_the_batch_that_releases_it()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("A");
        await w.Elapse(TimeSpan.FromSeconds(1));
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        await w.Settle();
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.A);
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "embedder");
        await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectModelPolicyEntry(project, profile, true)));
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var backup = await w.TakeBackup(w.A);
        await w.Elapse(TimeSpan.FromSeconds(60));
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g70", "shape 70"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        var atB = (await PublishAssertCommitted(w, w.B, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk two"))).Value;
        var atA = await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk one", "other two"));
        var setAtA = (await EmbedAssertCommitted(w, w.A, page.Revision, page.Page, atA.Value.Generation, space)).Changes[0];
        await EmbedAssertCommitted(w, w.B, page.Revision, page.Page, atB.Generation, space, 3);
        await w.Heal(w.A, w.B);
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true })).Instance;

        var pulled = await w.Pull(a2, w.B);

        AssertSetup(pulled.Delivered.Any(d => d.Change.Id == atA.Changes[0].Id && d.Buffered == BufferReason.MissingDependencies), "A's publication to wait at A#2 for the page");
        (await w.Disposition(a2, atA.Changes[0])).AssertDisposition(ChangeDisposition.Superseded, "A's publication at A#2");
        (await w.Disposition(a2, setAtA)).AssertDisposition(ChangeDisposition.Discarded(7), "A's set at A#2");
        Assert.All((await w.Derived(a2)).Embeddings.Values.Where(e => e.Space == space), v => Assert.Equal(siteB, v.OriginSiteId));
        Assert.DoesNotContain(await w.Removals(a2), r => r.Cause == RemovalKind.DerivedRows);
    }

    // Seeds c60 and c100, made smaller: B is the lower site and A the origin of a page; while the link is down each publishes the page's generation with other texts. A is
    // restored from a backup older than the page; its replay takes B's stream first, where B's publication waits for the page, then A's old stream, which brings the page and
    // A's publication. Judged at the end of that batch (decision 59), the origin's publication is applied and the lower site's, released from the buffer, is superseded.
    [RuleFact("D-5", "G-3", "N-3")]
    public async Task Fc60_the_lower_sites_waiting_publication_is_superseded_by_the_origins_in_the_batch_that_releases_it()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("B");
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.A);
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g94", "derived 94"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        var atA = await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk two"));
        var atB = await PublishAssertCommitted(w, w.B, page.Revision, page.Page, configuration, Chunks("chunk one", "other two"));
        await w.Heal(w.A, w.B);
        await w.Settle();
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;

        var pulled = await w.Pull(a2, w.B);

        AssertSetup(pulled.Delivered.Any(d => d.Change.Id == atB.Changes[0].Id && d.Buffered == BufferReason.MissingDependencies), "B's publication to wait at A#2 for the page");
        (await w.Disposition(a2, atA.Changes[0])).AssertDisposition(ChangeDisposition.Applied, "A's publication at A#2");
        (await w.Disposition(a2, atB.Changes[0])).AssertDisposition(ChangeDisposition.Superseded, "B's publication at A#2");
    }

    // ---- n150, c43: K-2 ------------------------------------------------------------------------------------

    // Seed n150: B deregisters A; 23 days pass and the sites settle, so B refuses A's pull as deregistered; B is backed up and restored beside. A responder that refuses a
    // request records nothing and stores nothing (decision 59): the backup holds the counter as B last stored it, at the deregistration, and the restored instance starts there.
    [RuleFact("K-2", "K-4")]
    public async Task Fn150_a_responder_that_refuses_as_deregistered_stores_no_running_time()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("A");
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.Elapse(TimeSpan.FromSeconds(1987200));
        var settled = await w.Settle();
        AssertSetup(settled.Any(r => r.Puller == w.A && r.Result == ExchangeResult.RefusedDeregistered), "B to refuse A's pull as deregistered");
        var backup = await w.TakeBackup(w.B);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = false, OpenDegradedIfUnreachable = true });

        Assert.True((await w.Replication(restored.Instance)).Clocks.RunningTime.Elapsed < TimeSpan.FromDays(1), "the refusal B gave as responder stored no running time");
    }

    // Seed c43 (the unregistered world): 31 days pass and the sites settle, so A refuses B's pull as not registered; A is backed up and restored. A responder that refuses
    // records nothing and stores nothing (decision 59), and A pulls from nobody, so the restored instance starts from the counter A stored before the 31 days.
    [RuleFact("K-2", "K-4")]
    public async Task Fc43_a_responder_that_refuses_as_not_registered_stores_no_running_time()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        await w.Elapse(TimeSpan.FromSeconds(2678400));
        var settled = await w.Settle();
        AssertSetup(settled.Any(r => r.Puller == w.B && r.Result == ExchangeResult.NotRegistered), "A to refuse B's pull as not registered");
        var backup = await w.TakeBackup(w.A);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true });

        Assert.True((await w.Replication(restored.Instance)).Clocks.RunningTime.Elapsed < TimeSpan.FromDays(1), "the refusal A gave as responder stored no running time");
    }

    // ---- c23: G-3, D-7 -------------------------------------------------------------------------------------

    // Seed c23: A publishes a generation of its page and B a newer one; 91 days on A collects the older generation's chunks; a forged copy of A's publication, with other
    // coordinates, reaches A and is recorded as superseded. Only a publication that is applied stores the chunks it carries (G-3, D-7, decision 59): A holds no chunks of the
    // older generation again, and the next collection, 91 days on, collects nothing.
    [RuleFact("G-3", "D-7", "G-6")]
    public async Task Fc23_a_superseded_publication_stores_no_chunks()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings))).Value;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g32", "shape 32"))).Value;
        await w.Settle();
        var older = await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk two"));
        await PublishAssertCommitted(w, w.B, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk three"), 2, 1);
        await w.Settle();
        await w.Elapse(NinetyOneDays);
        AssertSetup((await w.RunJob(w.A, SiteJob.ChunkCollection)).GenerationsCollected.Contains(older.Value.Generation), "A to collect the older generation");
        var forged = await w.DeliverForged(w.A, older.Changes[0], new Forgery.OtherCoordinates());
        forged.Got(forged.Delivered[0].Change).AssertDisposition(ChangeDisposition.Superseded, "the forged copy of A's publication");

        await AssertChunksNotHeld(w, w.A, older.Value.Generation, "a superseded publication stores nothing");
        await w.Elapse(NinetyOneDays);
        Assert.Empty((await w.RunJob(w.A, SiteJob.ChunkCollection)).GenerationsCollected);
    }

    // ---- The shape "nopeer" at its completion: K-4 ---------------------------------------------------------

    // The fuzzer's shape "nopeer", step 7: A, which holds no peer row, is restored with the link down, so its mark is pending; the link comes up and the restore is completed
    // with no exchange in between. Its completion asks the peer the restore was pointed at, over the link the restore was given, and takes its mark from that answer
    // (decisions 58 and 59): the mark is shown, and the restore replays until a pull reaches it.
    [RuleFact("K-4", "I-6", "I-7")]
    public async Task Fc146_a_restores_completion_asks_the_peer_it_was_pointed_at_for_its_mark()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("A", spec => spec with { RegisterPeers = false });
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"));
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = true });
        AssertSetup((await w.Replication(restored.Instance)).HighWaterMark.Count == 0, "the mark to be pending with the link down");
        await w.Heal(restored.Instance, w.B);

        var completed = await w.Act(new CompleteRestore(restored.Instance));

        Assert.Equal(RestoreStep.Replaying, completed.Step);
        Assert.NotEmpty((await w.Replication(restored.Instance)).HighWaterMark);
    }

    // ---- The shape "fence": K-4, K-1 -------------------------------------------------------------------

    // The fuzzer's shape "fence": A deregisters B and B's pull is refused, so B fences itself; A registers B again and is restored beside, rejoining, so A#2 is A's current instance;
    // B's pull from the old instance completes. The fence lifts only when an exchange with the peer as it now is completes: the old instance's answer is not one, and B stays
    // read-only until it has pulled from A#2 (decision 59).
    [RuleFact("K-4", "K-1")]
    public async Task Fshape_fence_an_old_instances_answer_does_not_lift_the_fence_of_a_refusal_as_deregistered()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("A");
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"));
        await w.Settle();
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedDeregistered);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        var backup = await w.TakeBackup(w.A);
        var a1 = w.A;
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = false, OpenDegradedIfUnreachable = true })).Instance;

        (await w.Pull(w.B, a1)).AssertExchange(ExchangeResult.Completed);

        var refused = await w.Act(new CreateProject(w.B, w.Admin, "p10", "web"));
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, refused.Refusal?.ReadOnlyReason);
        (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.Completed);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "p12", "docs"));
    }
}
