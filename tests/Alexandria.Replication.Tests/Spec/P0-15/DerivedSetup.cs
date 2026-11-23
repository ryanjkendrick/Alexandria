using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Spec.P0_15;

// The setup the tests of group P0-15 share, and the assertions about derived data that several of
// them make. Every member names contract calls; none decides anything a rule decides. A member
// whose name contains "Assert" asserts; no other member does.

/// <summary>The rows a derived-data test starts from: a space with its profile, a configuration, and a page at A.</summary>
internal sealed record DerivedWorld(
    EntityRef Space,
    EntityRef Profile,
    EntityRef Configuration,
    EntityRef Project,
    EntityRef Page,
    EntityRef Revision);

internal static class DerivedSetup
{
    /// <summary>The built-in model of the space the tests embed into.</summary>
    public static readonly EmbeddingSpaceSpec SpaceSpec = new(ModelBackend.Builtin, "model-file-hash", "mean-pooling", 4);

    /// <summary>A second built-in model, for a second space (a cut-over, a warming space).</summary>
    public static readonly EmbeddingSpaceSpec OtherSpaceSpec = new(ModelBackend.Builtin, "other-model-file-hash", "mean-pooling", 4);

    public static readonly ChunkingSettings Settings = new("words", 200, 400, 20);

    public static ValueList<string> Chunks(params string[] texts) => new(texts);

    /// <summary>
    /// A converged world with, created at A: a built-in embedding space and an embedding profile
    /// of it, a chunking configuration made active, a project and a page with its first revision
    /// (so A is the origin of the source). Then each site in <paramref name="serveAt"/> serves the
    /// space as active, and the world is settled again.
    /// </summary>
    public static async Task<DerivedWorld> CreateAssertCommitted(SpecWorld w, params SiteRef[] serveAt)
    {
        await w.Settle();
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "Embedding");
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.A);
        var (project, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        foreach (var site in serveAt)
        {
            await w.ActAssertCommitted(new SetEmbeddingRole(site, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        }

        await w.Settle();
        return new DerivedWorld(space, profile, configuration, project, page, revision);
    }

    /// <summary>An embedding space and a built-in embedding profile of it, created at <paramref name="site"/>.</summary>
    public static async Task<(EntityRef Space, EntityRef Profile)> CreateSpaceAssertCommitted(
        SpecWorld w, SiteRef site, EmbeddingSpaceSpec spec, string profileName)
    {
        var space = (await w.ActAssertCommitted(new CreateEmbeddingSpace(site, w.Admin, spec))).Value;
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(
            site, w.Admin, new ModelProfileSpec(profileName, ModelRole.Embedding, spec.Backend, spec.ModelIdentity) { EmbeddingSpace = space }))).Value;
        return (space, profile);
    }

    /// <summary>A chunking configuration created at <paramref name="site"/> and made the active one there (G-2).</summary>
    public static async Task<EntityRef> CreateActiveConfigurationAssertCommitted(SpecWorld w, SiteRef site)
    {
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(site, w.Admin, Settings))).Value;
        await w.ActAssertCommitted(new SetGlobalSetting(site, w.Admin, SettingKeys.ActiveChunkingConfigurationId, configuration.Id.ToString()));
        return configuration;
    }

    /// <summary>
    /// <c>PublishGeneration(site, source, extractor, chunker, cfg, chunks)</c>, by the jobs principal,
    /// asserting only that the write committed. Whether it published is in its changes.
    /// </summary>
    public static Task<WriteOutcome<GenerationPublished>> PublishAssertCommitted(
        SpecWorld w, SiteRef site, EntityRef source, EntityRef root, EntityRef configuration, ValueList<string> chunks, int extractor = 1, int chunker = 1) =>
        w.ActAssertCommitted(new PublishGeneration(site, w.Jobs, source, root, extractor, chunker, configuration, chunks));

    /// <summary><c>PublishEmbeddings(site, g, s)</c> by the jobs principal, asserting that it committed.</summary>
    public static Task<WriteOutcome<Done>> EmbedAssertCommitted(
        SpecWorld w, SiteRef site, EntityRef source, EntityRef root, EntityRef generation, EntityRef space, int vectorSeed = 0) =>
        w.ActAssertCommitted(new PublishEmbeddings(site, w.Jobs, source, root, generation, space) { VectorSeed = vectorSeed });

    /// <summary>The vectors an instance holds in a space for the text whose output hash is given.</summary>
    public static async Task<IReadOnlyList<EmbeddingView>> VectorsOf(SpecWorld w, SiteRef site, EntityRef space, ContentHash outputHash) =>
        [.. (await w.Derived(site)).Embeddings.Values.Where(e => e.Space == space && e.OutputHash == outputHash)];

    /// <summary>
    /// G-8: "A site never holds chunks of one text under a row that records another." Every
    /// generation whose chunks the instance holds has a row, and the chunks are held under the
    /// hash that row records.
    /// </summary>
    public static async Task AssertChunksOnlyUnderRecordedHash(SpecWorld w, SiteRef site)
    {
        var rows = (await w.Registers(site)).Generations;
        foreach (var (id, held) in (await w.Derived(site)).Generations)
        {
            if (!held.ChunksPresent)
            {
                continue;
            }

            Assert.True(rows.TryGetValue(id, out var row), $"G-6: {site} holds chunks of {held.Generation}, which has no generation row there.");
            Assert.True(
                held.ChunksHash == row!.OutputHash,
                $"G-8: {site} holds the chunks of {held.Generation} under {held.ChunksHash}, but its row records {row.OutputHash}.");
        }
    }

    /// <summary>The generation's chunks are held at the instance, under the given hash.</summary>
    public static async Task AssertChunksHeld(SpecWorld w, SiteRef site, EntityRef generation, ContentHash hash)
    {
        var held = (await w.Derived(site)).Generations;
        Assert.True(held.TryGetValue(generation.Id, out var entry) && entry.ChunksPresent, $"{site} does not hold the chunks of {generation}.");
        Assert.Equal(hash, entry!.ChunksHash);
    }

    /// <summary>The generation's chunks are not held at the instance (its row may remain, G-6).</summary>
    public static async Task AssertChunksNotHeld(SpecWorld w, SiteRef site, EntityRef generation, string why)
    {
        var held = (await w.Derived(site)).Generations;
        Assert.False(held.TryGetValue(generation.Id, out var entry) && entry.ChunksPresent, $"{site} still holds the chunks of {generation}: {why}");
    }

    /// <summary>The row of the change a write logged is a publication of a generation.</summary>
    public static async Task AssertLoggedPublication(SpecWorld w, SiteRef site, WriteOutcome<GenerationPublished> outcome, string what)
    {
        var change = Assert.Single(outcome.Changes);
        var stored = await w.StoredChange(site, change);
        Assert.True(stored is not null, $"{site} stores the change {what} logged.");
        Assert.Equal(new ChangeType(EntityKind.DerivationGeneration, OperationKind.PublishGeneration), stored!.Envelope.Type);
        Assert.Equal(outcome.Value.Generation.Id, stored.Envelope.EntityId);
    }

    /// <summary>Restores a backup with a rejoin, stopped before the replay, and returns the new instance.</summary>
    public static async Task<SiteRef> RestoreAssertStoppedBeforeReplay(SpecWorld w, BackupRef backup)
    {
        var report = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(RestoreStep.Adopted, report.Step);
        return report.Instance;
    }

    /// <summary>A setup condition the test arranged; failing it means the world did not move as the test assumed.</summary>
    public static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}.");
}
