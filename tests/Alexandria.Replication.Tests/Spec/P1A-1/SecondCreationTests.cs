using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.Forging;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// C-188 and C-189 (N-2, N-3, G-3, G-4, D-4; decision 143): one site creates a row with a derived identifier twice, under
// two incarnations, and the creation with the lower HLC wins, whichever comes first and however the row was come by. The
// site is A, restored from a backup taken before the first creation.
public sealed class SecondCreationTests
{
    /// <summary>How A is restored before it creates again.</summary>
    public enum Restored
    {
        Isolated,
        Degraded,
    }

    // ---- C-188: a generation and its vectors -----------------------------------------------------------

    // B meets A's first set and then the second, and the restored A its second and then the first.
    // Catches: of two sets of one site the later to arrive kept, or the earlier, so that which vectors a site holds hangs on
    // the order; the coordinates of a generation moved to the publication that came last.
    [CaseTheory("C-188", "G-4", "G-3", "N-2", "N-3", Phase = "1A")]
    [InlineData(Restored.Isolated)]
    [InlineData(Restored.Degraded)]
    public async Task C188_of_two_publications_and_two_sets_of_one_site_with_one_output_the_first_are_kept_at_both_sites(Restored how)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var backup = await w.TakeBackup(w.A);
        var first = await PublishAndEmbed(w, w.A, d, "text", vectorSeed: 1);
        await w.Settle();
        var vectors = await VectorsOf(w, w.B, d.Space, first.Output);
        AssertSetup(vectors.Count == 1 && vectors[0].Origin == first.Set.Coordinates, "B to hold the vectors of the first set");
        var a2 = await RestoredAgain(w, backup, how);
        var second = await PublishAndEmbed(w, a2, d, "text", vectorSeed: 2);
        AssertSetup(second.Publication.Hlc > first.Publication.Hlc && second.Set.Hlc > first.Set.Hlc, "the second pair to have the higher HLCs");
        AssertSetup((await VectorsOf(w, a2, d.Space, first.Output)).Single().Vector != vectors[0].Vector, "the second set to have vectors of its own");

        await Joined(w, a2, how);

        foreach (var site in new[] { w.B, a2 })
        {
            Assert.Equal((first.Publication.Coordinates, first.Output), await GenerationAt(w, site, first.Generation));
            Assert.Equal(vectors, await VectorsOf(w, site, d.Space, first.Output));
        }

