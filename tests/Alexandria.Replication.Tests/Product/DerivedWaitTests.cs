using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.Forging;

namespace Alexandria.Replication.Tests.Product;

// A set buffered under step 9 of D-4 waits for derived data, which converges by selection: it stays
// buffered and is judged again as any waiting set is, and it does not hold its stream's applied
// watermark (D-4, D-5; decision 44). So a restore whose replay meets one opens, and a wait gone
// stale after a local write holds nothing until the next handshake discards it. The watermark of a
// stream is recomputed in the transaction in which a change of it enters the buffer, leaves it or
// changes its reason there; it falls only where an older build judges a waiting set again as
// unknown, and then at once (D-5).
public sealed class DerivedWaitTests
{
    private static readonly TimeSpan PastMinimumAge = TimeSpan.FromDays(91);

    // Decision 44 (D-4, D-5): a rejoining restore whose replay meets a set waiting for chunks no
    // instance holds opens without the peer's help, and its own derivation then applies the set.
    [Fact]
    public async Task A_restore_meeting_a_set_that_waits_for_chunks_no_instance_holds_opens_and_its_own_derivation_then_applies_the_set()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await CollectedAtBothSites(w);
        var backup = await w.TakeBackup(w.A);
        await w.Heal(w.A, w.B);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        var a2 = restored.Instance;
        Assert.True(
            restored.Step == RestoreStep.Open,
            $"D-5: the restore opens though B's set e waits at {a2} under step 9, which holds no watermark; it reported {restored.Step}.");
        await AssertWaitingWithoutHoldingTheWatermark(w, a2, h.Set);
        await AssertChunksNotHeld(w, w.B, h.Generation.Generation, "Setup: the peer supplies nothing.");

