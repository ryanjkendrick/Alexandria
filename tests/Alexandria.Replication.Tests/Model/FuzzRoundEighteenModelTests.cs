using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the eighteenth round of the fuzzer of P0-17 showed wrong, one test for each. These run on the model alone, whichever implementation the run
// selects. The trace each stands for is named at each test.
public sealed class FuzzRoundEighteenModelTests
{
    private static readonly TimeSpan NinetyOneDays = TimeSpan.FromSeconds(7862400);

    // ---- M36: G-6 (decision 70) ---------------------------------------------------------------------------------------------------------

    // The fuzzer's first long run, reduced: a project and a chunking configuration created at A reach B; B creates a page and adds a revision to it, so the first is
    // superseded; B publishes a generation of the first revision with no chunks, committed with the empty output's hash; 91 days pass and a site runs the chunk collection,
    // at the origin B, or at A once the generation has replicated there. "A generation whose output is empty is never collected: it has no chunk to remove, and a site that
    // holds its empty chunk set goes on holding it" (G-6, decision 70): the outcome names no generation, and the empty set stays held as it was, under the empty output's
    // hash, with no removal recorded. With one chunk in place of none the generation is collected at either site, its chunks no longer held. The model collected the empty
    // generation as any other, and showed its chunk set absent.
    [RuleTheory("G-6", "K-2", "K-3")]
    [InlineData("at the origin", 0)]
    [InlineData("at the origin", 1)]
    [InlineData("at the other site", 0)]
    [InlineData("at the other site", 1)]
    public async Task M36_a_generation_whose_output_is_empty_is_never_collected(string at, int chunks)
    {
        await using var w = await ModelWorld();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value!;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("cl100k", 200, 400, 20)))).Value;
        await w.Settle();
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page r73", "revision 73"))).Value;
        await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page.Page, page.Revision, "revision 75"));
        var published = (await PublishAssertCommitted(w, w.B, page.Revision, page.Page, configuration, chunks == 0 ? Chunks() : Chunks("chunk one"))).Value;
        AssertSetup(published.ChunksStored && (chunks == 0) == (published.OutputHash == GenerationOutput.EmptyOutputHash), "the generation committed with its chunks stored, under the empty output's hash where it has none");
        var site = at == "at the origin" ? w.B : w.A;
        await w.Settle();
        await AssertChunksHeld(w, site, published.Generation, published.OutputHash);
        await w.Elapse(NinetyOneDays);
        var before = (await w.Derived(site)).Generations[published.Generation.Id];
        var removed = (await w.Removals(site)).Count;

        var collected = await w.RunJob(site, SiteJob.ChunkCollection);

        if (chunks == 0)
        {
            Assert.DoesNotContain(published.Generation, collected.GenerationsCollected);
            Assert.Equal(before, (await w.Derived(site)).Generations[published.Generation.Id]);
            await AssertChunksHeld(w, site, published.Generation, GenerationOutput.EmptyOutputHash);
            Assert.Equal(removed, (await w.Removals(site)).Count);
        }
        else
        {
            Assert.Contains(published.Generation, collected.GenerationsCollected);
            await AssertChunksNotHeld(w, site, published.Generation, "its revision is superseded and the minimum age has passed");
            Assert.Equal(removed + 1, (await w.Removals(site)).Count);
        }
    }

    // One collection at B finds two generations of superseded revisions of B's page: one of the first revision with no chunks, and one of the second with two chunks, which
    // B embedded in the space it serves while that revision was current. Only the second is named and goes, with its two vectors, each removal recorded (decision 55); the
    // empty one stays held as it was. Decision 70 changes nothing else of a collection.
    [RuleFact("G-6", "K-3")]
    public async Task M36_a_collection_names_the_generation_with_chunks_beside_an_empty_one_and_not_the_empty_one()
    {
        await using var w = await ModelWorld();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value!;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("cl100k", 200, 400, 20)))).Value;
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "embedder");
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page r73", "revision 73"))).Value;
        var empty = (await PublishAssertCommitted(w, w.B, page.Revision, page.Page, configuration, Chunks())).Value;
        var second = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page.Page, page.Revision, "revision 75"))).Value;
        var withChunks = (await PublishAssertCommitted(w, w.B, second, page.Page, configuration, Chunks("chunk one", "chunk two"))).Value;
        await EmbedAssertCommitted(w, w.B, second, page.Page, withChunks.Generation, space, 2);
        await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page.Page, second, "revision 77"));
        AssertSetup((await VectorsOf(w, w.B, space, withChunks.OutputHash)).Count == 2, "B to hold the second generation's two vectors");
        await w.Elapse(NinetyOneDays);
        var before = (await w.Derived(w.B)).Generations[empty.Generation.Id];
        var removed = (await w.Removals(w.B)).Count(r => r.Cause == RemovalKind.DerivedRows);

        var collected = await w.RunJob(w.B, SiteJob.ChunkCollection);

        Assert.Equal(withChunks.Generation, Assert.Single(collected.GenerationsCollected));
        await AssertChunksNotHeld(w, w.B, withChunks.Generation, "its revision is superseded and the minimum age has passed");
        Assert.Empty(await VectorsOf(w, w.B, space, withChunks.OutputHash));
        Assert.Equal(removed + 4, (await w.Removals(w.B)).Count(r => r.Cause == RemovalKind.DerivedRows));
        Assert.Equal(before, (await w.Derived(w.B)).Generations[empty.Generation.Id]);
        await AssertChunksHeld(w, w.B, empty.Generation, GenerationOutput.EmptyOutputHash);
    }

    // ---- M37: G-6 (decision 71), G-8, X-6 ---------------------------------------------------------------------------------------------------

    // A holds two pages, each with a superseded first revision: one generation of the first page's first revision with no chunks, and one of the second page's with a
    // chunk. B is seeded from A. "A seeded site holds the empty chunk set of every generation its seed gives it whose output is empty, whether or not that generation is
    // lexically active: a seed has no chunk to carry for one" (G-6, decision 71); the generation with a chunk, of a superseded revision, is not carried (decision 55). 91 days
    // later a chunk collection at the seeded site names neither: the first is never collected (decision 70), the second is not held. An expunge there of the first page's
    // current revision makes the older one current again (X-6): its empty generation is held and lexically active, nothing is asked of a peer for it, and no alert of G-8
    // stands. The model held at the import only what the seed carried.
    [RuleFact("G-6", "G-8", "X-6")]
    public async Task M37_a_seeded_site_holds_every_empty_chunk_set_its_seed_gives_it()
    {
        await using var w = await ModelWorld();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value!;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("cl100k", 200, 400, 20)))).Value;
        var emptyPage = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page e1", "empty one"))).Value;
        var empty = (await PublishAssertCommitted(w, w.A, emptyPage.Revision, emptyPage.Page, configuration, Chunks())).Value;
        var newer = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, emptyPage.Page, emptyPage.Revision, "empty two"))).Value;
        var chunkedPage = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page c1", "chunked one"))).Value;
        var chunked = (await PublishAssertCommitted(w, w.A, chunkedPage.Revision, chunkedPage.Page, configuration, Chunks("chunk one"))).Value;
        await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, chunkedPage.Page, chunkedPage.Revision, "chunked two"));
        await w.Settle();
        AssertSetup(empty.OutputHash == GenerationOutput.EmptyOutputHash, "the first generation committed with the empty output's hash");

        var seeded = (await w.SeedFrom(await w.ExportSeed(w.A), w.B)).Instance;

        await AssertChunksHeld(w, seeded, empty.Generation, GenerationOutput.EmptyOutputHash);
        await AssertChunksNotHeld(w, seeded, chunked.Generation, "a seed carries nothing of a superseded revision's generation with chunks");
        await AssertChunksOnlyUnderRecordedHash(w, seeded);

        await w.Elapse(NinetyOneDays);
        Assert.Empty((await w.RunJob(seeded, SiteJob.ChunkCollection)).GenerationsCollected);
        await AssertChunksHeld(w, seeded, empty.Generation, GenerationOutput.EmptyOutputHash);

        await w.ActAssertCommitted(new Expunge(seeded, w.Admin, ExpungeTarget.Of(newer), "reason 37"));

        var held = (await w.Derived(seeded)).Generations[empty.Generation.Id];
        Assert.True(held.ChunksPresent && held.FullTextIndexed, "the older revision's empty generation is held and lexically active");
        Assert.Equal(GenerationOutput.EmptyOutputHash, held.ChunksHash);
        (await w.Report(seeded)).AssertNoActiveAlert(AlertKind.NoChunksWithRecordedHash);
        Assert.Empty((await w.Pull(seeded, w.A)).ChunkSetsObtained);
        (await w.Report(seeded)).AssertNoActiveAlert(AlertKind.NoChunksWithRecordedHash);
    }

    // ---- M38, M39: I-6, K-4 (decision 72), the contract on CompleteRestore -------------------------------------------------------------------

    // A is backed up; B writes and the sites settle; B stops, and A's backup is restored replacing A, rejoining and stopped before its replay, so its mark is pending: no
    // instance of B could be reached. B starts again and A#2 pulls from it, everything or the handshake alone. "An exchange gives no mark: what a pull brings while the
    // mark is pending is applied, and the next completion still asks. A completion whose call is not answered leaves the mark pending, whatever an exchange has brought
    // since" (I-6, decision 72). B stops before the completion: the call is not answered, and the restore opens degraded on the operator's acknowledgement, or reports the
    // replay with the mark still not shown. With B left running (the control), the completion's call is answered and the mark is taken from that answer: B's stream at what
    // B holds of it, and A's old stream; the restore opens after a pull of everything and replays after a handshake alone. The same at a site that holds no row for its peer
    // (A backed up before the sites registered each other). The model took the mark from the pull.
    [RuleTheory("I-6", "K-4", "I-7")]
    [InlineData("a row", "everything", true, true)]
    [InlineData("a row", "everything", false, true)]
    [InlineData("a row", "handshake", true, true)]
    [InlineData("a row", "handshake", false, true)]
    [InlineData("a row", "everything", true, false)]
    [InlineData("a row", "everything", false, false)]
    [InlineData("a row", "handshake", true, false)]
    [InlineData("a row", "handshake", false, false)]
    [InlineData("no row", "everything", true, true)]
    [InlineData("no row", "everything", false, true)]
    [InlineData("no row", "handshake", true, true)]
    [InlineData("no row", "handshake", false, true)]
    [InlineData("no row", "everything", true, false)]
    [InlineData("no row", "everything", false, false)]
    [InlineData("no row", "handshake", true, false)]
    [InlineData("no row", "handshake", false, false)]
    public async Task M38_a_pending_mark_is_taken_from_the_completions_answer_and_from_no_exchange(string peerRow, string pull, bool acknowledged, bool peerGoneAtTheCompletion)
    {
        await using var w = await ModelWorld(peerRow == "no row" ? spec => spec with { RegisterPeers = false } : null);
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p1", "ops"))).Value!;
        var backup = await BackupAndSettle(w, w.A, peerRow);
        var aOld = await StreamOf(w, w.A);
        await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g6", "text 6"));
        await w.Settle();
        await w.StopInstance(w.B);
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true, OpenDegradedIfUnreachable = acknowledged })).Instance;
        AssertSetup((await w.Replication(a2)).HighWaterMark.Count == 0, "A#2's mark to be pending, B out of reach at its adoption");
        await w.StartInstance(w.B);
        (await (pull == "everything" ? w.Pull(a2, w.B) : w.Handshake(a2, w.B))).AssertExchange(ExchangeResult.Completed);
        if (peerGoneAtTheCompletion)
        {
            await w.StopInstance(w.B);
        }

        var completed = await w.Act(new CompleteRestore(a2));

        var mark = (await w.Replication(a2)).HighWaterMark;
        if (peerGoneAtTheCompletion)
        {
            Assert.Equal(acknowledged ? RestoreStep.OpenDegraded : RestoreStep.Replaying, completed.Step);
            Assert.Empty(mark);
            return;
        }

        Assert.Equal(pull == "everything" ? RestoreStep.Open : RestoreStep.Replaying, completed.Step);
        var b = await StreamOf(w, w.B);
        Assert.Equal(2, mark.Count);
        Assert.Equal(await HeadOf(w, w.B, b), mark[b]);
        Assert.True(mark.ContainsKey(aOld), "the mark lists A's old stream");
    }

    // A is backed up; B writes, is backed up, and writes again. B's backup is restored beside B (B#2), which replays from A and stays in maintenance, B#1 still running
    // beside it; B#2 pulls from A, and B#1 makes itself known to A in a handshake. A's backup is restored replacing A, rejoining and stopped: B#2 is in maintenance and so
    // out of reach, and A#2's mark is pending. A#2 pulls from B#1, everything or the handshake alone. "The peer answers when an instance of it answers the call a completion
    // makes ... whether or not that instance is the peer's current incarnation: whoever answers is a holder in reach" (I-6, decision 72), and the completion asks over the
    // instance's link, which reaches the instance of the peer site that last answered a pull of this instance (the contract on CompleteRestore, M39): B#1, not B#2.
    // - B#1 stops before the completion: the call is not answered, and the mark stays pending (degraded on the acknowledgement, replaying otherwise).
    // - B#2 completes its own restore and leaves maintenance first, with no exchange with A#2: A#2's completion still asks B#1, and not B#2, which would give the mark.
    // - Neither: the same.
    // Decision 146 (1) changed what the last two expect: B#1, which A#2 knows to be an older instance once its answer is merged, gives no mark, where it gave one under decision 72.
    // A site that holds no row for its peer still, after a handshake alone, knows no instance of B for an older one, and takes the mark from B#1's answer: B#2's incarnation at
    // nothing, B#1's stream at what B#1 holds of it, above what A#2 has received.
    // The same at a site that holds no row for its peer. The model built the mark from the backup's report of B (the pull was answered by an older instance), or kept no link
    // but the restore's.
    [RuleTheory("I-6", "K-4", "I-7")]
    [InlineData("a row", "everything", true, "B#1 stopped")]
    [InlineData("a row", "everything", false, "B#1 stopped")]
    [InlineData("a row", "handshake", true, "B#1 stopped")]
    [InlineData("a row", "handshake", false, "B#1 stopped")]
    [InlineData("a row", "everything", false, "B#2 in reach")]
    [InlineData("a row", "everything", false, "neither")]
    [InlineData("a row", "handshake", false, "neither")]
    [InlineData("no row", "everything", true, "B#1 stopped")]
    [InlineData("no row", "everything", false, "B#1 stopped")]
    [InlineData("no row", "handshake", true, "B#1 stopped")]
    [InlineData("no row", "handshake", false, "B#1 stopped")]
    [InlineData("no row", "everything", false, "B#2 in reach")]
    [InlineData("no row", "everything", false, "neither")]
    [InlineData("no row", "handshake", false, "neither")]
    public async Task M39_the_completion_asks_the_instance_of_the_peer_that_last_answered_a_pull(string peerRow, string pull, bool acknowledged, string between)
    {
        await using var w = await ModelWorld(peerRow == "no row" ? spec => spec with { RegisterPeers = false } : null);
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p1", "ops"))).Value!;
        var backupA = await BackupAndSettle(w, w.A, peerRow);
        await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g6", "text 6"));
        var backupB = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g8", "text 8"));
        var b2 = (await w.Restore(new RestoreBackup(backupB) { Rejoin = true, ReplaceInstance = false })).Instance;
        await w.Pull(b2, w.A);
        await w.Handshake(w.B, w.A);
        await w.Cut(w.A, w.B);
        await w.Cut(w.A, b2);
        var a2 = (await w.Restore(new RestoreBackup(backupA) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true, OpenDegradedIfUnreachable = acknowledged })).Instance;
        AssertSetup((await w.Replication(a2)).HighWaterMark.Count == 0, "A#2's mark to be pending, every instance of B out of reach at its adoption");
        await w.Heal(a2, w.B);
        (await (pull == "everything" ? w.Pull(a2, w.B) : w.Handshake(a2, w.B))).AssertExchange(ExchangeResult.Completed);
        if (between == "B#1 stopped")
        {
            await w.StopInstance(w.B);
        }
        else if (between == "B#2 in reach")
        {
            await w.Heal(a2, b2);
        }

        var completed = await w.Act(new CompleteRestore(a2));

        var mark = (await w.Replication(a2)).HighWaterMark;
        if (between == "B#1 stopped")
        {
            Assert.Equal(acknowledged ? RestoreStep.OpenDegraded : RestoreStep.Replaying, completed.Step);
            Assert.Empty(mark);
            return;
        }

        var b1Stream = await StreamOf(w, w.B);
        var b2Stream = await StreamOf(w, b2);

        // I-6, I-10 (decision 98): only B#1 answers, which A#2 knows, once the answer is merged, to be an older instance of B: the peer is out of reach and the restore
        // waits, whatever its mark says.
        Assert.Equal(RestoreStep.Replaying, completed.Step);
        if (peerRow == "a row" || pull == "everything")
        {
            Assert.Empty(mark); // I-6 (decision 146): an older instance "gives a restore no mark, neither at a completion nor in an adoption".
            return;
        }

        Assert.Equal(3, mark.Count);
        Assert.Equal(Sequence.Zero, mark[b2Stream]);
        Assert.Equal(await HeadOf(w, w.B, b1Stream), mark[b1Stream]);
        var received = (await w.Replication(a2)).Cursors.TryGetValue(b1Stream, out var cursor) ? cursor.Received : Sequence.Zero;
        Assert.True(received < mark[b1Stream], "the mark asks for more of B#1's stream than A#2 has received");
    }

    // q5, the fuzzer's reduced difference: A is backed up (b43) and restored beside, rejoining, a day ahead (A#2); A#2 is backed up (b53); B's backup is restored beside
    // (B#2); the sites settle; b53 is restored beside, rejoining and stopped before its replay, a day ahead (A#3). A#3 pulls everything from B#1, the older instance of B,
    // and completes. The completion asks over A#3's link, which follows B#1, the instance that last answered its pull (M39). While only an instance the site knows to be an older one
    // of its peer answers, the peer is out of reach (I-6, decision 98), and A#3 opens degraded on its acknowledgement.
    // Decision 146 (1) changed what this test expects of the mark: B#1 gives none, and it is pending; under decision 72 it listed B's new incarnation at nothing.
    [RuleFact("I-6", "K-4", "I-7")]
    public async Task M38_q5_an_older_instance_of_the_peer_gives_no_mark_and_the_restore_opens_degraded()
    {
        await using var w = await ModelWorld();
        var dayAhead = TimeSpan.FromSeconds(86400);
        var a2 = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true, WallClockOffset = dayAhead })).Instance;
        await w.Pull(a2, w.B); // I-10 (decision 98): b43 holds no row of B, so A#2 opens after one exchange more, as it opened at once in the seed.
        AssertSetup((await w.Act(new CompleteRestore(a2))).Step == RestoreStep.Open, "A#2 to open");
        var b53 = await w.TakeBackup(a2);
        var b2 = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true })).Instance;
        await w.Settle();
        var a3 = (await w.Restore(new RestoreBackup(b53) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true, WallClockOffset = dayAhead })).Instance;
        (await w.Pull(a3, w.B)).AssertExchange(ExchangeResult.Completed);
        var bNow = (await w.Replication(b2)).CurrentIncarnation;

        var completed = await w.Act(new CompleteRestore(a3));

        Assert.Equal(RestoreStep.OpenDegraded, completed.Step);
        AssertSetup((await w.Replication(a3)).Incarnations.Any(i => i.Incarnation == bNow && i.IsCurrent), "A#3 to know B#2's incarnation as B's current one");
        Assert.Empty((await w.Replication(a3)).HighWaterMark);
    }

    // ---- M40: I-6 ---------------------------------------------------------------------------------------------------------------------------

    // A is backed up; the backup is restored beside A, rejoining, a day ahead (A#2, incarnation X), and B hears of it. B stops; the backup is restored beside again, rejoining
    // and stopped before its replay (A#3, incarnation Y, adopted below X), its mark pending. B starts, and A#3's completion is the first answer it has: B reports X as A's
    // current incarnation. "A restore whose mark was pending because its peer was out of reach makes the same check when the peer answers, and adopts afresh where the peer
    // holds an incarnation of the site with a higher adoption HLC" (I-6). A#3 adopts Z, above X, and retires X and Y; it takes its mark from the same answer, listing Y at what
    // it holds of it and leaving out Z alone; it writes its row and the adoption's audit event under Z, its HLC is now a day ahead of its wall clock, and it replays, not
    // fenced. The model took the mark and left Y current, to be fenced at its first pull.
    [RuleFact("I-6", "I-7", "T-8")]
    public async Task M40_a_completions_answer_that_holds_a_higher_incarnation_of_the_site_makes_the_restore_adopt_afresh()
    {
        await using var w = await ModelWorld();
        var (backup, first, x, a2) = await RestoredAheadThenBackupAgain(w);
        await w.StopInstance(w.B);
        var a3 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false })).Instance;
        var before = await w.Replication(a3);
        var y = before.CurrentIncarnation;
        AssertSetup(before.HighWaterMark.Count == 0 && before.Mode == SiteMode.Maintenance, "A#3's mark to be pending");
        await w.StartInstance(w.B);
        var logged = (await w.Log(a3)).Changes.Count;

        var completed = await w.Act(new CompleteRestore(a3));

        Assert.Equal(RestoreStep.Replaying, completed.Step);
        Assert.Null(completed.Refusal);
        var z = completed.Incarnation;
        Assert.NotNull(z);
        Assert.NotEqual(y, z);
        Assert.NotEqual(x, z);
        var after = await w.Replication(a3);
        Assert.Equal(SiteMode.Maintenance, after.Mode);
        Assert.Equal(z, after.CurrentIncarnation);
        Assert.NotEqual(ReadOnlyReason.IncarnationRetired, after.ReadOnly);
        var ofA = after.Incarnations.Where(i => i.Site == after.Site).ToDictionary(i => i.Incarnation);
        Assert.True(ofA[z!.Value].IsCurrent);
        Assert.True(ofA[x].Fence is not null && ofA[y].Fence is not null && ofA[first].Fence is not null, "X, Y and the first incarnation retired");
        Assert.Equal(await HeadOf(w, a3, new OriginStream(after.Site, y)), ofA[y].Fence);
        Assert.Equal(await HeadOf(w, a2, new OriginStream(after.Site, x)), ofA[x].Fence);
        var xAdopted = (await w.Replication(a2)).Incarnations.Single(i => i.Incarnation == x).AdoptionHlc;
        Assert.True(ofA[z.Value].AdoptionHlc > xAdopted, "Z adopted above X");
        var mark = after.HighWaterMark;
        Assert.Equal(4, mark.Count);
        Assert.True(mark.ContainsKey(new OriginStream(after.Site, y)) && mark.ContainsKey(new OriginStream(after.Site, x)) && mark.ContainsKey(new OriginStream(after.Site, first)));
        Assert.True(mark.ContainsKey(await StreamOf(w, w.B)));
        var underZ = (await w.Log(a3)).Changes.Where(c => c.Envelope.Coordinates.Stream == new OriginStream(after.Site, z.Value)).ToList();
        Assert.Equal(2, underZ.Count);
        Assert.Equal(logged + 2, (await w.Log(a3)).Changes.Count);
        Assert.Contains((await w.Registers(a3)).AuditEvents.Values, e => e.Action == AuditActions.IncarnationAdopted && e.Hlc.Incarnation == z);
        (await w.Report(a3)).AssertAlertActive(AlertKind.HlcAheadOfWallClock);

        // The mark is no longer pending: a second completion adopts nothing more.
        Assert.Equal(z, (await w.Act(new CompleteRestore(a3))).Incarnation);
        Assert.Equal(z, (await w.Replication(a3)).CurrentIncarnation);
    }

    // The same history, and A#3 pulls everything from B before it completes. "A restore that a pull has told, before a completion of its own is answered, that its incarnation
    // is retired does not adopt afresh: it stays retired (I-8), and the remedy is another restore" (I-6). The completion reports the replay, refused read-only as the
    // incarnation is retired, and A#3 writes under no new incarnation.
    [RuleFact("I-6", "I-8")]
    public async Task M40_a_restore_a_pull_told_its_incarnation_is_retired_does_not_adopt_afresh()
    {
        await using var w = await ModelWorld();
        var (backup, _, _, _) = await RestoredAheadThenBackupAgain(w);
        await w.StopInstance(w.B);
        var a3 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false })).Instance;
        var y = (await w.Replication(a3)).CurrentIncarnation;
        await w.StartInstance(w.B);
        await w.Pull(a3, w.B);
        AssertSetup((await w.Replication(a3)).ReadOnly == ReadOnlyReason.IncarnationRetired, "the pull to tell A#3 that its incarnation is retired");

        var completed = await w.Act(new CompleteRestore(a3));

        Assert.Equal(RestoreStep.Replaying, completed.Step);
        Assert.Equal(ReadOnlyReason.IncarnationRetired, completed.Refusal?.ReadOnlyReason);
        Assert.Equal(y, completed.Incarnation);
        Assert.Equal(y, (await w.Replication(a3)).CurrentIncarnation);
        Assert.Equal(ReadOnlyReason.IncarnationRetired, (await w.Replication(a3)).ReadOnly);
    }

    /// <summary>M40: A backed up, restored beside a day ahead and settled. Returns the backup, A's first incarnation, the incarnation A#2 adopted and A#2.</summary>
    private static async Task<(BackupRef Backup, IncarnationId First, IncarnationId Ahead, SiteRef AheadInstance)> RestoredAheadThenBackupAgain(SpecWorld w)
    {
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p1", "ops"));
        await w.Settle();
        var first = (await w.Replication(w.A)).CurrentIncarnation;
        var backup = await w.TakeBackup(w.A);
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, WallClockOffset = TimeSpan.FromSeconds(86400) })).Instance;
        await w.Settle();
        return (backup, first, (await w.Replication(a2)).CurrentIncarnation, a2);
    }

    /// <summary>A backup of <paramref name="site"/> and a settle, the backup taken before the sites register each other where the site is to hold no row for its peer.</summary>
    private static async Task<BackupRef> BackupAndSettle(SpecWorld w, SiteRef site, string peerRow)
    {
        if (peerRow == "a row")
        {
            await w.Settle();
            return await w.TakeBackup(site);
        }

        var backup = await w.TakeBackup(site);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register)); // B, seeded from A, holds A registered already.
        await w.Settle();
        return backup;
    }

    /// <summary>The stream an instance writes under.</summary>
    private static async Task<OriginStream> StreamOf(SpecWorld w, SiteRef instance)
    {
        var state = await w.Replication(instance);
        return new OriginStream(state.Site, state.CurrentIncarnation);
    }

    /// <summary>The highest sequence of a stream an instance's log holds.</summary>
    private static async Task<Sequence> HeadOf(SpecWorld w, SiteRef instance, OriginStream stream) =>
        (await w.Log(instance)).Changes.Select(c => c.Envelope.Coordinates).Where(c => c.Stream == stream).Select(c => c.Sequence).DefaultIfEmpty(Sequence.Zero).Max();

    /// <summary>Two sites on the model alone.</summary>
    private static async Task<SpecWorld> ModelWorld(Func<WorldSpec, WorldSpec>? configure = null) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(
            configure is null ? WorldSpec.TwoSites : configure(WorldSpec.TwoSites), TestContext.Current.CancellationToken));
}
