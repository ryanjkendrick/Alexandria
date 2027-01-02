using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// X-3: "Where several delete records of the entity share the highest HLC, which no origin writes (T-3), each of them is its latest: every
// peer's applied watermark has to have passed each, and the minimum age has to have passed since each, by that record's own times (K-2).
// No applied watermark passes a delete record whose coordinates are no part of their stream as this site holds it (D-5) [...]. While such
// a record is the entity's latest, or one of them, the condition does not hold at a site with a registered peer, and retention there
// purges the entity only where it purges the project that holds it (X-4). The purge can still come from a site that does not hold the
// record, and an expunge waits for none of this (X-7)" (decision 166).
//
// The record is a copy of a genuine delete under another change identifier, at coordinates that its origin never reaches: with the
// original's HLC (`OtherCoordinates`), or with the logical counter at its largest, which makes the copy alone the latest
// (`MaximalCounter`). Nobody serves it. No test lets a stream grow to such coordinates: what then holds is open (decision 166).
public sealed class ForgedDeleteRecordTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    /// <summary>What is deleted.</summary>
    public enum Deleted
    {
        APage,
        ADocument,
        AProject,
    }

    /// <summary>Which site holds the copy, and what arrived there first. A writes the delete.</summary>
    public enum Holder
    {
        TheWriter,
        ThePeerAfterTheOriginal,
        ThePeerBeforeTheOriginal,
    }

    // The record goes on holding retention once the holder's log is pruned, whether or not the copy's row is among what goes.
    // Catches: one of the equal records taken for the latest, by sequence or by arrival; every record of the peer's stream taken for
    // acknowledged because the stream is the peer's own; the same for a document or a project, whose records are read elsewhere.
    [SubjectTheory(Subjects.ForgedDeleteRecords, "X-3", "K-1", "D-5", "166")]
    [InlineData(Deleted.APage, Holder.TheWriter)]
    [InlineData(Deleted.APage, Holder.ThePeerAfterTheOriginal)]
    [InlineData(Deleted.APage, Holder.ThePeerBeforeTheOriginal)]
    [InlineData(Deleted.ADocument, Holder.TheWriter)]
    [InlineData(Deleted.ADocument, Holder.ThePeerAfterTheOriginal)]
    [InlineData(Deleted.AProject, Holder.TheWriter)]
    [InlineData(Deleted.AProject, Holder.ThePeerAfterTheOriginal)]
    public async Task A_site_that_holds_a_copy_of_the_latest_delete_purges_nothing_and_takes_the_purge_of_the_other_site(Deleted deleted, Holder holder)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var h = await Arranged(w, deleted, holder, new Forgery.OtherCoordinates());
        await AgeAndSettle(w);

        AssertNoPurge(await w.RunJob(h.Site, SiteJob.Retention), $"at {h.Site}, which holds the copy");
        await AssertPrunedAsK1HasIt(w, h);
        AssertNoPurge(await w.RunJob(h.Site, SiteJob.Retention), $"at {h.Site} once its log is pruned");

        Assert.Equal(h.Purged, (await w.RunJob(h.Other, SiteJob.Retention)).PurgesIssued);
        await w.Settle();
        var atHolder = (await w.Registers(h.Site)).PurgeSet;
        Assert.All(h.Purged, e => Assert.True(atHolder.ContainsKey(e.Id), $"X-4: the other site's purge of {e} reaches {h.Site}."));
        await w.AssertFreshOk(w.A, w.B);
    }

    // The copy alone is the latest: its HLC is the original's with the counter at its largest.
    // Catches: the check made only where two records tie.
    [SubjectTheory(Subjects.ForgedDeleteRecords, "X-3", "K-1", "D-5", "166")]
    [InlineData(Holder.ThePeerAfterTheOriginal)]
    [InlineData(Holder.ThePeerBeforeTheOriginal)]
    public Task A_site_whose_single_latest_delete_record_is_no_part_of_its_peers_stream_purges_nothing(Holder holder) =>
        AssertASingleLatestCopyHoldsThePurge(holder);

    private static async Task AssertASingleLatestCopyHoldsThePurge(Holder holder)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var h = await Arranged(w, Deleted.APage, holder, new Forgery.MaximalCounter());
        await AgeAndSettle(w);

        AssertNoPurge(await w.RunJob(h.Site, SiteJob.Retention), $"at {h.Site}, which holds the copy");

        Assert.Equal(h.Purged, (await w.RunJob(h.Other, SiteJob.Retention)).PurgesIssued);
    }

    // B is handed a copy of A's delete before it has pulled the delete, and A is put back to before it: the page is live at A, which goes
    // on editing it, and the copy is the only delete record that B holds. What the rule is for: a purge at B would destroy it for good.
    // Catches: a record of the peer's stream above what this site has received taken for one that the peer has seen.
    [SubjectFact(Subjects.ForgedDeleteRecords, "X-3", "K-1", "X-1", "166")]
    public async Task A_site_that_holds_the_copy_alone_does_not_purge_what_lives_at_its_peer()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var beforeTheDelete = await w.TakeBackup(w.A);
        var delete = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, page))).Last();
        await DeliveredAssertStored(w, w.B, delete, new Forgery.OtherCoordinates());
        await w.PutBack(beforeTheDelete);
        await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "Worked on" });
        await AgeAndSettle(w);
        AssertSetup(!(await w.Projections(w.A)).Content[page.Id].IsDeleted && (await w.Projections(w.B)).Content[page.Id].IsDeleted, "the page to live at A and to be deleted at B");

        AssertNoPurge(await w.RunJob(w.B, SiteJob.Retention), "at B, whose one delete record A has never seen");
        AssertNoPurge(await w.RunJob(w.A, SiteJob.Retention), "at A, where the page lives");
        await w.Settle();
        Assert.False((await w.Registers(w.A)).PurgeSet.ContainsKey(page.Id));
    }

    // Each site holds a copy of its own. Decision 166: "neither purges the entity by retention while the other is its registered peer
    // [...], and otherwise an expunge is what removes it (X-7)".
    // Catches: a purge at the one site because the other holds such a record too.
    [SubjectFact(Subjects.ForgedDeleteRecords, "X-3", "X-7", "D-5", "166")]
    public async Task Where_both_sites_hold_such_a_record_neither_purges_and_an_expunge_does()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var h = await Arranged(w, Deleted.APage, Holder.TheWriter, new Forgery.OtherCoordinates());
        await DeliveredAssertStored(w, w.B, h.Delete, new Forgery.OtherCoordinates());
        await AgeAndSettle(w);

        AssertNoPurge(await w.RunJob(w.A, SiteJob.Retention), "at A, which holds a copy");
        AssertNoPurge(await w.RunJob(w.B, SiteJob.Retention), "at B, which holds a copy");

        await ExpungeAssertPurgedAtBoth(w, w.A, Assert.Single(h.Purged));
    }

    /// <summary>What the site holds last, and ten days after the first, once it has deregistered its peer.</summary>
    private enum Later
    {
        /// <summary>The copy, of the site's own stream.</summary>
        TheCopy,

        /// <summary>The genuine delete of the peer, which the site pulls.</summary>
        TheOriginal,
    }

    // K-4: "A site with no peer has no acknowledgement to wait for, and only the age conditions apply." The origin's time is the same in
    // both records; the second is stored ten days after the first, by both clocks of K-2. Here the second is the copy; where it is the
    // original, the test is below.
    // Catches: the age taken from one of the two, by sequence, by arrival or by the origin's time; a site with no peer held up for good.
    [SubjectFact(Subjects.ForgedDeleteRecords, "X-3", "K-2", "K-4", "166")]
    public Task At_a_site_with_no_peer_the_age_has_to_have_passed_since_the_copy_that_came_later() => AssertTheAgeOfEachCounts(Later.TheCopy);

    private static async Task AssertTheAgeOfEachCounts(Later later)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (site, peer) = later == Later.TheCopy ? (w.A, w.B) : (w.B, w.A);
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var delete = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, page))).Last();
        if (later == Later.TheOriginal)
        {
            await DeliveredAssertStored(w, w.B, delete, new Forgery.OtherCoordinates());
        }

        await w.Elapse(TimeSpan.FromDays(10));
        if (later == Later.TheCopy)
        {
            await DeliveredAssertStored(w, w.A, delete, new Forgery.OtherCoordinates());
        }

        await w.Settle();
        await w.ActAssertCommitted(new ConfigurePeer(site, w.Admin, peer, PeerAction.Deregister));

        await AssertPurgesOnlyPastTheAgeOfTheSecond(w, site, page);
    }

    // ---- What holds on both sides today ----------------------------------------------------------------

    // As above, at the site that writes the stream: the peer's watermark does not pass the copy.
    // Catches: the site's own delete taken for acknowledged because the peer has passed the last that it wrote.
    [SubjectFact(Subjects.ForgedDeleteRecordsHeld, "X-3", "K-1", "D-5", "166")]
    public Task A_site_whose_single_latest_delete_record_is_no_part_of_its_own_stream_purges_nothing() =>
        AssertASingleLatestCopyHoldsThePurge(Holder.TheWriter);

    // Catches: the age taken from the copy, which came first and has the higher sequence.
    [SubjectFact(Subjects.ForgedDeleteRecordsHeld, "X-3", "K-2", "K-4", "166")]
    public Task At_a_site_with_no_peer_the_age_has_to_have_passed_since_the_original_that_came_later() => AssertTheAgeOfEachCounts(Later.TheOriginal);

    // "What is pruned stays as K-1 has it" (decision 166): what is asked of each record is asked for a purge alone.
    // Catches: the check of X-3 made by log pruning too, which would keep the copy's row at the peer for good; the copy's row pruned at the
    // writer, whose stream it is no part of, as the peer's watermark is not above it.
    [SubjectTheory(Subjects.ForgedDeleteRecordsHeld, "K-1", "X-3", "166")]
    [InlineData(Holder.TheWriter)]
    [InlineData(Holder.ThePeerAfterTheOriginal)]
    [InlineData(Holder.ThePeerBeforeTheOriginal)]
    public async Task Log_pruning_takes_the_row_of_a_copy_as_it_does_any_other(Holder holder)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var h = await Arranged(w, Deleted.APage, holder, new Forgery.OtherCoordinates());
        await AgeAndSettle(w);

        await AssertPrunedAsK1HasIt(w, h);
    }

    // B deletes the page, and A, which has not heard of it, deletes it a minute later: two delete records, of which A's is the latest. A is
    // handed a copy of B's, which no peer can acknowledge, or nothing.
    // Catches: every delete record of the entity asked for its acknowledgement, and not the latest alone, which holds the site up for good.
    [SubjectTheory(Subjects.ForgedDeleteRecordsHeld, "X-3", "P-5", "166")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_copy_of_an_earlier_delete_beside_a_later_one_holds_no_purge(bool copied)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.Cut(w.A, w.B);
        var earlier = (await w.ActAssertCommitted(new Delete(w.B, w.Admin, page))).Last();
        await w.Elapse(TimeSpan.FromMinutes(1));
        var later = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, page))).Last();
        await w.Heal(w.A, w.B);
        await w.Settle();
        (await w.Disposition(w.A, earlier)).AssertDisposition(ChangeDisposition.Applied, "the earlier delete, at A");
        (await w.Disposition(w.B, later)).AssertDisposition(ChangeDisposition.Applied, "the later delete, at B");
        if (copied)
        {
            await DeliveredAssertStored(w, w.A, earlier, new Forgery.OtherCoordinates());
        }

        await AgeAndSettle(w);

        Assert.Equal(page, Assert.Single((await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued));
    }

    // The copy, ten days after the original, is the latest alone.
    // Catches: the age taken from the original because the copy is no part of the stream.
    [SubjectFact(Subjects.ForgedDeleteRecordsHeld, "X-3", "K-2", "K-4", "166")]
    public async Task At_a_site_with_no_peer_the_age_of_a_single_latest_copy_is_its_own()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        var delete = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, page))).Last();
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(10));
        await DeliveredAssertStored(w, w.A, delete, new Forgery.MaximalCounter());
        await w.Settle();
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));

        await AssertPurgesOnlyPastTheAgeOfTheSecond(w, w.A, page);
    }

    // X-4: a project that retention purges takes what it holds, and the conditions are asked of the project alone.
    // Catches: the page left behind, orphaned, or the project held up by it.
    [SubjectTheory(Subjects.ForgedDeleteRecordsHeld, "X-3", "X-4", "166")]
    [InlineData(Holder.TheWriter)]
    [InlineData(Holder.ThePeerAfterTheOriginal)]
    public async Task A_deleted_project_takes_its_page_with_it_whatever_the_pages_delete_records_are(Holder holder)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var h = await Arranged(w, Deleted.APage, holder, new Forgery.OtherCoordinates());
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, h.Project));
        await AgeAndSettle(w);

        Assert.Equal([Assert.Single(h.Purged), h.Project], (await w.RunJob(h.Site, SiteJob.Retention)).PurgesIssued);
    }

    // Catches: the condition of retention asked of an expunge.
    [SubjectTheory(Subjects.ForgedDeleteRecordsHeld, "X-7", "X-3", "166")]
    [InlineData(Holder.TheWriter)]
    [InlineData(Holder.ThePeerAfterTheOriginal)]
    public async Task An_expunge_waits_for_none_of_it(Holder holder)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var h = await Arranged(w, Deleted.APage, holder, new Forgery.OtherCoordinates());
        await w.Settle();

        await ExpungeAssertPurgedAtBoth(w, h.Site, Assert.Single(h.Purged));
    }

    // The page is restored and deleted again: the restoration undoes the two records, and the one that stands the stream brought.
    // Catches: a site held up for good by a record that a restoration has undone.
    [SubjectTheory(Subjects.ForgedDeleteRecordsHeld, "X-3", "P-5", "166")]
    [InlineData(Holder.TheWriter)]
    [InlineData(Holder.ThePeerAfterTheOriginal)]
    public async Task A_later_delete_of_the_stream_lets_the_site_purge(Holder holder)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var h = await Arranged(w, Deleted.APage, holder, new Forgery.OtherCoordinates());
        var page = Assert.Single(h.Purged);
        await w.Settle();
        await w.Elapse(TimeSpan.FromMinutes(1));
        await w.ActAssertCommitted(new Restore(w.A, w.Admin, page));
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await AgeAndSettle(w);

        Assert.Equal(h.Purged, (await w.RunJob(h.Site, SiteJob.Retention)).PurgesIssued);
    }

    // ---- The shared world ------------------------------------------------------------------------------

    private sealed record Copied(SiteRef Site, SiteRef Other, ChangeRef Delete, ChangeRef Copy, EntityRef Project, IReadOnlyList<EntityRef> Purged);

    /// <summary>A creates and deletes; the holder has the original and the copy, and the other site the original alone.</summary>
    private static async Task<Copied> Arranged(SpecWorld w, Deleted deleted, Holder holder, Forgery copy)
    {
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var target = deleted switch
        {
            Deleted.APage => page,
            Deleted.ADocument => (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Document", "document.txt", "Text"))).Value.Document,
            _ => project,
        };
        await w.Settle();
        var delete = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, target))).Last();
        var site = holder == Holder.TheWriter ? w.A : w.B;
        if (holder != Holder.ThePeerBeforeTheOriginal)
        {
            await w.Settle();
        }

        var forged = await DeliveredAssertStored(w, site, delete, copy);
        await w.Settle();
        (await w.Disposition(w.B, delete)).AssertDisposition(ChangeDisposition.Applied, "the original, at B");
        return new Copied(site, site == w.A ? w.B : w.A, delete, forged, project, deleted == Deleted.AProject ? [page, project] : [target]);
    }

    /// <summary>
    /// The holder prunes its log. K-1: a change of the incarnation known as the peer's current one is acknowledged by that peer, so that B
    /// prunes the copy in A's stream with the original. In A's own stream no watermark of B passes the copy, and A keeps its row.
    /// </summary>
    private static async Task AssertPrunedAsK1HasIt(SpecWorld w, Copied h)
    {
        var pruned = (await w.RunJob(h.Site, SiteJob.ChangeLogPruning)).ChangesPruned;
        Assert.Contains(h.Delete, pruned);
        Assert.Equal(h.Site == w.B, pruned.Contains(h.Copy));
    }

    /// <summary>The copy is stored at the site as a change of its own, above everything that the site holds of the stream.</summary>
    private static async Task<ChangeRef> DeliveredAssertStored(SpecWorld w, SiteRef site, ChangeRef delete, Forgery copy)
    {
        var delivered = (await w.DeliverForged(site, delete, copy)).Delivered;
        var (forged, disposition) = (Assert.Single(delivered).Change, Assert.Single(delivered).Disposition);
        AssertSetup(disposition == ChangeDisposition.Applied, $"the copy to be applied at {site} ({disposition})");
        AssertSetup(
            forged.Id != delete.Id && forged.Coordinates.Stream == delete.Coordinates.Stream
            && forged.Coordinates.Sequence > (await w.Log(site)).Changes.Where(c => c.Ref.Coordinates.Stream == delete.Coordinates.Stream && c.Ref.Id != forged.Id).Max(c => c.Ref.Coordinates.Sequence),
            "the copy to lie above everything that the site holds of the stream");
        return forged;
    }

    /// <summary>Ninety-one days after the first record, ten less after the second, nothing; nor ninety-nine; at a hundred and one the purge.</summary>
    private static async Task AssertPurgesOnlyPastTheAgeOfTheSecond(SpecWorld w, SiteRef site, EntityRef page)
    {
        await w.Elapse(TimeSpan.FromDays(81));
        AssertNoPurge(await w.RunJob(site, SiteJob.Retention), "91 days after the first record and 81 after the second");
        await w.Elapse(TimeSpan.FromDays(8));
        AssertNoPurge(await w.RunJob(site, SiteJob.Retention), "99 days after the first record and 89 after the second");
        await w.Elapse(TimeSpan.FromDays(2));
        Assert.Equal(page, Assert.Single((await w.RunJob(site, SiteJob.Retention)).PurgesIssued));
    }

    private static async Task ExpungeAssertPurgedAtBoth(SpecWorld w, SiteRef site, EntityRef page)
    {
        await w.ActAssertCommitted(new Expunge(site, w.Admin, ExpungeTarget.Of(page), "removed at once"));
        await w.Settle();
        Assert.Equal(PurgeReason.Expunge, (await w.Registers(w.A)).PurgeSet[page.Id].Reason);
        Assert.Equal(PurgeReason.Expunge, (await w.Registers(w.B)).PurgeSet[page.Id].Reason);
    }

    private static async Task AgeAndSettle(SpecWorld w)
    {
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
    }

    private static void AssertNoPurge(JobReport report, string when) =>
        Assert.True(report.PurgesIssued.Count == 0, $"Expected retention to issue no purge {when} (X-3), but it issued {string.Join(", ", report.PurgesIssued)}.");
}
