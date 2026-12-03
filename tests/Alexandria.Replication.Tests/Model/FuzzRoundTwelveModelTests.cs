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
        var completed = await w.Act(new CompleteRestore(restored.Instance));

        Assert.Equal(RestoreStep.Open, completed.Step);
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
