using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_11;

// Rules I-2 (a fence is a high-water mark: a change of a retired incarnation at or below its fence
// is accepted from any holder, one above it is rejected and reported), I-3 (fences only rise: a
// site that learns of a retirement sets the fence to the maximum of the reported fence and its own
// received sequence) and I-7 (retired streams are ordinary streams, pulled up to their fence, with
// a cursor that is never dropped, including a site's cursor for its own retired incarnation).
// Cases: C-009 (I-2, I-3), with a rule test of a fence learned from either side of an exchange
// (the responder's merge of the request's retired map, and a lower fence reported later); C-010
// (I-2), with a
// rule test of the restored site's own retired stream (the rejection at the peer is tested by
// group P0-9 on the same case); C-011 (I-3, I-7), with a rule test of a seeded site's cursor for
// its own retired incarnation.
//
// Sequences are read from the writes that made them, never assumed: the first sequence of A's
// stream depends on what the world wrote when it was built.
public sealed class FenceTests
{
    // ---- C-009 -------------------------------------------------------------------------------

    // A writes up to the backup, then five more, which B takes. The restore, out of reach, knows
    // only the backup's counter and fences A's old incarnation there; on reconnection the fence
    // rises at both sites to what B had received, and the restored site takes the five from B.
    [CaseFact("C-009", "I-2", "I-3")]
    public async Task C009_a_restore_made_while_the_link_is_down_fences_at_the_backup_and_on_reconnection_the_fence_rises_to_what_the_peer_received()
    {
        await using var w = await SpecWorld.TwoSites();
        var s = await WriteAroundBackupAssertPeerReceived(w);

        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(s.Backup) { Rejoin = true, OpenDegradedIfUnreachable = true });

        Assert.Equal(RestoreStep.OpenDegraded, restored.Step);
        AssertFence(await w.Replication(restored.Instance), s.Original, s.AtBackup, restored.Instance);

        var degraded = (await w.ActAssertCommitted(new UpdatePage(restored.Instance, w.Admin, s.Page) { Position = "written while degraded" })).Last();
        await w.Heal(restored.Instance, w.B);
        await w.Settle();

        var head = s.AfterBackup[^1].Coordinates.Sequence;
        AssertFence(await w.Replication(restored.Instance), s.Original, head, restored.Instance);
        AssertFence(await w.Replication(w.B), s.Original, head, w.B);
        foreach (var change in s.AfterBackup)
        {
            (await w.Disposition(restored.Instance, change))
                .AssertDisposition(ChangeDisposition.Applied, $"A's change {change.Coordinates.Sequence}, pulled from B as the restored site's own retired stream");
        }

