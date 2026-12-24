using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_13;

// Rule X-6 (only an expunge purges a single revision, version or attachment; a purged revision
// leaves a stub with its identifier, owner, edges, HLC and coordinates, which the Purge change
// carries itself; applying it reduces the revision to the stub or creates the stub, so the order
// of arrival does not matter; the revision's own AddRevision arriving later is a no-op; P-4 treats
// the stub as transparent and P-5 still finds its ancestors; a stub row exists only while its page
// is not purged), with P-4 (effective heads, current revision, conflict), P-5 (a delete covers its
// observed heads and their ancestors), D-2 (a purged dependency is satisfied) and D-3 (graphs are
// never evaluated partially, except for a stub whose parent has not arrived).
// - C-044 (X-6, P-4): the head revision expunged, at its origin and at the other site. Rule tests:
//   the only revision expunged leaves no current revision; the head version of a document; the
//   newer or the older of two conflicting heads expunged; a seed taken after a middle revision is
//   expunged carries its stub row, so the seeded site builds the same graph.
// - C-045 (X-6, P-4): a middle revision expunged.
// - C-046 (X-6, P-4): a merge revision expunged, with either parent the newer.
// - C-047 (X-6, P-5): the observed head of a deleted page expunged. Rule test: the uncovered head
//   of a delete-conflicted page expunged leaves the page deleted.
// - C-048 (X-6, D-2): a late revision naming an expunged revision as its parent. Rule test: a late
//   merge naming an expunged revision as merged from. The first wave's D-2 tests on C-048 are in
//   Spec/P0-9/DependencyTests.cs.
// - C-069 (X-6, D-3, P-4): a restored observer receiving the purge of a revision before the
//   revision, before a delete that observed it and before its child. Rule tests: every order of
//   the purge against those three; a purge whose stub names a parent that has not arrived.
// - C-099 (X-6, X-5, X-1): a page purged at one site while one of its revisions is expunged at the
//   other. Rule tests: a revision expunged at one site and its page at the other later; a single
//   attachment expunged. The X-5 tests of what a whole purge removes are in PurgeRemovalTests.cs.
public sealed class RevisionPurgeTests
{
    private const string Reason = "removed by an administrator";

    // ---- C-044 ---------------------------------------------------------------------------------

