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
    [InlineData(true)]
    [InlineData(false)]
    public async Task I5_a_site_told_that_the_incarnation_it_holds_as_current_is_retired_and_of_no_other_knows_none_until_an_update_brings_one(bool inTheRequest)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts);
        var (siteA, siteB, first) = await Sites(w);
        var before = await w.Replication(w.B);
        AssertSetup(before.IncarnationOf(first)?.IsCurrent == true, "B to hold A#1 as A's current incarnation");
        await w.Elapse(TimeSpan.FromMinutes(1));

        // What A says of its own site is that A#1 is retired, and nothing else.
        var told = inTheRequest
            ? await Open(hosts, w.A, w.B, siteA, request: m => Retire(m, siteA, first))
            : await Open(hosts, w.B, w.A, siteB, answer: m => Retire(m, siteA, first));

        await AssertNoneIsCurrent(w, siteA, first, before);
        if (inTheRequest)
        {
            AssertTellsTheRetiredAlone(told.Answer, siteA, first);
        }

        // B sends what it knows, in request and answer alike; and A#1, which names itself as current, is one that is already retired here.
        AssertTellsTheRetiredAlone((await Open(hosts, w.B, w.A, siteB)).Request, siteA, first);
        await AssertNoneIsCurrent(w, siteA, first, before);
        AssertTellsTheRetiredAlone((await Open(hosts, w.A, w.B, siteA)).Answer, siteA, first);

        // An update brings one.
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = true });
        await w.Handshake(w.B, restored.Instance);
        var after = await w.Replication(w.B);
        Assert.Equal(restored.Incarnation, after.Incarnations.Single(i => i.Site == siteA && i.IsCurrent).Incarnation);
        Assert.Equal(restored.Incarnation, (await w.Registers(w.B)).SiteRows[siteA].CurrentIncarnation);
        Assert.False(after.IncarnationOf(first)?.IsCurrent);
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

    // ---- Helpers ----------------------------------------------------------------------------------------------------------------------------------------------

    private static async Task AssertNoneIsCurrent(SpecWorld w, SiteId site, IncarnationId retired, ReplicationState before, SiteRef? at = null)
    {
        var instance = at ?? w.B;
        var state = await w.Replication(instance);
        var known = Assert.Single(state.Incarnations, i => i.Site == site);
        Assert.Equal((retired, false), (known.Incarnation, known.IsCurrent));
        Assert.NotNull(known.Fence);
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
        var told = Assert.Single(EntriesOf(message, site));
        Assert.Equal(retired.Value, Guid.Parse((string)told["I"]!));
        Assert.False((bool)told["C"]!);
        Assert.NotNull(told["Fence"]);
        Assert.Null(told["Hlc"]);
    }

    private static List<JsonObject> EntriesOf(JsonObject message, SiteId site) =>
        [.. ((JsonArray)message["Incs"]!).Select(n => (JsonObject)n!).Where(e => Guid.Parse((string)e["S"]!) == site.Value)];

    /// <summary>What the message says of the site is that the incarnation is retired at the head it reports, and no more.</summary>
    private static JsonObject Retire(JsonObject message, SiteId site, IncarnationId incarnation)
    {
        var entry = Assert.Single(EntriesOf(message, site));
        AssertSetup(Guid.Parse((string)entry["I"]!) == incarnation.Value, "the message to speak of the incarnation");
        entry["C"] = false;
        entry.Remove("Hlc");
        entry["Fence"] = (long)entry["Head"]!;
        return message;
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
