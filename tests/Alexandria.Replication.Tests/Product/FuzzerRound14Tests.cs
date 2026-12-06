using Alexandria.Core;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Sites;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// The product's side of the fuzzer's fourteenth round of P0-17, by the numbers of its report and the
// lead's rulings.
public sealed class FuzzerRound14Tests
{
    private static readonly TimeSpan PastTheBound = TimeSpan.FromSeconds(61);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // P1, e53 and n61 (T-3, the contract's DeliveredChange): a change released from the skew buffer
    // after the changes it depends on moved the clock. B's clock runs two minutes ahead; B creates a
    // project with a page (r21), adds r23 on r21 and expunges r21. A takes r21 as a stub and defers
    // the rest for skew. Once A's clock has caught up, A's handshake judges its buffer again: r23
    // passes the skew check and waits for r21, which the purge, passed later in the same judging,
    // accounts for; r23 then leaves the buffer. Its one entry in the exchange says that it moved the
    // clock, as every other released entry does. Written against the contract only.
    [Fact]
    public async Task Finding_P1_e53_a_change_that_left_skew_deferral_and_then_waited_for_a_later_one_moved_the_clock()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.Skew(w.B, TimeSpan.FromMinutes(2));
        var project = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ops", "Ops"))).Value;
        var created = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page", "r21"))).Value;
        var r23 = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, created.Page, created.Revision, "second"))).Last();
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(created.Revision), "removed"));
        var deferred = (await w.Pull(w.A, w.B)).Got(r23)!;
        AssertSetup(deferred.Buffered == BufferReason.ClockSkew && !deferred.MovedClock, "r23 to be deferred for skew at A, not moving its clock");
        await w.Elapse(w.A, TimeSpan.FromMinutes(2));

        var handshake = await w.Handshake(w.A, w.B);

        var released = Assert.Single(handshake.FromBuffer, d => d.Change.Id == r23.Id);
        Assert.Equal(ChangeDisposition.Applied, released.Disposition);
        Assert.True(released.MovedClock, "T-3: r23 passed the skew check in this exchange, whatever it waited for afterwards.");
        Assert.All(handshake.FromBuffer, d => Assert.True(d.MovedClock, $"{d.Change} passed the skew check in this exchange."));
        Assert.Empty((await w.Replication(w.A)).Buffer);
    }

    // P1 on the product's other routes out of the skew buffer, the same history driven directly: A's
    // clock alone runs past the bound, A writes it, and B defers it. The override passes A's changes
    // in the order of streams and sequences and then judges what waits; a batch of A's stream judges
    // A's changes held for skew before its own. Either way r23 passes the skew check, waits for r21,
    // and leaves the buffer in the same transaction once the purge is applied: it moved the clock.
    [Theory]
    [InlineData("accept-skew")]
    [InlineData("batch")]
    public async Task Finding_P1_a_change_that_left_skew_deferral_and_waited_in_the_same_transaction_moved_the_clock_on_every_route(string route)
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await b.PullFrom(a);
        a.Clock.Advance(PastTheBound);
        var project = (await a.Site.CreateProject(admin, "ops", "Ops", Cancel)).AssertCommitted();
        var (page, r21) = (await a.Site.CreatePage(admin, project.Id, "Page", "r21", null, null, Cancel)).AssertCommitted();
        var added = await a.Site.AddRevision(admin, page, r21.Id, ValueSet<EntityId>.Empty, "second", null, Cancel);
        var r23 = added.Changes.Single(c => c.EntityId == added.AssertCommitted().Id);
        (await a.Site.Expunge(admin, [r21], "removed", Cancel)).AssertCommitted();
        var link = new DirectLink(a.Site, DirectSite.SiteB);
        var span = Assert.Single((await b.Site.OpenPull(DirectSite.SiteA, link, Cancel)).Streams, s => s.Stream.Site == DirectSite.SiteA);
        var throughR23 = (int)(r23.Coordinates.Sequence.Value - span.After.Value);
        var first = await b.Site.PullChanges(DirectSite.SiteA, link, span.Stream, span.Through, throughR23, null, Cancel);
        AssertSetup(first.Delivered.Single(d => d.Id == r23.Id) is { Buffered: BufferReason.ClockSkew, MovedClock: false }, "r23 to be deferred for skew at B");

        IReadOnlyList<ReceivedChange> left;
        if (route == "accept-skew")
        {
            var rest = await b.Site.PullChanges(DirectSite.SiteA, link, span.Stream, span.Through, null, null, Cancel);
            AssertSetup(rest.Delivered.Count != 0 && rest.Delivered.All(d => d.Buffered == BufferReason.ClockSkew), "the purge to be deferred for skew at B too");
            left = (await b.Site.AcceptSkew(admin, DirectSite.SiteA, Cancel)).AssertCommitted().FromBuffer;
        }
        else
        {
            b.Clock.Advance(PastTheBound);
            left = (await b.Site.PullChanges(DirectSite.SiteA, link, span.Stream, span.Through, null, null, Cancel)).FromBuffer;
        }

        var released = Assert.Single(left, r => r.Id == r23.Id);
        Assert.Equal(ChangeDisposition.Applied, released.Disposition);
        Assert.True(released.MovedClock, "T-3: r23 passed the skew check in this transaction, whatever it waited for afterwards.");
        Assert.Empty(await b.Read(r => r.Buffer(default)));
    }

    // P1, the other half of the flag (T-3; decision 50, the fuzzer's 74), unchanged: a change of a
    // batch that waits for a later change of the same batch moved the clock when it was admitted, so
    // its delivered entry says so and its release does not. B's clock runs ahead of nothing here.
    [Fact]
    public async Task Finding_P1_a_change_of_a_batch_that_waits_for_a_later_one_moved_the_clock_once_when_admitted()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var created = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "r21"))).Value;
        var r23 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, created.Page, created.Revision, "second"))).Last();
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(created.Revision), "removed"));

        var pulled = await w.Pull(w.B, w.A);

        var admitted = Assert.Single(pulled.Delivered, d => d.Change.Id == r23.Id);
        Assert.Equal((BufferReason?)BufferReason.MissingDependencies, admitted.Buffered);
        Assert.True(admitted.MovedClock);
        Assert.False(Assert.Single(pulled.FromBuffer, d => d.Change.Id == r23.Id).MovedClock);
    }

    // P2, shape s3 (K-4, I-6), what the product does; the ruling's change is not made (see the
    // round's record). In a world whose sites did not register each other, A is backed up, registers
    // B, and then deregisters it; B's pull is refused as deregistered, and B is backed up holding
    // that refusal. A is restored from its first backup, isolated, and enabled: A#2 holds no row for
    // B and refuses it as not registered. B is restored from its backup beside, rejoining, stopped.
    // The restore's read-only incarnation call is refused as not registered and records nothing: no
    // alert, the loaded refusal as deregistered kept, the mark pending, as for a peer out of reach.
    // The replay's pull, an exchange of the restoring instance, is refused as not registered too,
    // and that refusal is recorded on the peer row as at a running site: the alert of not registered
    // is raised, and the record of the refusal as deregistered the backup held is replaced by it.
    // Opened degraded, B#2 is fenced by the loaded refusal and shows the alert of not registered
    // instead of the deregistered one; with no such pull (A#2 only out of reach) it would show the
    // deregistered alert its loaded rows hold.
    [Fact]
    public async Task Shape_s3_a_restores_call_refused_as_not_registered_records_nothing_and_its_replays_pull_records_the_refusal()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var beforeRegistration = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        await w.Settle();
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedDeregistered);
        var refusedB = await w.TakeBackup(w.B);
        var a2 = (await w.Restore(new RestoreBackup(beforeRegistration) { Rejoin = false, StopBeforeReplay = false, ReplaceInstance = false })).Instance;
        AssertSetup((await w.Act(new EnableReplication(a2))).Refusal is null, "A#2 to be enabled");

        var b2 = await w.Restore(new RestoreBackup(refusedB) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });

        Assert.Equal(RestoreStep.Adopted, b2.Step);
        Assert.Empty((await w.Replication(b2.Instance)).HighWaterMark);
        (await w.Report(b2.Instance)).AssertNoActiveAlert(AlertKind.PeerNotRegistered);

        (await w.Pull(b2.Instance, a2)).AssertExchange(ExchangeResult.NotRegistered);

        Assert.Equal(ReadOnlyReason.Maintenance, (await w.Replication(b2.Instance)).ReadOnly);
        (await w.Report(b2.Instance)).AssertAlertActive(AlertKind.PeerNotRegistered);
        Assert.Equal(RestoreStep.OpenDegraded, (await w.Act(new CompleteRestore(b2.Instance))).Step);
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(b2.Instance)).ReadOnly);
        var opened = await w.Report(b2.Instance);
        opened.AssertAlertActive(AlertKind.PeerNotRegistered);
        opened.AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