    // r0 and r1 are written at A and settled, so B holds r1 as a received change. The variant names
    // the expunging site: the revision is reduced to its stub where it originated and where it was
    // received, and the other site applies the replicated purge.
    [CaseTheory("C-044", "X-6", "P-4")]
    [InlineData("A")]
    [InlineData("B")]
    public async Task C044_the_head_revision_expunged_leaves_a_stub_and_its_parent_becomes_current_at_both_sites(string expungingSite)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, r0) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var marker = Marker.Of("C044-head");
        var r1 = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r0, marker));
        await w.Settle();
        var added = r1.Changes[0];
        var original = await AssertStoredEnvelope(w, w.A, added);
        var revisionBefore = (await w.Registers(w.A)).Revisions[r1.Value.Id];
        Assert.Equal(new ContentProjection(Ids(r1.Value), r1.Value, false, false, false, false), (await w.Projections(w.A)).Content[page.Id]);

        var x = await w.ActAssertCommitted(new Expunge(Site(w, expungingSite), w.Admin, ExpungeTarget.Of(r1.Value), Reason));
        await w.Settle();

        Assert.Equal(new ValueList<EntityRef>([r1.Value]), x.Value.Purged);
        var stub = new RevisionStub(r1.Value, new RevisionGraphFields(page, r0.Id, ValueSet<EntityId>.Empty), added.Hlc, added.Coordinates);
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.Equal(revisionBefore with { IsStub = true, Content = null, Author = null, FileName = null }, registers.Revisions[r1.Value.Id]);
            Assert.True(registers.PurgeSet.ContainsKey(r1.Value.Id), $"X-6: r1 is in the purge set at {site}.");
            Assert.Equal(stub, registers.PurgeSet[r1.Value.Id].Stub);
            Assert.Equal(new ContentProjection(Ids(r0), r0, false, false, false, false), (await w.Projections(site)).Content[page.Id]);

            var purge = await w.StoredChange(site, x.Changes[0]);
            Assert.NotNull(purge);
            Assert.Equal(StoredForm.Whole, purge.Form);
            Assert.Equal(stub, purge.Envelope.PurgedRevision);
            Assert.Equal(page, purge.Envelope.PurgeRoot);

            var stored = AssertStoredAsStubOf(await w.StoredChange(site, added), original, $"r1's AddRevision at {site}");
            Assert.Equal(stub.Graph, stored.Envelope.RevisionGraph);
        }

        await w.AssertNoTextAnywhere(marker);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-044: rule tests of X-6 and P-4 ------------------------------------------------------

    // P-4: "An entity with no unpurged revision has no current revision and is shown as removed
    // content." The page row stays: only the revision was purged.
    [CaseFact("C-044", "X-6", "P-4")]
    public async Task C044_the_only_revision_of_a_page_expunged_leaves_the_page_with_no_current_revision_and_its_row_kept()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var marker = Marker.Of("C044-only");
        var (_, page, r0) = await w.CreateProjectWithPageAssertCommitted(w.A, text: marker);
        await w.Settle();
        var pageBefore = (await w.Registers(w.A)).Pages[page.Id];
        var revisionBefore = (await w.Registers(w.A)).Revisions[r0.Id];

        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(r0), Reason));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.Equal(pageBefore, registers.Pages[page.Id]);
            Assert.Equal(revisionBefore with { IsStub = true, Content = null, Author = null, FileName = null }, registers.Revisions[r0.Id]);
            Assert.Equal(new ContentProjection(ValueSet<EntityId>.Empty, null, false, false, false, false), (await w.Projections(site)).Content[page.Id]);
        }

        await w.AssertNoTextAnywhere(marker);
        await w.AssertFreshOk(w.A, w.B);
    }

    // The same as C-044 for a document: X-6 names versions with revisions. The marker is in the
    // version's file name, a column of the row; its bytes are a blob, which X-5 leaves to the
    // collector (K-5).
    [CaseFact("C-044", "X-6", "P-4")]
    public async Task C044_the_head_version_of_a_document_expunged_leaves_a_stub_and_its_parent_becomes_current()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var (document, v0) = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Doc", "first.txt", "first bytes"))).Value;
        var marker = Marker.Of("C044-version");
        var v1 = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, document, v0, "second bytes") { FileName = marker + ".txt" });
        await w.Settle();
        var versionBefore = (await w.Registers(w.A)).Revisions[v1.Value.Id];
        Assert.Equal(marker + ".txt", versionBefore.FileName);

        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(v1.Value), Reason));
        await w.Settle();

        var stub = new RevisionStub(v1.Value, new RevisionGraphFields(document, v0.Id, ValueSet<EntityId>.Empty), v1.Changes[0].Hlc, v1.Changes[0].Coordinates);
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.Equal(versionBefore with { IsStub = true, Content = null, Author = null, FileName = null, BlobHash = null, SizeBytes = null, MediaType = null }, registers.Revisions[v1.Value.Id]);
            Assert.Equal(stub, registers.PurgeSet[v1.Value.Id].Stub);
            Assert.Equal(new ContentProjection(Ids(v0), v0, false, false, false, false), (await w.Projections(site)).Content[document.Id]);
        }

        await w.AssertNoTextAnywhere(marker);
        await w.AssertFreshOk(w.A, w.B);
    }

    // r1 (A) and r2 (B) are concurrent children of r0, r2 written one second later, so r2 has the
    // higher HLC and is current. Expunging the newer leaves the older current; expunging the older
    // leaves the newer. An engine that made the purged head's parent current would show r0, and one
    // that kept the stub as a head would stay in conflict.
    [CaseTheory("C-044", "X-6", "P-4")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C044_one_of_two_conflicting_heads_expunged_leaves_the_other_current_and_no_conflict(bool expungeNewer)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, r0) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.Cut(w.A, w.B);
        var r1 = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r0, "from A"));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var r2 = await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, r0, "from B"));
        Assert.True(r1.Changes[0].Hlc < r2.Changes[0].Hlc, "Setup: B's revision is the newer.");
        await w.Heal(w.A, w.B);
        await w.Settle();
        var older = r1.Value;
        var newer = r2.Value;
        Assert.Equal(new ContentProjection(Ids(older, newer), newer, true, false, false, false), (await w.Projections(w.A)).Content[page.Id]);

        var expunged = expungeNewer ? newer : older;
        var remaining = expungeNewer ? older : newer;
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(expunged), Reason));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(new ContentProjection(Ids(remaining), remaining, false, false, false, false), (await w.Projections(site)).Content[page.Id]);
            Assert.True((await w.Registers(site)).Revisions[expunged.Id].IsStub, $"X-6: the expunged head is a stub at {site}.");
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // A stub row is a replicated row and travels in a seed, as the purge set does (X-1; ruling made
    // during the review of this group). p: r0 -> r1 -> r2 at A, settled; A expunges the middle
    // revision r1; settled. B is then seeded from A as B#2. The middle revision is chosen so that the
    // seeded site depends on the stub: with r1's stub row, r2 hangs from r0 through it and the only
    // effective head is r2; a seed that dropped the stub row would leave r2's parent absent, so r0
    // would have no descendant and B#2 would show the heads {r0, r2} in conflict. The purge and
    // r1's AddRevision are below the seed's starting cursors, so catch-up does not bring the stub
    // back: B#2's graph is asserted right after the seed opens, and again after a settle, which
    // exchanges both ways since a seeded site has its exporter registered as a peer.
    [CaseFact("C-044", "X-6", "P-4")]
    public async Task C044_a_seed_taken_after_a_revision_is_expunged_carries_its_stub_row_so_the_seeded_site_builds_the_same_graph()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, r0) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var marker = Marker.Of("C044-seed");
        var r1 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r0, marker))).Value;
        var r2 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r1, "third"))).Value;
        await w.Settle();
        var stubRow = (await w.Registers(w.A)).Revisions[r1.Id] with { IsStub = true, Content = null, Author = null, FileName = null };

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(r1), Reason));
        await w.Settle();
        var atExporter = await w.State(w.A);
        Assert.Equal(stubRow, atExporter.Registers.Revisions[r1.Id]);
        var expected = new ContentProjection(Ids(r2), r2, false, false, false, false);
        Assert.Equal(expected, atExporter.Projections.Content[page.Id]);

        var seed = await w.ExportSeed(w.A);
        var inSeed = (await w.SeedContents(seed)).Registers;
        Assert.Equal(stubRow, inSeed.Revisions[r1.Id]);
        Assert.Equal(atExporter.Registers.PurgeSet[r1.Id], inSeed.PurgeSet[r1.Id]);
        await w.AssertNoTextInSeed(seed, marker);

        var seeded = await w.SeedFrom(seed, w.B);
        Assert.Equal(RestoreStep.Open, seeded.Step);
        var b2 = seeded.Instance;
        foreach (var settled in new[] { false, true })
        {
            if (settled)
            {
                await w.Settle();
            }

            var atSeeded = await w.State(b2);
            Assert.Equal(stubRow, atSeeded.Registers.Revisions[r1.Id]);
            Assert.True(atSeeded.Registers.PurgeSet.ContainsKey(r1.Id), "X-1: r1 is in the purge set at the seeded site.");
            Assert.Equal(atExporter.Registers.PurgeSet[r1.Id].Stub, atSeeded.Registers.PurgeSet[r1.Id].Stub);
            Assert.Equal(RevisionsOf(atExporter.Registers, page), RevisionsOf(atSeeded.Registers, page));
            Assert.Equal(expected, atSeeded.Projections.Content[page.Id]);
            await w.AssertProjectionsMatchRecomputation(b2);
        }

        await w.AssertNoText(b2, marker);
        await w.AssertFreshOk(w.A, b2);
    }

    // ---- C-045 ---------------------------------------------------------------------------------

    // r0 -> r1 -> r2, all at A; B expunges r1. The stub keeps r2 connected to r0: an engine that
    // dropped the stub's edges would find r0 without an unpurged descendant, and show the heads
    // {r0, r2} in conflict.
    [CaseFact("C-045", "X-6", "P-4")]
    public async Task C045_a_middle_revision_expunged_stays_in_the_graph_as_a_stub_and_no_new_head_appears()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, r0) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var marker = Marker.Of("C045");
        var r1 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r0, marker))).Value;
        var r2 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r1, "third"))).Value;
        await w.Settle();

        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(r1), Reason));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(new ContentProjection(Ids(r2), r2, false, false, false, false), (await w.Projections(site)).Content[page.Id]);
            var registers = await w.Registers(site);
            Assert.False(registers.Revisions[r2.Id].IsStub);
            Assert.Equal(r1.Id, registers.Revisions[r2.Id].Parent);
            Assert.True(registers.Revisions[r1.Id].IsStub, $"X-6: r1 is a stub at {site}.");
            Assert.Equal(r0.Id, registers.Revisions[r1.Id].Parent);
            Assert.False(registers.Revisions[r0.Id].IsStub);
        }

        await w.AssertNoTextAnywhere(marker);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-046 ---------------------------------------------------------------------------------

    // r1 (A) and r2 (B) are concurrent children of r0, one second apart in the order the variant
    // names; A merges them as rM with r1 its parent and r2 merged from, resolving the conflict; B
    // expunges rM. The parents are heads again and the current one is the newer, which with
    // mergedFromIsNewer is the merged-from parent, not rM's first parent.
    [CaseTheory("C-046", "X-6", "P-4")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C046_a_merge_revision_expunged_makes_its_parents_heads_again_and_the_page_is_in_conflict_at_both_sites(bool mergedFromIsNewer)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, r0) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.Cut(w.A, w.B);
        WriteOutcome<EntityRef> r1, r2;
        if (mergedFromIsNewer)
        {
            r1 = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r0, "from A"));
            await w.Elapse(TimeSpan.FromSeconds(1));
            r2 = await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, r0, "from B"));
        }
        else
        {
            r2 = await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, r0, "from B"));
            await w.Elapse(TimeSpan.FromSeconds(1));
            r1 = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r0, "from A"));
        }

        Assert.Equal(mergedFromIsNewer, r1.Changes[0].Hlc < r2.Changes[0].Hlc);
        var newer = mergedFromIsNewer ? r2.Value : r1.Value;
        await w.Heal(w.A, w.B);
        await w.Settle();
        var marker = Marker.Of("C046");
        var rM = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r1.Value, marker)
        {
            MergedFrom = new ValueList<EntityRef>([r2.Value]),
        })).Value;
        await w.Settle();
        Assert.Equal(new ContentProjection(Ids(rM), rM, false, false, false, false), (await w.Projections(w.B)).Content[page.Id]);

        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(rM), Reason));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(new ContentProjection(Ids(r1.Value, r2.Value), newer, true, false, false, false), (await w.Projections(site)).Content[page.Id]);
            var stub = (await w.Registers(site)).Revisions[rM.Id];
            Assert.True(stub.IsStub, $"X-6: the merge is a stub at {site}.");
            Assert.Equal(r1.Value.Id, stub.Parent);
            Assert.Equal(Ids(r2.Value), stub.MergedFrom);
        }

        await w.AssertNoTextAnywhere(marker);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-047 ---------------------------------------------------------------------------------

    // p: r0 -> r1; A deletes p seeing the heads {r1}; B expunges r1. The effective head is r0,
    // which the delete covers only as an ancestor of r1 through r1's stub: an engine that lost the
    // stub's edge would show p delete-conflicted. The delete record keeps naming r1.
    [CaseFact("C-047", "X-6", "P-5")]
    public async Task C047_the_observed_head_of_a_deleted_page_expunged_leaves_the_page_deleted_at_both_sites()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, r0) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var marker = Marker.Of("C047");
        var r1 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r0, marker))).Value;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Settle();
        var deletes = (await w.Registers(w.A)).Pages[page.Id].Deletes;
        Assert.Equal(Ids(r1), Assert.Single(deletes).DeletedHeads);
        Assert.Equal(new ContentProjection(Ids(r1), r1, false, true, false, false), (await w.Projections(w.B)).Content[page.Id]);

        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(r1), Reason));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(new ContentProjection(Ids(r0), r0, false, true, false, false), (await w.Projections(site)).Content[page.Id]);
            var registers = await w.Registers(site);
            Assert.Equal(deletes, registers.Pages[page.Id].Deletes);
            Assert.Equal(r0.Id, registers.Revisions[r1.Id].Parent);
        }

        await w.AssertNoTextAnywhere(marker);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-047: rule test of X-6 and P-5 -------------------------------------------------------

    // A deletes p seeing {r0} while B, partitioned, adds r1 on r0 (B does not see p deleted, so
    // its save writes no restore). After the heal p is delete-conflicted: r1 is not covered.
    // Expunging r1 leaves r0 the only effective head, covered by the delete: p is deleted again.
    // An engine that stored liveness instead of computing it from the graph and the purge set
    // would keep the conflict.
    [CaseFact("C-047", "X-6", "P-5")]
    public async Task C047_the_uncovered_head_of_a_delete_conflicted_page_expunged_leaves_the_page_deleted()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, r0) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        var r1 = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, r0, "unseen by the delete"))).Value;
        await w.Heal(w.A, w.B);
        await w.Settle();
        Assert.Equal(new ContentProjection(Ids(r1), r1, false, false, true, false), (await w.Projections(w.A)).Content[page.Id]);

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(r1), Reason));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(new ContentProjection(Ids(r0), r0, false, true, false, false), (await w.Projections(site)).Content[page.Id]);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-048 ---------------------------------------------------------------------------------

    // p: r0 -> r1, settled; partitioned, A expunges r1 while B adds r2 on r1. A receives r2 after
    // its purge: r2's scope is {r2, p}, neither purged, and its parent r1 is satisfied by the purge
    // set (D-2), so r2 applies at once. B receives the purge after r2 and reduces r1 to its stub.
    // The two sites give the two orders.
    [CaseFact("C-048", "X-6", "D-2")]
    public async Task C048_a_late_revision_naming_an_expunged_revision_as_its_parent_applies_and_is_the_head_at_both_sites()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, r0) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var marker = Marker.Of("C048");
        var r1 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r0, marker))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        var x = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(r1), Reason));
        var r2 = await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, r1, "late, on r1"));
        await w.Heal(w.A, w.B);

        (await w.Pull(w.A, w.B)).Got(r2.Changes[0])
            .AssertDisposition(ChangeDisposition.Applied, "r2 at A, after A purged its parent")
            .AssertMovedClock(true, "r2 at A");
        (await w.Replication(w.A)).AssertBufferEmpty();
        (await w.Pull(w.B, w.A)).Got(x.Changes[0]).AssertDisposition(ChangeDisposition.Applied, "the purge of r1 at B, after r2");

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(new ContentProjection(Ids(r2.Value), r2.Value, false, false, false, false), (await w.Projections(site)).Content[page.Id]);
            var registers = await w.Registers(site);
            Assert.True(registers.Revisions[r1.Id].IsStub, $"X-6: r1 is a stub at {site}.");
            Assert.Equal(r1.Id, registers.Revisions[r2.Value.Id].Parent);
            Assert.False(registers.Revisions[r2.Value.Id].IsStub);
        }

        await w.AssertNoTextAnywhere(marker);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-048: rule test of X-6 and D-2 -------------------------------------------------------

    // r1 (A) and r2 (B) conflict; partitioned again, A expunges r2 while B merges r2 into r1 as
    // rM. At A the merge arrives after the purge: its merged-from dependency r2 is satisfied by the
    // purge set and it applies at once, resolving the conflict. An engine that checked only the
    // first parent's dependency against the purge set would buffer it.
    [CaseFact("C-048", "X-6", "D-2")]
    public async Task C048_a_late_merge_naming_an_expunged_revision_as_merged_from_applies_at_once_and_is_the_only_head()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, r0) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.Cut(w.A, w.B);
        var r1 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r0, "from A"))).Value;
        var marker = Marker.Of("C048-merged");
        var r2 = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, r0, marker))).Value;
        await w.Heal(w.A, w.B);
        await w.Settle();
        await w.Cut(w.A, w.B);

        var x = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(r2), Reason));
        var rM = await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, r1, "merged")
        {
            MergedFrom = new ValueList<EntityRef>([r2]),
        });
        await w.Heal(w.A, w.B);

        (await w.Pull(w.A, w.B)).Got(rM.Changes[0]).AssertDisposition(ChangeDisposition.Applied, "the merge at A, after A purged its merged-from parent");
        (await w.Replication(w.A)).AssertBufferEmpty();
        (await w.Pull(w.B, w.A)).Got(x.Changes[0]).AssertDisposition(ChangeDisposition.Applied, "the purge of r2 at B, after the merge");

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(new ContentProjection(Ids(rM.Value), rM.Value, false, false, false, false), (await w.Projections(site)).Content[page.Id]);
            var registers = await w.Registers(site);
            Assert.True(registers.Revisions[r2.Id].IsStub, $"X-6: r2 is a stub at {site}.");
            Assert.Equal(Ids(r2), registers.Revisions[rM.Value.Id].MergedFrom);
        }

        await w.AssertNoTextAnywhere(marker);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-069 ---------------------------------------------------------------------------------

    // Setup (SetUpRevisionPurgedAfterBackup): p and r0 at A; a backup of A; then at A r1 on r0
    // (with the marker), a delete of p that observes {r1}, and r2 on r1 saved through the API, which
    // writes no restore, so p is delete-conflicted (r2 is not covered). Settled. B expunges r1: B's
    // copy of r1's AddRevision becomes a stub, its copies of the delete and of r2 stay whole. A is
    // restored from the backup as A#2, which holds p and r0 and none of r1, the delete or r2.
    // A#2 pulls B's stream through the purge x, then A's old stream (held by B, I-7) through r2:
    // x is applied and creates r1's stub; r1 arrives as a stub, a no-op that does not move the
    // clock; the delete and r2 apply, their dependency r1 satisfied by the purge set (D-2).
    [CaseFact("C-069", "X-6", "D-3", "P-4")]
    public async Task C069_a_restored_site_that_receives_a_revisions_purge_before_the_revision_and_its_child_ends_with_the_peers_heads_and_liveness()
    {
        await using var w = await SpecWorld.TwoSites();
        var s = await SetUpRevisionPurgedAfterBackup(w);
        var expected = new ContentProjection(Ids(s.R2), s.R2, false, false, true, false);
        Assert.Equal(expected, (await w.Projections(w.B)).Content[s.Page.Id]);

        var a2 = await RestoreAssertStoppedBeforeReplay(w, s.Backup);
        var report = await w.PullInOrder(a2, w.B, s.Purge, s.R2Added);

        report.Got(s.Purge).AssertDisposition(ChangeDisposition.Applied, "the purge of r1 at A#2, before r1 arrived");
        report.Got(s.R1Added).AssertDisposition(ChangeDisposition.NoOpStub, "r1's AddRevision, served as a stub").AssertMovedClock(false, "r1's stub");
        report.Got(s.Delete).AssertDisposition(ChangeDisposition.Applied, "the delete that observed r1, after r1's purge");
        report.Got(s.R2Added).AssertDisposition(ChangeDisposition.Applied, "r2, child of the purged r1");
        (await w.Replication(a2)).AssertBufferEmpty();

        var atB = await w.State(w.B);
        var atA2 = await w.State(a2);
        Assert.Equal(expected, atA2.Projections.Content[s.Page.Id]);
        Assert.Equal(atB.Projections.Content[s.Page.Id], atA2.Projections.Content[s.Page.Id]);
        Assert.Equal(RevisionsOf(atB.Registers, s.Page), RevisionsOf(atA2.Registers, s.Page));
        Assert.True(atA2.Registers.Revisions[s.R1.Id].IsStub, "X-6: the purge created r1's stub at A#2.");
        await w.AssertProjectionsMatchRecomputation(a2);

        await w.CompleteAssertOpen(a2, w.B);
        await w.AssertNoTextAnywhere(s.Marker);
        await w.AssertFreshOk(a2, w.B);
    }

    // ---- C-069: rule tests of X-6 and D-3 ------------------------------------------------------

    // The same setup; A#2 receives the purge x at each place in A's old stream r1, d, r2 (the four
    // interleavings of [x] with [r1, d, r2]). Where r1's stub arrives before x, it is a no-op all
    // the same (X-2) and r1 is then absent, so the delete and r2 wait for it (D-1) until x creates
    // the stub. In every order A#2 ends with B's graph, heads and liveness.
    [CaseTheory("C-069", "X-6", "D-3", "P-4")]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task C069_in_every_order_of_a_revisions_purge_against_the_revision_its_delete_and_its_child_the_restored_site_ends_with_the_peers_graph(int order)
    {
        await using var w = await SpecWorld.TwoSites();
        var s = await SetUpRevisionPurgedAfterBackup(w);
        var orders = Orders.Interleavings<ChangeRef>([s.Purge], [s.R1Added, s.Delete, s.R2Added]);
        Assert.Equal(4, orders.Count);

        var a2 = await RestoreAssertStoppedBeforeReplay(w, s.Backup);
        await w.Pull(a2, w.B, new PullSelection.InOrder(new ValueList<ChangeRef>(orders[order])));

        // The buffer is judged again in every exchange (T-4); a handshake makes sure a change that
        // waited for r1 has been judged after the purge arrived, whether or not the engine re-judges
        // its buffer within the exchange that brought the purge.
        await w.Handshake(a2, w.B);
        (await w.Disposition(a2, s.Purge)).AssertDisposition(ChangeDisposition.Applied, "the purge of r1 at A#2");
        (await w.Disposition(a2, s.R1Added)).AssertDisposition(ChangeDisposition.NoOpStub, "r1's AddRevision, served as a stub");
        (await w.Disposition(a2, s.Delete)).AssertDisposition(ChangeDisposition.Applied, "the delete that observed r1");
        (await w.Disposition(a2, s.R2Added)).AssertDisposition(ChangeDisposition.Applied, "r2, child of r1");
        (await w.Replication(a2)).AssertBufferEmpty();
        var atB = await w.State(w.B);
        var atA2 = await w.State(a2);
        Assert.Equal(new ContentProjection(Ids(s.R2), s.R2, false, false, true, false), atA2.Projections.Content[s.Page.Id]);
        Assert.Equal(atB.Projections.Content[s.Page.Id], atA2.Projections.Content[s.Page.Id]);
        Assert.Equal(RevisionsOf(atB.Registers, s.Page), RevisionsOf(atA2.Registers, s.Page));
        await w.AssertProjectionsMatchRecomputation(a2);

        await w.CompleteAssertOpen(a2, w.B);
        await w.AssertFreshOk(a2, w.B);
    }

    // D-3's one exception: a stub created by a purge may name a parent that has not arrived. p and
    // r0 at A; a backup of A; r1 on r0 at A; r2 on r1 at B; B expunges r2. A#2, restored from the
    // backup, pulls B's stream through the purge: r2's AddRevision arrives as a stub (no-op), then
    // the purge, which creates r2's stub naming r1, which A#2 does not hold yet. The purge is
    // applied, not buffered; r1 is absent from the graph, so r0 is the only effective head. When
    // r1 arrives from A's old stream it applies, and the heads are recomputed: r1, whose only
    // descendant is the purged r2.
    [CaseFact("C-069", "X-6", "D-3", "P-4")]
    public async Task C069_a_purge_whose_stub_names_a_parent_that_has_not_arrived_is_applied_at_once_and_the_graph_completes_when_the_parent_arrives()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, r0) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var r1 = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r0, "from A"));
        await w.Settle();
        var marker = Marker.Of("C069-parent-absent");
        var r2 = await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, r1.Value, marker));
        await w.Settle();
        var x = await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(r2.Value), Reason));
        await w.Settle();
        var expected = new ContentProjection(Ids(r1.Value), r1.Value, false, false, false, false);
        Assert.Equal(expected, (await w.Projections(w.B)).Content[page.Id]);

        var a2 = await RestoreAssertStoppedBeforeReplay(w, backup);
        var first = await w.PullThrough(a2, w.B, x.Changes[0]);

        first.Got(r2.Changes[0]).AssertDisposition(ChangeDisposition.NoOpStub, "r2's AddRevision, served as a stub").AssertMovedClock(false, "r2's stub");
        var applied = first.Got(x.Changes[0]).AssertDisposition(ChangeDisposition.Applied, "the purge of r2, whose parent r1 has not arrived");
        Assert.Null(applied.Buffered);
        (await w.Replication(a2)).AssertBufferEmpty();
        var waiting = await w.Registers(a2);
        Assert.False(waiting.Revisions.ContainsKey(r1.Value.Id), "D-3: r1 has not arrived at A#2.");
        var stub = waiting.Revisions[r2.Value.Id];
        Assert.True(stub.IsStub, "X-6: the purge creates r2's stub where r2 is not.");
        Assert.Equal(r1.Value.Id, stub.Parent);
        Assert.Equal(new ContentProjection(Ids(r0), r0, false, false, false, false), (await w.Projections(a2)).Content[page.Id]);
        await w.AssertProjectionsMatchRecomputation(a2);

        (await w.PullThrough(a2, w.B, r1.Changes[0])).Got(r1.Changes[0]).AssertDisposition(ChangeDisposition.Applied, "r1, the stub's parent, arriving last");
        Assert.Equal(expected, (await w.Projections(a2)).Content[page.Id]);
        Assert.Equal(RevisionsOf(await w.Registers(w.B), page), RevisionsOf(await w.Registers(a2), page));
        await w.AssertProjectionsMatchRecomputation(a2);

        await w.CompleteAssertOpen(a2, w.B);
        await w.AssertNoTextAnywhere(marker);
        await w.AssertFreshOk(a2, w.B);
    }

    // ---- C-099 ---------------------------------------------------------------------------------

    // p: r0 -> r1, settled; partitioned, A expunges p and B expunges r1. A receives r1's purge after
    // p's: r1 is not yet in the purge set there, so the purge is applied (X-1), and it creates no
    // stub row, its page being purged (X-6). B receives p's purge after r1's: p's purge removes the
    // stub row with the rest (X-5). The two sites give the two orders.
    [CaseFact("C-099", "X-6", "X-5", "X-1")]
    public async Task C099_a_page_purged_at_one_site_while_one_of_its_revisions_is_expunged_at_the_other_leaves_both_purge_rows_and_no_stub_row()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var pageMarker = Marker.Of("C099-page");
        var revisionMarker = Marker.Of("C099-revision");
        var (_, page, r0) = await w.CreateProjectWithPageAssertCommitted(w.A, text: pageMarker);
        var r1 = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r0, revisionMarker));
        await w.Settle();
        var stub = new RevisionStub(r1.Value, new RevisionGraphFields(page, r0.Id, ValueSet<EntityId>.Empty), r1.Changes[0].Hlc, r1.Changes[0].Coordinates);
        await w.Cut(w.A, w.B);

        var pagePurge = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason));
        var revisionPurge = await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(r1.Value), Reason));
        Assert.True((await w.Registers(w.B)).Revisions[r1.Value.Id].IsStub, "Setup: B holds r1's stub before p's purge arrives.");
        await w.Heal(w.A, w.B);

        (await w.Pull(w.A, w.B)).Got(revisionPurge.Changes[0])
            .AssertDisposition(ChangeDisposition.Applied, "r1's purge at A, where its page is already purged: r1 was not yet in the purge set");
        await AssertBothPurgedAndNoRowOfThePage(w, w.A, page, r1.Value, stub);
        (await w.Pull(w.B, w.A)).Got(pagePurge.Changes[0])
            .AssertDisposition(ChangeDisposition.Applied, "p's purge at B, where r1 is a stub");
        await AssertBothPurgedAndNoRowOfThePage(w, w.B, page, r1.Value, stub);

        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            await AssertBothPurgedAndNoRowOfThePage(w, site, page, r1.Value, stub);
        }

        await w.AssertNoTextAnywhere(pageMarker);
        await w.AssertNoTextAnywhere(revisionMarker);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-099: rule tests of X-6 and X-5 ------------------------------------------------------

    // A expunges r1 and both sites hold its stub; later B expunges p. B's own purge of p removes the
    // stub row it holds, and A, receiving p's purge, removes its stub too: the same rows as the
    // other order (X-6, last sentence).
    [CaseFact("C-099", "X-6", "X-5")]
    public async Task C099_a_revision_expunged_and_later_its_page_leaves_no_stub_row_at_either_site()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, r0) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var r1 = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r0, "second"));
        await w.Settle();
        var stub = new RevisionStub(r1.Value, new RevisionGraphFields(page, r0.Id, ValueSet<EntityId>.Empty), r1.Changes[0].Hlc, r1.Changes[0].Coordinates);

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(r1.Value), Reason));
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.True((await w.Registers(site)).Revisions[r1.Value.Id].IsStub, $"Setup: {site} holds r1's stub.");
        }

        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page), Reason));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            await AssertBothPurgedAndNoRowOfThePage(w, site, page, r1.Value, stub);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // X-6: a single attachment may be purged, by expunge. Its row goes and its change becomes a
    // stub (X-5); the page, its revisions and its projections are left as they were. The marker
    // is in the file name, a column of the row: the attachment's bytes are a blob, which X-5
    // leaves unreferenced for the collector (K-5, phase 1A).
    [CaseFact("C-099", "X-6", "X-5")]
    public async Task C099_a_single_attachment_expunged_leaves_no_row_of_it_a_stub_of_its_change_and_its_page_as_it_was()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var marker = Marker.Of("C099-attachment");
        var attachment = await w.ActAssertCommitted(new AddAttachment(w.B, w.Admin, page, marker + ".txt", "attached bytes"));
        await w.Settle();
        var original = await AssertStoredEnvelope(w, w.A, attachment.Changes[0]);
        var before = await w.State(w.A);
        Assert.Equal(marker + ".txt", before.Registers.Attachments[attachment.Value.Id].FileName);

        var x = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(attachment.Value), Reason));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var after = await w.State(site);
            Assert.False(after.Registers.Attachments.ContainsKey(attachment.Value.Id), $"X-5: the attachment's row is gone at {site}.");
            Assert.False(after.Projections.AttachmentIsDeleted.ContainsKey(attachment.Value.Id), $"The purged attachment has no liveness at {site}.");
            Assert.True(after.Registers.PurgeSet.ContainsKey(attachment.Value.Id), $"X-6: the attachment is in the purge set at {site}.");
            Assert.Equal(before.Registers.Pages[page.Id], after.Registers.Pages[page.Id]);
            Assert.Equal(RevisionsOf(before.Registers, page), RevisionsOf(after.Registers, page));
            Assert.Equal(before.Projections.Content[page.Id], after.Projections.Content[page.Id]);
            AssertStoredAsStubOf(await w.StoredChange(site, attachment.Changes[0]), original, $"the attachment's creation at {site}");
            Assert.Equal(StoredForm.Whole, (await w.StoredChange(site, x.Changes[0]))?.Form);
        }

        await w.AssertNoTextAnywhere(marker);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- helpers -------------------------------------------------------------------------------

    private static async Task<RevisionPurgedAfterBackup> SetUpRevisionPurgedAfterBackup(SpecWorld w)
    {
        await w.Settle();
        var (_, page, r0) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var marker = Marker.Of("C069");
        var r1 = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r0, marker));
        var delete = await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        var r2 = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r1.Value, "child, saved through the API") { ThroughEditor = false });
        await w.Settle();
        Assert.Equal(new ValueSet<EntityId>([r1.Value.Id]), Assert.Single((await w.Registers(w.B)).Pages[page.Id].Deletes).DeletedHeads);
        var x = await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(r1.Value), Reason));
        await w.Settle();
        Assert.Equal(StoredForm.Stub, (await w.StoredChange(w.B, r1.Changes[0]))?.Form);
        Assert.Equal(StoredForm.Whole, (await w.StoredChange(w.B, delete.Last()))?.Form);
        Assert.Equal(StoredForm.Whole, (await w.StoredChange(w.B, r2.Changes[0]))?.Form);
        return new RevisionPurgedAfterBackup(page, r1.Value, r1.Changes[0], delete.Last(), r2.Value, r2.Changes[0], x.Changes[0], marker, backup);
    }

    private static async Task AssertBothPurgedAndNoRowOfThePage(SpecWorld w, SiteRef site, EntityRef page, EntityRef revision, RevisionStub stub)
    {
        var registers = await w.Registers(site);
        Assert.True(registers.PurgeSet.ContainsKey(page.Id), $"X-1: p is in the purge set at {site}.");
        Assert.True(registers.PurgeSet.ContainsKey(revision.Id), $"X-1: r1 is in the purge set at {site}.");
        Assert.Equal(stub, registers.PurgeSet[revision.Id].Stub);
        Assert.False(registers.Pages.ContainsKey(page.Id), $"X-5: no row of p is left at {site}.");
        Assert.Empty(RevisionsOf(registers, page));
        Assert.False(registers.Revisions.ContainsKey(revision.Id), $"X-6: no stub row of r1 exists at {site}, its page being purged.");
    }

    private static ValueList<RevisionView> RevisionsOf(RegisterState registers, EntityRef owner) =>
        new(registers.Revisions.Values.Where(v => v.Owner == owner).OrderBy(v => v.Revision));

    private static SiteRef Site(SpecWorld w, string name) => name == "A" ? w.A : w.B;

    private static ValueSet<EntityId> Ids(params EntityRef[] revisions) => new(revisions.Select(r => r.Id));

    private static async Task<ChangeEnvelope> AssertStoredEnvelope(SpecWorld w, SiteRef site, ChangeRef change)
    {
        var stored = await w.StoredChange(site, change);
        Assert.True(stored is not null, $"Setup: {site} stores the change at {change.Coordinates}.");
        return stored!.Envelope;
    }

    /// <summary>
    /// The change's row is still in the log at its coordinates, as a stub: marked, keeping the
    /// identifier, coordinates, HLC, creation time, entity, purge scope, operation and, for a
    /// revision, its graph fields, and nothing else (X-2, X-5, X-6).
    /// </summary>
    private static StoredChange AssertStoredAsStubOf(StoredChange? stored, ChangeEnvelope original, string what)
    {
        Assert.True(stored is not null, $"X-5: {what} keeps its row in the log as a stub, so that sequences stay gap-free (T-1), but the row is gone.");
        Assert.True(stored!.Form == StoredForm.Stub, $"X-5: {what} is replaced by a stub, but it is stored {stored.Form}.");
        var e = stored.Envelope;
        Assert.True(e.IsStub, $"X-2: the stub of {what} is marked as one.");
        Assert.Equal(
            (original.Id, original.Coordinates, original.Hlc, original.CreatedAt, original.EntityType, original.EntityId, original.Operation),
            (e.Id, e.Coordinates, e.Hlc, e.CreatedAt, e.EntityType, e.EntityId, e.Operation));
        Assert.Equal(original.PurgeScope, e.PurgeScope);
        Assert.Equal(original.RevisionGraph, e.RevisionGraph);
        Assert.Null(e.Payload);
        Assert.Null(e.ActorId);
        Assert.Empty(e.Dependencies);
        Assert.Empty(e.BlobHashes);
        return stored;
    }

    /// <summary>
    /// Restores A from a backup with the peer reachable, stopping before the replay, asserts that it
    /// stopped there, and returns the new instance, which then receives the streams in the order the
    /// test pulls them.
    /// </summary>
    private static async Task<SiteRef> RestoreAssertStoppedBeforeReplay(SpecWorld w, BackupRef backup)
    {
        var report = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(RestoreStep.Adopted, report.Step);
        return report.Instance;
    }

    private sealed record RevisionPurgedAfterBackup(
        EntityRef Page,
        EntityRef R1,
        ChangeRef R1Added,
        ChangeRef Delete,
        EntityRef R2,
        ChangeRef R2Added,
        ChangeRef Purge,
        string Marker,
        BackupRef Backup);
}
