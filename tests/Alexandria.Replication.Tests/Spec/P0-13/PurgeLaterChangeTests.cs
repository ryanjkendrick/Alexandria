using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_13;

// Rule X-2, what happens to later changes: a change with a purged entity in its purge scope is a
// recorded no-op, judged first (before the skew, unknown-type and dependency checks), never
// buffered, moving no clock, and stored as a stub; a stub is a no-op at every site that receives
// it, whether or not the purge has reached that site; a purge is never a no-op and never a stub,
// so the purge always follows its stubs. With X-1 (purged by membership alone, whatever the HLCs),
// X-5 where a purge stubs the change rows it finds, and P-2 where a purged requested parent is an
// ineffective reference.
// Cases: C-041 (X-1, X-2), C-084 (X-2, X-1), C-085 (X-2, X-5, X-1), C-020 (P-2, X-2). The P0-9
// and P0-10 tests already on C-041 and C-084 (a no-op not buffered as unknown or for skew, a stub
// of an unknown type or stamped ahead, admission before the purge check) are not repeated here.
// Rule tests beyond the cases: on C-041, a no-op whose dependency is absent is not buffered for
// it, and what a stub keeps and drops; on C-084, both delivery orders of a stub and its purge at a
// restored site, and a stub that reaches a site which purged the entity itself; on C-085, a
// restored site that never held the entity; on C-020, a requested parent purged concurrently.
public sealed class PurgeLaterChangeTests
{
    // ---- C-041 -----------------------------------------------------------------------------------

