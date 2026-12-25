using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.Forging;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// C-167 (D-5, decision 126): a change that was admitted and that its own rule rejected stands in the log with
// that disposition, and is a change of its stream as any other: acknowledged, served and pruned. A change turned
// away at admission is not in the log and is not served; the one that holds its coordinates is.
public sealed class ServedRejectionTests
{
    // B makes a page. A takes it, is backed up, and then writes five changes, of which B rejects the first, the
    // third and the last: a second write to the page's revision, the creation of the page under coordinates of A's
    // own, and a publication under a hash that its chunks do not give. A is lost and restored from the backup, and
    // gets its own stream back from B.
    // Catches:
    // - the rejected change left out of what is served: A#2 meets a gap, or does not receive one of the three, or
    //   (the last) never reaches its high-water mark and does not open;
    // - a stream served from the lowest change that was applied: the first rejected change is missing, and A#2 takes
    //   the stream for pruned;
    // - B's verdict served with the change, or the change served and taken unjudged: A#2 has another disposition, no
    //   alert, or a row that B rejected;
    // - a rejected change that is not acknowledged, or is kept for ever.
    [CaseFact("C-167", "D-5", "D-7", "I-7", "K-1", Phase = "1A")]
    public async Task C167_changes_a_site_rejects_are_acknowledged_served_to_the_restored_origin_judged_there_again_and_pruned()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await PageAssertCommitted(w, w.B);
        await w.Pull(w.A, w.B);
        await w.Pull(w.B, w.A);
        var stream = await w.CurrentStream(w.A);
        await PruneEverything(w, w.A, w.B);
        AssertSetup((await w.Log(w.B)).Changes.All(c => c.Ref.Coordinates.Stream != stream), "B to hold no change of A's stream yet");
        var newPage = await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, d.Project, "Another", "Text"));
        await w.Pull(w.A, w.B);
        var backup = await w.TakeBackup(w.A);

        var secondWrite = await LabelAssertCommitted(w, w.A, "one");
        var second = await LabelAssertCommitted(w, w.A, "two");
        var creation = await LabelAssertCommitted(w, w.A, "three");
        var fourth = await LabelAssertCommitted(w, w.A, "four");
        var published = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, ChunksOf("right"));
        var publication = Assert.Single(published.Changes);
        var (page, revision) = (newPage.Value.Page, newPage.Value.Revision);
        await w.Act(new ForgeInLog(w.A, secondWrite, await ChangeAbout(w, w.B, newPage.Changes, revision), new Forgery.SecondWrite()));
        await w.Act(new ForgeInLog(w.A, creation, await ChangeAbout(w, w.B, newPage.Changes, page), new Forgery.OtherCoordinates()));
        await w.Act(new ForgeInLog(w.A, publication, publication, PublicationWith(ChunksOf("right"), ChunkFault.AnotherText)));
        var rejected = new (ChangeRef Change, RejectionReason Reason, string What)[]
        {
            (secondWrite, RejectionReason.SecondWrite, "a second write to a revision"),
            (creation, RejectionReason.Fault, "the creation of a page held under other coordinates"),
            (publication, RejectionReason.WrongOutputHash, "a publication whose chunks do not give its hash"),
        };
        var all = new[] { secondWrite, second, creation, fourth, publication };

        var atB = await w.Pull(w.B, w.A);

        foreach (var (change, reason, what) in rejected)
        {
            atB.Got(change).AssertDisposition(ChangeDisposition.Rejected(reason), what);
            await AssertRejectedAndReported(w, w.B, change, ChangeDisposition.Rejected(reason), what);
        }

        Assert.Equal(all, await HeldOf(w, w.B, stream));
        await AssertPassed(w, w.B, publication);
        await w.Handshake(w.B, w.A);
        var siteB = (await w.Replication(w.B)).Site;
        Assert.Equal(publication.Coordinates.Sequence, (await w.Replication(w.A)).PeerOf(siteB)!.AcknowledgedWatermarks[stream]);

        var restored = await RestoreAssertStoppedBeforeReplay(w, backup);
        var replay = await w.Pull(restored, w.B);

        // Every change of the five, each once and in the order of its sequence: the three among the others, no gap.
        Assert.Equal(all.Select(c => c.Id), replay.Delivered.Where(c => c.Change.Coordinates.Stream == stream).Select(c => c.Change.Id));
        foreach (var (change, reason, what) in rejected)
        {
            replay.Got(change).AssertDisposition(ChangeDisposition.Rejected(reason), $"{what}, served back to its origin");
            await AssertRejectedAndReported(w, restored, change, ChangeDisposition.Rejected(reason), what);
        }

        replay.Got(second).AssertDisposition(ChangeDisposition.Applied, "the change between the first two");
        replay.Got(fourth).AssertDisposition(ChangeDisposition.Applied, "the change between the last two");
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(restored))).Step);
        var atA2 = await w.Registers(restored);
        var rowsAtB = await w.Registers(w.B);
        Assert.Equal((rowsAtB.Pages[page.Id], rowsAtB.Revisions[revision.Id]), (atA2.Pages[page.Id], atA2.Revisions[revision.Id]));
        Assert.False(atA2.Generations.ContainsKey(published.Value.Generation.Id), "G-3: a rejected publication stores no row of the generation.");

        await PruneEverything(w, restored, w.B);
        Assert.Empty(await HeldOf(w, w.B, stream));
        Assert.Empty(await HeldOf(w, restored, stream));
    }

    // B holds a change of A's and is sent another under the same coordinates, which it turns away. A is restored from
    // a backup taken before the change.
    // Catches: the change that was turned away kept in the log and served, beside the one that holds its coordinates
    // or in its place.
    [CaseFact("C-167", "D-5", "D-7", "I-7", Phase = "1A")]
    public async Task C167_a_change_turned_away_for_its_coordinates_is_not_served_and_the_change_that_holds_them_is()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var stream = await w.CurrentStream(w.A);
        var backup = await w.TakeBackup(w.A);
        var held = await LabelAssertCommitted(w, w.A, "held");
        await w.Pull(w.B, w.A);
        var turnedAway = Assert.Single((await w.DeliverForged(w.B, held, new Forgery.ReusedCoordinates())).Delivered);
        turnedAway.AssertDisposition(ChangeDisposition.Rejected(RejectionReason.CoordinatesReused), "another change at the coordinates of one B holds");
        Assert.Null(await w.StoredChange(w.B, turnedAway.Change));

        var restored = await RestoreAssertStoppedBeforeReplay(w, backup);
        var replay = await w.Pull(restored, w.B);

        Assert.Equal([held], replay.Delivered.Where(c => c.Change.Coordinates.Stream == stream).Select(c => c.Change));
        replay.Got(held).AssertDisposition(ChangeDisposition.Applied, "the change that holds the coordinates");
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(restored))).Step);
        (await w.Report(restored)).AssertNoActiveAlert(AlertKind.ChangeRejected);
    }

    private static async Task<IEnumerable<ChangeRef>> HeldOf(SpecWorld w, SiteRef site, OriginStream stream) =>
        (await w.Log(site)).Changes.Where(c => c.Ref.Coordinates.Stream == stream).Select(c => c.Ref);

    /// <summary>Both sites acknowledge all they hold, the minimum age passes, and both prune what K-1 allows.</summary>
    private static async Task PruneEverything(SpecWorld w, SiteRef a, SiteRef b)
    {
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(91));
        await w.Settle();
        await w.RunJob(a, SiteJob.ChangeLogPruning);
        await w.RunJob(b, SiteJob.ChangeLogPruning);
    }
}
