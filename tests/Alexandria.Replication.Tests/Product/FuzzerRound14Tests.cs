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
    // accounts for; r23 then leaves the buffer. The purge has a transaction of its own (X-4; decision 139), and
    // the flag is of the transaction the entry comes from: r23 moved the clock in the part before it, where it was
    // given no entry, so its entry says false, and every other released entry says true. A change that waits and is
    // released in one transaction is ExchangeTests' to show. Written against the contract only.
    [Fact]
    public async Task Finding_P1_e53_a_change_that_left_skew_deferral_and_then_waited_for_a_purge_moved_the_clock_before_it()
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
        Assert.False(released.MovedClock, "T-3: r23 passed the skew check in the transaction before the purge's.");
        Assert.All(handshake.FromBuffer.Where(d => d.Change.Id != r23.Id), d => Assert.True(d.MovedClock, $"{d.Change} passed the skew check and left the buffer in one transaction."));
        Assert.Empty((await w.Replication(w.A)).Buffer);
    }

    // P1 on the product's other routes out of the skew buffer, the same history driven directly: A's
    // clock alone runs past the bound, A writes it, and B defers it. The override passes A's changes
    // in the order of streams and sequences and then judges what waits; a batch of A's stream judges
    // A's changes held for skew before its own. Either way r23 passes the skew check, waits for r21,
    // and leaves the buffer with the purge, in a later transaction: the clock had moved before (X-4; decision 139).
    [Theory]
    [InlineData("accept-skew")]
    [InlineData("batch")]
    public async Task Finding_P1_a_change_that_left_skew_deferral_and_waited_for_a_purge_moved_the_clock_before_it_on_every_route(string route)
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
        var first = await b.Site.PullChanges(DirectSite.SiteA, link, span.Stream, span.Through, throughR23, null, null, Cancel);
        AssertSetup(first.Delivered.Single(d => d.Id == r23.Id) is { Buffered: BufferReason.ClockSkew, MovedClock: false }, "r23 to be deferred for skew at B");

        IReadOnlyList<ReceivedChange> left;
        if (route == "accept-skew")
        {
            var rest = await b.Site.PullChanges(DirectSite.SiteA, link, span.Stream, span.Through, null, null, null, Cancel);
            AssertSetup(rest.Delivered.Count != 0 && rest.Delivered.All(d => d.Buffered == BufferReason.ClockSkew), "the purge to be deferred for skew at B too");
            left = (await b.Site.AcceptSkew(admin, DirectSite.SiteA, Cancel)).AssertCommitted().FromBuffer;
        }
        else
        {
            b.Clock.Advance(PastTheBound);
            left = (await b.Site.PullChanges(DirectSite.SiteA, link, span.Stream, span.Through, null, null, null, Cancel)).FromBuffer;
        }

        var released = Assert.Single(left, r => r.Id == r23.Id);
        Assert.Equal(ChangeDisposition.Applied, released.Disposition);
        Assert.False(released.MovedClock, "T-3: r23 passed the skew check in a transaction before the purge's.");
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

    // P1, from the lead's addenda (T-3, the contract's DeliveredChange): the flag is of the
    // transaction its entry comes from, and a purge has one of its own (X-4; decision 139). A's build does not know the creation of a page. B's clock runs two minutes ahead; B
    // creates a project with a page (r21) and r23 on r21, which A defers for skew; B then expunges
    // the page, and A defers the purge too. Once A's clock has caught up, one judging of A's buffer
    // passes them all through the skew check: the page's creation waits as unknown, r21 and r23 for
    // the page, and the purge then stubs all three, which leave the buffer in its transaction and say false,
    // as they do where the purge comes in a batch after the handshake.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Finding_P1_a_change_stubbed_by_a_purge_says_that_it_moved_no_clock_in_that_transaction(bool sameJudging)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.SetBuild(w.A, Builds.Unknown(EntityKind.Page, OperationKind.Create));
        await w.Skew(w.B, TimeSpan.FromMinutes(2));
        var project = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ops", "Ops"))).Value;
        var created = await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page", "r21"));
        var r23 = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, created.Value.Page, created.Value.Revision, "second"))).Last();
        AssertSetup((await w.Pull(w.A, w.B)).Got(r23)?.Buffered == BufferReason.ClockSkew, "r23 to be deferred for skew at A");
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(created.Value.Page), "removed"));
        if (sameJudging)
        {
            AssertSetup((await w.Pull(w.A, w.B)).Delivered.All(d => d.Buffered == BufferReason.ClockSkew), "the purge to be deferred for skew at A");
        }

        await w.Elapse(w.A, TimeSpan.FromMinutes(2));
        var exchange = sameJudging ? await w.Handshake(w.A, w.B) : await w.Pull(w.A, w.B);

        var stubbed = Assert.Single(exchange.FromBuffer, d => d.Change.Id == r23.Id);
        Assert.Equal(ChangeDisposition.NoOpPurged, stubbed.Disposition);
        Assert.False(stubbed.MovedClock);
        var page = created.Changes.First();
        Assert.False(Assert.Single(exchange.FromBuffer, d => d.Change.Id == page.Id).MovedClock);
        Assert.Empty((await w.Replication(w.A)).Buffer);
    }

    // P2, shape s3 (K-4, I-6; the lead's addenda to round fourteen): at an instance whose restore
    // is not yet open a refusal as not registered is no answer, whichever request met it. In a world
    // whose sites did not register each other, A is backed up, registers B, and then deregisters it;
    // B's pull is refused as deregistered, and B is backed up holding that refusal. A is restored
    // from its first backup, rejoining, with B out of reach and the operator's acknowledgement: A#2
    // opens degraded, holds no row for B, since it registers B only at B's answer (K-4; decision 95),
    // never pulls from B, and refuses it as not registered. B is restored from its backup beside,
    // rejoining, stopped: its incarnation call and
    // then its replay's pull are refused as not registered, the pull's outcome says so, and neither
    // records anything: no alert. Opened degraded, B#2 shows the fence and the alert its loaded rows
    // hold. It is then a running site: its own exchange so refused raises the alert of not
    // registered, ends the deregistered one, and lifts nothing.
    [Fact]
    public async Task Shape_s3_a_restoring_instance_refused_as_not_registered_records_nothing_until_it_runs()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var beforeRegistration = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        await w.Settle();
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedDeregistered);
        var refusedB = await w.TakeBackup(w.B);
        await w.Cut(w.A, w.B);
        var restoredA = await w.Restore(new RestoreBackup(beforeRegistration) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(restoredA.Step == RestoreStep.OpenDegraded, $"A#2 to open degraded ({restoredA.Step})");
        var a2 = restoredA.Instance;
        await w.Heal(w.A, w.B);
        await w.Heal(a2, w.B);
        var b2 = await w.Restore(new RestoreBackup(refusedB) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(b2.Step == RestoreStep.Adopted && (await w.Replication(b2.Instance)).HighWaterMark.Count == 0, "B#2 adopted, its mark pending");

        (await w.Pull(b2.Instance, a2)).AssertExchange(ExchangeResult.NotRegistered);

        Assert.Equal(ReadOnlyReason.Maintenance, (await w.Replication(b2.Instance)).ReadOnly);
        (await w.Report(b2.Instance)).AssertNoActiveAlert(AlertKind.PeerNotRegistered);
        Assert.Equal(RestoreStep.OpenDegraded, (await w.Act(new CompleteRestore(b2.Instance))).Step);
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(b2.Instance)).ReadOnly);
        var opened = await w.Report(b2.Instance);
        opened.AssertAlertActive(AlertKind.DeregisteredByPeer);
        opened.AssertNoActiveAlert(AlertKind.PeerNotRegistered);

        (await w.Pull(b2.Instance, a2)).AssertExchange(ExchangeResult.NotRegistered);

        var running = await w.Report(b2.Instance);
        running.AssertAlertActive(AlertKind.PeerNotRegistered);
        running.AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(b2.Instance)).ReadOnly);
    }

    // P2 for a seed load (K-4, I-6; the lead's addenda): in a world whose sites did not register
    // each other, B is seeded from A, stopped before its replay. A has not registered B, so the
    // replay's pull is refused as not registered, the outcome says so, and B#2 records nothing. Once
    // open (a seed whose exporter refuses it opens, and not degraded), its own exchange so refused
    // raises the alert.
    [Fact]
    public async Task A_seeded_instance_refused_as_not_registered_records_nothing_until_it_runs()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var b2 = (await w.SeedFrom(w.A, w.B, stop: true)).Instance;

        (await w.Pull(b2, w.A)).AssertExchange(ExchangeResult.NotRegistered);

        (await w.Report(b2)).AssertNoActiveAlert(AlertKind.PeerNotRegistered);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(b2))).Step);
        (await w.Report(b2)).AssertNoActiveAlert(AlertKind.PeerNotRegistered);

        (await w.Pull(b2, w.A)).AssertExchange(ExchangeResult.NotRegistered);

        (await w.Report(b2)).AssertAlertActive(AlertKind.PeerNotRegistered);
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
