using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// The product's side of the fuzzer's seventh round of P0-17, by the numbers of its report and the
// lead's rulings (decision 53).
public sealed class FuzzerRound7Tests
{
    // 113 (P-9; decision 53), the fuzzer's history (seed 47): B runs rules 2 with minimum 2 and is
    // seeded from A, which runs the current rules; A's request to the seeded instance is refused for
    // the rule version. The instance records A's rule versions, so that the alert stands, and nothing
    // else the request reports: not A's acknowledgement of what it has applied.
    [Fact]
    public async Task Finding_113_a_request_refused_for_the_rule_version_records_the_callers_rule_versions_and_nothing_else()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        await w.SetBuild(w.B, Builds.Rules(2, 2));
        var b2 = (await w.SeedFrom(w.A, w.B)).Instance;
        AssertSetup((await w.Replication(b2)).PeerOf(siteA) is { AcknowledgedWatermarks.Count: 0 }, "the seeded instance to hold no acknowledgement of A's");

        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.RefusedRuleVersion);

        var peer = (await w.Replication(b2)).PeerOf(siteA)!;
        Assert.Equal(SiteBuild.Current.Rules, peer.ReportedRules);
        Assert.Empty(peer.AcknowledgedWatermarks);
        Assert.Empty(peer.ReportedHeads);
        Assert.Equal(siteA, Assert.Single((await w.Report(b2)).AssertAlertActive(AlertKind.PeerBelowMinimumRuleVersion)).Origin);
    }

    // 113 (P-9; decision 53), a report already kept: B holds A's acknowledgement from an exchange
    // before B's own latest change reached A. A then takes that change, B is upgraded to rules 2
    // with minimum 2, and A's next request, which acknowledges the change, is refused: B keeps the
    // acknowledgement it held, and does not read the refused request's.
    [Fact]
    public async Task Finding_113_a_refused_request_replaces_no_acknowledgement_the_responder_holds()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var latest = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "late", "Late"))).Last();
        await w.Pull(w.A, w.B);
        var held = (await w.Replication(w.B)).PeerOf(siteA)!.AcknowledgedWatermarks;
        AssertSetup(!held.TryGetValue(latest.Coordinates.Stream, out var acknowledged) || acknowledged < latest.Coordinates.Sequence, "B to hold an acknowledgement from before A took B's latest change");
        await w.SetBuild(w.B, Builds.Rules(2, 2));

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedRuleVersion);

        var peer = (await w.Replication(w.B)).PeerOf(siteA)!;
        Assert.Equal(held, peer.AcknowledgedWatermarks);
        Assert.Equal(SiteBuild.Current.Rules, peer.ReportedRules);
    }

    // 116 (P-5, X-5, G-6; traced for decision 53): FindText is every place a text is stored, not a
    // search, and a delete removes nothing. A page created at A is deleted at B, and B then publishes
    // a generation of its revision: the page's text is found at both sites, in its revision and the
    // change that carries it, and so is the chunks' text, in the chunks each site holds and the
    // publication's change, until the page is purged; then at neither. Phase 0 has no search to
    // return either from.
    [Fact]
    public async Task Finding_116_a_deleted_pages_text_and_its_chunks_are_stored_at_both_sites_until_the_page_is_purged()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g11", "page text m116-page"))).Value;
        await w.Settle();
        await w.ActAssertCommitted(new Delete(w.B, w.Admin, page.Page));
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings))).Value;
        await w.Pull(w.B, w.A);
        await PublishAssertCommitted(w, w.B, page.Revision, page.Page, configuration, Chunks("chunk m116-chunk"), 2, 2);
        await w.Settle();
        AssertSetup((await w.Projections(w.A)).Content[page.Page.Id].IsDeleted, "the page to be deleted at A");

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Contains((await w.FindText(site, "m116-page")).Found, f => f.Row == page.Revision);
            Assert.Contains((await w.FindText(site, "m116-chunk")).Found, f => f.Place.StartsWith("Chunk.", StringComparison.Ordinal));
        }

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page.Page), "reason 116"));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.True((await w.FindText(site, "m116")).IsEmpty, $"X-5: the purge leaves no copy at {site}.");
        }
    }

    // Reading (a) of decision 53 (G-6, X-5, K-3; the fuzzer's 117): the vectors of a generation
    // that is no longer semantically active go with the reconciler's run, not at once when the newer
    // generation is embedded, so a purge before that run removes them and records their removal.
    // A embeds g1 (extractor 1) and then g2 (extractor 2) of its page and expunges the page.
    [Fact]
    public async Task Reading_117_a_purge_before_the_reconciler_records_the_removal_of_the_vectors_of_the_generation_no_longer_semantically_active()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("one", "two"), extractor: 1)).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g1.Generation, d.Space);
        var g2 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("one", "three"), extractor: 2)).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g2.Generation, d.Space);
        Assert.Equal(g2.Generation, (await w.Derived(w.A)).SemanticallyActive[new SourceInSpace(d.Revision, d.Space)]);
        Assert.Equal(2, (await VectorsOf(w, w.A, d.Space, g1.OutputHash)).Count);

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(d.Page), "reason 117"));

        var removals = (await w.Removals(w.A)).Where(r => r.Row?.Kind == EntityKind.Embedding).ToList();
        Assert.Equal(4, removals.Count);
        Assert.All(removals, r => Assert.True(r.Cause == RemovalKind.Purge && r.PurgedEntity == d.Page, $"{r.Cause} {r.PurgedEntity}"));
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
