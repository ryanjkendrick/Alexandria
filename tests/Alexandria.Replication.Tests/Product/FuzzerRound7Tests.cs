using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// The product's side of the fuzzer's seventh round of P0-17, by the numbers of its report and the
// lead's rulings (decision 53, and its rulings on the traces).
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

    // 116 (G-6, P-8; decision 53): a generation has full-text entries at a site exactly when it is
    // the lexically active generation of a source that is current and live and the site holds its
    // chunks. A page's generation is published at A and both sites index it; B deletes the page, and
    // neither site indexes it though both keep its chunks; B restores the page, and both index it
    // again. Its selection never moved: only the page's liveness did.
    [Fact]
    public async Task Finding_116_a_generation_of_a_deleted_pages_current_revision_has_no_full_text_entries_while_its_chunks_are_kept()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g11", "after the backup 11"))).Value;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings))).Value;
        var generation = (await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk 45"), 2, 2)).Value.Generation;
        await w.Settle();
        await AssertIndexed(true, "the page is live");

        await w.ActAssertCommitted(new Delete(w.B, w.Admin, page.Page));
        await w.Settle();
        await AssertIndexed(false, "the page is deleted");

        await w.ActAssertCommitted(new Restore(w.B, w.Admin, page.Page));
        await w.Settle();
        await AssertIndexed(true, "the page is restored");

        async Task AssertIndexed(bool indexed, string when)
        {
            foreach (var site in new[] { w.A, w.B })
            {
                var held = (await w.Derived(site)).Generations[generation.Id];
                Assert.True(held.ChunksPresent, $"G-6: {site} keeps the chunks while {when}.");
                Assert.True(held.FullTextIndexed == indexed, $"G-6: at {site} the generation is {(indexed ? "" : "not ")}full-text indexed while {when}.");
            }
        }
    }

    // 114 (G-6; decisions 44 and 53): selection and keeping are two things. B is seeded from A, which
    // serves the space and has embedded its page's generation g1; A then publishes g2, which B takes
    // and does not embed. B, not yet told what it serves, reports no generation semantically active,
    // yet keeps g1's vectors and chunks, which its seed carried, through the reconciler and chunk
    // collection past the minimum age, though g1 is no longer lexically active; once told that it
    // serves the space, g1 is semantically active there.
    [Fact]
    public async Task Finding_114_a_site_not_yet_told_what_it_serves_selects_nothing_and_keeps_what_its_seed_carried()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("chunk one", "chunk two"))).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g1.Generation, d.Space);
        var b2 = (await w.SeedFrom(w.A, w.B)).Instance;
        AssertSetup((await VectorsOf(w, b2, d.Space, g1.OutputHash)).Count == 2, "the seeded instance to hold the two vectors its seed carried");
        var g2 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("chunk one", "chunk three"), extractor: 2)).Value;
        await w.Pull(b2, w.A);
        AssertSetup((await w.Projections(b2)).Sources[d.Revision.Id].LexicallyActiveGeneration == g2.Generation, "g2 to be lexically active at the seeded instance");

        await w.Elapse(TimeSpan.FromDays(91));
        var reconciled = await w.RunJob(b2, SiteJob.EmbeddingReconciler);
        var collected = await w.RunJob(b2, SiteJob.ChunkCollection);

        Assert.Empty((await w.Derived(b2)).SemanticallyActive);
        Assert.Empty(reconciled.VectorsRemoved);
        Assert.Empty(reconciled.QueuedForLocalEmbedding);
        Assert.DoesNotContain(g1.Generation, collected.GenerationsCollected);
        await AssertChunksHeld(w, b2, g1.Generation, g1.OutputHash);
        Assert.Equal(2, (await VectorsOf(w, b2, d.Space, g1.OutputHash)).Count);

        await w.ActAssertCommitted(new SetEmbeddingRole(b2, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Active));

        Assert.Equal(g1.Generation, (await w.Derived(b2)).SemanticallyActive[new SourceInSpace(d.Revision, d.Space)]);
    }

    // 115, the other half (T-8; decision 53): at a load the alert of an HLC ahead names the site
    // written in the highest HLC loaded only when that HLC is ahead of the wall clock at the load,
    // and no one otherwise, so a wall clock set back later names the site itself. The loaded rows'
    // highest HLC is another site's, not ahead at the load: B's latest change, which A took before
    // its backup; or A's latest change, which A's seed carries to B. The load is made at the same
    // wall clock, its adoption raises only the logical counter, and the loaded instance's wall clock
    // is then set back ten minutes.
    [Theory]
    [InlineData("restore")]
    [InlineData("seed")]
    public async Task Finding_115_a_load_whose_highest_hlc_is_not_ahead_names_no_one_and_a_clock_set_back_later_names_the_site_itself(string load)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        SiteRef loaded;
        if (load == "restore")
        {
            var last = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "last", "Last"))).Last();
            await w.Pull(w.A, w.B);
            AssertSetup((await w.Replication(w.A)).LastHlc == last.Hlc, "A's highest HLC to be B's last change's");
            loaded = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { StopBeforeReplay = true })).Instance;
        }
        else
        {
            await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "last", "Last"));
            loaded = (await w.SeedFrom(w.A, w.B)).Instance;
        }

        var self = (await w.Replication(loaded)).Site;
        (await w.Report(loaded)).AssertNoActiveAlert(AlertKind.HlcAheadOfWallClock);
        var wall = (await w.Replication(loaded)).Clocks.WallClock;

        await w.Clock(loaded, new ClockStep.SetWallClock(wall - TimeSpan.FromMinutes(10)));

        Assert.Equal(self, Assert.Single((await w.Report(loaded)).AssertAlertActive(AlertKind.HlcAheadOfWallClock)).Origin);
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
