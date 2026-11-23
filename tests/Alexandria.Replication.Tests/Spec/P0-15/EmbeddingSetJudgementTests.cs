using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Spec.P0_15;

// Rule D-4 (an embedding set is judged against rows, in a fixed order: 1 purged source, a no-op;
// 2 source or space row absent, buffered; 3 space neither active nor warming here, discarded;
// 4 source superseded, deleted or not allowed an eligible profile, discarded; 5 a higher-ranked
// generation fully embedded here, discarded; 6 row holds the set's hash and its chunks are held,
// applied; 7 row holds another hash published by the origin, discarded; 8 row holds the hash, its
// chunks not held and it is not lexically active, discarded; 9 otherwise, buffered until that
// changes), with N-4 (nothing waits for a change), G-5, X-2 and X-9.
// - C-035 (D-4): a restored site replaying the peer's set of the winning text before its own
//   generation (step 9, then 6). Rule tests: a set of the winning text meeting the non-origin's row
//   of another text (step 9, not 7); a seeded site judging a set against the row its seed carried.
// - C-036 (D-4, N-4): the same at a seeded site after the generation's change was pruned. Change-log
//   pruning is P0-16's (K-1), so this case first passes at P0-16.
// - C-037 (D-4, G-5): a set arriving for a source superseded, or moved into a lexical-only project,
//   meanwhile (step 4).
// - C-076 (D-4): a set before its space row (step 2, then 3), and one for a space not served here
//   (step 3). Rule tests: steps 3 and 4 come before 9 and 3 before 4, whether or not the generation
//   row exists; a warming space passes step 3 and a retired one does not.
// - C-087 (X-9, X-2, D-4): a generation and a set for a source purged meanwhile are no-ops at once
//   (step 1, before 3). Rule test of X-9: the purge scope of a generation and of a set. That the
//   vector blob is not kept is the collector's, phase 1A.
// Where a set may be applied either on arrival or when it leaves the buffer in the same exchange,
// the test reads its final disposition from the log.
public sealed class EmbeddingSetJudgementTests
{
    // ---- C-035 ---------------------------------------------------------------------------------

