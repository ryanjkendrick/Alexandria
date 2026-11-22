using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_12;

// Rule P-6 (liveness of a project: each delete records the deleting site's applied watermark per
// origin incarnation, its own retired ones included, and in ObservedAbove the membership
// coordinates of the live content it holds above them; a record covers coordinates at or below its
// watermark, or listed; D is the records above RestoreHlc; IsDeleted when D is non-empty;
// HasUnseenContent when some live content has membership coordinates no record of D covers; a
// confirming delete covers everything the confirming site holds; a local write into a deleted
// project is refused as invalid, except its own restore, its confirming delete and any purge; a
// replicated one is applied and raises unseen content), with N-3 (a page's membership coordinates
// are those of the write its ProjectId register holds) and I-7 (a site keeps a cursor for its own
// retired incarnation).
// - C-030 (P-6, N-3): content created in, moved into or attached within a project deleted
//   concurrently at the other site, for a page, a document, a revision of a page or a version of a
//   document already there, a move and an attachment, with the content earlier and later than the
//   delete, in both delivery orders at a restored observer; the flag is the same at both sites and a
//   confirming delete clears it. The first wave's N-3 test on C-030 is in
//   Spec/P0-8/CoordinateTests.cs.
// - C-108 (P-6, I-7): a delete made while an unrelated change of the same stream is buffered, with
//   later content and a confirming delete made while it is still buffered; a delete made after the
//   deleting site retired an incarnation of its own.
// - Rule tests of P-6 at P0-12, attached to C-030: the local writes refused in a deleted project and
//   the two of the three exceptions that exist before P0-13 (the purge is C-110's and C-042's);
//   content covered by an older record and not by the newest is covered; content exactly at the
//   watermark is covered; content moved out raises nothing; content created
//   and deleted meanwhile raises nothing; a restore against a delete at the other site; content of
//   an incarnation the record does not name is unseen.
public sealed class ProjectLivenessTests
{
    // ---- C-030 ---------------------------------------------------------------------------------

