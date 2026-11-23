using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Spec.P0_15;

// Rules G-4 (one vector per chunk and space, chosen by the origin site of the source), G-5
// (embeddable is a predicate: current, live, a lexically active generation with at least one
// chunk, and a project policy allowing an eligible profile of the space; a site computes vectors
// only with the exact profile it runs, and only if the policy allows it; an external profile never
// shares a space with a built-in one) and G-7 (no site waits for another's vectors for ever: the
// reconciler re-decides periodically, and an embeddable source still without vectors once the
// origin's backlog has passed it is embedded locally after a grace period), with D-4.
// - C-038 (G-4): the worked example is in Spec/Support/Examples. Rule test: a site that is not the
//   origin publishing its own set after it holds the origin's keeps the origin's.
// - C-063 (G-7): the origin retires the space, cuts over to another, or is restored to before it
//   served the space, after the peer began waiting for its vectors; the peer queues the source.
//   The real reconciler job and the backlog figures are phase 2. The test of the Site row as the
//   place of the hint is in Spec/P0-9/SchemaTests.cs.
// - C-073 (D-4, G-7): a source deleted and restored at the peer while the origin's set is in
//   flight; the set is discarded and the reconciler replaces it. Phase 2: the real backlog and job.
// - C-107 (G-5): two profiles of one space, one allowed by a restricted project; a site running the
//   other never queues the project's source; the allowed one retired; an external profile's space.
//   Phase 2: that the router never sends the text. Rule tests of G-5: eligibility, and the
//   currency, liveness and chunks of the source.
// The reconciler's grace period and the timeout for an unreachable origin are both one hour by
// default; a test that needs the peer to stop waiting lets 1 h 1 min pass on every clock and then
// exchanges a handshake, so whichever condition the reconciler reads holds.
public sealed class EmbeddingReconcilerTests
{
    private static readonly TimeSpan PastGracePeriod = TimeSpan.FromHours(1) + TimeSpan.FromMinutes(1);

    // ---- C-038: rule test of G-4 ---------------------------------------------------------------