    // A serves the space in its backup, taken before g. g is published at A, B embeds it (e: B
    // holds g's chunks from A's change, so e carries g's hash), and all is settled. A is restored
    // as A#2 and replays B's stream through e before A's old stream (held by B, I-7) through g:
    // e finds no generation row (step 9: AwaitingGeneration); g applies with its chunks, which
    // judges e again: step 6, applied, with g's hash and B's coordinates.
    [CaseFact("C-035", "D-4")]
    public async Task C035_a_restored_site_replaying_the_peers_set_of_the_winning_text_before_its_own_generation_buffers_it_and_applies_it_when_the_generation_arrives()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var siteB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.A);
        var g = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first", "second"));
        await w.Settle();
        var e = (await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, g.Value.Generation, d.Space)).Last();
        await w.Settle();

        var a2 = await RestoreAssertStoppedBeforeReplay(w, backup);
        var report = await w.PullInOrder(a2, w.B, e, g.Last());

        report.Got(e).AssertBuffered(BufferReason.AwaitingGeneration, "B's set at A#2, which holds no generation row yet (step 9)");
        report.Got(g.Last()).AssertDisposition(ChangeDisposition.Applied, "A's own generation, replayed from its old stream");
        report.FromBufferOf(e).AssertDisposition(ChangeDisposition.Applied, "B's set, judged again once the generation is there (step 6)");
        var vectors = await VectorsOf(w, a2, d.Space, g.Value.OutputHash);
        Assert.Equal(2, vectors.Count);
        Assert.All(vectors, v => Assert.Equal(e.Coordinates, v.Origin));
        Assert.All(vectors, v => Assert.Equal(siteB, v.OriginSiteId));
        (await w.Replication(a2)).AssertBufferEmpty();

        await w.CompleteAssertOpen(a2, w.B);
        await w.AssertFreshOk(a2, w.B);
    }

    // ---- C-035: rule tests of D-4 --------------------------------------------------------------

    // B has the lower identifier and is not r's origin. A is backed up (serving the space). Cut
    // off, B publishes "Y" and A, a second later, "X"; healed and settled, A's text has won at B,
    // which then embeds it (eB, of "X"). A is restored as A#2 and replays B's stream through eB:
    // gB arrives first and creates the row with "Y", published by B; eB then meets a row of
    // another hash that the origin did not publish: not step 7 but step 9, buffered. A's old
    // stream through gA follows: the origin's text replaces B's row and eB applies (step 6).
    [CaseFact("C-035", "D-4")]
    public async Task C035_a_set_of_the_winning_text_meeting_a_row_of_another_text_published_by_a_site_that_is_not_the_origin_waits_for_the_origins_generation()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("B");
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var gB = await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks("Y"));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var gA = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X"));
        await w.Heal(w.A, w.B);
        await w.Settle();
        AssertSetup((await w.Registers(w.B)).Generations[gA.Value.Generation.Id].OutputHash == gA.Value.OutputHash, "the origin's text to have won at B");
        var eB = (await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, gA.Value.Generation, d.Space)).Last();
        await w.Settle();

        var a2 = await RestoreAssertStoppedBeforeReplay(w, backup);
        var report = await w.PullInOrder(a2, w.B, eB, gA.Last());

        report.Got(gB.Last()).AssertDisposition(ChangeDisposition.Applied, "B's publication at A#2, where no row existed");
        report.Got(eB).AssertBuffered(BufferReason.AwaitingGeneration, "B's set of the origin's text, meeting B's row of another text (step 9)");
        report.Got(gA.Last()).AssertDisposition(ChangeDisposition.Applied, "the origin's publication, replacing B's row");
        report.FromBufferOf(eB).AssertDisposition(ChangeDisposition.Applied, "B's set, once the row holds its hash (step 6)");
        Assert.Single(await VectorsOf(w, a2, d.Space, gA.Value.OutputHash));
        (await w.Replication(a2)).AssertBufferEmpty();

        await w.CompleteAssertOpen(a2, w.B);
        await w.AssertFreshOk(a2, w.B);
    }

    // B is rebuilt from a seed of A that holds g's row and no change for it, and told to serve the
    // space. A then embeds g: at B#2 the set is judged against the row from the seed and applied
    // (step 6); no change of g's is held or awaited (N-4). Step 6 is reached at once because a seed
    // carries the chunks and vectors of current sources, the lexically active generation of each
    // (the data model; lead's ruling on the P0-15 review), so B#2 holds g's chunks from the seed.
    [CaseFact("C-035", "D-4")]
    public async Task C035_a_seeded_site_judges_a_set_against_the_generation_row_its_seed_carried_and_applies_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first", "second"))).Value;
        await w.Settle();
        var b2 = await SeedAndServeAssertCommitted(w, d);

        var e = (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g.Generation, d.Space)).Last();
        await w.Pull(b2, w.A);

        (await w.Disposition(b2, e)).AssertDisposition(ChangeDisposition.Applied, "A's set at the seeded instance (step 6)");
        Assert.Equal(2, (await VectorsOf(w, b2, d.Space, g.OutputHash)).Count);
        await AssertChunksHeld(w, b2, g.Generation, g.OutputHash);
        (await w.Replication(b2)).AssertBufferEmpty();
        Assert.DoesNotContain((await w.Log(b2)).Changes, c => c.Envelope.EntityId == g.Generation.Id);
        await w.AssertFreshOk(w.A, b2);
    }

    // ---- C-036 ---------------------------------------------------------------------------------

    // Generations g1 of r and g2 of q are published at A and settled; past the minimum age, once B
    // has acknowledged them, A prunes their changes (K-1, P0-16). B is rebuilt from a seed of A,
    // which carries their rows and no log. A embeds g1: B#2 serves no space yet, so step 3
    // discards it and nothing waits. Told to serve the space, B#2 receives A's set of g2 and
    // applies it against the row from the seed (step 6), with no change of g2's anywhere in its
    // log and nothing buffered (N-4). This rests on the seed carrying the chunks of current sources,
    // the lexically active generation of each (the data model; lead's ruling on the P0-15 review),
    // so B#2 holds g2's chunks and step 6 applies the set in the one pull.
    [CaseFact("C-036", "D-4", "N-4")]
    public async Task C036_after_the_generations_change_is_pruned_and_a_site_seeded_its_embedding_catch_up_completes_against_the_generation_row()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var q = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, d.Project, "Other", "Other text"))).Value;
        var g1 = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first"));
        var g2 = await PublishAssertCommitted(w, w.A, q.Revision, q.Page, d.Configuration, Chunks("other first", "other second"));
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(91));
        await w.Settle();
        var pruned = await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        AssertSetup(
            pruned.ChangesPruned.Any(c => c.Id == g1.Last().Id) && pruned.ChangesPruned.Any(c => c.Id == g2.Last().Id),
            "A to prune the generations' changes, acknowledged by B and past the minimum age (K-1)");
        var seeded = await w.SeedFrom(w.A, w.B);
        AssertSetup(seeded.Step == RestoreStep.Open, "the seeded instance to catch up and open");
        var b2 = seeded.Instance;
        AssertSetup((await w.Registers(b2)).Generations.ContainsKey(g2.Value.Generation.Id), "the seed to carry g2's row");

        var e1 = (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g1.Value.Generation, d.Space)).Last();
        (await w.Pull(b2, w.A)).Got(e1).AssertDisposition(ChangeDisposition.Discarded(3), "A's set at the seeded instance, which serves no space yet");
        (await w.Replication(b2)).AssertBufferEmpty();

        await w.ActAssertCommitted(new SetEmbeddingRole(b2, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Active));
        var e2 = (await EmbedAssertCommitted(w, w.A, q.Revision, q.Page, g2.Value.Generation, d.Space)).Last();
        await w.Pull(b2, w.A);

        (await w.Disposition(b2, e2)).AssertDisposition(ChangeDisposition.Applied, "A's set of g2 at the seeded instance, judged against the row (step 6)");
        Assert.Equal(2, (await VectorsOf(w, b2, d.Space, g2.Value.OutputHash)).Count);
        (await w.Replication(b2)).AssertBufferEmpty();
        Assert.DoesNotContain(
            (await w.Log(b2)).Changes,
            c => c.Envelope.EntityId == g1.Value.Generation.Id || c.Envelope.EntityId == g2.Value.Generation.Id);
        await w.AssertFreshOk(w.A, b2);
    }

    // ---- C-037 ---------------------------------------------------------------------------------

    // g1 of r1 is settled; cut off, B embeds it (e). Meanwhile, at A, r1 is superseded by r2, or p
    // is moved into P2, which A has made restricted with no profile allowed. When e reaches A,
    // step 4 discards it: the source is superseded, or its project allows no eligible profile. A
    // holds no vector of g1. In the second variant, once p is back in P, r1 is embeddable again and
    // A's reconciler queues it for local embedding: it originated at A.
    [CaseTheory("C-037", "D-4", "G-5")]
    [InlineData("superseded")]
    [InlineData("lexical-only")]
    public async Task C037_a_set_arriving_for_a_source_superseded_or_moved_into_a_lexical_only_project_meanwhile_is_discarded_at_step_4(string meanwhile)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var restricted = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "lexical", "Lexical only"))).Value;
        var g1 = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first", "second"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        var e = (await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, g1.Generation, d.Space)).Last();

        if (meanwhile == "superseded")
        {
            await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "second text"));
        }
        else
        {
            await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(restricted) { IsRestricted = true }));
            await w.ActAssertCommitted(new Move(w.A, w.Admin, d.Page, restricted));
        }

        await w.Heal(w.A, w.B);
        (await w.Pull(w.A, w.B)).Got(e).AssertDisposition(ChangeDisposition.Discarded(4), $"B's set at A, its source {meanwhile} meanwhile");

        Assert.True((await VectorsOf(w, w.A, d.Space, g1.OutputHash)).Count == 0, "D-4: a discarded set stores no vector.");
        var source = (await w.Projections(w.A)).Sources[d.Revision.Id];
        Assert.DoesNotContain(d.Space, source.EmbeddableIn);
        if (meanwhile == "superseded")
        {
            Assert.False(source.IsCurrent);
        }
        else
        {
            await w.ActAssertCommitted(new Move(w.A, w.Admin, d.Page, d.Project));
            Assert.Contains(d.Space, (await w.Projections(w.A)).Sources[d.Revision.Id].EmbeddableIn);
            var report = await w.RunJob(w.A, SiteJob.EmbeddingReconciler);
            var due = new SourceInSpace(d.Revision, d.Space);
            Assert.Contains(due, report.QueuedForLocalEmbedding);
            Assert.Contains(due, (await w.Derived(w.A)).DueForLocalEmbedding);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-076 ---------------------------------------------------------------------------------

    // r and g exist at A and are settled; A is backed up; then A creates the space and its profile,
    // both sites serve it, and B embeds g (e). A is restored as A#2 from the backup, which has no
    // space row and serves nothing. It replays B's stream through e: the space row is absent, so e
    // waits for it (step 2), and the buffer entry names the space. A's old stream through the
    // space's creation follows: e is judged again and discarded at step 3, since A#2 does not serve
    // the space.
    [CaseFact("C-076", "D-4")]
    public async Task C076_a_set_arriving_before_its_space_row_waits_for_it_and_is_then_discarded_at_a_site_that_does_not_serve_the_space()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.A);
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var g = (await PublishAssertCommitted(w, w.A, revision, page, configuration, Chunks("first", "second"))).Value;
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var spaceCreated = await w.ActAssertCommitted(new CreateEmbeddingSpace(w.A, w.Admin, SpaceSpec));
        var space = spaceCreated.Value;
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(
            w.A, w.Admin, new ModelProfileSpec("Embedding", ModelRole.Embedding, ModelBackend.Builtin, SpaceSpec.ModelIdentity) { EmbeddingSpace = space }))).Value;
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var e = (await EmbedAssertCommitted(w, w.B, revision, page, g.Generation, space)).Last();
        await w.Settle();

        var a2 = await RestoreAssertStoppedBeforeReplay(w, backup);
        (await w.PullThrough(a2, w.B, e)).Got(e).AssertBuffered(BufferReason.MissingDependencies, "B's set at A#2, which holds no space row (step 2)");
        Assert.Equal(new ValueSet<EntityRef>([space]), (await w.Replication(a2)).AssertBufferHolds(e, BufferReason.MissingDependencies).MissingDependencies);

        var report = await w.PullThrough(a2, w.B, spaceCreated.Last());
        report.Got(spaceCreated.Last()).AssertDisposition(ChangeDisposition.Applied, "the space's creation at A#2");
        report.FromBufferOf(e).AssertDisposition(ChangeDisposition.Discarded(3), "B's set, judged again once the space row is there");
        (await w.Replication(a2)).AssertBufferEmpty();

        await w.CompleteAssertOpen(a2, w.B);
        Assert.DoesNotContain((await w.Derived(a2)).Embeddings.Values, v => v.Space == space);
        await w.AssertFreshOk(a2, w.B);
    }

    // Both sites serve s; B also warms s2, which A does not serve. B embeds g in both spaces: at A
    // the set in s applies and the set in s2 is discarded at step 3.
    [CaseFact("C-076", "D-4")]
    public async Task C076_a_set_for_a_space_the_site_does_not_serve_is_discarded_at_step_3_while_one_for_a_space_it_serves_applies()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var (unserved, unservedProfile) = await CreateSpaceAssertCommitted(w, w.A, OtherSpaceSpec, "Other embedding");
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first", "second"))).Value;
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, unserved, unservedProfile, EmbeddingSpaceRole.Warming));
        var inUnserved = (await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, g.Generation, unserved)).Last();
        var inServed = (await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, g.Generation, d.Space)).Last();

        var report = await w.Pull(w.A, w.B);

        report.Got(inUnserved).AssertDisposition(ChangeDisposition.Discarded(3), "B's set in a space A does not serve");
        report.Got(inServed).AssertDisposition(ChangeDisposition.Applied, "B's set in the space A serves");
        Assert.DoesNotContain((await w.Derived(w.A)).Embeddings.Values, v => v.Space == unserved);
        Assert.Equal(2, (await VectorsOf(w, w.A, d.Space, g.OutputHash)).Count);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-076: rule tests of D-4 --------------------------------------------------------------

    // A's build does not know PublishGeneration, so B's generation of r waits at A as unknown and
    // A has no generation row when B's set arrives behind it. Cut off before, A has deleted p, or
    // not; A serves the space, or not. The set is discarded at step 3 when A does not serve the
    // space (before step 4 looks at the deleted source), at step 4 when it serves it and p is
    // deleted (step 4 reads liveness, not whether a generation exists), and only otherwise waits at
    // step 9. Upgraded, A applies the generation, and the set that waited applies (step 6).
    [CaseTheory("C-076", "D-4")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task C076_steps_3_and_4_are_judged_before_whether_a_generation_row_exists_and_step_3_before_step_4(bool served, bool deleted)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = served ? await CreateAssertCommitted(w, w.A, w.B) : await CreateAssertCommitted(w, w.B);
        await w.SetBuild(w.A, Builds.Unknown(EntityKind.DerivationGeneration, OperationKind.PublishGeneration));
        await w.Cut(w.A, w.B);
        if (deleted)
        {
            await w.ActAssertCommitted(new Delete(w.A, w.Admin, d.Page));
        }

        var g = await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks("first", "second"));
        var e = (await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, g.Value.Generation, d.Space)).Last();
        await w.Heal(w.A, w.B);

        var report = await w.Pull(w.A, w.B);
        report.Got(g.Last()).AssertBuffered(BufferReason.UnknownOperation, "B's generation at A, whose build does not know it");
        var got = report.Got(e);
        if (!served)
        {
            got.AssertDisposition(ChangeDisposition.Discarded(3), "a set for a space A does not serve, before any later step");
        }
        else if (deleted)
        {
            got.AssertDisposition(ChangeDisposition.Discarded(4), "a set for a deleted source, though no generation row exists");
        }
        else
        {
            got.AssertBuffered(BufferReason.AwaitingGeneration, "a set for a live source in a served space with no generation row yet");
        }

        await w.SetBuild(w.A, SiteBuild.Current);
        await w.Pull(w.A, w.B);
        (await w.Disposition(w.A, g.Last())).AssertDisposition(ChangeDisposition.Applied, "B's generation at A, once A knows it");
        (await w.Disposition(w.A, e)).AssertDisposition(
            served && !deleted ? ChangeDisposition.Applied : got!.Disposition!,
            "B's set at A after the upgrade");
        (await w.Replication(w.A)).AssertBufferEmpty();
        await w.AssertFreshOk(w.A, w.B);
    }

    // A is active in s, and s2 is warming at A, retired at A (after warming), or not served there.
    // B is active in s2 only and embeds g in it. Step 3 passes for a warming space and discards a
    // set for a retired or unserved one.
    [CaseTheory("C-076", "D-4")]
    [InlineData("warming")]
    [InlineData("retired")]
    [InlineData("not served")]
    public async Task C076_a_set_for_a_space_warming_at_the_site_passes_step_3_and_one_for_a_space_retired_there_is_discarded(string roleAtA)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var (s2, profile2) = await CreateSpaceAssertCommitted(w, w.A, OtherSpaceSpec, "Other embedding");
        await w.Settle();
        if (roleAtA != "not served")
        {
            await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, s2, profile2, EmbeddingSpaceRole.Warming));
        }

        if (roleAtA == "retired")
        {
            await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, s2, profile2, EmbeddingSpaceRole.Retired));
        }

        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, s2, profile2, EmbeddingSpaceRole.Active));
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first", "second"))).Value;
        await w.Settle();

        var e = (await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, g.Generation, s2)).Last();
        var got = (await w.Pull(w.A, w.B)).Got(e);

        if (roleAtA == "warming")
        {
            got.AssertDisposition(ChangeDisposition.Applied, "B's set in a space warming at A");
            Assert.Equal(2, (await VectorsOf(w, w.A, s2, g.OutputHash)).Count);
        }
        else
        {
            got.AssertDisposition(ChangeDisposition.Discarded(3), $"B's set in a space {roleAtA} at A");
            Assert.True((await VectorsOf(w, w.A, s2, g.OutputHash)).Count == 0, "D-4: a discarded set stores no vector.");
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-087 ---------------------------------------------------------------------------------

    // r is settled. Cut off, B expunges the page p, or the revision r alone, while A publishes a
    // generation of r (its chunk text carries a marker) and embeds it. When they reach B each is a
    // no-op at once (X-2; D-4 step 1 for the set), before anything else: not buffered, not
    // discarded at step 3 where B does not serve the space, and the clock does not move. Each is
    // stored as a stub with no payload and no blob, so nothing of the text is at B, and B's applied
    // watermark of A's stream reaches the set.
    [CaseTheory("C-087", "X-9", "X-2", "D-4")]
    [InlineData("page", true)]
    [InlineData("page", false)]
    [InlineData("revision", true)]
    [InlineData("revision", false)]
    public async Task C087_a_generation_and_a_set_for_a_source_purged_meanwhile_are_no_ops_at_once_stored_as_stubs_and_nothing_is_buffered(string purged, bool bServes)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = bServes ? await CreateAssertCommitted(w, w.A, w.B) : await CreateAssertCommitted(w, w.A);
        var streamA = await w.CurrentStream(w.A);
        var marker = Marker.Of("C087-" + purged + "-" + bServes);
        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(purged == "page" ? d.Page : d.Revision), "removed at B"));
        var g = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks(marker + " first", "second"));
        var e = (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g.Value.Generation, d.Space)).Last();
        await w.Heal(w.A, w.B);

        var report = await w.Pull(w.B, w.A);

        report.Got(g.Last()).AssertDisposition(ChangeDisposition.NoOpPurged, "A's generation of a purged source, at B").AssertMovedClock(false);
        report.Got(e).AssertDisposition(ChangeDisposition.NoOpPurged, "A's set for a purged source, at B (D-4 step 1)").AssertMovedClock(false);
        var atB = await w.Replication(w.B);
        atB.AssertBufferEmpty();
        Assert.Equal(e.Coordinates.Sequence, atB.CursorOf(streamA)!.Applied);
        foreach (var change in new[] { g.Last(), e })
        {
            var stored = await w.StoredChange(w.B, change);
            Assert.True(stored is not null, $"X-2: B stores the change at {change.Coordinates}.");
            Assert.Equal(StoredForm.Stub, stored!.Form);
            Assert.True(stored.Envelope.IsStub);
            Assert.Null(stored.Envelope.Payload);
            Assert.Empty(stored.Envelope.BlobHashes);
        }

        Assert.False((await w.Registers(w.B)).Generations.ContainsKey(g.Value.Generation.Id));
        Assert.False((await w.Derived(w.B)).Generations.ContainsKey(g.Value.Generation.Id));
        Assert.True((await VectorsOf(w, w.B, d.Space, g.Value.OutputHash)).Count == 0);
        await w.AssertNoText(w.B, marker);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-087: rule test of X-9 ---------------------------------------------------------------

    // Generations and sets of three sources: p's revision, a document's version and an attachment
    // of p. The purge scope of each change is its source and the source's page or document, at
    // the origin and at the peer.
    [CaseFact("C-087", "X-9")]
    public async Task C087_a_generation_or_an_embedding_set_has_the_scope_of_its_source_and_the_sources_page_or_document()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, d.Project, "Document", "file.txt", "Content"))).Value;
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, d.Page, "notes.txt", "attached bytes"))).Value;
        await w.Settle();

        var expected = new List<(ChangeRef Change, ValueSet<EntityRef> Scope)>();
        foreach (var (source, root) in new[] { (d.Revision, d.Page), (document.Version, document.Document), (attachment, d.Page) })
        {
            var g = await PublishAssertCommitted(w, w.A, source, root, d.Configuration, Chunks("first", "second"));
            var e = await EmbedAssertCommitted(w, w.A, source, root, g.Value.Generation, d.Space);
            var scope = new ValueSet<EntityRef>([source, root]);
            expected.Add((g.Last(), scope));
            expected.Add((e.Last(), scope));
        }

        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            foreach (var (change, scope) in expected)
            {
                var stored = await w.StoredChange(site, change);
                Assert.True(stored is not null, $"{site} stores the change at {change.Coordinates}.");
                Assert.Equal(scope, stored!.Envelope.PurgeScope.Entities);
            }
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- Helpers -------------------------------------------------------------------------------

    /// <summary>Rebuilds B from a seed of A taken now, which opens, and has it serve the space.</summary>
    private static async Task<SiteRef> SeedAndServeAssertCommitted(SpecWorld w, DerivedWorld d)
    {
        var seeded = await w.SeedFrom(w.A, w.B);
        AssertSetup(seeded.Step == RestoreStep.Open, "the seeded instance to catch up and open");
        await w.ActAssertCommitted(new SetEmbeddingRole(seeded.Instance, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Active));
        return seeded.Instance;
    }
}
