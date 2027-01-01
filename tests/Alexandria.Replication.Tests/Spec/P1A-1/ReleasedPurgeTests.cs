using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.Forging;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// Cases C-176 to C-178 (X-4, D-5; decision 139): a purge released from the buffer bounds the judging, as one
// bounds a batch. The observer of C-176 and C-177 is B restored from a backup, open, so that a revision written by the
// instance it replaced reaches it in a stream of its own site, beside A's.
public sealed class ReleasedPurgeTests
{
    private const string Reason = "removed at once";
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);
    private static readonly TimeSpan TenMinutes = TimeSpan.FromMinutes(10);

    // ---- C-176 and C-177: released by an upgrade -------------------------------------------------------

    /// <summary>
    /// At <paramref name="Observer"/> a page's creation and its purge, both of A's stream, wait as unknown, and a
    /// revision of the page, of B's retired incarnation, waits for the creation. The build that knows both is installed
    /// and has judged nothing yet. <paramref name="Trashed"/> is another page, which retention may purge.
    /// </summary>
    private sealed record Waiting(
        SiteRef Observer, EntityRef Page, EntityRef Revision, ChangeRef Creation, ChangeRef Revising, ChangeRef Purge,
        ChangeRef? UnknownPurge, ChangeRef? AfterUnknownPurge, EntityRef Trashed);

    private static async Task<Waiting> Upgraded(SpecWorld w, bool withUnknownPurge = false)
    {
        var project = (await w.CreateProjectWithPageAssertCommitted(w.A)).Project;
        var trashed = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Trashed", "Text"))).Value.Page;
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Guide", "guide.txt", "one"))).Value.Document;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, trashed));
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        var backup = await w.TakeBackup(w.B);

        var created = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"));
        var page = created.Value.Page;
        await w.Pull(w.B, w.A);
        var revised = await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, created.Value.Revision, "Text of B"));
        await w.Pull(w.A, w.B);

        await w.SetBuild(w.B, SiteBuild.Current with
        {
            UnknownChangeTypes = new ValueSet<ChangeType>([new(EntityKind.Page, OperationKind.Create), new(EntityKind.Page, OperationKind.Purge)]),
        });
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, "B restored to open degraded");
        var observer = restored.Instance;
        await w.Heal(w.A, observer);
        await w.Pull(observer, w.A);

        ChangeRef? unknownPurge = null;
        ChangeRef? afterUnknownPurge = null;
        if (withUnknownPurge)
        {
            await w.SetBuild(w.A, Builds.Removal(EntityKind.Document, 2));
            var expunged = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(document), Reason));
            unknownPurge = await ChangeAbout(w, w.A, expunged.Changes, document);
            var next = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "After it", "Text"));
            afterUnknownPurge = await ChangeAbout(w, w.A, next.Changes, next.Value.Page);
        }

        var purged = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason));
        var waiting = new Waiting(
            observer, page, revised.Value, await ChangeAbout(w, w.A, created.Changes, page), revised.Last(),
            await ChangeAbout(w, w.A, purged.Changes, page), unknownPurge, afterUnknownPurge, trashed);
        await w.Pull(observer, w.A);
        var before = await w.Replication(observer);
        before.AssertBufferHolds(waiting.Creation, BufferReason.UnknownOperation);
        before.AssertBufferHolds(waiting.Purge, BufferReason.UnknownOperation);
        before.AssertBufferHolds(waiting.Revising, BufferReason.MissingDependencies);
        await w.SetBuild(observer, SiteBuild.Current);
        AssertSetup((await w.Replication(observer)).BufferEntryOf(waiting.Creation) is not null, "the upgrade alone to judge nothing");
        return waiting;
    }

    // The revision's site is the lower of the two, so that its turn comes before the creation's; or the higher, so
    // that its turn would come after the purge's.
    // Catches: the whole buffer judged in one order of turns and the purge applied at its own, so that what waited is
    // a no-op of a purged page where its site is the higher, or where it is judged at the end; a purge that takes a
    // revision without recording it.
    [CaseTheory("C-176", "X-4", "D-5", "D-9", "X-5", Phase = "1A")]
    [InlineData("A")]
    [InlineData("B")]
    public async Task C176_one_handshake_releases_a_page_its_purge_and_what_waited_for_the_page_which_is_applied_before_the_purge_takes_it(string lower)
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier(lower);
        var waiting = await Upgraded(w);

        var report = (await w.Handshake(waiting.Observer, w.A)).AssertExchange(ExchangeResult.Completed);

        report.FromBufferOf(waiting.Creation).AssertDisposition(ChangeDisposition.Applied, "the page's creation");
        report.FromBufferOf(waiting.Revising).AssertDisposition(ChangeDisposition.Applied, "the revision that waited for it");
        report.FromBufferOf(waiting.Purge).AssertDisposition(ChangeDisposition.Applied, "the purge");
        await AssertTakenByThePurge(w, waiting);
        (await w.Replication(waiting.Observer)).AssertBufferEmpty();
    }

    // A's stream holds another purge before the one that is released, of a document, by a removal version this build does
    // not know, and the creation of a page after it. The site stops when the page's creation is committed.
    // Catches: a purge that waits taken for a boundary: the creation after it is then in a part of its own; the
    // changes after it held until it is known.
    [CaseTheory("C-176", "X-4", "D-5", "D-9", Phase = "1A")]
    [InlineData("A")]
    [InlineData("B")]
    public async Task C176_a_purge_that_goes_on_waiting_bounds_nothing(string lower)
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier(lower);
        var waiting = await Upgraded(w, withUnknownPurge: true);

        await StopAt(w, waiting, new Moment.Settled(waiting.Creation));

        (await w.Disposition(waiting.Observer, waiting.AfterUnknownPurge!.Value)).AssertDisposition(
            ChangeDisposition.Applied, "the creation after the purge that waits, in the part of the first");
        var stopped = await w.Replication(waiting.Observer);
        stopped.AssertBufferHolds(waiting.UnknownPurge!.Value, BufferReason.UnknownOperation);
        Assert.NotNull(stopped.BufferEntryOf(waiting.Purge));

        await w.Handshake(waiting.Observer, w.A);
        await AssertTakenByThePurge(w, waiting);
        Assert.Equal([waiting.UnknownPurge!.Value], (await w.Replication(waiting.Observer)).Buffer.Select(e => e.Change));
    }

    // Catches: the whole buffer in one transaction, where the stop finds the purge committed with the creation; the
    // watermark moved past a purge that waits; retention that purges at a site which has not applied all it holds; a
    // purge left in the buffer for good, or judged with everything before it once more.
    [CaseTheory("C-177", "X-4", "D-5", "T-4", "X-3", Phase = "1A")]
    [InlineData("A")]
    [InlineData("B")]
    public async Task C177_after_a_stop_between_two_parts_the_page_is_there_its_purge_waits_and_the_next_exchange_goes_on_from_there(string lower)
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier(lower);
        var waiting = await Upgraded(w);
        var observer = waiting.Observer;

        await StopAt(w, waiting, new Moment.Settled(waiting.Creation));

        (await w.Disposition(observer, waiting.Creation)).AssertDisposition(ChangeDisposition.Applied, "the page's creation");
        (await w.Disposition(observer, waiting.Revising)).AssertDisposition(ChangeDisposition.Applied, "the revision, in the part of the creation");
        var rows = await w.Registers(observer);
        Assert.True(rows.Pages.ContainsKey(waiting.Page.Id), "The page is there until its purge is applied.");
        Assert.True(rows.Revisions.ContainsKey(waiting.Revision.Id));
        Assert.False(rows.PurgeSet.ContainsKey(waiting.Page.Id));
        var stopped = await w.Replication(observer);
        Assert.NotNull(stopped.BufferEntryOf(waiting.Purge));
        Assert.True(
            stopped.CursorOf(waiting.Purge.Coordinates.Stream)!.Applied < waiting.Purge.Coordinates.Sequence,
            "D-5: the applied watermark stands below a change that waits.");
        Assert.Empty((await w.RunJob(observer, SiteJob.Retention)).PurgesIssued);
        (await w.Pull(w.A, observer)).AssertExchange(ExchangeResult.Completed); // T-4: a site that is asked judges nothing.
        Assert.NotNull((await w.Replication(observer)).BufferEntryOf(waiting.Purge));

        var next = (await w.Handshake(observer, w.A)).AssertExchange(ExchangeResult.Completed);

        next.FromBufferOf(waiting.Purge).AssertDisposition(ChangeDisposition.Applied, "the purge, in the next exchange");
        Assert.DoesNotContain(next.FromBuffer, d => d.Change == waiting.Creation || d.Change == waiting.Revising);
        await AssertTakenByThePurge(w, waiting);

        // The purge that waited was all that held retention back.
        await w.Settle();
        Assert.Equal([waiting.Trashed], (await w.RunJob(observer, SiteJob.Retention)).PurgesIssued);
    }

    // B is backed up while the creation and the purge wait, and restored on the build that knows them. A prunes what B
    // needs next before it has heard of the restored instance, so the first handshake, which releases the two, stops the
    // restore at pruned history (X-4, I-7). The transaction of the handshake is finished with the first part of the
    // judging in it, and the exchange answers as that transaction did.
    // Catches: the parts after the first run at a restore that has stopped; the first part undone with them; a part left
    // out told to the caller as a peer out of reach.
    [SubjectFact(Subjects.StoppedAtPrunedHistory, "X-4", "I-9", "I-7", "146")]
    public async Task C176_a_restore_that_stops_at_pruned_history_applies_the_first_part_and_leaves_the_released_purge_in_the_buffer()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.CreateProjectWithPageAssertCommitted(w.A)).Project;
        await w.Settle();
        await w.SetBuild(w.B, SiteBuild.Current with
        {
            UnknownChangeTypes = new ValueSet<ChangeType>([new(EntityKind.Page, OperationKind.Create), new(EntityKind.Page, OperationKind.Purge)]),
        });
        var created = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"));
        var page = created.Value.Page;
        await w.Pull(w.B, w.A);
        var purged = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason));
        await w.Pull(w.B, w.A);
        ChangeRef[] both = [await ChangeAbout(w, w.A, created.Changes, page), await ChangeAbout(w, w.A, purged.Changes, page)];
        var waiting = await w.Replication(w.B);
        Assert.All(both, c => waiting.AssertBufferHolds(c, BufferReason.UnknownOperation));
        var backup = await w.TakeBackup(w.B);
        await w.SetBuild(w.B, SiteBuild.Current);
        var needed = await LabelAssertCommitted(w, w.A, "needed");
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        var restored = await RestoreAssertStoppedBeforeReplay(w, backup);
        AssertSetup((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == needed.Id), "A to prune what the restored B needs");

        (await w.Handshake(restored, w.A)).AssertExchange(ExchangeResult.Completed);

        var stopped = await w.Replication(restored);
        Assert.Equal(RestoreStep.PrunedHistory, stopped.RestoreStep);
        (await w.Disposition(restored, both[0])).AssertDisposition(ChangeDisposition.Applied, "the creation, in the transaction of the handshake");
        Assert.Equal([both[1]], stopped.Buffer.Select(e => e.Change));
        var rows = await w.Registers(restored);
        Assert.True(rows.Pages.ContainsKey(page.Id));
        Assert.False(rows.PurgeSet.ContainsKey(page.Id));
        (await w.Report(restored)).AssertAlertActive(AlertKind.PrunedHistory);
    }

    private static async Task StopAt(SpecWorld w, Waiting waiting, Moment at)
    {
        var stop = await w.Act(new Interrupted<DeliveryReport>(
            new Pull(waiting.Observer, w.A, new PullSelection.HandshakeOnly()), waiting.Observer, at, new Interruption.Stop()));
        Assert.Equal(MomentReached.BetweenTransactions, stop.Moment);
        await w.StartInstance(waiting.Observer);
    }

    /// <summary>The page and the revision are gone, the revision's change is a stub that was applied, and the purge recorded the row it took.</summary>
    private static async Task AssertTakenByThePurge(SpecWorld w, Waiting waiting)
    {
        var rows = await w.Registers(waiting.Observer);
        Assert.True(rows.PurgeSet.ContainsKey(waiting.Page.Id));
        Assert.False(rows.Pages.ContainsKey(waiting.Page.Id));
        Assert.False(rows.Revisions.ContainsKey(waiting.Revision.Id));
        var revising = await w.StoredChange(waiting.Observer, waiting.Revising);
        Assert.Equal((StoredForm.Stub, ChangeDisposition.Applied), (revising!.Form, revising.Disposition));
        Assert.Contains(
            await w.Removals(waiting.Observer),
            r => r.Row == waiting.Revision && r.Cause == RemovalKind.Purge && r.PurgedEntity == waiting.Page);
    }

    // ---- C-178: released before a batch ----------------------------------------------------------------

    /// <summary>
    /// A, ten minutes ahead, has created a page and purged two others, and has then purged a third. B holds a change
    /// that waits for the page: another copy of an update it has, so that it is recorded as a replay once it is judged.
    /// </summary>
    private sealed record Ahead(
        ChangeRef Creation, ChangeRef Waited, ChangeRef First, ChangeRef BeforeSecond, ChangeRef Second,
        ChangeRef LastDeferred, ChangeRef OfTheBatch, int FirstBatch);

    private static async Task<Ahead> DeferredBeforeABatch(SpecWorld w)
    {
        var (project, kept, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var pages = new List<EntityRef>();
        foreach (var title in new[] { "One", "Two", "Three" })
        {
            pages.Add((await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, title, "Text"))).Value.Page);
        }

        var renamed = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, kept) { Title = "Renamed" })).Last();
        await w.Settle();
        await w.Skew(w.A, TenMinutes);
        var created = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"));
        var waited = Assert.Single((await w.DeliverForged(w.B, renamed, new Forgery.ExtraDependency(created.Value.Page))).Delivered);
        waited.AssertBuffered(BufferReason.MissingDependencies, "the change that waits for the page");
        var received = (await w.Replication(w.B)).CursorOf(await w.CurrentStream(w.A))!.Received;
        var purges = new List<ChangeRef>();
        foreach (var page in pages)
        {
            var expunged = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason));
            purges.Add(await ChangeAbout(w, w.A, expunged.Changes, page));
        }

        var log = (await w.Log(w.A)).Changes;
        ChangeRef Before(ChangeRef purge) => log.Single(c =>
            c.Ref.Coordinates.Stream == purge.Coordinates.Stream && c.Ref.Coordinates.Sequence.Value == purge.Coordinates.Sequence.Value - 1).Ref;
        var last = Before(purges[2]);
        return new Ahead(
            await ChangeAbout(w, w.A, created.Changes, created.Value.Page), waited.Change, purges[0], Before(purges[1]), purges[1], last, purges[2],
            (int)(last.Coordinates.Sequence.Value - received.Value));
    }

    /// <summary>
    /// B pulls everything of A in two batches: the first ends with the last change before the third purge, and all of it
    /// is deferred. B's clock then reaches A's, and before the second batch what is deferred is judged again.
    /// </summary>
    private static Interrupted<DeliveryReport> InTwoBatches(SpecWorld w, Ahead ahead) => new(
        Pull.Everything(w.B, w.A) with { BatchSize = ahead.FirstBatch }, w.B,
        new Moment.Held(ahead.LastDeferred), new Interruption.Clock(new ClockStep.Elapse(TenMinutes)));

    // The pull with a stop after each part. Each purge is followed by its audit event, which is released with it and is
    // the part between it and the next purge.
    // Catches: everything a judging before a batch releases in one transaction; what is released after a purge in the
    // transaction of that purge; the last of the released changes in the transaction of the purge the batch brings, as
    // where the batch's first transaction does what is left of the judging before it; the judging of the batch before
    // what the clock released; what waited for the page left for the end, after the purges.
    [CaseTheory("C-178", "X-4", "D-5", "T-4", Phase = "1A")]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task C178_what_is_released_before_a_batch_is_committed_in_parts_each_purge_alone_the_batchs_own_included(int committed)
    {
        await using var w = await SpecWorld.TwoSites();
        var ahead = await DeferredBeforeABatch(w);
        ChangeRef[] parts = [ahead.Creation, ahead.First, ahead.BeforeSecond, ahead.Second, ahead.LastDeferred, ahead.OfTheBatch];

        var stopped = await w.Act(new Interrupted<InterruptedOutcome<DeliveryReport>>(
            InTwoBatches(w, ahead), w.B, new Moment.Settled(parts[committed]), new Interruption.Stop()));

        // The batch's purge is followed by its audit event, so that the pull goes on after each of the six.
        Assert.Equal(MomentReached.BetweenTransactions, stopped.Moment);
        await w.StartInstance(w.B);
        for (var part = 0; part < parts.Length; part++)
        {
            var disposition = await w.Disposition(w.B, parts[part]);
            if (part <= committed)
            {
                disposition.AssertDisposition(ChangeDisposition.Applied, $"part {part} of the judging, committed before the stop");
            }
            else
            {
                Assert.True(disposition is null, $"X-4: part {part} was committed with part {committed}.");
            }
        }

        (await w.Disposition(w.B, ahead.Waited)).AssertDisposition(ChangeDisposition.Replayed, "what waited for the page, in the part of its creation");
        var held = await w.Replication(w.B);
        Assert.Equal(committed < 3, held.BufferEntryOf(ahead.Second)?.Reason == BufferReason.ClockSkew);
        Assert.Equal(committed == 5, await w.StoredChange(w.B, ahead.OfTheBatch) is not null);

        await w.Pull(w.B, w.A);
        (await w.Replication(w.B)).AssertBufferEmpty();
        await w.AssertFreshOk(w.A, w.B);
    }

    // Catches: the judging before a batch rolled back whole where a part of it fails; a batch received though what
    // had to be judged before it was not; the received cursor moved for changes the site does not hold.
    [CaseFact("C-178", "X-4", "D-5", "T-4", Phase = "1A")]
    public async Task C178_a_failure_at_the_second_purge_leaves_the_parts_before_it_applied_and_the_batch_not_received()
    {
        await using var w = await SpecWorld.TwoSites();
        var ahead = await DeferredBeforeABatch(w);

        var failed = await w.Act(new Interrupted<InterruptedOutcome<DeliveryReport>>(
            InTwoBatches(w, ahead), w.B, new Moment.Settled(ahead.BeforeSecond), new Interruption.Failure()));

        Assert.Equal(MomentReached.BetweenTransactions, failed.Moment);
        (await w.Disposition(w.B, ahead.Creation)).AssertDisposition(ChangeDisposition.Applied, "the creation, committed before the failure");
        (await w.Disposition(w.B, ahead.Waited)).AssertDisposition(ChangeDisposition.Replayed, "what waited for it");
        (await w.Disposition(w.B, ahead.First)).AssertDisposition(ChangeDisposition.Applied, "the first purge, committed before the failure");

        var held = await w.Replication(w.B);
        held.AssertBufferHolds(ahead.Second, BufferReason.ClockSkew);
        Assert.Null(await w.StoredChange(w.B, ahead.OfTheBatch));
        Assert.Equal(ahead.LastDeferred.Coordinates.Sequence, held.CursorOf(ahead.LastDeferred.Coordinates.Stream)!.Received);

        await w.Pull(w.B, w.A);
        (await w.Replication(w.B)).AssertBufferEmpty();
        await w.AssertFreshOk(w.A, w.B);
    }

    // B's build does not know the creation of a page, so one of A's waits as unknown, and another copy of an update B has
    // waits for that page. A, ahead, purges the page and writes a label, and both are deferred. Once the time has
    // passed one handshake releases them, and the site stops when the purge is committed. The creation is never known.
    // Catches: what waited for the purged page left for a later part, or for good; what is released after the purge in
    // the purge's transaction, at a handshake.
    [CaseFact("C-178", "X-4", "D-5", "T-4", Phase = "1A")]
    public async Task C178_a_released_purge_has_with_it_what_waited_for_its_entity_alone_and_nothing_that_is_released_after_it()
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
        var purge = await ChangeAbout(w, w.A, (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason))).Changes, page);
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