        await w.AssertFreshOk(a2, w.B);
    }

    // Catches: the origin's later publication taken for the final one; the losing text left with its chunks or vectors at the
    // site that wrote it; no alert, because the two publications are of one site.
    [CaseTheory("C-188", "G-3", "D-4", "N-2", "N-3", Phase = "1A")]
    [InlineData(Restored.Isolated)]
    [InlineData(Restored.Degraded)]
    public async Task C188_of_two_outputs_of_one_site_the_first_wins_at_both_sites_and_each_names_the_source(Restored how)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var backup = await w.TakeBackup(w.A);
        var first = await PublishAndEmbed(w, w.A, d, "first text", vectorSeed: 1);
        await w.Settle();
        var a2 = await RestoredAgain(w, backup, how);
        var second = await PublishAndEmbed(w, a2, d, "second text", vectorSeed: 2);
        AssertSetup(second.Generation == first.Generation && second.Output != first.Output, "one generation with two outputs");
        AssertSetup(second.Publication.Hlc > first.Publication.Hlc, "the second publication to have the higher HLC");

        await Joined(w, a2, how);

        foreach (var site in new[] { w.B, a2 })
        {
            Assert.Equal((first.Publication.Coordinates, first.Output), await GenerationAt(w, site, first.Generation));
            await AssertChunksHeld(w, site, first.Generation, first.Output);
            var vector = Assert.Single((await w.Derived(site)).Embeddings.Values);
            Assert.Equal((first.Output, first.Set.Coordinates), (vector.OutputHash, vector.Origin));
            Assert.Contains((await w.Report(site)).AssertAlertActive(AlertKind.GenerationOutputDiffers), a => a.Subjects.Contains(d.Revision));
        }

        await w.AssertFreshOk(a2, w.B);
    }

    // B has the first publication and not its set, and embeds the text itself. The restored A holds its own second
    // publication, with another text, when B's set reaches it; A's first publication reaches it after that.
    // Catches: B's set left to wait for a publication that nothing announces; the restored A left without vectors.
    [CaseFact("C-188", "D-4", "G-3", "G-7", "N-2", Phase = "1A")]
    public async Task C188_the_other_sites_set_of_the_first_text_is_discarded_at_step_7_before_that_text_arrives_and_the_reconciler_makes_up_for_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var backup = await w.TakeBackup(w.A);
        var first = await PublishAndEmbed(w, w.A, d, "first text", vectorSeed: 1);
        await w.PullThrough(w.B, w.A, first.Publication);
        AssertSetup(await w.StoredChange(w.B, first.Set) is null, "B not to have received A's set");
        var ofB = (await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, first.Generation, d.Space, vectorSeed: 3)).Last();
        var a2 = await RestoredAgain(w, backup, Restored.Isolated);
        await PublishAndEmbed(w, a2, d, "second text", vectorSeed: 2);
        await w.Heal(a2, w.B);
        var enabled = await w.Act(new EnableReplication(a2) { StopBeforeReplay = true });
        AssertSetup(enabled.Step == RestoreStep.Adopted, $"the enabling to stop before the replay ({enabled.Step})");

        var replay = await w.PullInOrder(a2, w.B, ofB, first.Publication);

        replay.Got(ofB).AssertDisposition(ChangeDisposition.Discarded(7), "B's set of a text that loses at the restored A as yet");
        replay.Got(first.Publication).AssertDisposition(ChangeDisposition.Applied, "A's first publication");
        await w.CompleteAssertOpen(a2, w.B);
        await w.Settle();
        Assert.Equal((first.Publication.Coordinates, first.Output), await GenerationAt(w, a2, first.Generation));
        Assert.Empty((await w.Derived(a2)).Embeddings);
        Assert.Contains(new SourceInSpace(d.Revision, d.Space), (await w.RunJob(a2, SiteJob.EmbeddingReconciler)).QueuedForLocalEmbedding);
        await EmbedAssertCommitted(w, a2, d.Revision, d.Page, first.Generation, d.Space, vectorSeed: 4);
        Assert.Single(await VectorsOf(w, a2, d.Space, first.Output));
    }

    private sealed record Pair(EntityRef Generation, ContentHash Output, ChangeRef Publication, ChangeRef Set);

    private static async Task<Pair> PublishAndEmbed(SpecWorld w, SiteRef site, DerivedWorld d, string text, int vectorSeed)
    {
        var published = await DerivedSetup.PublishAssertCommitted(w, site, d.Revision, d.Page, d.Configuration, Chunks(text));
        var set = await EmbedAssertCommitted(w, site, d.Revision, d.Page, published.Value.Generation, d.Space, vectorSeed);
        return new Pair(published.Value.Generation, published.Value.OutputHash, published.Last(), set.Last());
    }

    private static async Task<SiteRef> RestoredAgain(SpecWorld w, BackupRef backup, Restored how)
    {
        await w.Elapse(TimeSpan.FromMinutes(1));
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(how == Restored.Isolated
            ? new RestoreBackup(backup)
            : new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == (how == Restored.Isolated ? RestoreStep.OpenIsolated : RestoreStep.OpenDegraded), $"A restored to open ({restored.Step})");
        return restored.Instance;
    }

    private static async Task Joined(SpecWorld w, SiteRef a2, Restored how)
    {
        await w.Heal(a2, w.B);
        if (how == Restored.Isolated)
        {
            Assert.Equal(RestoreStep.Open, (await w.Act(new EnableReplication(a2))).Step);
        }

        await w.Settle();
    }

    private static async Task<(Coordinates Origin, ContentHash Output)> GenerationAt(SpecWorld w, SiteRef site, EntityRef generation)
    {
        var row = (await w.Registers(site)).Generations[generation.Id];
        return (row.Origin, row.OutputHash);
    }

    // ---- C-189: a row held without its creation --------------------------------------------------------

    /// <summary>How B comes to hold a row and not the change that created it.</summary>
    public enum Come
    {
        FromASeed,
        FromABackupOfASeededSite,
        AfterPruning,
    }

    /// <summary>The three rows one instance of A creates, with what follows each creation as that instance holds it.</summary>
    private sealed record Rows(
        EntityRef Space, ChangeRef OfSpace, ContentHash Probes,
        EntityRef Generation, ChangeRef OfGeneration, ContentHash Output,
        EntityRef Principal, ChangeRef OfPrincipal, PrincipalKind Kind);

    // A creates a space, a generation and a principal of a directory, and again under another incarnation: the generation
    // from another text, and the principal as a group. The instance restored runs beside the first, on a machine an hour
    // behind where its creations are to have the lower HLCs. B takes the rows of the one, and then the changes of the other.
    // Catches: a row whose creation's HLC is not held taken for the earliest, or for the latest; the HLC looked up in the
    // log, which a seeded site never had and a pruned one has no more; coordinates that change and what follows them not.
    // The contract's probe vectors differ by site and not by incarnation, so for the space only the coordinates tell.
    [CaseTheory("C-189", "N-2", "N-3", "D-7", "K-1", Phase = "1A")]
    [InlineData(Come.FromASeed, false, false)]
    [InlineData(Come.FromASeed, false, true)]
    [InlineData(Come.FromASeed, true, false)]
    [InlineData(Come.FromASeed, true, true)]
    [InlineData(Come.FromABackupOfASeededSite, false, false)]
    [InlineData(Come.FromABackupOfASeededSite, false, true)]
    [InlineData(Come.FromABackupOfASeededSite, true, false)]
    [InlineData(Come.FromABackupOfASeededSite, true, true)]
    [InlineData(Come.AfterPruning, false, false)]
    [InlineData(Come.AfterPruning, false, true)]
    [InlineData(Come.AfterPruning, true, false)]
    [InlineData(Come.AfterPruning, true, true)]
    public async Task C189_a_row_held_without_its_creation_ends_with_the_creation_of_the_lower_hlc(Come come, bool holdsTheSecond, bool secondIsLower)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.A);
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        await w.Elapse(TimeSpan.FromSeconds(30));
        var first = await Created(w.A, "first text", new PrincipalSpec.DirectoryUser("provider", "realm", "one", "One"), PrincipalKind.User);
        await w.Elapse(TimeSpan.FromMinutes(1));
        var restored = await w.Restore(new RestoreBackup(backup)
        {
            Rejoin = true,
            ReplaceInstance = false,
            OpenDegradedIfUnreachable = true,
            WallClockOffset = secondIsLower ? TimeSpan.FromHours(-1) : TimeSpan.Zero,
        });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"A restored to open degraded ({restored.Step})");
        var a2 = restored.Instance;
        var second = await Created(a2, "second text", new PrincipalSpec.DirectoryGroup("provider", "realm", "one", "One"), PrincipalKind.Group);
        AssertSetup((first.Space, first.Generation, first.Principal) == (second.Space, second.Generation, second.Principal), "the same three rows");
        AssertSetup(
            secondIsLower == second.OfPrincipal.Hlc < first.OfSpace.Hlc && secondIsLower == second.OfSpace.Hlc < first.OfPrincipal.Hlc,
            "the order of the HLCs this run sets out to have");

        var (holder, held) = holdsTheSecond ? (a2, second) : (w.A, first);
        var b = await HoldingWithoutTheChanges(holder, held);
        await AssertRows(b, held);
        var (other, arriving) = holdsTheSecond ? (w.A, first) : (a2, second);
        await w.Cut(b, holder);
        await w.Heal(b, other);

        var report = (await w.Pull(b, other)).AssertExchange(ExchangeResult.Completed);

        Assert.All([arriving.OfSpace, arriving.OfGeneration, arriving.OfPrincipal], c =>
            Assert.True(report.Got(c)?.Disposition is { Kind: DispositionKind.Applied or DispositionKind.Superseded }, $"D-7: {c} is judged by its row's rule."));
        await AssertRows(b, secondIsLower ? second : first);
        (await w.Report(b)).AssertNoActiveAlert(AlertKind.ChangeRejected);

        async Task<Rows> Created(SiteRef site, string text, PrincipalSpec principal, PrincipalKind kind)
        {
            var space = await w.ActAssertCommitted(new CreateEmbeddingSpace(site, w.Admin, SpaceSpec));
            var generation = await DerivedSetup.PublishAssertCommitted(w, site, revision, page, configuration, Chunks(text));
            var entry = await w.ActAssertCommitted(new CreatePrincipal(site, w.Admin, principal));
            var rows = await w.Registers(site);
            return new Rows(
                space.Value, space.Last(), rows.EmbeddingSpaces[space.Value.Id].ProbeVectors,
                generation.Value.Generation, generation.Last(), generation.Value.OutputHash,
                entry.Value, Assert.Single(entry.Changes), kind);
        }

        async Task<SiteRef> HoldingWithoutTheChanges(SiteRef from, Rows rows)
        {
            await w.Heal(from, w.B);
            SiteRef instance;
            if (come == Come.AfterPruning)
            {
                instance = w.B;
                await w.Pull(w.B, from);
                await w.Pull(from, w.B);
                await w.Elapse(TimeSpan.FromDays(91));
                await w.Pull(w.B, from);
                await w.Pull(from, w.B);
                await w.RunJob(w.B, SiteJob.ChangeLogPruning);
            }
            else
            {
                var seeded = await w.SeedFrom(from, w.B);
                AssertSetup(seeded.Step == RestoreStep.Open, $"the seeded B to open ({seeded.Step})");
                instance = seeded.Instance;
                if (come == Come.FromABackupOfASeededSite)
                {
                    var ofSeeded = await w.TakeBackup(instance);
                    await w.Cut(instance, from);
                    var again = await w.Restore(new RestoreBackup(ofSeeded) { Rejoin = true, OpenDegradedIfUnreachable = true });
                    AssertSetup(again.Step == RestoreStep.OpenDegraded, $"B restored to open degraded ({again.Step})");
                    instance = again.Instance;
                }
            }

            foreach (var change in new[] { rows.OfSpace, rows.OfGeneration, rows.OfPrincipal })
            {
                AssertSetup(await w.StoredChange(instance, change) is null, "B to hold no change that created the rows");
            }

            return instance;
        }

        async Task AssertRows(SiteRef site, Rows expected)
        {
            var rows = await w.Registers(site);
            var space = rows.EmbeddingSpaces[expected.Space.Id];
            Assert.Equal((expected.OfSpace.Coordinates, expected.Probes), (space.Origin, space.ProbeVectors));
            var generation = rows.Generations[expected.Generation.Id];
            Assert.Equal((expected.OfGeneration.Coordinates, expected.Output), (generation.Origin, generation.OutputHash));
            await AssertChunksHeld(w, site, expected.Generation, expected.Output);
            var principal = rows.Principals[expected.Principal.Id];
            Assert.Equal((expected.OfPrincipal.Coordinates, expected.Kind), (principal.Origin, principal.Kind));
        }
    }
}
