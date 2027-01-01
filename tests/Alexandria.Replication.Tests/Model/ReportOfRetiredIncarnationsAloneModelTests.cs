using System.Text;
using System.Text.Json.Nodes;
using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// I-5 (decision 160): "each side of an exchange tells the other every incarnation it knows, of every site: the current one, where it knows one, with its adoption HLC, and the retired ones with their
// fences." And: "When none remains, as when what is told retires the incarnation held as current and names as current none, or one that is already retired here, no incarnation of that site is current until
// an update brings one; the Site row goes on showing the incarnation it showed last, which the retired map holds." No history of honest exchanges tells a site so: whoever knows an incarnation as retired
// knows a later one as current. So these tests alter a message on its way. They run on the model alone, whichever implementation the run selects.
public sealed class ReportOfRetiredIncarnationsAloneModelTests
{
    [RuleTheory("I-5", "K-1")]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task I5_a_site_told_that_the_incarnation_it_holds_as_current_is_retired_and_of_no_other_knows_none_until_an_update_brings_one(bool inTheRequest, bool learnedByAnExchangeAlone)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var (siteA, siteB, held) = await Sites(w);
        var a = w.A;
        if (learnedByAnExchangeAlone)
        {
            // B has been told of A#2, and has none of its changes: the row that B's own log gives shows A#1.
            var second = await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = true });
            (a, held) = (second.Instance, second.Incarnation!.Value);
            await w.Handshake(w.B, a);
            AssertSetup((await w.Replication(w.B)).CursorOf(new OriginStream(siteA, held)) is null or { Received.Value: 0 }, "B to hold no change of A#2");
        }

        var before = await w.Replication(w.B);
        AssertSetup(before.IncarnationOf(held)?.IsCurrent == true, "B to hold the incarnation as A's current one");
        await w.Elapse(TimeSpan.FromMinutes(1));

        // What A says of its own site is that this incarnation is retired, and names none as current.
        var told = inTheRequest
            ? await Open(hosts, a, w.B, siteA, request: m => Retire(m, siteA, held))
            : await Open(hosts, w.B, a, siteB, answer: m => Retire(m, siteA, held));

        await AssertNoneIsCurrent(w, siteA, held, before);
        if (inTheRequest)
        {
            AssertTellsTheRetiredAlone(told.Answer, siteA, held);
        }

        // B sends what it knows, in request and answer alike; and the instance, which names itself as current, is one that is already retired here.
        AssertTellsTheRetiredAlone((await Open(hosts, w.B, a, siteB)).Request, siteA, held);
        await AssertNoneIsCurrent(w, siteA, held, before);
        AssertTellsTheRetiredAlone((await Open(hosts, a, w.B, siteA)).Answer, siteA, held);

        // An update brings one.
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(a)) { Rejoin = true });
        await w.Handshake(w.B, restored.Instance);
        var after = await w.Replication(w.B);
        Assert.Equal(restored.Incarnation, after.Incarnations.Single(i => i.Site == siteA && i.IsCurrent).Incarnation);
        Assert.Equal(restored.Incarnation, (await w.Registers(w.B)).SiteRows[siteA].CurrentIncarnation);
        Assert.False(after.IncarnationOf(held)?.IsCurrent);
    }

    // I-8: "an instance that learns its incarnation is retired" fences itself, whether or not it is told which one is current; and it does not go on telling of its own as the current one.
    [RuleTheory("I-5", "I-8")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task I5_an_instance_told_that_its_own_incarnation_is_retired_and_of_no_other_fences_itself_and_tells_of_none_as_current(bool inTheRequest)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var (siteA, siteB, first) = await Sites(w);
        var before = await w.Replication(w.A);

        _ = inTheRequest
            ? await Open(hosts, w.B, w.A, siteB, request: m => Retire(m, siteA, first))
            : await Open(hosts, w.A, w.B, siteA, answer: m => Retire(m, siteA, first));

        var state = await w.Replication(w.A);
        Assert.Equal((first, ReadOnlyReason.IncarnationRetired), (state.CurrentIncarnation, state.ReadOnly));
        await AssertNoneIsCurrent(w, siteA, first, before, w.A);
        AssertTellsTheRetiredAlone((await Open(hosts, w.B, w.A, siteB)).Answer, siteA, first);
    }

    // K-1: "A site keeps for each peer the last report made by the incarnation it knows as that peer's current one, once it has merged what the request says of incarnations: a report from any other
    // instance is not kept and replaces nothing"; X-3: "A pull counts, too, only if the peer's current incarnation answered it, as this site knows once it has merged the answer". Where B holds A's row
    // and knows none as current, that is nobody: nor one that it has not been told of. A#2 says that A#1 is retired, and its own incarnation is left out.
    [RuleTheory("K-1", "X-3", "I-5")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task K1_while_none_is_current_a_report_from_an_incarnation_the_site_was_not_told_of_is_credited_to_nobody(bool inTheRequest)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var (siteA, siteB, first) = await Sites(w);
        var ofB = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ofb", "Of B"))).Last();
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        var a2 = await RestoredUnheardOf(w, await w.TakeBackup(w.A), w.B);
        var before = await w.Replication(w.B);
        AssertSetup(AcknowledgedOf(before) < ofB.Coordinates.Sequence, "A#1 not to have acknowledged what B wrote last");
        await w.Elapse(TimeSpan.FromMinutes(1));

        await Exchanged(leftOut: true);

        var told = await w.Replication(w.B);
        Assert.DoesNotContain(told.Incarnations, i => i.Site == siteA && i.IsCurrent);
        Assert.Null(told.IncarnationOf(a2.Incarnation));
        Assert.Equal(
            (before.PeerOf(siteA)!.LastSuccessAt, AcknowledgedOf(before), before.PeerOf(siteA)!.ReportedHeads),
            (told.PeerOf(siteA)!.LastSuccessAt, AcknowledgedOf(told), told.PeerOf(siteA)!.ReportedHeads));
        Assert.False(told.PeerOf(siteA)!.IsCurrent);

        // The same message with nothing left out is credited.
        await Exchanged(leftOut: false);
        var after = await w.Replication(w.B);
        Assert.True(after.IncarnationOf(a2.Incarnation)?.IsCurrent);
        if (inTheRequest)
        {
            Assert.Equal(ofB.Coordinates.Sequence, AcknowledgedOf(after));
        }
        else
        {
            Assert.True(after.PeerOf(siteA)!.LastSuccessAt > before.PeerOf(siteA)!.LastSuccessAt);
        }

        Sequence AcknowledgedOf(ReplicationState state) => state.PeerOf(siteA)!.AcknowledgedWatermarks.TryGetValue(ofB.Coordinates.Stream, out var sequence) ? sequence : Sequence.Zero;

        Task Exchanged(bool leftOut)
        {
            JsonObject Altered(JsonObject m) => leftOut ? LeaveOut(m, siteA, first, a2.Incarnation) : m;
            return inTheRequest ? Open(hosts, a2.Instance, w.B, siteA, request: Altered) : Open(hosts, w.B, a2.Instance, siteB, answer: Altered);
        }
    }

    // K-4: the fence of a refusal as deregistered is lifted by an exchange that the peer's current incarnation answers; K-1 judges whose answer it is "once what it says of incarnations is merged".
    [RuleFact("K-1", "K-4", "I-5")]
    public async Task K1_while_none_is_current_such_an_answer_does_not_lift_the_fence_of_a_refusal_as_deregistered()
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var (siteA, siteB, first) = await Sites(w);
        var registered = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedDeregistered);
        var a2 = await RestoredUnheardOf(w, registered, w.B);
        AssertSetup((await w.Replication(w.B)).ReadOnly == ReadOnlyReason.DeregisteredByPeer, "B to have fenced itself");

        await Open(hosts, w.B, a2.Instance, siteB, answer: m => LeaveOut(m, siteA, first, a2.Incarnation));

        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(w.B)).ReadOnly);
        await Open(hosts, w.B, a2.Instance, siteB);
        Assert.Null((await w.Replication(w.B)).ReadOnly);
    }

    // K-1: "A mark falls with the next report of the peer's current incarnation". B#2, a seed, takes its mark from A#1, which wrote a project after the export that A#2, restored from before it, lacks.
    // (I-6: the mark that A#1 gave a restore would be pending once A#1 is known to be retired; one given to a seed is not.)
    [RuleFact("K-1", "I-7", "I-5")]
    public async Task K1_while_none_is_current_such_an_answer_lowers_no_mark()
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var (siteA, siteB, first) = await Sites(w);
        var ofA = await w.TakeBackup(w.A);
        var seed = await w.ExportSeed(w.A);
        var lost = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ofa", "Of A"))).Last().Coordinates;
        var b2 = (await w.Act(new SeedSite(seed, w.B) { StopBeforeReplay = true })).Instance;
        AssertSetup((await w.Replication(b2)).HighWaterMark[lost.Stream] == lost.Sequence, "the mark of B#2 to name what A#1 wrote last");
        var a2 = await RestoredUnheardOf(w, ofA, b2);

        await Open(hosts, b2, a2.Instance, siteB, answer: m => LeaveOut(m, siteA, first, a2.Incarnation));

        Assert.Equal(lost.Sequence, (await w.Replication(b2)).HighWaterMark[lost.Stream]);
        await Open(hosts, b2, a2.Instance, siteB);
        Assert.True((await w.Replication(b2)).HighWaterMark[lost.Stream] < lost.Sequence);
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------------------------------------------------------

    private static async Task AssertNoneIsCurrent(SpecWorld w, SiteId site, IncarnationId retired, ReplicationState before, SiteRef? at = null)
    {
        var instance = at ?? w.B;
        var state = await w.Replication(instance);
        Assert.DoesNotContain(state.Incarnations, i => i.Site == site && i.IsCurrent);
        Assert.NotNull(state.IncarnationOf(retired)?.Fence);
        var row = (await w.Registers(instance)).SiteRows[site];
        Assert.Equal(retired, row.CurrentIncarnation);
        Assert.Equal(before.IncarnationOf(retired)!.AdoptionHlc, row.CurrentIncarnationHlc);
        Assert.True(row.RetiredIncarnations.ContainsKey(retired));
        if (at is null)
        {
            // K-1, X-3: nothing that a retired incarnation of the peer says is credited to the peer.
            Assert.Equal(before.PeerOf(site)!.LastSuccessAt, state.PeerOf(site)!.LastSuccessAt);
            Assert.False(state.PeerOf(site)!.IsCurrent);
        }
    }

    private static void AssertTellsTheRetiredAlone(JsonObject message, SiteId site, IncarnationId retired)
    {
        var told = EntriesOf(message, site);
        Assert.Contains(told, e => Guid.Parse((string)e["I"]!) == retired.Value);
        Assert.All(told, e => Assert.Equal((false, true, false), ((bool)e["C"]!, e["Fence"] is not null, e["Hlc"] is not null)));
    }

    private static List<JsonObject> EntriesOf(JsonObject message, SiteId site) =>
        [.. ((JsonArray)message["Incs"]!).Select(n => (JsonObject)n!).Where(e => Guid.Parse((string)e["S"]!) == site.Value)];

    /// <summary>What the message says of the site is that the incarnation is retired at the head it reports, beside those it tells of as retired already.</summary>
    private static JsonObject Retire(JsonObject message, SiteId site, IncarnationId incarnation)
    {
        var entry = Assert.Single(EntriesOf(message, site), e => (bool)e["C"]!);
        AssertSetup(Guid.Parse((string)entry["I"]!) == incarnation.Value, "the message to name the incarnation as the current one");
        entry["C"] = false;
        entry.Remove("Hlc");
        entry["Fence"] = (long)entry["Head"]!;
        return message;
    }

    /// <summary>What the message says of the site is that its first incarnation is retired: the one that is current, under which the sender writes, is left out.</summary>
    private static JsonObject LeaveOut(JsonObject message, SiteId site, IncarnationId retired, IncarnationId current)
    {
        var told = EntriesOf(message, site);
        AssertSetup(Guid.Parse((string)message["By"]!) == current.Value, "the message to be sent by the incarnation left out");
        ((JsonArray)message["Incs"]!).Remove(Assert.Single(told, e => (bool)e["C"]! && Guid.Parse((string)e["I"]!) == current.Value));
        AssertTellsTheRetiredAlone(message, site, retired);
        return message;
    }

    /// <summary>A#2, restored from the backup while the peer was out of reach, so that the peer has not been told of it.</summary>
    private static async Task<(SiteRef Instance, IncarnationId Incarnation)> RestoredUnheardOf(SpecWorld w, BackupRef backup, SiteRef peer)
    {
        await w.Cut(w.A, peer);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"A#2 to open degraded ({restored.Step})");
        AssertSetup((await w.Replication(peer)).IncarnationOf(restored.Incarnation!.Value) is null, "the peer not to have been told of A#2");
        return (restored.Instance, restored.Incarnation.Value);
    }

    private static async Task<(JsonObject Request, JsonObject Answer)> Open(
        JudgingInPartsModelTests.WatchedHosts hosts, SiteRef puller, SiteRef responder, SiteId pullersSite, Func<JsonObject, JsonObject>? request = null, Func<JsonObject, JsonObject>? answer = null)
    {
        var link = new Altering(new JudgingInPartsModelTests.Channel(hosts.HostOf(responder), pullersSite, responder), request ?? (m => m), answer ?? (m => m));
        await hosts.HostOf(puller).OpenPull(link);
        return (link.Request!, link.Answer!);
    }

    private static async Task<(SiteId A, SiteId B, IncarnationId First)> Sites(SpecWorld w)
    {
        await w.Settle();
        var a = await w.Replication(w.A);
        return (a.Site, (await w.Replication(w.B)).Site, a.CurrentIncarnation);
    }

    private static async Task<SpecWorld> World(JudgingInPartsModelTests.WatchedHosts hosts) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));

    /// <summary>A link that alters the handshake's request, or its answer, on the way, and keeps both as they were sent on.</summary>
    private sealed class Altering(IPeerChannel link, Func<JsonObject, JsonObject> request, Func<JsonObject, JsonObject> answer) : IPeerChannel
    {
        public SiteRef Peer => link.Peer;

        public JsonObject? Request { get; private set; }

        public JsonObject? Answer { get; private set; }

        public async Task<ExchangeMessage?> Send(ExchangeMessage message)
        {
            Request = request(Read(message));
            Answer = answer(Read((await link.Send(Written(Request)))!));
            return Written(Answer);
        }

        private static JsonObject Read(ExchangeMessage message) => (JsonObject)JsonNode.Parse(Encoding.UTF8.GetString(message.Content.Span))!;

        private static ExchangeMessage Written(JsonObject content) => new(Encoding.UTF8.GetBytes(content.ToJsonString()));
    }
}
