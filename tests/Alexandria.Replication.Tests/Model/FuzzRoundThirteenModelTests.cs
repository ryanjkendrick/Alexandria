using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the thirteenth round of the fuzzer of P0-17 showed wrong, one test for each, through the contract. The histories are the fuzzer's own (reduced), step
// for step where the contract can express them, or the shapes it built; the seed and the set (c the current generator, l the gate's long run) are named at each test. Most run
// against whichever implementation the run selects. Those marked "the model only" build their world on the reference model whatever the run selects: they show the model where
// the product on this branch does not yet do what the round ruled (the product's changes of the round are on a branch of their own), or where the contract cannot reach the state.
public sealed class FuzzRoundThirteenModelTests
{
    // ---- M2, c49 and c101: I-6, I-7, K-4 ---------------------------------------------------------------------------

    // Seed c49, unregistered: A, which holds no row for B, is backed up and restored rejoining, stopped, replacing; its mark asks for B's stream as B then reported it. A seed is
    // exported at A#2 and B is rebuilt from it, so B's current instance holds none of B's old stream. A mark falls with the report of the peer's current incarnation on the path
    // with no peer row too (decision 59): the changes above it existed only at the peer's lost instance, and the restore opens and writes.
    [RuleFact("I-7", "I-6", "K-4")]
    public async Task Fc49_a_restore_with_no_peer_row_lets_its_mark_fall_with_the_report_of_the_peers_current_incarnation()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var backup = await w.TakeBackup(w.A);
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;
        var oldB = await w.CurrentStream(w.B);
        AssertSetup((await w.Replication(a2)).HighWaterMark.TryGetValue(oldB, out var asked) && asked > Sequence.Zero, "A#2's mark to ask for B's old stream");
        var b2 = (await w.SeedFrom(a2, w.B)).Instance;

        (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed);
        var completed = await w.Act(new CompleteRestore(a2));

        Assert.Equal(RestoreStep.Open, completed.Step);
        (await w.Act(new CreateProject(a2, w.Admin, "p9", "after"))).AssertCommitted("a write at A#2 once it opens");
    }

    // ---- M3, c19: T-5, R-7 ---------------------------------------------------------------------------------------------

    // Seed c19, as C-119 builds it: A, a site with no peer, reboots with its clock two hours ahead and accepts the time with an audit event (T-5). The event names the site and
    // carries no actor: the site accepts by rule, and no principal acts (decision 61).
    [RuleFact("T-5", "R-7")]
    public async Task Fc19_the_audit_event_of_a_time_accepted_without_a_peer_carries_no_actor()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        await w.Clock(w.A, new ClockStep.Reboot(TimeSpan.FromHours(2), OperatingSystemSynchronised: false));
        (await w.Act(new CreateProject(w.A, w.Admin, "after", "After the reboot"))).AssertCommitted();
        var siteA = (await w.Replication(w.A)).Site;
        var audit = (await w.Registers(w.A)).AuditEvents.Values.Single(e => e.Action == AuditActions.ClockAcceptedWithoutPeer);

        var change = (await w.Log(w.A)).Changes.Single(c => c.Envelope.EntityId == audit.AuditEvent.Id);

        Assert.Equal(siteA, audit.Site);
        Assert.Equal<EntityRef?>(new EntityRef(EntityKind.Site, new EntityId(siteA.Value)), audit.Target);
        Assert.Null(change.Envelope.ActorId);
    }

    // ---- l39: X-8 ------------------------------------------------------------------------------------------------------

    // Seed l39: a conversation at A with no message; the sites settle; at B an expunge of that principal's conversations limited to a period that holds the conversation's
    // creation. A conversation falls within a period when one of its messages was written in it; one with no message falls within no period, so the request purges nothing and
    // flags nothing; a request with no period purges it (decision 61).
    [RuleFact("X-8", "X-7")]
    public async Task Fl39_a_conversation_with_no_message_falls_within_no_period()
    {
        await using var w = await SpecWorld.TwoSites();
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.General))).Value;
        await w.Settle();
        var now = (await w.Replication(w.B)).Clocks.WallClock;
        var period = new ExpungeTarget.ConversationsOf(w.Admin) { ActiveFrom = now - TimeSpan.FromDays(1), ActiveTo = now + TimeSpan.FromDays(400) };

        var limited = (await w.ActAssertCommitted(new Expunge(w.B, w.Admin, period, "reason 99"))).Value;

        Assert.Empty(limited.Purged);
        Assert.True((await w.Registers(w.B)).Conversations.ContainsKey(conversation.Id));
        Assert.DoesNotContain((await w.Report(w.B)).ConversationsFlaggedForFurtherRequest, f => f.Conversation == conversation);

        var whole = (await w.ActAssertCommitted(new Expunge(w.B, w.Admin, new ExpungeTarget.ConversationsOf(w.Admin), "reason 100"))).Value;

        Assert.Equal(conversation, Assert.Single(whole.Purged));
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}; the world did not reach the state the test arranged.");
}