    // A deletes the project; B, which has not seen the delete, writes content x into it, one second
    // earlier or later than the delete. A's record does not cover x, whose membership coordinates
    // are on B's stream above A's watermark for it, whatever the HLC order. The observer B#2,
    // restored from before both, receives A's stream (the delete) and B's old stream (x) in the order
    // the variant names; x arriving after the delete is a replicated write into a deleted project,
    // applied, and it raises the flag.
    [CaseTheory("C-030", "P-6", "N-3")]
    [InlineData("page", true, true)]
    [InlineData("page", true, false)]
    [InlineData("page", false, true)]
    [InlineData("page", false, false)]
    [InlineData("document", true, true)]
    [InlineData("document", true, false)]
    [InlineData("document", false, true)]
    [InlineData("document", false, false)]
    [InlineData("revision", true, true)]
    [InlineData("revision", true, false)]
    [InlineData("revision", false, true)]
    [InlineData("revision", false, false)]
    [InlineData("version", true, true)]
    [InlineData("version", true, false)]
    [InlineData("version", false, true)]
    [InlineData("version", false, false)]
    [InlineData("move", true, true)]
    [InlineData("move", true, false)]
    [InlineData("move", false, true)]
    [InlineData("move", false, false)]
    [InlineData("attachment", true, true)]
    [InlineData("attachment", true, false)]
    [InlineData("attachment", false, true)]
    [InlineData("attachment", false, false)]
    public async Task C030_content_written_into_a_project_deleted_concurrently_at_the_other_site_is_unseen_at_both_until_a_confirming_delete(
        string kind, bool contentLater, bool deleteArrivesFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var (p0, r0) = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "p0", "Text"))).Value;
        var (doc, v0) = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Doc", "doc.txt", "v0"))).Value;
        var other = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "two", "Two"))).Value;
        var q = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, other, "q", "Text"))).Value.Page;
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var aStream = await w.CurrentStream(w.A);
        var bStream = await w.CurrentStream(w.B);
        await w.Cut(w.A, w.B);

        async Task<ValueList<ChangeRef>> WriteContent() => kind switch
        {
            "page" => (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Late", "Text"))).Changes,
            "document" => (await w.ActAssertCommitted(new CreateDocument(w.B, w.Admin, project, "Late", "late.txt", "bytes"))).Changes,
            "revision" => (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, p0, r0, "Edited"))).Changes,
            "version" => (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, doc, v0, "v1") { FileName = "doc.txt" })).Changes,
            "move" => (await w.ActAssertCommitted(new Move(w.B, w.Admin, q, project))).Changes,
            _ => (await w.ActAssertCommitted(new AddAttachment(w.B, w.Admin, p0, "notes.txt", "Notes"))).Changes,
        };

        ValueList<ChangeRef> x;
        ChangeRef d;
        if (contentLater)
        {
            d = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, project))).Last();
            await w.Elapse(TimeSpan.FromSeconds(1));
            x = await WriteContent();
            Assert.True(d.Hlc < x[^1].Hlc, "Setup: the content is later than the delete.");
        }
        else
        {
            x = await WriteContent();
            await w.Elapse(TimeSpan.FromSeconds(1));
            d = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, project))).Last();
            Assert.True(x[^1].Hlc < d.Hlc, "Setup: the content is earlier than the delete.");
        }

        await w.Heal(w.A, w.B);
        await w.Settle();

        var unseen = new ProjectProjection("ops", false, true, true);
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(unseen, (await w.Projections(site)).Projects[project.Id]);
            var record = Assert.Single((await w.Registers(site)).Projects[project.Id].Deletes);
            Assert.Equal(d.Hlc, record.DeletedHlc);
            Assert.Empty(record.ObservedAbove);
            Assert.Equal(d.Coordinates.Sequence, WatermarkOf(record, aStream));
            Assert.True(
                WatermarkOf(record, bStream) < x[0].Coordinates.Sequence,
                $"P-6: A's record at {site} does not cover the content B wrote before it saw the delete.");
            if (kind == "move")
            {
                var moved = (await w.Registers(site)).Pages[q.Id];
                Assert.Equal(new Register<EntityRef>(project, x[^1].Hlc), moved.ProjectId);
                Assert.Equal(x[^1].Coordinates, moved.ProjectIdOrigin);
            }
        }

        // B has now seen the delete: a local write into the project is refused.
        (await w.Act(new CreatePage(w.B, w.Admin, project, "After the delete", "Text"))).AssertRefused(RefusalKind.Invalid);
        await w.AssertConverged(w.A, w.B);

        var b2 = await RestoreAssertStoppedBeforeReplay(w, backup);
        if (deleteArrivesFirst)
        {
            await w.PullInOrder(b2, w.A, d);
            Assert.Equal(new ProjectProjection("ops", false, true, false), (await w.Projections(b2)).Projects[project.Id]);
            await w.AssertProjectionsMatchRecomputation(b2);
            await w.PullInOrder(b2, w.A, x[^1]);
        }
        else
        {
            await w.PullInOrder(b2, w.A, x[^1]);
            Assert.Equal(new ProjectProjection("ops", false, false, false), (await w.Projections(b2)).Projects[project.Id]);
            await w.AssertProjectionsMatchRecomputation(b2);
            await w.PullInOrder(b2, w.A, d);
        }

        Assert.Equal(unseen, (await w.Projections(b2)).Projects[project.Id]);
        await w.AssertProjectionsMatchRecomputation(b2);
        await w.CompleteAssertOpen(b2, w.A);
        await w.AssertFreshOk(w.A, b2);

        // The confirming delete is not refused, and its record covers everything A holds.
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, project));
        await w.Settle();
        foreach (var site in new[] { w.A, b2 })
        {
            Assert.Equal(new ProjectProjection("ops", false, true, false), (await w.Projections(site)).Projects[project.Id]);
            Assert.Equal(2, (await w.Registers(site)).Projects[project.Id].Deletes.Count);
        }

        await w.AssertFreshOk(w.A, b2);
    }

    // ---- C-108 ---------------------------------------------------------------------------------

    // B does not know attachments, so A's attachment x on a page of another project waits at B as
    // unknown, and B's applied watermark for A's stream stays just below it. A's page p and its first
    // revision r0, written after x in the project, are applied at B above that watermark. B's delete
    // lists their membership coordinates in ObservedAbove, so they are covered.
    [CaseFact("C-108", "P-6")]
    public async Task C108_a_delete_made_while_an_unrelated_change_is_buffered_lists_the_content_it_holds_above_the_watermark_and_raises_nothing()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var elsewhere = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "zero", "Zero"))).Value;
        var p0 = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, elsewhere, "p0", "Text"))).Value.Page;
        await w.Settle();
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Attachment, OperationKind.Create));
        var aStream = await w.CurrentStream(w.A);

        var x = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, p0, "notes.txt", "Notes"))).Last();
        var p = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"));
        var report = await w.Pull(w.B, w.A);
        report.Got(x).AssertBuffered(BufferReason.UnknownOperation, "the attachment at B");
        report.Got(p.Changes[0]).AssertDisposition(ChangeDisposition.Applied, "the page at B");
        report.Got(p.Changes[1]).AssertDisposition(ChangeDisposition.Applied, "its first revision at B");
        var watermark = (await w.Replication(w.B)).CursorOf(aStream)!.Applied;
        Assert.Equal(x.Coordinates.Sequence.Value - 1, watermark.Value);

        await w.ActAssertCommitted(new Delete(w.B, w.Admin, project));
        var record = Assert.Single((await w.Registers(w.B)).Projects[project.Id].Deletes);
        Assert.Equal(watermark, WatermarkOf(record, aStream));
        Assert.Equal(new ValueSet<Coordinates>([p.Changes[0].Coordinates, p.Changes[1].Coordinates]), record.ObservedAbove);
        Assert.Equal(p.Changes[0].Coordinates, (await w.Registers(w.B)).Pages[p.Value.Page.Id].ProjectIdOrigin);

        await w.Settle();
        (await w.Replication(w.B)).AssertBufferHolds(x, BufferReason.UnknownOperation);
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(new ProjectProjection("ops", false, true, false), (await w.Projections(site)).Projects[project.Id]);
            Assert.Equal(record, Assert.Single((await w.Registers(site)).Projects[project.Id].Deletes));
        }

        // Once B knows attachments, x applies; it is not in the project, and the flag stays down.
        await w.SetBuild(w.B, SiteBuild.Current);
        await w.Settle();
        (await w.Replication(w.B)).AssertBufferEmpty();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(new ProjectProjection("ops", false, true, false), (await w.Projections(site)).Projects[project.Id]);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // As above, but A, cut off before it sees B's delete, writes a page into the project: it is
    // unseen at both. B confirms the deletion while x is still buffered there, so its watermark for
    // A's stream is still below x; the confirming record lists everything B holds above it, the late
    // page among it, and the flag clears.
    [CaseFact("C-108", "P-6")]
    public async Task C108_content_that_arrives_after_the_delete_is_unseen_and_a_confirming_delete_made_while_the_change_is_still_buffered_covers_it()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var elsewhere = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "zero", "Zero"))).Value;
        var p0 = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, elsewhere, "p0", "Text"))).Value.Page;
        await w.Settle();
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Attachment, OperationKind.Create));
        var aStream = await w.CurrentStream(w.A);
        var x = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, p0, "notes.txt", "Notes"))).Last();
        var p = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"));
        await w.Pull(w.B, w.A);
        await w.Cut(w.A, w.B);

        await w.ActAssertCommitted(new Delete(w.B, w.Admin, project));
        Assert.False((await w.Projections(w.B)).Projects[project.Id].HasUnseenContent, "Setup: B's own delete leaves nothing unseen at B.");
        var late = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Late", "Text"));
        await w.Heal(w.A, w.B);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(new ProjectProjection("ops", false, true, true), (await w.Projections(site)).Projects[project.Id]);
        }

        (await w.Replication(w.B)).AssertBufferHolds(x, BufferReason.UnknownOperation);
        var confirm = (await w.ActAssertCommitted(new Delete(w.B, w.Admin, project))).Last();
        var record = Assert.Single((await w.Registers(w.B)).Projects[project.Id].Deletes, r => r.DeletedHlc == confirm.Hlc);
        Assert.Equal(x.Coordinates.Sequence.Value - 1, WatermarkOf(record, aStream).Value);
        Assert.Equal(
            new ValueSet<Coordinates>([p.Changes[0].Coordinates, p.Changes[1].Coordinates, late.Changes[0].Coordinates, late.Changes[1].Coordinates]),
            record.ObservedAbove);

        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(new ProjectProjection("ops", false, true, false), (await w.Projections(site)).Projects[project.Id]);
        }

        await w.SetBuild(w.B, SiteBuild.Current);
        await w.AssertFreshOk(w.A, w.B);
    }

    // A is backed up, writes a page into the project, and is restored from the backup as A#2, which
    // replays that page from B's copy of A's old stream (I-7). A#2's delete names A's retired
    // incarnation at the sequence it reached, so the content of both lives of A is covered. B, cut
    // off before it sees the delete, then writes into the project: unseen at both, until A#2 confirms.
    [CaseFact("C-108", "P-6", "I-7")]
    public async Task C108_a_delete_after_the_site_retired_an_incarnation_of_its_own_covers_that_incarnations_content_and_later_content_is_still_unseen()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "two", "Two"))).Value;
        await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Before the backup", "Text"));
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var oldStream = await w.CurrentStream(w.A);
        var afterBackup = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "After the backup", "Text"));
        await w.Settle();

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        Assert.Equal(RestoreStep.Open, restored.Step);
        var a2 = restored.Instance;
        await w.Settle();
        var cursor = (await w.Replication(a2)).CursorOf(oldStream);
        Assert.NotNull(cursor);
        Assert.Equal(afterBackup.Last().Coordinates.Sequence, cursor.Applied);

        await w.Cut(a2, w.B);
        await w.ActAssertCommitted(new Delete(a2, w.Admin, project));
        var record = Assert.Single((await w.Registers(a2)).Projects[project.Id].Deletes);
        Assert.Equal(afterBackup.Last().Coordinates.Sequence, WatermarkOf(record, oldStream));
        Assert.Empty(record.ObservedAbove);
        Assert.Equal(new ProjectProjection("two", false, true, false), (await w.Projections(a2)).Projects[project.Id]);

        // B has not seen the delete and writes into the project; A#2 receives it, but B is not yet
        // pulled from, so it still sees the project live.
        await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Later", "Text"));
        await w.Heal(a2, w.B);
        await w.Pull(a2, w.B);
        Assert.Equal(new ProjectProjection("two", false, true, true), (await w.Projections(a2)).Projects[project.Id]);

        // A#2 confirms; content that B writes after the confirm, and A#2 receives, raises the flag
        // again: a confirming delete covers what the confirming site held, not what comes later.
        await w.ActAssertCommitted(new Delete(a2, w.Admin, project));
        Assert.Equal(new ProjectProjection("two", false, true, false), (await w.Projections(a2)).Projects[project.Id]);
        await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Later still", "Text"));
        await w.Pull(a2, w.B);
        Assert.Equal(new ProjectProjection("two", false, true, true), (await w.Projections(a2)).Projects[project.Id]);
        await w.Settle();
        foreach (var site in new[] { a2, w.B })
        {
            Assert.Equal(new ProjectProjection("two", false, true, true), (await w.Projections(site)).Projects[project.Id]);
        }

        await w.ActAssertCommitted(new Delete(a2, w.Admin, project));
        await w.Settle();
        foreach (var site in new[] { a2, w.B })
        {
            Assert.Equal(new ProjectProjection("two", false, true, false), (await w.Projections(site)).Projects[project.Id]);
        }

        await w.AssertFreshOk(a2, w.B);
    }

    // ---- P-6 rule tests, on C-030 ------------------------------------------------------------

    [CaseTheory("C-030", "P-6")]
    [InlineData("A")]
    [InlineData("B")]
    public async Task C030_every_local_write_into_a_deleted_project_is_refused_as_invalid_except_its_restore_and_its_confirming_delete(string writingSite)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"))).Value;
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Doc", "doc.txt", "v0"))).Value;
        var deletedPage = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Deleted", "Text"))).Value.Page;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, deletedPage));
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page.Page, "kept.txt", "Kept"))).Value;
        var deletedAttachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page.Page, "gone.txt", "Gone"))).Value;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, deletedAttachment));
        var other = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "two", "Two"))).Value;
        var outside = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, other, "Outside", "Text"))).Value.Page;
        await w.Settle();
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, project));
        await w.Settle();

        var site = writingSite == "A" ? w.A : w.B;
        var before = await w.Registers(site);
        await AssertInvalid(w.Act(new CreatePage(site, w.Admin, project, "New", "Text")));
        await AssertInvalid(w.Act(new CreateDocument(site, w.Admin, project, "New", "new.txt", "bytes")));
        await AssertInvalid(w.Act(new Move(site, w.Admin, outside, project)));
        await AssertInvalid(w.Act(new Move(site, w.Admin, page.Page, other)));
        await AssertInvalid(w.Act(new AddRevision(site, w.Admin, page.Page, page.Revision, "edited")));
        await AssertInvalid(w.Act(new AddRevision(site, w.Admin, page.Page, page.Revision, "edited") { ThroughEditor = false }));
        await AssertInvalid(w.Act(new AddRevision(site, w.Admin, document.Document, document.Version, "v1") { FileName = "doc.txt" }));
        await AssertInvalid(w.Act(new AddAttachment(site, w.Admin, page.Page, "notes.txt", "Notes")));
        await AssertInvalid(w.Act(new UpdatePage(site, w.Admin, page.Page) { Title = "Renamed" }));
        await AssertInvalid(w.Act(new UpdateDocument(site, w.Admin, document.Document) { Title = "Renamed" }));
        await AssertInvalid(w.Act(new UpdateProject(site, w.Admin, project) { Name = "Renamed" }));
        await AssertInvalid(w.Act(new Restore(site, w.Admin, deletedPage)));
        await AssertInvalid(w.Act(new Delete(site, w.Admin, page.Page)));
        await AssertInvalid(w.Act(new Delete(site, w.Admin, attachment)));
        await AssertInvalid(w.Act(new Restore(site, w.Admin, deletedAttachment)));
        Assert.Equal(before, await w.Registers(site));

        await w.ActAssertCommitted(new Delete(site, w.Admin, project));
        Assert.Equal(2, (await w.Registers(site)).Projects[project.Id].Deletes.Count);
        await w.ActAssertCommitted(new Restore(site, w.Admin, project));
        Assert.False((await w.Projections(site)).Projects[project.Id].IsDeleted, "P-6: the project's own restore is not refused, and it is live again.");
        await w.ActAssertCommitted(new CreatePage(site, w.Admin, project, "New", "Text"));
        await w.AssertFreshOk(w.A, w.B);
    }

    // During a partition A writes a page into the project and then deletes it; B deletes it one
    // second later without having seen A's page. A's record covers the page and B's, the newest,
    // does not: content is unseen only when no record of D covers it, so nothing is unseen.
    [CaseFact("C-030", "P-6")]
    public async Task C030_content_covered_by_an_older_delete_record_and_not_by_the_newest_is_not_unseen()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        var page = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "From A", "Text"));
        var dA = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, project))).Last();
        await w.Elapse(TimeSpan.FromSeconds(1));
        var dB = (await w.ActAssertCommitted(new Delete(w.B, w.Admin, project))).Last();
        Assert.True(dA.Hlc < dB.Hlc, "Setup: B's record is the newest.");
        await w.Heal(w.A, w.B);
        await w.Settle();

        var aStream = await w.CurrentStream(w.A);
        foreach (var site in new[] { w.A, w.B })
        {
            var deletes = (await w.Registers(site)).Projects[project.Id].Deletes;
            Assert.Equal(2, deletes.Count);
            var newest = Assert.Single(deletes, r => r.DeletedHlc == dB.Hlc);
            Assert.True(
                WatermarkOf(newest, aStream) < page.Changes[0].Coordinates.Sequence && newest.ObservedAbove.Count == 0,
                "Setup: B's record does not cover A's page.");
            Assert.Equal(new ProjectProjection("ops", false, true, false), (await w.Projections(site)).Projects[project.Id]);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // B writes a page into the project and A pulls it: the page's first revision is the last change
    // of B's stream, so A's watermark for that stream is exactly its sequence. A record covers
    // coordinates at or below its watermark, so nothing is unseen.
    [CaseFact("C-030", "P-6")]
    public async Task C030_content_exactly_at_the_deleting_sites_watermark_is_covered()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        var bStream = await w.CurrentStream(w.B);
        var created = await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "From B", "Text"));
        await w.Pull(w.A, w.B);
        Assert.Equal(created.Last().Coordinates.Sequence, (await w.Replication(w.A)).CursorOf(bStream)!.Applied);

        await w.ActAssertCommitted(new Delete(w.A, w.Admin, project));
        Assert.Equal(created.Last().Coordinates.Sequence, WatermarkOf(Assert.Single((await w.Registers(w.A)).Projects[project.Id].Deletes), bStream));
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(new ProjectProjection("ops", false, true, false), (await w.Projections(site)).Projects[project.Id]);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // B moves a page out of the project while A deletes it. The page's ProjectId register holds the
    // move, so it is no longer content of the project, though the move's coordinates are not covered.
    [CaseTheory("C-030", "P-6")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C030_a_page_moved_out_of_a_project_deleted_concurrently_raises_no_unseen_content(bool moveLater)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"))).Value.Page;
        var other = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "two", "Two"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        if (moveLater)
        {
            await w.ActAssertCommitted(new Delete(w.A, w.Admin, project));
            await w.Elapse(TimeSpan.FromSeconds(1));
            await w.ActAssertCommitted(new Move(w.B, w.Admin, page, other));
        }
        else
        {
            await w.ActAssertCommitted(new Move(w.B, w.Admin, page, other));
            await w.Elapse(TimeSpan.FromSeconds(1));
            await w.ActAssertCommitted(new Delete(w.A, w.Admin, project));
        }

        await w.Heal(w.A, w.B);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(other, (await w.Registers(site)).Pages[page.Id].ProjectId.Value);
            var projects = (await w.Projections(site)).Projects;
            Assert.Equal(new ProjectProjection("ops", false, true, false), projects[project.Id]);
            Assert.Equal(new ProjectProjection("two", false, false, false), projects[other.Id]);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // B, which has not seen A's delete, creates content in the project and deletes it again. A
    // deleted page is not live content, nor is its revision, and a deleted attachment is not either.
    [CaseTheory("C-030", "P-6")]
    [InlineData("page")]
    [InlineData("attachment")]
    public async Task C030_content_created_and_deleted_again_at_the_other_site_raises_no_unseen_content(string kind)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var p0 = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "p0", "Text"))).Value.Page;
        await w.Settle();
        await w.Cut(w.A, w.B);

        await w.ActAssertCommitted(new Delete(w.A, w.Admin, project));
        var created = kind == "page"
            ? (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Brief", "Text"))).Value.Page
            : (await w.ActAssertCommitted(new AddAttachment(w.B, w.Admin, p0, "notes.txt", "Notes"))).Value;
        await w.ActAssertCommitted(new Delete(w.B, w.Admin, created));
        await w.Heal(w.A, w.B);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var projections = await w.Projections(site);
            Assert.True(
                kind == "page" ? projections.Content[created.Id].IsDeleted : projections.AttachmentIsDeleted[created.Id],
                $"Setup: {created} is deleted at {site}.");
            Assert.Equal(new ProjectProjection("ops", false, true, false), projections.Projects[project.Id]);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // A deletes the project and restores it; B, which has seen neither, deletes it, earlier than A's
    // restore (D is empty: live) or later (D holds B's record: deleted). B's record covers the page,
    // which A wrote before the partition, so nothing is unseen either way.
    [CaseTheory("C-030", "P-6")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C030_a_restore_at_one_site_against_a_delete_at_the_other_leaves_only_the_deletes_above_the_restore(bool deleteAfterRestore)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"));
        await w.Settle();
        await w.Cut(w.A, w.B);

        ChangeRef? earlyDelete = null;
        if (!deleteAfterRestore)
        {
            earlyDelete = (await w.ActAssertCommitted(new Delete(w.B, w.Admin, project))).Last();
            await w.Elapse(TimeSpan.FromSeconds(1));
        }

        var dA = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, project))).Last();
        await w.Elapse(TimeSpan.FromSeconds(1));
        var restore = (await w.ActAssertCommitted(new Restore(w.A, w.Admin, project))).Last();
        if (deleteAfterRestore)
        {
            await w.Elapse(TimeSpan.FromSeconds(1));
        }

        var dB = earlyDelete ?? (await w.ActAssertCommitted(new Delete(w.B, w.Admin, project))).Last();
        Assert.Equal(deleteAfterRestore, restore.Hlc < dB.Hlc);
        await w.Heal(w.A, w.B);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = (await w.Registers(site)).Projects[project.Id];
            Assert.Equal(restore.Hlc, registers.RestoreHlc);
            Assert.Equal(new[] { dA.Hlc, dB.Hlc }.Order(), registers.Deletes.Select(x => x.DeletedHlc).Order());
            Assert.Equal(new ProjectProjection("ops", false, deleteAfterRestore, false), (await w.Projections(site)).Projects[project.Id]);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // B is restored as B#2, a new incarnation, and is cut off from A before A applies anything of
    // it. B#2 writes a page into the project and A deletes the project: A's record names B#2's
    // incarnation at zero or not at all, and covers nothing of it.
    [CaseFact("C-030", "P-6")]
    public async Task C030_content_of_an_incarnation_the_delete_record_does_not_name_is_unseen()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        Assert.Equal(RestoreStep.Open, restored.Step);
        var b2 = restored.Instance;
        await w.Cut(w.A, b2);

        var b2Stream = await w.CurrentStream(b2);
        await w.ActAssertCommitted(new CreatePage(b2, w.Admin, project, "From the new incarnation", "Text"));
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, project));
        Assert.Equal(Sequence.Zero, WatermarkOf(Assert.Single((await w.Registers(w.A)).Projects[project.Id].Deletes), b2Stream));
        await w.Heal(w.A, b2);
        await w.Settle();

        foreach (var site in new[] { w.A, b2 })
        {
            Assert.Equal(new ProjectProjection("ops", false, true, true), (await w.Projections(site)).Projects[project.Id]);
        }

        await w.AssertFreshOk(w.A, b2);
    }

    // A watermark for an incarnation a record does not name is zero (P-6).
    private static Sequence WatermarkOf(ProjectDeleteRecord record, OriginStream stream) =>
        record.ObservedWatermarks.TryGetValue(stream, out var sequence) ? sequence : Sequence.Zero;

    private static async Task AssertInvalid<T>(Task<WriteOutcome<T>> write) => (await write).AssertRefused(RefusalKind.Invalid);

    private static async Task<SiteRef> RestoreAssertStoppedBeforeReplay(SpecWorld w, BackupRef backup)
    {
        var report = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(RestoreStep.Adopted, report.Step);
        return report.Instance;
    }
}
