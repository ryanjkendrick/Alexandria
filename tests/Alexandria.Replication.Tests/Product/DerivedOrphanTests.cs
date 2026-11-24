using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// An orphan (X-2) has no project whose policy could allow a profile: it is embeddable in no
// space (G-5; decision 44), and the four uses of the predicate agree: step 4 of D-4, the
// reconciler, a local embedding and a cut-over.
public sealed class DerivedOrphanTests
{
    // Decision 44 (G-5): an orphan is embeddable in no space. A page of a restricted project is moved
    // at B into another restricted project that A purges meanwhile; orphaned at both sites, it does
    // not become embeddable under an unverified external profile, is queued nowhere, and A's
    // embedding of it is refused.
    [Fact]
    public async Task An_orphan_of_restricted_projects_is_embeddable_in_no_space_and_embedded_nowhere()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, verified) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "Built-in");
        var externalSpec = new EmbeddingSpaceSpec(ModelBackend.External, "https://embeddings.example/v1", "mean-pooling", 4);
        var external = (await w.ActAssertCommitted(new CreateEmbeddingSpace(w.A, w.Admin, externalSpec))).Value;
        var unverified = (await w.ActAssertCommitted(new CreateModelProfile(
            w.A, w.Admin, new ModelProfileSpec("External", ModelRole.Embedding, ModelBackend.External, externalSpec.ModelIdentity) { EmbeddingSpace = external }))).Value;
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.A);
        var from = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "restricted", "Restricted"))).Value;
        var into = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "target", "Target"))).Value;
        foreach (var project in new[] { from, into })
        {
            await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = true }));
            await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectModelPolicyEntry(project, verified, true)));
            await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectModelPolicyEntry(project, unverified, true)));
        }

        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, from, "Secret", "Secret text"))).Value;
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            await w.ActAssertCommitted(new SetEmbeddingRole(site, w.Admin, external, unverified, EmbeddingSpaceRole.Active));
        }

        var g = (await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("Secret text"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new Move(w.B, w.Admin, page.Page, into));
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(into), "removed"));
        await w.Heal(w.A, w.B);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            AssertSetup((await w.Report(site)).Orphaned.Contains(page.Page), $"the page orphaned at {site}");
            var source = (await w.Projections(site)).Sources[page.Revision.Id];
            Assert.True(source.IsCurrent && source.IsLive, $"Setup: the orphan's revision is current and live at {site}.");
            Assert.Empty(source.EmbeddableIn);
            var reconciled = await w.RunJob(site, SiteJob.EmbeddingReconciler);
            Assert.DoesNotContain(reconciled.QueuedForLocalEmbedding, q => q.Source == page.Revision);
        }

        var embedded = await w.Act(new PublishEmbeddings(w.A, w.Jobs, page.Revision, page.Page, g.Generation, external));
        embedded.AssertRefused(RefusalKind.Invalid);
    }

    // Decision 44 (G-5): vectors held of a source before it was orphaned are removed by the
    // reconciler, a set of it computed before the orphaning is discarded at step 4 where it arrives
    // after it, and a cut-over does not wait for it. Cut off, A embeds a page's text; B moves the
    // page into a project A purges meanwhile, and embeds it there.
    [Fact]
    public async Task The_vectors_of_a_source_held_before_it_was_orphaned_go_and_a_set_arriving_after_is_discarded_at_step_4()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var other = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "other", "Other"))).Value;
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("text"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g.Generation, d.Space);
        AssertSetup((await VectorsOf(w, w.A, d.Space, g.OutputHash)).Count == 1, "A to hold g's vector before the orphaning");
        await w.ActAssertCommitted(new Move(w.B, w.Admin, d.Page, other));
        var fromB = (await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, g.Generation, d.Space, vectorSeed: 1)).Last();
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(other), "removed"));
        await w.Heal(w.A, w.B);
        (await w.Pull(w.A, w.B)).Got(fromB).AssertDisposition(ChangeDisposition.Discarded(4), "B's set of the orphan, judged at A after the orphaning");
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            AssertSetup((await w.Report(site)).Orphaned.Contains(d.Page), $"the page orphaned at {site}");
            var reconciled = await w.RunJob(site, SiteJob.EmbeddingReconciler);
            Assert.Contains(new SourceInSpace(d.Revision, d.Space), reconciled.VectorsRemoved);
            Assert.Empty(await VectorsOf(w, site, d.Space, g.OutputHash));
        }

        // A cut-over to a new space does not wait for the orphan, never to be embedded there.
        var (s2, profile2) = await CreateSpaceAssertCommitted(w, w.A, OtherSpaceSpec, "Other embedding");
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, s2, profile2, EmbeddingSpaceRole.Warming));
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, s2, profile2, EmbeddingSpaceRole.Active));
    }

    // Decision 44 (G-5): every use of the predicate agrees for each kind of source, a page revision, a
    // document version and an attachment: B's set is discarded at step 4, no site finds the orphan
    // embeddable, queues it or keeps its vectors, and a local embedding is refused. Moved back into a
    // project that stands, it is embeddable again, queued, and embedded.
    [Theory]
    [InlineData("revision")]
    [InlineData("version")]
    [InlineData("attachment")]
    public async Task Every_use_of_the_predicate_agrees_on_an_orphan_of_each_kind_and_a_move_back_makes_it_embeddable(string kind)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var other = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "other", "Other"))).Value;
        var (source, root) = await SourceOfKind(w, kind, d);
        var g = (await PublishAssertCommitted(w, w.A, source, root, d.Configuration, Chunks("text of " + kind))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        await EmbedAssertCommitted(w, w.A, source, root, g.Generation, d.Space);
        AssertSetup((await VectorsOf(w, w.A, d.Space, g.OutputHash)).Count >= 1, "A to hold g's vectors before the orphaning");
        await w.ActAssertCommitted(new Move(w.B, w.Admin, root, other));
        var fromB = (await EmbedAssertCommitted(w, w.B, source, root, g.Generation, d.Space, vectorSeed: 1)).Last();
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(other), "removed"));
        await w.Heal(w.A, w.B);
        await w.Pull(w.A, w.B);
        Assert.Equal(ChangeDisposition.Discarded(4), await w.Disposition(w.A, fromB));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            AssertSetup((await w.Report(site)).Orphaned.Contains(root), $"the {kind}'s {root.Kind} orphaned at {site}");
            Assert.Empty((await w.Projections(site)).Sources[source.Id].EmbeddableIn);
            var reconciled = await w.RunJob(site, SiteJob.EmbeddingReconciler);
            Assert.DoesNotContain(reconciled.QueuedForLocalEmbedding, q => q.Source == source);
            Assert.Empty(await VectorsOf(w, site, d.Space, g.OutputHash));
        }

        (await w.Act(new PublishEmbeddings(w.A, w.Jobs, source, root, g.Generation, d.Space))).AssertRefused(RefusalKind.Invalid);

        await w.ActAssertCommitted(new Move(w.A, w.Admin, root, d.Project));
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.False((await w.Report(site)).Orphaned.Contains(root), $"X-2: the {kind}'s {root.Kind} is no orphan at {site} once moved back.");
            Assert.Contains(d.Space, (await w.Projections(site)).Sources[source.Id].EmbeddableIn);
        }

        Assert.Contains(new SourceInSpace(source, d.Space), (await w.RunJob(w.A, SiteJob.EmbeddingReconciler)).QueuedForLocalEmbedding);
        await EmbedAssertCommitted(w, w.A, source, root, g.Generation, d.Space, vectorSeed: 2);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.NotEmpty(await VectorsOf(w, site, d.Space, g.OutputHash));
        }
    }

    /// <summary>A source of the kind named, in the project of the world, with its page or document.</summary>
    private static async Task<(EntityRef Source, EntityRef Root)> SourceOfKind(SpecWorld w, string kind, DerivedWorld d)
    {
        switch (kind)
        {
            case "revision":
                return (d.Revision, d.Page);
            case "version":
                {
                    var created = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, d.Project, "Doc", "doc.txt", "document text"))).Value;
                    return (created.Version, created.Document);
                }

            default:
                return ((await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, d.Page, "a.txt", "attached text"))).Value, d.Page);
        }
    }
}
