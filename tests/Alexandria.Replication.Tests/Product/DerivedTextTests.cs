using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// The contest of two texts of one generation (G-3, N-3), of two vectors of one chunk (G-4), and the
// alerts that stand while a text is in doubt (G-3, G-8).
public sealed class DerivedTextTests
{
    private static readonly TimeSpan PastMinimumAge = TimeSpan.FromDays(91);

    // G-3 (pins choice 4, the alert at both sites): the alert of G-3 stands where the losing
    // publication arrives after the winner too. B, not the origin, publishes "Y"; A, the origin,
    // publishes "X"; cut off, then settled.
    [Fact]
    public async Task The_alert_of_G3_stands_where_the_losing_publication_arrives_second()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        await w.Cut(w.A, w.B);
        await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks("Y"));
        await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X"));
        await w.Heal(w.A, w.B);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            var alerts = (await w.Report(site)).AssertAlertActive(AlertKind.GenerationOutputDiffers);
            Assert.Contains(alerts, a => a.Subjects.Contains(d.Revision));
        }
    }

    // G-3 and G-1 (pins the removal of the loser's extra ordinals): the winner's text has fewer
    // chunks than the loser's; the loser's extra chunks go, and each site holds exactly the winner's
    // chunk set under the recorded hash.
    [Fact]
    public async Task The_losers_extra_chunks_go_when_the_winners_text_has_fewer()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        await w.Cut(w.A, w.B);
        var byB = (await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks("Y1", "Y2", "Y3"))).Value;
        var byA = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X"))).Value;
        await w.Heal(w.A, w.B);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            await AssertChunksHeld(w, site, byB.Generation, byA.OutputHash);
            await AssertChunksOnlyUnderRecordedHash(w, site);
        }
    }

    // G-4 and D-4 step 5 (pins "higher-ranked" as strictly higher): a site that embedded a generation
    // itself, receiving the origin's set of the same generation and text, takes the origin's vectors;
    // its own generation fully embedded is not a higher-ranked one.
    [Fact]
    public async Task The_origins_set_replaces_a_sites_own_vectors_of_the_same_generation()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var siteA = (await w.Replication(w.A)).Site;
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first", "second"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, g.Generation, d.Space, vectorSeed: 2);
        var fromA = (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g.Generation, d.Space, vectorSeed: 1)).Last();
        await w.Heal(w.A, w.B);
        (await w.Pull(w.B, w.A)).Got(fromA).AssertDisposition(ChangeDisposition.Applied, "the origin's set at B, which holds its own");
        var atB = await VectorsOf(w, w.B, d.Space, g.OutputHash);
        Assert.Equal(2, atB.Count);
        Assert.All(atB, v => Assert.Equal(siteA, v.OriginSiteId));
    }

    // G-3 and N-3 (pins the lower HLC between two incarnations of one site): A#1 publishes "X"; A is
    // restored isolated from a backup taken before, publishes "Y" at a later HLC, and enables
    // replication; both sites end with A#1's publication.
    [Fact]
    public async Task Between_two_incarnations_of_the_origin_the_earlier_publication_wins()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var backup = await w.TakeBackup(w.A);
        var first = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X"));
        await w.Settle();
        var restored = await w.Restore(new RestoreBackup(backup));
        var a2 = restored.Instance;
        await w.Elapse(TimeSpan.FromMinutes(5));
        var second = await w.Act(new PublishGeneration(a2, w.Jobs, d.Revision, d.Page, 1, 1, d.Configuration, Chunks("Y")));
        AssertSetup(second.IsCommitted && second.Changes.Count == 1, $"A#2 to publish its own text ({second.Refusal?.Kind})");
        var enabled = await w.Act(new EnableReplication(a2));
        if (enabled.Step != RestoreStep.Open)
        {
            await w.CompleteAssertOpen(a2, w.B);
        }

        await w.Settle();
        foreach (var site in new[] { a2, w.B })
        {
            var row = (await w.Registers(site)).Generations[first.Value.Generation.Id];
            Assert.Equal(first.Value.OutputHash, row.OutputHash);
            Assert.Equal(first.Last().Coordinates, row.Origin);
        }
    }

    // G-8 (pins choice 5, the alert's conditions): the alert needs the peer's refusal, and stands
    // only while the generation is lexically active. C-106's history: no alert after the differing
    // derivations until an exchange asks; then raised; gone once a newer generation is published.
    [Fact]
    public async Task The_alert_of_G8_needs_the_peers_refusal_and_ends_with_the_generations_activity()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X"));
        await w.Settle();
        var r2 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "second"))).Value;
        await w.Settle();
        await w.Elapse(PastMinimumAge);
        await w.RunJob(w.A, SiteJob.ChunkCollection);
        await w.RunJob(w.B, SiteJob.ChunkCollection);
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(r2), "removed"));
        await w.Settle();
        await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("Z"));
        await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks("W"));
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.NoChunksWithRecordedHash);
        await w.Settle();
        (await w.Report(w.A)).AssertAlertActive(AlertKind.NoChunksWithRecordedHash);
        await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("Z"), extractor: 2);
        await w.Settle();
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.NoChunksWithRecordedHash);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.NoChunksWithRecordedHash);
    }
}