    // r originates at A. A's set reaches B before B's own embedding job publishes for the same
    // generation and space. Whether B's job publishes or not, both sites end with A's vectors: at
    // B the origin's row wins over B's own, and a set of B's that reaches A changes nothing there.
    [CaseTheory("C-038", "G-4")]
    [InlineData("A")]
    [InlineData("B")]
    public async Task C038_a_site_that_is_not_the_origin_and_already_holds_the_origins_vectors_keeps_them_when_its_own_job_embeds_the_same_chunks(string lowerSite)
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier(lowerSite);
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var siteA = (await w.Replication(w.A)).Site;
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first", "second"))).Value;
        await w.Settle();
        var fromA = (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g.Generation, d.Space, vectorSeed: 1)).Last();
        await w.Settle();
        var originsAtB = await VectorsOf(w, w.B, d.Space, g.OutputHash);
        AssertSetup(originsAtB.Count == 2 && originsAtB.All(v => v.OriginSiteId == siteA), "B to hold A's vectors before its own job runs");

        var byB = await w.Act(new PublishEmbeddings(w.B, w.Jobs, d.Revision, d.Page, g.Generation, d.Space) { VectorSeed = 2 });
        await w.Settle();

        var atA = await VectorsOf(w, w.A, d.Space, g.OutputHash);
        Assert.Equal(2, atA.Count);
        Assert.All(atA, v => Assert.Equal(siteA, v.OriginSiteId));
        Assert.All(atA, v => Assert.Equal(fromA.Coordinates, v.Origin));
        Assert.Equal(atA, await VectorsOf(w, w.B, d.Space, g.OutputHash));
        if (byB.IsCommitted && byB.Changes.Count != 0)
        {
            (await w.Disposition(w.A, byB.Last())).AssertDisposition(ChangeDisposition.Superseded, "B's set at A, which holds the origin's");
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-063 ---------------------------------------------------------------------------------

    // Both sites serve s; A, r's origin, publishes g and the world settles, so B holds g and waits
    // for A's vectors, which A has not published. A then retires s; or cuts over to s2 (warming it,
    // embedding r there, and making it active); or is restored from a backup taken before it
    // served s, so that the restored instance serves nothing and re-asserts its Site row. Every
    // site then sees that A no longer serves s, and once the grace period has passed and B has
    // heard from A, B's reconciler queues r for local embedding in s.
    [CaseTheory("C-063", "G-7")]
    [InlineData("retired")]
    [InlineData("cut over")]
    [InlineData("restored")]
    public async Task C063_when_the_origin_stops_serving_the_space_after_the_peer_began_waiting_for_its_vectors_the_peer_embeds_locally(string change)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w);
        var (s2, profile2) = await CreateSpaceAssertCommitted(w, w.A, OtherSpaceSpec, "Other embedding");
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Active));
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Active));
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first", "second"))).Value;
        await w.Settle();
        AssertSetup((await VectorsOf(w, w.B, d.Space, g.OutputHash)).Count == 0, "B to hold no vector of r, waiting for A's");

        var origin = w.A;
        switch (change)
        {
            case "retired":
                await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Retired));
                break;
            case "cut over":
                await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, s2, profile2, EmbeddingSpaceRole.Warming));
                await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g.Generation, s2);
                await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, s2, profile2, EmbeddingSpaceRole.Active));
                break;
            default:
                await w.Elapse(TimeSpan.FromMinutes(1));
                var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
                AssertSetup(restored.Step == RestoreStep.Open, "A's restored instance to replay and open");
                origin = restored.Instance;
                break;
        }

        await w.Settle();
        foreach (var site in new[] { origin, w.B })
        {
            var served = (await w.Registers(site)).SiteRows[siteA].ServedEmbeddingSpaces.Value;
            Assert.DoesNotContain(d.Space, served);
            if (change == "cut over")
            {
                Assert.Contains(s2, served);
            }
        }

        await w.Elapse(PastGracePeriod);
        await w.Handshake(w.B, origin);
        var report = await w.RunJob(w.B, SiteJob.EmbeddingReconciler);

        var due = new SourceInSpace(d.Revision, d.Space);
        Assert.Contains(due, report.QueuedForLocalEmbedding);
        Assert.Contains(due, (await w.Derived(w.B)).DueForLocalEmbedding);
        await w.AssertFreshOk(origin, w.B);
    }

    // ---- C-073 ---------------------------------------------------------------------------------

    // A, r's origin, embeds g (e). B deletes p just before e arrives: step 4 discards e. Within a
    // minute B restores p, so r is embeddable at B again with no vector there, and A will not
    // publish the set again. Right after the restore B's reconciler must still wait: r did not
    // originate at B, A serves the space, was reached half a minute ago and has embedded r (its
    // backlog passed r only just now), so the grace period of G-7 has not run; the discarded set
    // and the brief delete give no reason to stop waiting. Past the grace period, after an
    // exchange, B's reconciler queues r, and B's own embedding fills it.
    // G-4 decides between sets that meet at one site and is no claim across sites: afterwards A
    // holds its own vectors and B those it computed, which is correct, so nothing is compared.
    [CaseFact("C-073", "D-4", "G-7")]
    public async Task C073_a_set_discarded_while_its_source_was_briefly_deleted_at_the_peer_is_replaced_by_the_peers_reconciler()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var siteB = (await w.Replication(w.B)).Site;
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first", "second"))).Value;
        await w.Settle();
        var e = (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g.Generation, d.Space)).Last();

        await w.ActAssertCommitted(new Delete(w.B, w.Admin, d.Page));
        (await w.PullThrough(w.B, w.A, e)).Got(e).AssertDisposition(ChangeDisposition.Discarded(4), "A's set at B, its source deleted there");
        await w.Elapse(TimeSpan.FromSeconds(30));
        await w.ActAssertCommitted(new Restore(w.B, w.Admin, d.Page));
        AssertSetup((await w.Projections(w.B)).Sources[d.Revision.Id].EmbeddableIn.Contains(d.Space), "r to be embeddable at B again");
        AssertSetup((await VectorsOf(w, w.B, d.Space, g.OutputHash)).Count == 0, "B to hold no vector of r");
        var due = new SourceInSpace(d.Revision, d.Space);
        await AssertNotQueued(w, w.B, due, "the origin serves the space and embedded r, and the grace period has not passed (G-7)");

        await w.Elapse(PastGracePeriod);
        await w.Handshake(w.B, w.A);
        var report = await w.RunJob(w.B, SiteJob.EmbeddingReconciler);

        Assert.Contains(due, report.QueuedForLocalEmbedding);
        Assert.Contains(due, (await w.Derived(w.B)).DueForLocalEmbedding);
        await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, g.Generation, d.Space, vectorSeed: 2);
        var filled = await VectorsOf(w, w.B, d.Space, g.OutputHash);
        Assert.Equal(2, filled.Count);
        Assert.All(filled, v => Assert.Equal(siteB, v.OriginSiteId));
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-107 ---------------------------------------------------------------------------------

    // prof1 and prof2 are built-in embedding profiles of one space s. P is restricted and allows
    // prof1 only; r of a page in P originates at A. A runs prof2 and B runs prof1. r is embeddable
    // in s (an eligible profile of s is allowed), but A may not compute its vectors: its reconciler
    // never queues r, before or after the grace period, though A is r's origin. B's does, once the
    // grace period has passed, and B's set is applied at A, which may hold what it may not compute.
    // Then prof1 is retired: r is embeddable in s nowhere, and after each site's reconciler no
    // vector of r is left and nothing is queued.
    [CaseFact("C-107", "G-5")]
    public async Task C107_a_site_running_a_profile_the_restricted_project_does_not_allow_never_embeds_its_source_and_retiring_the_allowed_profile_removes_its_vectors()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (space, allowed) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "Allowed embedding");
        var other = (await w.ActAssertCommitted(new CreateModelProfile(
            w.A, w.Admin, new ModelProfileSpec("Other embedding", ModelRole.Embedding, ModelBackend.Builtin, SpaceSpec.ModelIdentity) { EmbeddingSpace = space }))).Value;
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.A);
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "restricted", "Restricted"))).Value;
        await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = true }));
        await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectModelPolicyEntry(project, allowed, true)));
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"))).Value;
        var g = (await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("first", "second"))).Value;
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, other, EmbeddingSpaceRole.Active));
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, space, allowed, EmbeddingSpaceRole.Active));
        await w.Settle();
        var due = new SourceInSpace(page.Revision, space);

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Contains(space, (await w.Projections(site)).Sources[page.Revision.Id].EmbeddableIn);
        }

        await AssertNotQueued(w, w.A, due, "A runs a profile the project does not allow (G-5)");
        await w.Elapse(PastGracePeriod);
        await w.Handshake(w.B, w.A);
        await AssertNotQueued(w, w.A, due, "A runs a profile the project does not allow, however long B has waited (G-5)");
        Assert.Contains(due, (await w.RunJob(w.B, SiteJob.EmbeddingReconciler)).QueuedForLocalEmbedding);

        var fromB = (await EmbedAssertCommitted(w, w.B, page.Revision, page.Page, g.Generation, space)).Last();
        await w.Settle();
        (await w.Disposition(w.A, fromB)).AssertDisposition(ChangeDisposition.Applied, "B's set at A: holding vectors needs only an allowed eligible profile");

        await w.ActAssertCommitted(new UpdateModelProfile(w.A, w.Admin, allowed) { IsRetired = true });
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.DoesNotContain(space, (await w.Projections(site)).Sources[page.Revision.Id].EmbeddableIn);
            var report = await w.RunJob(site, SiteJob.EmbeddingReconciler);
            Assert.DoesNotContain(due, report.QueuedForLocalEmbedding);
            Assert.DoesNotContain(due, (await w.Derived(site)).DueForLocalEmbedding);
            Assert.True((await VectorsOf(w, site, space, g.OutputHash)).Count == 0, $"G-5: the reconciler removes the vectors of a source no longer embeddable, at {site}.");
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // An external space whose endpoint identity is the very string a built-in space has as its
    // model file hash, with the same settings, is another space; so is one with a real endpoint
    // identity. An external profile is not verified by default.
    [CaseFact("C-107", "G-5")]
    public async Task C107_an_external_profile_never_has_a_built_in_profiles_space_and_is_unverified_by_default()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var builtin = (await w.ActAssertCommitted(new CreateEmbeddingSpace(w.A, w.Admin, SpaceSpec))).Value;
        var sameStrings = (await w.ActAssertCommitted(new CreateEmbeddingSpace(w.A, w.Admin, SpaceSpec with { Backend = ModelBackend.External }))).Value;
        var endpoint = (await w.ActAssertCommitted(new CreateEmbeddingSpace(
            w.A, w.Admin, new EmbeddingSpaceSpec(ModelBackend.External, "https://embeddings.example/v1", SpaceSpec.Settings, SpaceSpec.Dimensions)))).Value;
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(
            w.A, w.Admin, new ModelProfileSpec("External embedding", ModelRole.Embedding, ModelBackend.External, "https://embeddings.example/v1") { EmbeddingSpace = endpoint }))).Value;
        await w.Settle();

        Assert.NotEqual(builtin, sameStrings);
        Assert.NotEqual(builtin, endpoint);
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.False((await w.Registers(site)).ModelProfiles[profile.Id].IdentityVerified.Value, $"G-5: an external profile is unverified by default, at {site}.");
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-107: rule tests of G-5 --------------------------------------------------------------

    // One external (unverified) profile of an external space. P1 is unrestricted; P2 is restricted
    // and allows the profile; P3 is restricted and allows nothing. A page of each has a generation.
    // Eligible means not retired and, for a restricted project, verified: so the source of P1 is
    // embeddable in the space and those of P2 and P3 are not. Once the profile's identity is
    // verified, P2's is too; once the profile is retired, none is. At both sites.
    [CaseFact("C-107", "G-5")]
    public async Task C107_an_eligible_profile_is_one_not_retired_and_for_a_restricted_project_verified_and_a_restricted_project_allowing_none_is_embeddable_nowhere()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (space, profile) = await CreateSpaceAssertCommitted(
            w, w.A, new EmbeddingSpaceSpec(ModelBackend.External, "https://embeddings.example/v1", "mean-pooling", 4), "External embedding");
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.A);
        var sources = new List<EntityRef>();
        foreach (var (key, restricted, allows) in new[] { ("open", false, false), ("allowing", true, true), ("closed", true, false) })
        {
            var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, key, key))).Value;
            if (restricted)
            {
                await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = true }));
            }

            if (allows)
            {
                await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectModelPolicyEntry(project, profile, true)));
            }

            var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"))).Value;
            await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("some text"));
            sources.Add(page.Revision);
        }

        await w.Settle();
        await AssertEmbeddable(w, space, (sources[0], true), (sources[1], false), (sources[2], false));

        await w.ActAssertCommitted(new UpdateModelProfile(w.B, w.Admin, profile) { IdentityVerified = true });
        await w.Settle();
        await AssertEmbeddable(w, space, (sources[0], true), (sources[1], true), (sources[2], false));

        await w.ActAssertCommitted(new UpdateModelProfile(w.A, w.Admin, profile) { IsRetired = true });
        await w.Settle();
        await AssertEmbeddable(w, space, (sources[0], false), (sources[1], false), (sources[2], false));
        await w.AssertFreshOk(w.A, w.B);
    }

    // In an unrestricted project with a built-in space: a revision whose generation has no chunk is
    // not embeddable, though that generation is lexically active and its output hash is the hash of
    // the empty output; nor is one with no generation. A revision with chunks is, until a newer
    // revision supersedes it; the newer one, with chunks, is, until its page is deleted, and again
    // once it is restored; likewise until its project is deleted, and again once restored. An
    // attachment with chunks is its own current source while it is not deleted. At both sites.
    [CaseFact("C-107", "G-5")]
    public async Task C107_a_source_is_embeddable_only_while_it_is_current_and_live_and_its_lexically_active_generation_has_a_chunk()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w);
        var empty = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, d.Project, "Empty", "Empty"))).Value;
        var bare = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, d.Project, "Bare", "Bare"))).Value;
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, empty.Page, "notes.txt", "attached bytes"))).Value;
        await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first text"));
        var emptyGeneration = (await PublishAssertCommitted(w, w.A, empty.Revision, empty.Page, d.Configuration, Chunks())).Value;
        await PublishAssertCommitted(w, w.A, attachment, empty.Page, d.Configuration, Chunks("attached text"));
        await w.Settle();

        Assert.Equal(GenerationOutput.EmptyOutputHash, emptyGeneration.OutputHash);
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(emptyGeneration.Generation, (await w.Projections(site)).Sources[empty.Revision.Id].LexicallyActiveGeneration);
        }

        await AssertEmbeddable(w, d.Space, (d.Revision, true), (empty.Revision, false), (bare.Revision, false), (attachment, true));

        var r2 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "second text"))).Value;
        await PublishAssertCommitted(w, w.A, r2, d.Page, d.Configuration, Chunks("second text"));
        await w.Settle();
        await AssertEmbeddable(w, d.Space, (d.Revision, false), (r2, true));

        foreach (var target in new[] { d.Page, attachment, d.Project })
        {
            await w.ActAssertCommitted(new Delete(w.B, w.Admin, target));
            await w.Settle();
            var affected = target == attachment ? attachment : r2;
            await AssertEmbeddable(w, d.Space, (affected, false));
            await w.ActAssertCommitted(new Restore(w.B, w.Admin, target));
            await w.Settle();
            await AssertEmbeddable(w, d.Space, (affected, true));
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- Helpers -------------------------------------------------------------------------------

    private static async Task AssertNotQueued(SpecWorld w, SiteRef site, SourceInSpace due, string why)
    {
        var report = await w.RunJob(site, SiteJob.EmbeddingReconciler);
        Assert.False(report.QueuedForLocalEmbedding.Contains(due), $"{site}'s reconciler queued {due.Source} for local embedding, but {why}.");
        Assert.DoesNotContain(due, (await w.Derived(site)).DueForLocalEmbedding);
    }

    private static async Task AssertEmbeddable(SpecWorld w, EntityRef space, params (EntityRef Source, bool Embeddable)[] expected)
    {
        foreach (var site in new[] { w.A, w.B })
        {
            var sources = (await w.Projections(site)).Sources;
            foreach (var (source, embeddable) in expected)
            {
                var actual = sources.TryGetValue(source.Id, out var projection) && projection.EmbeddableIn.Contains(space);
                Assert.True(
                    actual == embeddable,
                    $"G-5: at {site} {source} should {(embeddable ? string.Empty : "not ")}be embeddable in {space}.");
            }
        }
    }
}