        var derived = await w.ActAssertCommitted(new PublishGeneration(a2, w.Jobs, h.D.Revision, h.D.Page, 1, 1, h.D.Configuration, Chunks("X")));
        Assert.True(derived.Value.ChunksStored, "G-8: the derivation of the recorded text stores the chunks at the restored instance.");
        Assert.Equal(ChangeDisposition.Applied, await w.Disposition(a2, h.Set));
        Assert.DoesNotContain((await w.Replication(a2)).Buffer, b => b.Change == h.Set);
        Assert.Single(await VectorsOf(w, a2, h.D.Space, h.Generation.OutputHash));
    }

    // Decision 44 (D-4, G-8): the same restore, the peer re-deriving the recorded text: the restored
    // instance obtains the chunk set at its next pull and the set is applied.
    [Fact]
    public async Task A_restore_meeting_such_a_set_applies_it_once_the_peer_re_derives_the_recorded_text()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await CollectedAtBothSites(w);
        var backup = await w.TakeBackup(w.A);
        await w.Heal(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        var a2 = restored.Instance;
        Assert.Equal(RestoreStep.Open, restored.Step);

        var atB = await w.ActAssertCommitted(new PublishGeneration(w.B, w.Jobs, h.D.Revision, h.D.Page, 1, 1, h.D.Configuration, Chunks("X")));
        AssertSetup(atB.Value.ChunksStored, "B to store the recorded text's chunks");
        var pull = await w.Pull(a2, w.B);
        Assert.Contains(h.Generation.Generation, pull.ChunkSetsObtained);
        Assert.Equal(ChangeDisposition.Applied, await w.Disposition(a2, h.Set));
        await w.AssertFreshOk(a2, w.B);
    }

    // Decision 44 (D-4, D-5): a set waiting at A goes stale when a local write supersedes its source,
    // which raises no generation event; it holds no watermark meanwhile, and the next handshake
    // discards it at step 4.
    [Fact]
    public async Task A_wait_gone_stale_after_a_local_write_holds_no_watermark_and_is_discarded_at_the_next_handshake()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await CollectedAtBothSites(w);
        await w.Heal(w.A, w.B);
        (await w.PullThrough(w.A, w.B, h.Set)).Got(h.Set).AssertBuffered(BufferReason.AwaitingGeneration, "B's set of g at A, which lacks g's chunks");
        await AssertWaitingWithoutHoldingTheWatermark(w, w.A, h.Set);

        await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, h.D.Page, h.D.Revision, "supersedes r1 at A"));
        await AssertWaitingWithoutHoldingTheWatermark(w, w.A, h.Set);

        await w.Handshake(w.A, w.B);
        Assert.Equal(ChangeDisposition.Discarded(4), await w.Disposition(w.A, h.Set));
        Assert.DoesNotContain((await w.Replication(w.A)).Buffer, b => b.Change == h.Set);
    }

    // D-5 (pins the recomputation of the watermark): a set buffered as unknown by an older build, judged again after the upgrade
    // and found waiting under step 9, stops holding the watermark in the handshake that judges it.
    [Fact]
    public async Task A_set_judged_again_from_unknown_into_step_9_passes_the_watermark_in_the_judging_handshake()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await CollectedAtBothSites(w);
        await w.SetBuild(w.A, Builds.Unknown(EntityKind.EmbeddingSet, OperationKind.PublishEmbeddings));
        await w.Heal(w.A, w.B);
        await w.Settle();
        (await w.Replication(w.A)).AssertBufferHolds(h.Set, BufferReason.UnknownOperation);
        AssertSetup(await AppliedOf(w, w.A, h.Set) < h.Set.Coordinates.Sequence, "the set buffered as unknown to hold the watermark");

        await w.SetBuild(w.A, SiteBuild.Current);
        await w.Handshake(w.A, w.B);
        await AssertWaitingWithoutHoldingTheWatermark(w, w.A, h.Set);
    }

    // D-5 (pins the recomputation of the watermark): the same where the set's stream is a retired incarnation that never moves
    // again: B is restored while A runs the older build. The judging handshake passes the watermark
    // of B#1's stream, and A acknowledges past the set to B#2.
    [Fact]
    public async Task A_set_judged_again_into_step_9_on_a_retired_stream_passes_its_watermark_and_the_acknowledgement()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await CollectedAtBothSites(w);
        await w.SetBuild(w.A, Builds.Unknown(EntityKind.EmbeddingSet, OperationKind.PublishEmbeddings));
        await w.Heal(w.A, w.B);
        await w.Settle();
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true });
        var b2 = restored.Instance;
        AssertSetup(restored.Step == RestoreStep.Open, $"B#2 to open ({restored.Step})");
        await w.Settle();
        AssertSetup(await AppliedOf(w, w.A, h.Set) < h.Set.Coordinates.Sequence, "the set buffered as unknown to hold B#1's watermark");

        await w.SetBuild(w.A, SiteBuild.Current);
        await w.Handshake(w.A, b2);
        await AssertWaitingWithoutHoldingTheWatermark(w, w.A, h.Set);
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var acknowledged = (await w.Replication(b2)).Peers.Single(p => p.Peer == siteA).AcknowledgedWatermarks;
        Assert.True(
            acknowledged.TryGetValue(h.Set.Coordinates.Stream, out var ack) && ack >= h.Set.Coordinates.Sequence,
            $"D-5: A acknowledges B#1's stream past the set at {h.Set.Coordinates.Sequence}; it acknowledged {ack}.");
    }

    // D-5 (pins the recomputation of the watermark): the one fall. A set waits under step 9, past the watermark; an older build
    // judges it again as unknown, and the watermark falls below it in that very handshake, then holds
    // there as B's stream moves on.
    [Fact]
    public async Task A_waiting_set_judged_again_as_unknown_by_an_older_build_brings_the_watermark_below_it_in_that_handshake()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await CollectedAtBothSites(w);
        await w.Heal(w.A, w.B);
        await w.Settle();
        await AssertWaitingWithoutHoldingTheWatermark(w, w.A, h.Set);

        await w.SetBuild(w.A, Builds.Unknown(EntityKind.EmbeddingSet, OperationKind.PublishEmbeddings));
        await w.Handshake(w.A, w.B);
        (await w.Replication(w.A)).AssertBufferHolds(h.Set, BufferReason.UnknownOperation);
        Assert.Equal(new Sequence(h.Set.Coordinates.Sequence.Value - 1), await AppliedOf(w, w.A, h.Set));

        await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, h.D.Page, h.D.Revision, "B moves its stream"));
        await w.Settle();
        Assert.Equal(new Sequence(h.Set.Coordinates.Sequence.Value - 1), await AppliedOf(w, w.A, h.Set));
    }

    // D-5 and T-6 (pins the recomputation in the override): a set deferred for skew and passed by the override into a step-9 wait
    // stops holding the watermark in the override's transaction. A lacks g's chunks, collected; B
    // keeps them and embeds g with its clock an hour ahead.
    [Fact]
    public async Task A_set_passed_by_the_skew_override_into_step_9_passes_the_watermark_in_the_overrides_transaction()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        var r2 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "at A"))).Value;
        var r3 = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, d.Page, d.Revision, "at B"))).Value;
        await w.Elapse(PastMinimumAge);
        await w.RunJob(w.A, SiteJob.ChunkCollection);
        await AssertChunksNotHeld(w, w.A, g.Generation, "Setup: A collects g's chunks; B keeps them.");
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(r2), "removed at A"));
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(r3), "removed at B"));
        await w.Skew(w.B, TimeSpan.FromHours(1));
        var set = (await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, g.Generation, d.Space)).Last();
        await w.Heal(w.A, w.B);
        await w.Pull(w.A, w.B);
        (await w.Replication(w.A)).AssertBufferHolds(set, BufferReason.ClockSkew);

        await w.ActAssertCommitted(new AcceptSkew(w.A, w.Admin, w.B));
        await AssertWaitingWithoutHoldingTheWatermark(w, w.A, set);
    }

    // D-5 (pins the recomputation of the watermark): a set waiting for a missing dependency, its source, moves into a step-9 wait
    // when the source arrives in another stream's transaction, during a restore's replay; its own
    // stream's watermark passes it in that transaction, and the restore opens. Restoring B makes the
    // set's own stream a retired incarnation; restoring A leaves it B's current one.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_set_moved_from_a_missing_dependency_into_step_9_by_another_streams_change_passes_its_watermark_there(bool restoreTheSetsSite)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "Embedding");
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.A);
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "docs", "Documents"))).Value;
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            await w.ActAssertCommitted(new SetEmbeddingRole(site, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        }

        await w.Settle();
        var (restoring, responder) = restoreTheSetsSite ? (w.B, w.A) : (w.A, w.B);
        var backup = await w.TakeBackup(restoring);
        var created = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"));
        var g = (await PublishAssertCommitted(w, w.A, created.Value.Revision, created.Value.Page, configuration, Chunks("X"))).Value;
        await w.Settle();
        var set = (await EmbedAssertCommitted(w, w.B, created.Value.Revision, created.Value.Page, g.Generation, space)).Last();
        await w.Settle();

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup(restored.Step == RestoreStep.Adopted, $"the restore to stop before its replay ({restored.Step})");
        var instance = restored.Instance;
        (await w.PullThrough(instance, responder, set)).Got(set).AssertBuffered(BufferReason.MissingDependencies, "the set, whose source has not arrived");
        await w.PullThrough(instance, responder, created.Last());
        await AssertWaitingWithoutHoldingTheWatermark(w, instance, set);
        await w.CompleteAssertOpen(instance, responder);
    }

    // D-5 (pins the lowest of the changes that hold a watermark): two sets of one stream, both
    // buffered as unknown by an older build, hold the watermark below the first of them.
    [Fact]
    public async Task Two_changes_of_one_stream_that_hold_the_watermark_hold_it_below_the_first()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var other = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, d.Project, "Other", "Other text"))).Value;
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first"))).Value;
        var g2 = (await PublishAssertCommitted(w, w.A, other.Revision, other.Page, d.Configuration, Chunks("second"))).Value;
        await w.Settle();
        await w.SetBuild(w.A, Builds.Unknown(EntityKind.EmbeddingSet, OperationKind.PublishEmbeddings));
        var e1 = (await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, g1.Generation, d.Space)).Last();
        var e2 = (await EmbedAssertCommitted(w, w.B, other.Revision, other.Page, g2.Generation, d.Space)).Last();
        await w.Pull(w.A, w.B);
        var replication = await w.Replication(w.A);
        replication.AssertBufferHolds(e1, BufferReason.UnknownOperation);
        replication.AssertBufferHolds(e2, BufferReason.UnknownOperation);
        Assert.Equal(new Sequence(e1.Coordinates.Sequence.Value - 1), replication.CursorOf(e1.Coordinates.Stream)!.Applied);
    }

    // X-4 and decision 139: "then the purge alone, with what waited only for the entity it puts in the purge set". A set that
    // waits for a generation is judged at the end of the part in which its turn came, so the purge after it has another. No
    // site serves the set's space any more, so that the set can be judged though nothing arrived for it (D-4 step 3).
    // Catches: the set noted at its turn as if nothing had happened, so that the purge after it is taken in the same
    // transaction and committed with the set.
    [Fact]
    public async Task A_purge_released_after_the_turn_of_a_set_that_waits_for_a_generation_is_not_in_the_transaction_that_judges_the_set()
    {
        await using var w = await SpecWorld.TwoSites();
        ChangeRef first = default;
        ChangeRef second = default;
        var h = await CollectedAtBothSites(w, async (d, embed) =>
        {
            var before = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, d.Project, "Purged before the set", "Text"))).Value.Page;
            var after = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, d.Project, "Purged after the set", "Text"))).Value.Page;
            await w.Settle();
            first = await PurgeAssertCommitted(before);
            var set = await embed();
            second = await PurgeAssertCommitted(after);
            return set;
        });
        await w.SetBuild(w.A, Builds.Unknown(EntityKind.Page, OperationKind.Purge));
        await w.Heal(w.A, w.B);
        await w.Settle();
        var before = await w.Replication(w.A);
        Assert.Equal(
            [(first, BufferReason.UnknownOperation), (h.Set, BufferReason.AwaitingGeneration), (second, BufferReason.UnknownOperation)],
            before.Buffer.OrderBy(e => e.Change.Coordinates.Sequence).Select(e => (e.Change, e.Reason)));
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, h.D.Space, h.D.Profile, EmbeddingSpaceRole.Retired));
        await w.SetBuild(w.A, SiteBuild.Current);

        var stopped = await w.Act(new Interrupted<DeliveryReport>(
            new Pull(w.A, w.B, new PullSelection.HandshakeOnly()), w.A, new Moment.Settled(h.Set), new Interruption.Stop()));

        Assert.Equal(MomentReached.BetweenTransactions, stopped.Moment);
        await w.StartInstance(w.A);
        Assert.Equal(ChangeDisposition.Applied, await w.Disposition(w.A, first));
        Assert.Equal(ChangeDisposition.Discarded(3), await w.Disposition(w.A, h.Set));
        Assert.Equal([second], (await w.Replication(w.A)).Buffer.Select(e => e.Change));

        await w.Handshake(w.A, w.B);
        Assert.Equal(ChangeDisposition.Applied, await w.Disposition(w.A, second));
        Assert.Empty((await w.Replication(w.A)).Buffer);

        async Task<ChangeRef> PurgeAssertCommitted(EntityRef page) =>
            await ChangeAbout(w, w.B, (await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page), "removed"))).Changes, page);
    }

    private static async Task<Sequence> AppliedOf(SpecWorld w, SiteRef instance, ChangeRef change) =>
        (await w.Replication(instance)).CursorOf(change.Coordinates.Stream)!.Applied;

    private sealed record History(DerivedWorld D, GenerationPublished Generation, ChangeRef Set);

    /// <summary>
    /// The history of C-106: g = "X" of r1 at A (A is r1's origin), settled; B embeds g (the set);
    /// cut. r2 at A and r3 at B supersede r1; B's reconciler drops r1's vectors; past the minimum age
    /// both collect g's chunks; each expunges its own new revision, so r1 is current again at both,
    /// g lexically active at both, and neither holds its chunks. Left cut. What <paramref name="embedding"/> is given
    /// embeds g; it may write more at B, before the set and after it.
    /// </summary>
    private static async Task<History> CollectedAtBothSites(
        SpecWorld w, Func<DerivedWorld, Func<Task<ChangeRef>>, Task<ChangeRef>>? embedding = null)
    {
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X"))).Value;
        await w.Settle();
        var set = await (embedding is null ? Embed() : embedding(d, Embed));
        await w.Cut(w.A, w.B);
        var r2 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "at A"))).Value;
        var r3 = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, d.Page, d.Revision, "at B"))).Value;
        await w.RunJob(w.B, SiteJob.EmbeddingReconciler);
        await w.Elapse(PastMinimumAge);
        foreach (var site in new[] { w.A, w.B })
        {
            await w.RunJob(site, SiteJob.ChunkCollection);
            await AssertChunksNotHeld(w, site, g.Generation, "Setup: g's chunks are collected at both sites.");
        }

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(r2), "removed at A"));
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(r3), "removed at B"));
        return new History(d, g, set);

        async Task<ChangeRef> Embed() => (await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, g.Generation, d.Space)).Last();
    }

    /// <summary>The set waits at the instance under step 9, and the applied watermark of its stream has passed it (D-5).</summary>
    private static async Task AssertWaitingWithoutHoldingTheWatermark(SpecWorld w, SiteRef instance, ChangeRef set)
    {
        var replication = await w.Replication(instance);
        Assert.Contains(replication.Buffer, b => b.Change == set && b.Reason == BufferReason.AwaitingGeneration);
        var cursor = replication.CursorOf(set.Coordinates.Stream);
        Assert.True(
            cursor is not null && cursor.Applied >= set.Coordinates.Sequence,
            $"D-5: the set at {set.Coordinates} waits at {instance} under step 9 and holds no watermark, but the applied watermark is {cursor?.Applied}.");
    }
}