        (await w.Disposition(w.B, degraded)).AssertDisposition(ChangeDisposition.Applied, "the degraded write at B");
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.ChangeRejected);
        await w.AssertRegistersEqual(restored.Instance, w.B);
    }

    // After C-009 the fence of A's old incarnation stands at what B received, the head. A second
    // restore of the same backup, out of reach, knows only the backup's counter. When the link
    // returns, either side may pull first. If B pulls first, its request carries its retired map
    // with the head, which the new instance merges as the responder (I-8): its fence rises before
    // it answers, and the answer reports the head. If the new instance pulls first, its request
    // carries the fence at the backup, a lower fence reported later, which B merges by maximum and
    // keeps at the head (I-3), and B's answer raises the new instance's fence. Either way the
    // changes between the two fences then arrive from B.
    [CaseTheory("C-009", "I-3")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C009_a_fence_learned_from_either_side_of_an_exchange_rises_to_the_higher_and_a_lower_fence_reported_later_never_lowers_it(bool peerPullsFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        var s = await WriteAroundBackupAssertPeerReceived(w);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(s.Backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        Assert.Equal(RestoreStep.OpenDegraded, restored.Step);
        await w.Heal(restored.Instance, w.B);
        await w.Settle();
        var head = s.AfterBackup[^1].Coordinates.Sequence;
        AssertFence(await w.Replication(w.B), s.Original, head, w.B);

        await w.Elapse(TimeSpan.FromMinutes(1));
        await w.Cut(restored.Instance, w.B);
        var again = await w.Restore(new RestoreBackup(s.Backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        Assert.Equal(RestoreStep.OpenDegraded, again.Step);
        AssertFence(await w.Replication(again.Instance), s.Original, s.AtBackup, again.Instance);
        await w.Heal(again.Instance, w.B);

        DeliveryReport fromB;
        if (peerPullsFirst)
        {
            (await w.Pull(w.B, again.Instance)).AssertExchange(ExchangeResult.Completed);
            AssertFence(await w.Replication(again.Instance), s.Original, head, again.Instance);
            AssertFence(await w.Replication(w.B), s.Original, head, w.B);
            fromB = (await w.Pull(again.Instance, w.B)).AssertExchange(ExchangeResult.Completed);
        }
        else
        {
            fromB = (await w.Pull(again.Instance, w.B)).AssertExchange(ExchangeResult.Completed);
            AssertFence(await w.Replication(w.B), s.Original, head, w.B);
            AssertFence(await w.Replication(again.Instance), s.Original, head, again.Instance);
        }

        foreach (var change in s.AfterBackup)
        {
            fromB.Got(change).AssertDisposition(ChangeDisposition.Applied, $"A's change {change.Coordinates.Sequence}, below the raised fence");
        }

        (await w.Report(again.Instance)).AssertNoActiveAlert(AlertKind.ChangeRejected);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.ChangeRejected);
    }

    // ---- C-010 -------------------------------------------------------------------------------

    // A writes five changes; B takes three. The backup holds all five. The restore (A keeps
    // running) fences A's old incarnation at max(backup's 5, B's received 3) = 5, and B takes the
    // fourth and fifth from the restored instance's copy: at and below the fence, from a holder
    // that is not their origin's running instance. The stale instance then writes a sixth before
    // it learns; in the pull that tells it, it fences itself at 6 and reports it, and B admits the
    // sixth under the raised fence.
    [CaseFact("C-010", "I-2")]
    public async Task C010_a_retired_incarnations_changes_the_peer_never_received_reach_it_from_any_holder_at_or_below_the_fence()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var original = await w.CurrentStream(w.A);
        var written = new List<ChangeRef>();
        for (var i = 1; i <= 5; i++)
        {
            written.Add((await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, $"k{i}", $"Project {i}"))).Last());
        }

        await w.PullBatch(w.B, w.A, original, 3);
        Assert.Equal(written[2].Coordinates.Sequence, (await w.Replication(w.B)).CursorOf(original)?.Received);
        var backup = await w.TakeBackup(w.A);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false });
        Assert.Equal(RestoreStep.Open, restored.Step);
        Assert.Equal(written[2].Coordinates.Sequence, (await w.Replication(w.B)).CursorOf(original)?.Received);

        var fromCopy = (await w.Pull(w.B, restored.Instance)).AssertExchange(ExchangeResult.Completed);

        AssertFence(await w.Replication(w.B), original.Incarnation, written[4].Coordinates.Sequence, w.B);
        fromCopy.Got(written[3]).AssertDisposition(ChangeDisposition.Applied, "the fourth change, from the restored copy");
        fromCopy.Got(written[4]).AssertDisposition(ChangeDisposition.Applied, "the fifth change, exactly at the fence, from the restored copy");

        var late = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "late", "Written by the stale instance"))).Last();
        Assert.Equal(original, late.Coordinates.Stream);
        var fromStale = (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed).AssertResponderFenced();

        fromStale.Got(late).AssertDisposition(ChangeDisposition.Applied, "the stale instance's sixth change, under the fence it raised");
        AssertFence(await w.Replication(w.B), original.Incarnation, late.Coordinates.Sequence, w.B);
        var stale = await w.Replication(w.A);
        AssertFence(stale, original.Incarnation, late.Coordinates.Sequence, w.A);
        Assert.Equal(ReadOnlyReason.IncarnationRetired, stale.ReadOnly);
        (await w.Report(w.A)).AssertAlertActive(AlertKind.SelfFenced);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.ChangeRejected);
    }

    // The restored site holds its own retired incarnation's stream, fenced at what it had reached.
    // A change of that stream above the fence is rejected at admission there too, and reported.
    [CaseFact("C-010", "I-2")]
    public async Task C010_a_restored_site_rejects_and_reports_a_change_of_its_own_retired_incarnation_above_the_fence()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Last();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        Assert.Equal(RestoreStep.Open, restored.Step);
        await w.Settle();
        var before = await w.Registers(restored.Instance);
        AssertFence(await w.Replication(restored.Instance), project.Coordinates.Incarnation, project.Coordinates.Sequence, restored.Instance);

        var report = await w.DeliverForged(restored.Instance, project, new Forgery.OtherCoordinates());

        var forged = Assert.Single(report.Delivered);
        Assert.Equal(project.Coordinates.Stream, forged.Change.Coordinates.Stream);
        forged.AssertDisposition(
                ChangeDisposition.Rejected(RejectionReason.AboveFence),
                "a creation forged on the restored site's own retired stream, above its fence")
            .AssertMovedClock(false, "a change turned away at admission");
        Assert.Contains((await w.Report(restored.Instance)).AssertAlertActive(AlertKind.ChangeRejected), a => a.Changes.Contains(forged.Change));
        Assert.DoesNotContain((await w.Log(restored.Instance)).Changes, c => c.Ref.Id == forged.Change.Id);
        Assert.Equal(before, await w.Registers(restored.Instance));
    }

    // ---- C-011 -------------------------------------------------------------------------------

    // The restored site's cursor for its own retired incarnation is complete at the backup's
    // sequence, which is the fence it knows. When B reports the higher fence, the fence rises after
    // the cursor was complete, the site pulls exactly the changes between the two, and a stream
    // complete at its fence is not pulled again.
    [CaseFact("C-011", "I-3", "I-7")]
    public async Task C011_a_fence_that_rises_after_its_cursor_was_complete_brings_exactly_the_changes_between_and_a_complete_retired_stream_is_not_pulled_again()
    {
        await using var w = await SpecWorld.TwoSites();
        var s = await WriteAroundBackupAssertPeerReceived(w);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(s.Backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        Assert.Equal(RestoreStep.OpenDegraded, restored.Step);
        var stream = new OriginStream(s.Site, s.Original);

        var atRestore = await w.Replication(restored.Instance);
        AssertFence(atRestore, s.Original, s.AtBackup, restored.Instance);
        Assert.Equal(new StreamCursor(s.AtBackup, s.AtBackup), atRestore.CursorOf(stream));

        await w.Heal(restored.Instance, w.B);
        (await w.Pull(w.B, restored.Instance)).AssertExchange(ExchangeResult.Completed);
        var head = s.AfterBackup[^1].Coordinates.Sequence;
        AssertFence(await w.Replication(w.B), s.Original, head, w.B);

        var raised = (await w.Pull(restored.Instance, w.B)).AssertExchange(ExchangeResult.Completed);

        AssertFence(await w.Replication(restored.Instance), s.Original, head, restored.Instance);
        Assert.Equal(
            s.AfterBackup.Select(c => c.Id).Order(),
            raised.Delivered.Where(d => d.Change.Coordinates.Stream == stream).Select(d => d.Change.Id).Order());
        Assert.Equal(new StreamCursor(head, head), (await w.Replication(restored.Instance)).CursorOf(stream));

        var again = (await w.Pull(restored.Instance, w.B)).AssertExchange(ExchangeResult.Completed);

        Assert.DoesNotContain(again.Delivered, d => d.Change.Coordinates.Stream == stream);
        Assert.Equal(new StreamCursor(head, head), (await w.Replication(restored.Instance)).CursorOf(stream));
    }

    // I-7: a site keeps a cursor for an incarnation of its own that it has retired, starting at the
    // sequence that incarnation had reached, so that its own earlier changes count as applied. For
    // a seeded site that is what the exporter had of the old stream, here all of it: none of it is
    // pulled again, at the load or later.
    [CaseFact("C-011", "I-3", "I-7")]
    public async Task C011_a_seeded_site_keeps_a_cursor_for_its_own_retired_incarnation_at_the_sequence_it_had_reached_and_pulls_none_of_it_again()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var original = await w.CurrentStream(w.B);
        ChangeRef last = default;
        for (var i = 1; i <= 3; i++)
        {
            last = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, $"b{i}", $"Made at B {i}"))).Last();
        }

        await w.Settle();
        var head = last.Coordinates.Sequence;

        var seeded = await w.SeedFrom(w.A, w.B);

        Assert.Equal(RestoreStep.Open, seeded.Step);
        var r = await w.Replication(seeded.Instance);
        Assert.NotEqual(original.Incarnation, r.CurrentIncarnation);
        AssertFence(r, original.Incarnation, head, seeded.Instance);
        Assert.Equal(new StreamCursor(head, head), r.CursorOf(original));
        Assert.DoesNotContain((await w.Log(seeded.Instance)).Changes, c => c.Envelope.Coordinates.Stream == original);

        var later = (await w.Pull(seeded.Instance, w.A)).AssertExchange(ExchangeResult.Completed);

        Assert.DoesNotContain(later.Delivered, d => d.Change.Coordinates.Stream == original);
        Assert.Equal(new StreamCursor(head, head), (await w.Replication(seeded.Instance)).CursorOf(original));
    }

    // ---- Helpers -------------------------------------------------------------------------------

    /// <summary>
    /// A settled world with a page at A; a title written, then the backup, then five more titles
    /// that B takes: A's old incarnation reached <c>AtBackup</c> in the backup and the last of
    /// <c>AfterBackup</c> at B. Asserts that B received all five.
    /// </summary>
    private static async Task<Scenario> WriteAroundBackupAssertPeerReceived(SpecWorld w)
    {
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        var atBackup = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "before the backup" })).Last();
        await w.Settle();
        var r = await w.Replication(w.A);
        var backup = await w.TakeBackup(w.A);
        var after = new List<ChangeRef>();
        for (var i = 1; i <= 5; i++)
        {
            after.Add((await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = $"after the backup {i}" })).Last());
        }

        await w.Settle();
        Assert.Equal(after[^1].Coordinates.Sequence, (await w.Replication(w.B)).CursorOf(new OriginStream(r.Site, r.CurrentIncarnation))?.Received);
        return new Scenario(r.Site, r.CurrentIncarnation, page, backup, atBackup.Coordinates.Sequence, after);
    }

    private static void AssertFence(ReplicationState replication, IncarnationId incarnation, Sequence fence, SiteRef observer)
    {
        var known = Assert.IsType<KnownIncarnation>(replication.IncarnationOf(incarnation));
        Assert.False(known.IsCurrent, $"The incarnation {incarnation} is retired at {observer} (I-4).");
        Assert.Equal(fence, known.Fence);
    }

    private sealed record Scenario(SiteId Site, IncarnationId Original, EntityRef Page, BackupRef Backup, Sequence AtBackup, IReadOnlyList<ChangeRef> AfterBackup);
}
