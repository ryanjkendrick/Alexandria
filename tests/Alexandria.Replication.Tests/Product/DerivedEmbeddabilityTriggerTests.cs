using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// Finding 148 (seed 1637): G-6 keeps the chunks of a generation that is neither lexically nor
// semantically active "until the minimum age (K-2) has passed since it last was either", and a
// generation is semantically active only while its source is embeddable (G-5). So whatever ends a
// source's embeddability ends the semantic activity of the generation its vectors kept, and the
// minimum age runs from that write, local or received, not from the next pass that happens to look:
// a project's delete (the seed's case), a document's delete, a document's move into a project whose
// policy allows no profile, a project's policy restricted, the space's only profile retired. Each
// history ends before anything else refreshes the record, and chunk collection refreshes every
// record before it decides, so a write that is not noted records the stop only at the collection's
// own pass, where the minimum age has not passed. A project's restore makes the generation active
// again, and a later delete starts the age afresh. A page's move was noted already (its row is a
// page's); it is kept here beside the document's.
public sealed class DerivedEmbeddabilityTriggerTests
{
    private static readonly TimeSpan PastMinimumAge = TimeSpan.FromDays(91);

    public static TheoryData<string> EndsOfEmbeddability => new()
    {
        "project deleted",
        "project deleted at the peer",
        "document deleted",
        "document moved into a restricted project",
        "page moved into a restricted project",
        "project restricted",
        "profile retired",
    };

    // g1 of the source is embedded at A and kept by its vectors; g2, ranked higher, is its lexically
    // active generation and is not embedded. The write ends the source's embeddability at A; once the
    // minimum age has passed since, A collects g1, its vectors with it, and keeps g2.
    [Theory]
    [MemberData(nameof(EndsOfEmbeddability))]
    public async Task An_end_of_embeddability_starts_the_minimum_age_of_the_generation_its_vectors_kept(string end)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var onDocument = end.StartsWith("document", StringComparison.Ordinal);
        var (source, root) = onDocument ? await DocumentAssertCommitted(w, d) : (d.Revision, d.Page);
        var (g1, g2) = await KeptByItsVectorsAssertCommitted(w, d, source, root);
        await w.Settle();

        switch (end)
        {
            case "project deleted":
                await w.ActAssertCommitted(new Delete(w.A, w.Admin, d.Project));
                break;
            case "project deleted at the peer":
                await w.ActAssertCommitted(new Delete(w.B, w.Admin, d.Project));
                await w.Settle();
                break;
            case "document deleted":
                await w.ActAssertCommitted(new Delete(w.A, w.Admin, root));
                break;
            case "document moved into a restricted project":
            case "page moved into a restricted project":
                await w.ActAssertCommitted(new Move(w.A, w.Admin, root, await RestrictedProjectAssertCommitted(w)));
                break;
            case "project restricted":
                await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(d.Project) { IsRestricted = true }));
                break;
            case "profile retired":
                await w.ActAssertCommitted(new UpdateModelProfile(w.A, w.Admin, d.Profile) { IsRetired = true });
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(end), end, null);
        }

        await w.Elapse(PastMinimumAge);
        var collected = (await w.RunJob(w.A, SiteJob.ChunkCollection)).GenerationsCollected;

        Assert.True(collected.Contains(g1.Generation), $"G-6: A collects g1, inactive since the {end}, once the minimum age has passed since then.");
        Assert.DoesNotContain(g2.Generation, collected);
        await AssertChunksNotHeld(w, w.A, g1.Generation, "G-6: collected past the minimum age.");
        Assert.Empty(await VectorsOf(w, w.A, d.Space, g1.OutputHash));
        await AssertChunksHeld(w, w.A, g2.Generation, g2.OutputHash);
    }

    // The project's restore makes g1 active again, so its age starts afresh at the project's next
    // delete. g1 stops being active when A retires its only space (a trigger of its own); the project
    // is deleted, the space served again (g1 still inactive, its project deleted), the project
    // restored ten days later and deleted again ten days after that. Ninety-one days after the first
    // stop and before the minimum age has passed since the second delete, A collects nothing; once
    // it has passed, A collects g1.
    [Fact]
    public async Task A_projects_restore_makes_the_generation_active_again_and_its_next_delete_starts_the_age_afresh()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var (g1, _) = await KeptByItsVectorsAssertCommitted(w, d, d.Revision, d.Page);
        var step = TimeSpan.FromDays(10);

        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Retired));
        await w.Elapse(step);
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, d.Project));
        await w.Elapse(step);
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Active));
        await w.Elapse(step);
        await w.ActAssertCommitted(new Restore(w.A, w.Admin, d.Project));
        await w.Elapse(step);
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, d.Project));

        await w.Elapse(PastMinimumAge - (4 * step) + TimeSpan.FromDays(1));
        var early = (await w.RunJob(w.A, SiteJob.ChunkCollection)).GenerationsCollected;
        Assert.False(early.Contains(g1.Generation), "G-6: g1 was active again from the project's restore, and the minimum age has not passed since the delete after it.");
        await AssertChunksHeld(w, w.A, g1.Generation, g1.OutputHash);

        await w.Elapse(4 * step);
        var late = (await w.RunJob(w.A, SiteJob.ChunkCollection)).GenerationsCollected;
        Assert.True(late.Contains(g1.Generation), "G-6: A collects g1 once the minimum age has passed since the project's second delete.");
    }

    /// <summary>A document in the world's project, created at A, and its first version.</summary>
    private static async Task<(EntityRef Source, EntityRef Root)> DocumentAssertCommitted(SpecWorld w, DerivedWorld d)
    {
        var created = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, d.Project, "Document", "file.txt", "document text"))).Value;
        return (created.Version, created.Document);
    }

    /// <summary>
    /// At A: g1 of the source published and embedded in the world's space, then g2 (extractor 2)
    /// published and not embedded: g2 is the lexically active generation, and g1 is kept by its
    /// vectors, as the semantically active one.
    /// </summary>
    private static async Task<(GenerationPublished G1, GenerationPublished G2)> KeptByItsVectorsAssertCommitted(
        SpecWorld w, DerivedWorld d, EntityRef source, EntityRef root)
    {
        var g1 = (await PublishAssertCommitted(w, w.A, source, root, d.Configuration, Chunks("one", "two"))).Value;
        await EmbedAssertCommitted(w, w.A, source, root, g1.Generation, d.Space);
        var g2 = (await PublishAssertCommitted(w, w.A, source, root, d.Configuration, Chunks("one", "three"), extractor: 2)).Value;
        AssertSetup((await VectorsOf(w, w.A, d.Space, g1.OutputHash)).Count == 2, "A to hold g1's two vectors");
        return (g1, g2);
    }

    /// <summary>Another project, created at A, whose policy is restricted and allows no profile.</summary>
    private static async Task<EntityRef> RestrictedProjectAssertCommitted(SpecWorld w)
    {
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "restricted", "Restricted"))).Value;
        await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = true }));
        return project;
    }
}
