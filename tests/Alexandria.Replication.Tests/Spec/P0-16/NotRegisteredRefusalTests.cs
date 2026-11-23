using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_16;

// Rule K-4: every replication request from a site that was never registered is refused as not
// registered; a running site that receives that refusal treats the peer, for that exchange, as one
// it cannot reach, raises an alert and does not fence itself; the alert clears when an exchange
// with that peer succeeds. Case C-128 (K-4, K-1), of P0-16; this test needs nothing of P0-16 (no
// retention, no pruning) and passes from P0-9 on with the pending list ignored.
public sealed class NotRegisteredRefusalTests
{
    // A world built without registrations: A never registered B; B's load of its seed registered
    // A. So A is the only site that refuses, and B the only one that has a peer.
    // 1. A creates a project, which B does not hold.
    // 2. Settle pairs a puller with a responder only where the puller has the responder registered
    //    (the contract), so its one exchange is B pulling from A: refused as not registered. A,
    //    which has no peer, pulls from nobody.
    // 3. Nothing is served: B's cursor of A's stream does not move and B holds no project of A's.
    //    The alert stands at B, which is not read-only and still writes.
    // 4. A registers B. Settle now pairs both ways and both exchanges complete: the alert is gone,
    //    each holds the other's write, and the registers agree.
    [CaseFact("C-128", "K-4")]
    public async Task C128_a_site_never_registered_is_refused_and_alerted_without_fencing_itself_until_an_exchange_completes_after_it_is_registered()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var streamOfA = await w.CurrentStream(w.A);
        var cursorBefore = (await w.Replication(w.B)).CursorOf(streamOfA);
        var atA = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "at-a", "Written at A"))).Last();

        var refused = await w.Settle();

        var exchange = Assert.Single(refused);
        Assert.Equal(w.B, exchange.Puller);
        Assert.Equal(w.A, exchange.Responder);
        exchange.AssertExchange(ExchangeResult.NotRegistered);
        Assert.Empty(exchange.Delivered);
        Assert.Equal(cursorBefore, (await w.Replication(w.B)).CursorOf(streamOfA));
        Assert.Null(await w.StoredChange(w.B, atA));
        Assert.DoesNotContain((await w.Registers(w.B)).Projects.Values, p => p.Origin == atA.Coordinates);
        (await w.Report(w.B)).AssertAlertActive(AlertKind.PeerNotRegistered);
        var atB = await w.Replication(w.B);
        Assert.Null(atB.ReadOnly);
        var fromB = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "at-b", "Written at B while refused"))).Last();

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        var reports = await w.Settle();

        Assert.Contains(reports, r => r.Puller == w.A && r.Responder == w.B && r.Result == ExchangeResult.Completed);
        Assert.Contains(reports, r => r.Puller == w.B && r.Responder == w.A && r.Result == ExchangeResult.Completed);
        Assert.DoesNotContain(reports, r => r.Result == ExchangeResult.NotRegistered);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.PeerNotRegistered);
        (await w.Disposition(w.B, atA)).AssertDisposition(ChangeDisposition.Applied, "A's project at B");
        (await w.Disposition(w.A, fromB)).AssertDisposition(ChangeDisposition.Applied, "B's project at A");
        await w.AssertRegistersEqual(w.A, w.B);
    }
}
