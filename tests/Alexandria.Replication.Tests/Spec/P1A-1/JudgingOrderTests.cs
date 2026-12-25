using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.Forging;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// What decisions 138 and 139 say of a judging of the buffer and no case does (D-5, X-4): the changes judged at the end
// of a transaction are taken in rounds, and a purge has with it, in its own transaction, what waited for its entity alone.
public sealed class JudgingOrderTests
{
    private static readonly TimeSpan TenMinutes = TimeSpan.FromMinutes(10);

    // The observer is B restored from a backup. In A's stream, of the lower site, three changes wait: X, a page's first
    // new title, for another page, though that comes after it; Y, that other page's creation, for a document; W, the first
    // page's second new title, for the document too. The document's creation Z is of the instance of B that was replaced,
    // so its turn comes after all three, and it waits as unknown until the build is upgraded. At one handshake Z is
    // applied, then the two that waited for it, Y and W, and then X, which waited for Y and by now has lost to W.
    // Catches: the lowest change that is ready taken each time, and the buffer looked through again from its start: X is
    // then judged as soon as Y is, before W, and is applied.
    [SubjectFact(Subjects.JudgingOrder, "D-5", "138")]
    public async Task What_is_judged_at_the_end_is_taken_in_rounds_and_what_waited_for_one_of_a_round_comes_after_them_all()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("A");
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var document = await w.ActAssertCommitted(new CreateDocument(w.B, w.Admin, project, "Guide", "guide.txt", "one"));
        var z = await ChangeAbout(w, w.B, document.Changes, document.Value.Document);
        await w.Pull(w.A, w.B);
        var titled = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "First" })).Last();
        var created = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Another", "Text"));
        var titledAgain = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "Second" })).Last();

        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Document, OperationKind.Create));
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, "B restored to open degraded");
        var observer = restored.Instance;
        await w.Heal(w.A, observer);
        await w.PullThrough(observer, w.A, z);
        var x = await Waiting(titled, created.Value.Page);
        var y = await Waiting(await ChangeAbout(w, w.A, created.Changes, created.Value.Page), document.Value.Document);
        var again = await Waiting(titledAgain, document.Value.Document);
        (await w.Replication(observer)).AssertBufferHolds(z, BufferReason.UnknownOperation);
        AssertSetup(x.Coordinates.CompareTo(y.Coordinates) < 0 && y.Coordinates.CompareTo(again.Coordinates) < 0, "the three to stand in A's stream in this order");
        AssertSetup(again.Coordinates.CompareTo(z.Coordinates) < 0, "the document's creation to have its turn after them");
        await w.SetBuild(observer, SiteBuild.Current);

        var report = (await w.Handshake(observer, w.A)).AssertExchange(ExchangeResult.Completed);

        report.FromBufferOf(z).AssertDisposition(ChangeDisposition.Applied, "Z, the document's creation");
        report.FromBufferOf(y).AssertDisposition(ChangeDisposition.Applied, "Y, the other page's creation, in the first round");
        report.FromBufferOf(again).AssertDisposition(ChangeDisposition.Applied, "W, the second title, in the first round");
        report.FromBufferOf(x).AssertDisposition(ChangeDisposition.Superseded, "X, the first title, in the round after");
        Assert.Equal("Second", (await w.Registers(observer)).Pages[page.Id].Title.Value);

        async Task<ChangeRef> Waiting(ChangeRef original, EntityRef dependency)
        {
            var delivered = Assert.Single((await w.DeliverForged(observer, original, new Forgery.ExtraDependency(dependency))).Delivered);
            return delivered.AssertBuffered(BufferReason.MissingDependencies, $"a change that waits for {dependency}").Change;
        }
    }

    // B's build does not know the creation of a page, so one of A's waits as unknown, and another copy of an update B has
    // waits for that page. A, ahead, purges the page and writes a label, and both are deferred. Once the time has
    // passed one handshake releases them, and the site stops when the purge is committed. The creation is never known.
    // Catches: what waited for the purged page left for a later part, or for good; what is released after the purge in
    // the purge's transaction, at a handshake.
    [SubjectFact(Subjects.JudgingOrder, "X-4", "D-5", "D-2", "139")]
    public async Task A_released_purge_has_with_it_what_waited_for_its_entity_alone_and_nothing_that_is_released_after_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, kept, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var renamed = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, kept) { Title = "Renamed" })).Last();
        await w.Settle();
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Page, OperationKind.Create));
        var created = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"));
        var page = created.Value.Page;
        var creation = await ChangeAbout(w, w.A, created.Changes, page);
        await w.Pull(w.B, w.A);
        var waited = Assert.Single((await w.DeliverForged(w.B, renamed, new Forgery.ExtraDependency(page))).Delivered).Change;
        await w.Skew(w.A, TenMinutes);
        var purge = await ChangeAbout(w, w.A, (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed at once"))).Changes, page);
        var label = await LabelAssertCommitted(w, w.A, "after the purge");
        await w.Pull(w.B, w.A);
        var before = await w.Replication(w.B);
        before.AssertBufferHolds(creation, BufferReason.UnknownOperation);
        before.AssertBufferHolds(waited, BufferReason.MissingDependencies);
        before.AssertBufferHolds(purge, BufferReason.ClockSkew);
        before.AssertBufferHolds(label, BufferReason.ClockSkew);
        await w.Elapse(TenMinutes);

        var stopped = await w.Act(new Interrupted<DeliveryReport>(
            new Pull(w.B, w.A, new PullSelection.HandshakeOnly()), w.B, new Moment.Settled(purge), new Interruption.Stop()));

        Assert.Equal(MomentReached.BetweenTransactions, stopped.Moment);
        await w.StartInstance(w.B);
        (await w.Disposition(w.B, purge)).AssertDisposition(ChangeDisposition.Applied, "the purge");
        (await w.Disposition(w.B, waited)).AssertDisposition(ChangeDisposition.Replayed, "what waited for the page, in the part of its purge");
        (await w.Disposition(w.B, creation)).AssertDisposition(ChangeDisposition.NoOpPurged, "the page's creation, which this build cannot read");
        (await w.Replication(w.B)).AssertBufferHolds(label, BufferReason.ClockSkew);

        (await w.Handshake(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        (await w.Disposition(w.B, label)).AssertDisposition(ChangeDisposition.Applied, "the label, in the next exchange");
        (await w.Replication(w.B)).AssertBufferEmpty();
    }
}
