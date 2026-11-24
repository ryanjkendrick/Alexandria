using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// The pruning of the change log (K-1) beyond the specification tests: what it keeps whatever its age
// because something still reads it (a buffered change, a stub no purge accounts for), what the
// pruned-history check makes of it at a restore (restore step 3), an expunge of a revision or an
// attachment whose changes it took, the dashboard's figure of what each peer holds back (K-4), and a
// site with no peer.
public sealed class PruningTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);
    private static readonly EntityRef NeverArrives = new(EntityKind.Page, new EntityId(Guid.Parse("0190a000-0000-7000-8000-00000000c1a0")));

    // K-1 and D-5 (pins that a buffered change is never pruned, and stops its stream's pruning there):
    // x again, at coordinates beyond A's stream, waiting at B for a page that never arrives. 91 days
    // on, acknowledged by its origin and past the age, it stays with its buffer entry, while the
    // rows of the stream below it go.
    [Fact]
    public async Task A_buffered_change_is_never_pruned_and_its_streams_rows_below_it_are()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        var x = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "x" })).Last();
        await w.Settle();
        var forged = Assert.Single((await w.DeliverForged(w.B, x, new Forgery.ExtraDependency(NeverArrives))).Delivered);
        forged.AssertBuffered(BufferReason.MissingDependencies, "setup: x again, waiting at B");
        await w.Elapse(PastTheAge);
        await w.Settle();

        var pruned = (await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned;
        Assert.Contains(pruned, c => c.Id == x.Id);
        Assert.DoesNotContain(pruned, c => c.Id == forged.Change.Id);
        Assert.NotNull(await w.StoredChange(w.B, forged.Change));
        (await w.Replication(w.B)).AssertBufferHolds(forged.Change, BufferReason.MissingDependencies);
    }

    // K-1 and D-10 (pins that a stub no purge accounts for is kept, whatever its age, while the
    // report reads it): the recipe of C-116, then 91 days of B's running time. Once the purge
    // arrives the stubs are accounted for, and pruned.
    [Fact]
    public async Task A_stub_no_purge_accounts_for_is_kept_past_the_age_and_pruned_once_its_purge_arrives()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        var created = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"));
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(created.Value.Page), "removed"));
        await w.PullBatch(w.B, w.A, await w.CurrentStream(w.A), 2);
        await w.StopInstance(w.A);
        await w.Elapse(w.B, PastTheAge);

        var pruned = (await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned;
        Assert.DoesNotContain(pruned, c => created.Changes.Any(s => s.Id == c.Id));
        foreach (var stub in created.Changes)
        {
            Assert.Equal(StoredForm.Stub, (await w.StoredChange(w.B, stub))?.Form);
        }

        (await w.Report(w.B)).AssertAlertActive(AlertKind.StubWithoutPurge);

        await w.StartInstance(w.A);
        await w.Pull(w.B, w.A);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.StubWithoutPurge);
        var later = (await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned;
        Assert.All(created.Changes, stub => Assert.Contains(later, c => c.Id == stub.Id));
    }

    // K-1 (pins that a copy of a retired incarnation of the peer is kept whole until the peer's
    // cursor for it reaches the fence, not only above that cursor): w written before A's backup, x
    // after it. A is restored and stops before its replay; its cursor for its old stream is at w.
    // 91 days on B keeps both, w too though the restored instance holds it; once the replay has taken
    // x and the cursor reached the fence, B prunes both.
    [Fact]
    public async Task A_copy_of_a_retired_incarnation_of_the_peer_is_kept_whole_until_its_cursor_reaches_the_fence()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var before = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "w", "W"))).Last();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var x = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"))).Last();
        await w.Settle();
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        var a2 = restored.Instance;
        await w.Handshake(a2, w.B);
        await w.Elapse(PastTheAge);

        var pruned = (await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned;
        Assert.DoesNotContain(pruned, c => c.Coordinates.Stream == before.Coordinates.Stream);
        Assert.NotNull(await w.StoredChange(w.B, before));

        await w.CompleteAssertOpen(a2, w.B);
        await w.Handshake(a2, w.B);
        var later = (await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned;
        Assert.Contains(later, c => c.Id == before.Id);
        Assert.Contains(later, c => c.Id == x.Id);
    }

    // Restore step 3 made real by pruning (pins that a rejoin below what the peer pruned stops at
    // the check): A writes x after a backup; 91 days on both sites prune it, and a restore of the
    // backup is refused as pruned history, to be seeded instead, with nothing replayed.
    [Fact]
    public async Task A_rejoining_restore_from_a_backup_older_than_what_its_peer_pruned_stops_at_the_pruned_history_check()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var x = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"))).Last();
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        Assert.Contains((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == x.Id);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        Assert.Equal(RestoreStep.PrunedHistory, restored.Step);
        (await w.Report(restored.Instance)).AssertAlertActive(AlertKind.PrunedHistory);
        Assert.False((await w.Registers(restored.Instance)).Projects.Values.Any(p => p.Origin == x.Coordinates), "Nothing was replayed.");
    }

    // Restore step 3 during the replay (pins that a restore whose peer prunes what its replay needs
    // after its adoption is refused, and never left replaying for good): the restore adopts while B
    // still holds x; B, which the read-only call told nothing, then prunes x; the replay meets the
    // gap, and completing the restore reports pruned history, however often it is asked.
    [Fact]
    public async Task A_restore_whose_peer_prunes_what_its_replay_needs_after_its_adoption_stops_at_the_pruned_history_check()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var x = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"))).Last();
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(RestoreStep.Adopted, restored.Step);
        var a2 = restored.Instance;
        Assert.Contains((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == x.Id);

        await w.Pull(a2, w.B);
        Assert.Equal(RestoreStep.PrunedHistory, (await w.Act(new CompleteRestore(a2))).Step);
        await w.Pull(a2, w.B);
        Assert.Equal(RestoreStep.PrunedHistory, (await w.Act(new CompleteRestore(a2))).Step);
    }

    // The hard point of P0-16 (pins that an expunge of a revision whose page was purged and whose
    // changes were pruned is built from the record of its row's removal): r1 of p, a message drawing
    // on it; p deleted, aged, its changes pruned at both sites, then purged by retention. The expunge
    // of r1 is accepted at A, carries r1's own stub fields, merges into one purge row at both sites,
    // and redacts the message there (X-7).
    [Fact]
    public async Task An_expunge_of_a_revision_whose_page_was_purged_after_its_changes_were_pruned_is_built_from_the_record_of_its_removal()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var r1 = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "second"));
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        var message = (await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, "drew on r1")
        {
            PromptSources = new ValueList<PromptSource>([new PromptSource(r1.Value, page)]),
        })).Value;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        var graph = (await w.Registers(w.A)).Revisions[r1.Value.Id];
        Assert.Contains((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == r1.Last().Id);
        Assert.Contains((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == r1.Last().Id);
        Assert.Equal(new[] { page }, (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
        await w.Settle();

        var expunge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(r1.Value), "removed"))).Changes[0];
        await w.Settle();
        var expected = new RevisionStub(r1.Value, new RevisionGraphFields(page, graph.Parent, graph.MergedFrom), graph.Hlc, graph.Origin);
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.Equal(expected, registers.PurgeSet[r1.Value.Id].Stub);
            Assert.True(registers.PurgeSet[r1.Value.Id].Expunged);
            Assert.False(registers.Revisions.ContainsKey(r1.Value.Id), $"X-6: no stub row under a purged page at {site}.");
            Assert.True(registers.Messages[message.Id].IsRedacted, $"X-7: the message that drew on r1 is redacted at {site}.");
        }

        (await w.Disposition(w.B, expunge)).AssertDisposition(ChangeDisposition.Applied, "A's expunge of r1 at B, under the purged page");
        await w.AssertFreshOk(w.A, w.B);
    }

    // As above for an attachment (pins that its page is read from the record of its removal once
    // its changes are pruned): its expunge under the purged page is accepted.
    [Fact]
    public async Task An_expunge_of_an_attachment_whose_page_was_purged_after_its_changes_were_pruned_is_accepted()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        var attachment = await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "bytes"));
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        Assert.Contains((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == attachment.Last().Id);
        Assert.Equal(new[] { page }, (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
        await w.Settle();

        (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(attachment.Value), "removed"))).AssertCommitted("the expunge of the attachment");
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.True((await w.Registers(site)).PurgeSet[attachment.Value.Id].Expunged, $"the attachment's purge row at {site}");
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // K-4's dashboard figure (pins the age of the oldest change a peer holds back): cut off from B,
    // A writes x and ten days pass; then B takes it, acknowledges it, and holds nothing back.
    [Fact]
    public async Task The_dashboard_shows_the_age_of_the_oldest_change_each_peer_holds_back()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"));
        await w.Elapse(TimeSpan.FromDays(10));

        var held = (await w.Report(w.A)).OldestHeldBackByPeer;
        Assert.True(held.TryGetValue(siteB, out var age) && age == TimeSpan.FromDays(10), $"K-4: B holds back a change ten days old, but the figure is {age}.");

        await w.Heal(w.A, w.B);
        await w.Settle();
        Assert.False((await w.Report(w.A)).OldestHeldBackByPeer.ContainsKey(siteB), "K-4: once B has acknowledged everything it holds nothing back.");
    }

    // K-4 (pins that a site with no peer prunes on the age alone): A, which registered nobody,
    // prunes x 91 days after writing it and not 89 days after, though B never received it.
    [Fact]
    public async Task A_site_with_no_peer_prunes_on_the_age_alone()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var x = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"))).Last();
        await w.Elapse(TimeSpan.FromDays(89));
        Assert.DoesNotContain((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == x.Id);
        await w.Elapse(TimeSpan.FromDays(2));
        Assert.Contains((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == x.Id);
    }

    // K-1 and D-4 (pins that pruning keeps the row of a set waiting under step 9, so that the set can
    // be judged again from it; the review's P2b): the history of C-106, B's set of g waiting at A.
    // Past the minimum age, pruning at A keeps the set's row. A newer generation of the source
    // published at A judges the set again from that row and discards it at step 8; past the age
    // again, pruning takes it, and the sites agree.
    [Fact]
    public async Task A_waiting_sets_row_is_kept_by_pruning_judged_again_from_it_and_then_pruned()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await DerivedSetup.CreateAssertCommitted(w, w.A, w.B);
        var g = (await DerivedSetup.PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, DerivedSetup.Chunks("X"))).Value;
        await w.Settle();
        var set = (await DerivedSetup.EmbedAssertCommitted(w, w.B, d.Revision, d.Page, g.Generation, d.Space)).Last();
        await w.Cut(w.A, w.B);
        var streamB = await w.CurrentStream(w.B);
        var r2 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "at A"))).Value;
        var r3 = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, d.Page, d.Revision, "at B"))).Value;
        await w.RunJob(w.B, SiteJob.EmbeddingReconciler);
        await w.Elapse(PastTheAge);
        foreach (var site in new[] { w.A, w.B })
        {
            await w.RunJob(site, SiteJob.ChunkCollection);
        }

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(r2), "removed at A"));
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(r3), "removed at B"));
        await w.Heal(w.A, w.B);
        await w.Settle();
        (await w.Replication(w.A)).AssertBufferHolds(set, BufferReason.AwaitingGeneration);

        await w.Elapse(PastTheAge);
        await w.Settle();
        await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        Assert.NotNull(await w.StoredChange(w.A, set));

        await DerivedSetup.PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, DerivedSetup.Chunks("Z"), extractor: 2);
        (await w.Disposition(w.A, set)).AssertDisposition(ChangeDisposition.Discarded(8), "B's set of g, judged again from its kept row");
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        Assert.Contains((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned, c => c.Id == set.Id);
        Assert.DoesNotContain((await w.Log(w.A)).Changes, c => c.Ref.Coordinates.Stream == streamB && c.Ref.Coordinates.Sequence <= set.Coordinates.Sequence);
        await w.AssertFreshOk(w.A, w.B);
    }

    // K-1 (pins that an acknowledgement can fall, and pruning then keeps what the peer's replay
    // needs; the review's W01): B is restored from a backup older than A's last changes and stops
    // before its replay; its first handshake tells A it holds A's stream only to the backup. A, past
    // the minimum age, prunes nothing B#2 still needs, and B#2's replay completes and opens.
    [Fact]
    public async Task An_acknowledgement_that_falls_after_a_restore_holds_pruning_so_that_the_replay_opens()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        for (var i = 0; i < 3; i++)
        {
            await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, $"later {i}", "Text"));
        }

        await w.Settle();
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(RestoreStep.Adopted, restored.Step);
        var b2 = restored.Instance;
        await w.Handshake(b2, w.A);
        await w.Elapse(PastTheAge);
        await w.RunJob(w.A, SiteJob.ChangeLogPruning);

        await w.Pull(b2, w.A);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(b2))).Step);
    }

    // The hard point (pins that the record of a revision's removal keeps its merged-from edges; the
    // review's H03): a merge revision of p, whose page is expunged at both sites; 91 days on A prunes
    // its changes. Its expunge at A, built from the record of its row's removal, carries its own
    // parent and merged-from edges.
    [Fact]
    public async Task The_record_of_a_removed_merge_revision_keeps_its_edges_for_its_expunge()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.Cut(w.A, w.B);
        var atA = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "at A"))).Value;
        var atB = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, first, "at B"))).Value;
        await w.Heal(w.A, w.B);
        await w.Settle();
        var merge = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, atA, "merged") { MergedFrom = new ValueList<EntityRef>([atB]) })).Value;
        await w.Settle();
        var expected = (await w.Registers(w.B)).Revisions[merge.Id];
        Assert.Contains(atB.Id, expected.MergedFrom);
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "page"));
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        Assert.DoesNotContain((await w.Log(w.A)).Changes, c => c.Envelope.EntityId == merge.Id);

        await w.Cut(w.A, w.B);
        (await w.Act(new Expunge(w.A, w.Admin, ExpungeTarget.Of(merge), "merge at A"))).AssertCommitted("the expunge at A");
        var stub = (await w.Registers(w.A)).PurgeSet[merge.Id].Stub!;
        Assert.Equal(expected.MergedFrom, stub.Graph.MergedFrom);
        Assert.Equal(expected.Parent, stub.Graph.Parent);
    }
}
