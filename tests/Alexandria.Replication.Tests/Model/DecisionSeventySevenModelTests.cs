using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's reading that seed 1216 of round eighteen showed and decision 77 settles (item M67), with the plain case beside it. These run on the model alone,
// whichever implementation the run selects.
public sealed class DecisionSeventySevenModelTests
{
    // ---- M67: G-5 (decision 77) ------------------------------------------------------------------------------------------------------------------

    // "Whether a site may compute them is narrower and is decided where the text would be sent: a site sends a source's text only to the exact profile it runs for the
    // space, and only if the project's policy allows that profile. Where it does not, the site embeds nothing for the source" (G-5). A serves a space with a profile;
    // B creates another profile of the space, which A takes. A writes a page and publishes a generation of it. Then either A's profile is retired, or the project is
    // restricted with an entry that allows B's profile and not A's: either way the source is still embeddable in the space, through B's profile, and A may not
    // compute its vectors. A's publication of them is refused as invalid and keeps nothing. The model checked only that the source was embeddable, and committed it.
    [RuleTheory("G-5")]
    [InlineData("retired")]
    [InlineData("restricted")]
    public async Task M67_a_publication_where_the_site_may_not_compute_is_refused(string shape)
    {
        await using var w = await ModelWorld();
        var (space, revision, page, generation) = await SourceEmbeddableThroughBsProfile(w, shape);

        var outcome = await w.Act(new PublishEmbeddings(w.A, w.Jobs, revision, page, generation, space) { VectorSeed = 2 });

        outcome.AssertRefused(RefusalKind.Invalid);
        Assert.DoesNotContain((await w.Derived(w.A)).Embeddings.Values, e => e.Space == space);
    }

    // The control: with A's profile live and the project unrestricted, A may compute, and its publication is committed.
    [RuleFact("G-5")]
    public async Task M67_a_publication_where_the_site_may_compute_is_committed()
    {
        await using var w = await ModelWorld();
        var (space, revision, page, generation) = await SourceEmbeddableThroughBsProfile(w, "plain");

        await w.ActAssertCommitted(new PublishEmbeddings(w.A, w.Jobs, revision, page, generation, space) { VectorSeed = 2 });

        Assert.Contains((await w.Derived(w.A)).Embeddings.Values, e => e.Space == space);
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A serves a space with its profile, B creates another profile of the space, and A takes it; A writes a page and publishes a generation of it. Then, by
    /// <paramref name="shape"/>: A's profile is retired ("retired"); the project is restricted with an entry allowing B's profile only ("restricted"); or nothing
    /// ("plain"). The source is embeddable in the space at A in every shape.
    /// </summary>
    private static async Task<(EntityRef Space, EntityRef Revision, EntityRef Page, EntityRef Generation)> SourceEmbeddableThroughBsProfile(SpecWorld w, string shape)
    {
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.A);
        var (space, mine) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "embedder");
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, mine, EmbeddingSpaceRole.Active));
        await w.Settle();
        var other = (await w.ActAssertCommitted(new CreateModelProfile(
            w.B, w.Admin, new ModelProfileSpec("other", ModelRole.Embedding, SpaceSpec.Backend, SpaceSpec.ModelIdentity) { EmbeddingSpace = space }))).Value;
        await w.Settle();
        switch (shape)
        {
            case "retired":
                await w.ActAssertCommitted(new UpdateModelProfile(w.A, w.Admin, mine) { IsRetired = true });
                break;
            case "restricted":
                await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = true }));
                await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectModelPolicyEntry(project, other, true)));
                break;
        }

        var created = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "m67"))).Value;
        var generation = (await PublishAssertCommitted(w, w.A, created.Revision, created.Page, configuration, Chunks("chunk ex"))).Value.Generation;
        AssertSetup((await w.Projections(w.A)).Sources[created.Revision.Id].EmbeddableIn.Contains(space), "the source embeddable in the space at A");
        return (space, created.Revision, created.Page, generation);
    }

    /// <summary>Two sites on the model alone.</summary>
    private static async Task<SpecWorld> ModelWorld() =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
}