    // During a partition A expunges the page and B writes to it: an edit, a restore (the page was
    // deleted before), a move to another project, or a revision. A receives B's write after its own
    // purge: a recorded no-op, stored as a stub, not buffered, moving no clock. B receives A's
    // purge after its own write: the purge is applied and removes what the write left. Run in both
    // HLC orders (one second apart, the clocks moving together): purged is decided by membership
    // alone, so a late write with the higher HLC loses as surely as one with the lower (X-1).
    [CaseTheory("C-041", "X-1", "X-2")]
    [InlineData("update", true)]
    [InlineData("update", false)]
    [InlineData("restore", true)]
    [InlineData("restore", false)]
    [InlineData("move", true)]
    [InlineData("move", false)]
    [InlineData("revision", true)]
    [InlineData("revision", false)]
    public async Task C041_a_late_write_to_a_purged_page_is_a_no_op_where_the_purge_came_first_and_is_removed_where_the_purge_came_after(
        string late, bool lateHasTheHigherHlc)
    {
        await using var w = await SpecWorld.TwoSites();
        var marker = Marker.Of($"C041-{late}");
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var other = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "other", "Other"))).Value;
        if (late == "restore")
        {
            await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        }

        await w.Settle();
        await w.Cut(w.A, w.B);

        async Task<ChangeRef> WriteLate() => late switch
        {
            "update" => (await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Title = marker })).Last(),
            "restore" => (await w.ActAssertCommitted(new Restore(w.B, w.Admin, page))).Last(),
            "move" => (await w.ActAssertCommitted(new Move(w.B, w.Admin, page, other))).Last(),
            _ => (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, first, marker))).Last(),
        };

        ChangeRef purge;
        ChangeRef lateChange;
        if (lateHasTheHigherHlc)
        {
            purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed at A"))).Changes[0];
            await w.Elapse(TimeSpan.FromSeconds(1));
            lateChange = await WriteLate();
        }
        else
        {
            lateChange = await WriteLate();
            await w.Elapse(TimeSpan.FromSeconds(1));
            purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed at A"))).Changes[0];
        }

        Assert.True(lateChange.Hlc > purge.Hlc == lateHasTheHigherHlc, "Setup: the HLCs are in the order the test names.");
        var clockAtA = (await w.Replication(w.A)).LastHlc;
        await w.Heal(w.A, w.B);

        // At A the purge came first: B's write is the only change of B's stream since the settle.
        var atA = await w.Pull(w.A, w.B);
        var got = atA.Got(lateChange).AssertDisposition(ChangeDisposition.NoOpPurged, $"B's late {late} at A").AssertMovedClock(false);
        Assert.Null(got.Buffered);
        Assert.True((await w.Replication(w.A)).LastHlc == clockAtA, "T-3, X-2: a no-op of X-2 does not move the receiver's clock.");
        Assert.Equal(StoredForm.Stub, (await w.StoredChange(w.A, lateChange))?.Form);

        // At B the write came first, and A's purge, arriving after it, is applied and removes it.
        await w.Settle();
        (await w.Disposition(w.B, purge)).AssertDisposition(ChangeDisposition.Applied, "A's purge at B, after B's write");
        (await w.Disposition(w.A, lateChange)).AssertDisposition(ChangeDisposition.NoOpPurged, $"the row of B's late {late} at A");
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.True(registers.PurgeSet.ContainsKey(page.Id), $"X-1: the page is purged at {site}.");
            Assert.False(registers.Pages.ContainsKey(page.Id), $"X-1: no row of the page is left at {site}, whatever wrote to it last.");
            Assert.DoesNotContain(registers.Revisions.Values, r => r.Owner == page);
            var row = await w.StoredChange(site, lateChange);
            Assert.Equal(StoredForm.Stub, row?.Form);
            Assert.True(row!.Envelope.IsStub, $"X-2: the stub of B's late {late} is marked as one at {site}.");
        }

        await w.AssertNoTextAnywhere(marker);
        await w.AssertFreshOk(w.A, w.B);
    }

    // B runs a build that does not know the creation of a page. A creates page q, which B buffers
    // as unknown, and sets q as the requested parent of p, a page B has expunged meanwhile. That
    // update depends on q, which is absent at B; but its purge scope holds the purged p, and the
    // purge check comes before the dependency check (D-7, X-2), so it is a no-op at once and never
    // waits for q.
    [CaseFact("C-041", "X-2")]
    public async Task C041_a_change_of_a_purged_page_whose_dependency_is_absent_is_a_no_op_at_once_and_is_not_buffered_for_the_dependency()
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Page, OperationKind.Create));
        await w.Cut(w.A, w.B);

        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page), "removed at B"));
        var parent = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Parent", "Text"));
        var update = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { RequestedParent = parent.Value.Page })).Last();
        await w.Heal(w.A, w.B);
        var report = await w.Pull(w.B, w.A);

        report.Got(parent.Changes[0]).AssertBuffered(BufferReason.UnknownOperation, "the creation of the parent at B, which B cannot read");
        var got = report.Got(update).AssertDisposition(ChangeDisposition.NoOpPurged, "the update of the purged page naming the absent parent").AssertMovedClock(false);
        Assert.Null(got.Buffered);
        var replication = await w.Replication(w.B);
        Assert.Null(replication.BufferEntryOf(update));
        Assert.False((await w.Registers(w.B)).Pages.ContainsKey(parent.Value.Page.Id), "Setup: the parent is absent at B.");

        await w.SetBuild(w.B, SiteBuild.Current);
        await w.Pull(w.B, w.A);
        (await w.Replication(w.B)).AssertBufferEmpty();
        await w.AssertFreshOk(w.A, w.B);
    }

    // A whole change that is judged a no-op is stored as a stub: it keeps the change's identifier,
    // coordinates, HLC, creation time, entity type, entity, purge scope and operation, and for a
    // revision its graph fields; it keeps no payload, actor or dependency and names no blob. B's
    // copy of the same change, stubbed when A's purge reaches B, is the same stub.
    [CaseTheory("C-041", "X-2")]
    [InlineData("revision")]
    [InlineData("attachment")]
    public async Task C041_a_change_recorded_as_a_no_op_is_stored_as_a_stub_that_keeps_its_identity_scope_and_graph_and_drops_its_payload_actor_dependencies_and_blobs(
        string kind)
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.Cut(w.A, w.B);

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed at A"));
        var late = kind == "revision"
            ? (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, first, "late text"))).Last()
            : (await w.ActAssertCommitted(new AddAttachment(w.B, w.Admin, page, "late.txt", "late bytes"))).Last();
        var whole = (await w.StoredChange(w.B, late))!.Envelope;
        Assert.False(whole.IsStub, "Setup: B holds its own write whole until the purge reaches it.");
        await w.Heal(w.A, w.B);

        (await w.Pull(w.A, w.B)).Got(late).AssertDisposition(ChangeDisposition.NoOpPurged, $"B's late {kind} at A");
        var row = (await w.StoredChange(w.A, late))!;
        Assert.Equal(StoredForm.Stub, row.Form);
        var stub = row.Envelope;
        Assert.True(stub.IsStub, "X-2: a stub is marked as one.");
        Assert.Equal(
            (whole.Id, whole.Coordinates, whole.Hlc, whole.CreatedAt, whole.EntityType, whole.EntityId, whole.PurgeScope, whole.Operation, whole.RevisionGraph),
            (stub.Id, stub.Coordinates, stub.Hlc, stub.CreatedAt, stub.EntityType, stub.EntityId, stub.PurgeScope, stub.Operation, stub.RevisionGraph));
        Assert.Null(stub.Payload);
        Assert.Null(stub.ActorId);
        Assert.Empty(stub.Dependencies);
        Assert.Empty(stub.BlobHashes);
        Assert.Equal(kind == "revision", stub.RevisionGraph is not null);

        await w.Settle();
        Assert.Equal(stub, (await w.StoredChange(w.B, late))?.Envelope);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-084 -----------------------------------------------------------------------------------

    // A backup of A holds page p and its first revision r0. A then adds r1, which B applies whole;
    // B expunges p, stubbing its copy of r1's change. A#2, restored from the backup and stopped
    // before its replay, receives A's old stream and B's stream from B in the order the test names:
    // r1 (a stub) before B's purge, which is the case, or after it. A stub is a no-op wherever and
    // whenever it is received: before the purge it leaves p as the backup had it, and after it, it
    // is recorded as a stub, not as a no-op of a purged entity. The purge, never a stub, follows or
    // precedes, and removes p.
    [CaseTheory("C-084", "X-2", "X-1")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C084_a_restored_site_records_a_stub_as_a_no_op_before_or_after_the_purge_that_caused_it_and_the_purge_then_removes_the_entity(
        bool stubFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A, text: Marker.Of("C084-first"));
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var second = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, Marker.Of("C084-second")));
        await w.Settle();
        var purge = (await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page), "removed at B"))).Changes[0];
        await w.Settle();
        Assert.Equal(StoredForm.Stub, (await w.StoredChange(w.B, second.Last()))?.Form);

        var restore = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(RestoreStep.Adopted, restore.Step);
        var a2 = restore.Instance;

        if (stubFirst)
        {
            var got = (await w.PullThrough(a2, w.B, second.Last())).Got(second.Last())
                .AssertDisposition(ChangeDisposition.NoOpStub, "the stub of r1 at A#2, before the purge").AssertMovedClock(false);
            Assert.Null(got.Buffered);
            var waiting = await w.Registers(a2);
            Assert.True(waiting.Pages.ContainsKey(page.Id), "X-2: the stub changes nothing; A#2 still holds the page from its backup.");
            Assert.True(waiting.Revisions.ContainsKey(first.Id));
            Assert.False(waiting.Revisions.ContainsKey(second.Value.Id), "X-2: the stub of r1 creates no revision.");
            Assert.False(waiting.PurgeSet.ContainsKey(page.Id), "Setup: the purge has not reached A#2.");
            Assert.Equal(StoredForm.Stub, (await w.StoredChange(a2, second.Last()))?.Form);
            (await w.Replication(a2)).AssertBufferEmpty();

            (await w.PullThrough(a2, w.B, purge)).Got(purge).AssertDisposition(ChangeDisposition.Applied, "B's purge at A#2");
        }
        else
        {
            (await w.PullThrough(a2, w.B, purge)).Got(purge).AssertDisposition(ChangeDisposition.Applied, "B's purge at A#2");
            (await w.PullThrough(a2, w.B, second.Last())).Got(second.Last())
                .AssertDisposition(ChangeDisposition.NoOpStub, "the stub of r1 at A#2, after the purge").AssertMovedClock(false);
        }

        var registers = await w.Registers(a2);
        Assert.True(registers.PurgeSet.ContainsKey(page.Id), "X-1: the page is purged at A#2.");
        Assert.False(registers.Pages.ContainsKey(page.Id), "X-1: the purge removed the page the backup held.");
        Assert.DoesNotContain(registers.Revisions.Values, r => r.Owner == page);
        await w.CompleteAssertOpen(a2, w.B);
        await w.AssertFreshOk(a2, w.B);
    }

    // A edits the page and expunges it while B, partitioned, expunges it too. A's purge stubbed its
    // copy of the edit, so B receives the edit as a stub after B's own purge: a stub is a no-op as a
    // stub wherever it is received, even where its entity is purged already.
    [CaseFact("C-084", "X-2")]
    public async Task C084_a_stub_is_recorded_as_a_stub_even_at_a_site_where_its_entity_is_already_purged()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.Cut(w.A, w.B);

        var edit = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "edited, then expunged" })).Last();
        var purgeAtA = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed at A"))).Changes[0];
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page), "removed at B"));
        await w.Heal(w.A, w.B);
        var report = await w.Pull(w.B, w.A);

        report.Got(edit).AssertDisposition(ChangeDisposition.NoOpStub, "A's stubbed edit at B, which purged the page itself").AssertMovedClock(false);
        report.Got(purgeAtA).AssertDisposition(ChangeDisposition.Merged, "A's purge at B");
        Assert.Equal(StoredForm.Stub, (await w.StoredChange(w.B, edit))?.Form);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-085 -----------------------------------------------------------------------------------

    // A edits page p and expunges it after a backup was taken; B applies the edit whole, then the
    // purge, which stubs B's copies of p's earlier changes (X-5) and leaves the purge's own whole
    // (X-2). A#2, restored from the backup, replays A's old stream from B's copy of it (I-7): the
    // stubs are no-ops and the purge, whole, is applied and removes p, whether the backup held p
    // (the case) or was taken before p was created.
    [CaseTheory("C-085", "X-2", "X-5", "X-1")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C085_a_restored_site_replaying_its_own_retired_stream_from_the_peer_applies_the_purge_whole_and_the_entity_is_removed(
        bool backupHoldsThePage)
    {
        await using var w = await SpecWorld.TwoSites();
        var pageText = Marker.Of("C085-page");
        var editText = Marker.Of("C085-edit");
        await w.Settle();
        BackupRef? backup = backupHoldsThePage ? null : await w.TakeBackup(w.A);
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var creation = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", pageText));
        var page = creation.Value.Page;
        var created = creation.Changes;
        await w.Settle();
        backup ??= await w.TakeBackup(w.A);

        var edit = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = editText })).Last();
        (await w.Pull(w.B, w.A)).Got(edit).AssertDisposition(ChangeDisposition.Applied, "A's edit at B, whole");
        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed at A"))).Changes[0];
        (await w.Pull(w.B, w.A)).Got(purge).AssertDisposition(ChangeDisposition.Applied, "A's purge at B");

        var purgeAtB = (await w.StoredChange(w.B, purge))!;
        Assert.Equal(StoredForm.Whole, purgeAtB.Form);
        Assert.False(purgeAtB.Envelope.IsStub, "X-2: a purge never becomes a stub.");
        Assert.NotNull(purgeAtB.Envelope.Payload);
        foreach (var change in created.Append(edit))
        {
            Assert.Equal(StoredForm.Stub, (await w.StoredChange(w.B, change))?.Form);
        }

        var restore = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(RestoreStep.Adopted, restore.Step);
        var a2 = restore.Instance;
        var replay = await w.Pull(a2, w.B);

        replay.Got(edit).AssertDisposition(ChangeDisposition.NoOpStub, "the stub of A's edit at A#2").AssertMovedClock(false);
        if (!backupHoldsThePage)
        {
            foreach (var change in created)
            {
                replay.Got(change).AssertDisposition(ChangeDisposition.NoOpStub, "the stubbed creation of the page at A#2");
            }
        }

        replay.Got(purge).AssertDisposition(ChangeDisposition.Applied, "A's own purge, replayed at A#2 from B's copy");
        var purgeAtA2 = (await w.StoredChange(a2, purge))!;
        Assert.Equal(StoredForm.Whole, purgeAtA2.Form);
        Assert.Equal(purgeAtB.Envelope, purgeAtA2.Envelope);
        var registers = await w.Registers(a2);
        Assert.Equal((await w.Registers(w.B)).PurgeSet[page.Id], registers.PurgeSet[page.Id]);
        Assert.False(registers.Pages.ContainsKey(page.Id), "X-1, X-5: no row of the page is left at A#2.");
        Assert.DoesNotContain(registers.Revisions.Values, r => r.Owner == page);

        await w.CompleteAssertOpen(a2, w.B);
        await w.AssertNoTextAnywhere(pageText);
        await w.AssertNoTextAnywhere(editText);
        await w.AssertFreshOk(a2, w.B);
    }

    // ---- C-020 -----------------------------------------------------------------------------------

    // Page q is at the root of P and page p asks for q as its parent. Each variant acts at A and
    // settles. A deleted parent is not effective, and p is a displaced root until q is restored. A
    // purged parent is not effective either, for good; p keeps its register and is not purged with
    // q. A parent moved alone to another project is not effective; moved with its subtree, it
    // carries p along and stays its parent.
    [CaseTheory("C-020", "P-2", "X-2")]
    [InlineData("deleted")]
    [InlineData("purged")]
    [InlineData("moved")]
    [InlineData("subtree")]
    public async Task C020_a_requested_parent_that_is_deleted_purged_or_moved_to_another_project_is_not_effective_and_the_child_is_a_displaced_root(
        string variant)
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, parent, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var child = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Child", "Text") { RequestedParent = parent });
        var p = child.Value.Page;
        var otherProject = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "other", "Other"))).Value;
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(new TreeProjection(parent, false), (await w.Projections(site)).Tree[p.Id]);
        }

        switch (variant)
        {
            case "deleted":
                await w.ActAssertCommitted(new Delete(w.A, w.Admin, parent));
                await w.Settle();
                await AssertTree(w, p, new TreeProjection(null, true));
                await w.ActAssertCommitted(new Restore(w.A, w.Admin, parent));
                await w.Settle();
                await AssertTree(w, p, new TreeProjection(parent, false));
                break;
            case "purged":
                await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(parent), "removed at A"));
                await w.Settle();
                await AssertTree(w, p, new TreeProjection(null, true));
                foreach (var site in new[] { w.A, w.B })
                {
                    var registers = await w.Registers(site);
                    Assert.True(registers.PurgeSet.ContainsKey(parent.Id), $"Setup: the parent is purged at {site}.");
                    Assert.Equal(new Register<EntityRef?>(parent, child.Changes[0].Hlc), registers.Pages[p.Id].RequestedParent);
                    Assert.True(registers.Revisions.ContainsKey(child.Value.Revision.Id), $"X-2: the child is not purged with its parent at {site}.");
                    Assert.False((await w.Projections(site)).Tree.ContainsKey(parent.Id));
                }

                break;
            case "moved":
                await w.ActAssertCommitted(new Move(w.A, w.Admin, parent, otherProject) { WithDescendants = false });
                await w.Settle();
                await AssertTree(w, p, new TreeProjection(null, true));
                foreach (var site in new[] { w.A, w.B })
                {
                    var registers = await w.Registers(site);
                    Assert.Equal(project, registers.Pages[p.Id].ProjectId.Value);
                    Assert.Equal(otherProject, registers.Pages[parent.Id].ProjectId.Value);
                    Assert.Equal(new TreeProjection(null, false), (await w.Projections(site)).Tree[parent.Id]);
                }

                break;
            default:
                await w.ActAssertCommitted(new Move(w.A, w.Admin, parent, otherProject));
                await w.Settle();
                await AssertTree(w, p, new TreeProjection(parent, false));
                foreach (var site in new[] { w.A, w.B })
                {
                    Assert.Equal(otherProject, (await w.Registers(site)).Pages[p.Id].ProjectId.Value);
                }

                break;
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // During a partition A expunges page q and B sets q as the requested parent of page p. At A the
    // update arrives after the purge: its scope is p, which is not purged, and its dependency on q
    // is satisfied by the purge set (D-2), so it is applied, not a no-op and not buffered; the
    // reference is ineffective by projection and p is a displaced root at both sites. Both HLC
    // orders, one second apart.
    [CaseTheory("C-020", "P-2", "X-2")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C020_an_update_naming_a_parent_purged_meanwhile_is_applied_and_the_page_is_a_displaced_root_at_both_sites(bool updateHasTheHigherHlc)
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, parent, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var p = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Child", "Text"))).Value.Page;
        await w.Settle();
        await w.Cut(w.A, w.B);

        WriteOutcome<Done> update;
        if (updateHasTheHigherHlc)
        {
            await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(parent), "removed at A"));
            await w.Elapse(TimeSpan.FromSeconds(1));
            update = await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, p) { RequestedParent = parent });
        }
        else
        {
            update = await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, p) { RequestedParent = parent });
            await w.Elapse(TimeSpan.FromSeconds(1));
            await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(parent), "removed at A"));
        }

        await w.Heal(w.A, w.B);
        (await w.Pull(w.A, w.B)).Got(update.Last()).AssertDisposition(ChangeDisposition.Applied, "B's update naming the purged parent, at A");
        (await w.Replication(w.A)).AssertBufferEmpty();
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(new Register<EntityRef?>(parent, update.Hlc!.Value), (await w.Registers(site)).Pages[p.Id].RequestedParent);
        }

        await AssertTree(w, p, new TreeProjection(null, true));
        await w.AssertFreshOk(w.A, w.B);
    }

    private static async Task AssertTree(SpecWorld w, EntityRef page, TreeProjection expected)
    {
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(expected, (await w.Projections(site)).Tree[page.Id]);
        }
    }
}
