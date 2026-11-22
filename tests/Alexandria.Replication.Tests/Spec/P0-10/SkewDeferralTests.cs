using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_10;

// Rules T-3 and T-4: a received change more than the skew bound ahead of the receiver's reference
// time is buffered for skew, not rewritten and not applied; the applied watermark stops before it;
// an alert names the origin; it is retried every cycle. Case C-002 and the rule tests attached to it:
// the bound exactly and one millisecond past it, each side of the "later of" in the reference time
// (its last-HLC side also carried by the receiver's own write), the retry as time catches up, later
// changes of the same stream, the receiver's own writes meanwhile, and the judgements after the
// check (D-9, D-1), which a change that passed it reaches with the receiver's clock already moved.
// A test is attached to a case of the package at which it can first pass: the no-op of a purged
// entity stamped ahead to C-041 (X-2), the stub stamped ahead with its purge deferred to C-084 (X-2,
// X-1), and the embedding set judged for skew before D-4 discards it to C-076 (D-4).
// Known gap: two origin streams at one receiver, one deferred and one not, needs a retired
// incarnation (a restore), and is left to the group of P0-11.
public sealed class SkewDeferralTests
{
    private static readonly TimeSpan Bound = new ReplicationSettings().SkewBound;

    [CaseFact("C-002", "T-3", "T-4")]
    public async Task C002_a_change_90_seconds_ahead_is_deferred_unaltered_then_applied_and_no_row_ends_with_different_hlcs()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var streamA = await w.CurrentStream(w.A);
        var titleBefore = (await w.Registers(w.B)).Pages[page.Id].Title;
        var clockBefore = (await w.Replication(w.B)).LastHlc;

        await w.Skew(w.A, TimeSpan.FromSeconds(90));
        var a = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "a" })).Last();
        var pull = await w.Pull(w.B, w.A);

        pull.Got(a).AssertBuffered(BufferReason.ClockSkew, "A's write at B").AssertMovedClock(false, "A's deferred write at B");
        var deferring = await w.Replication(w.B);
        var entry = deferring.AssertBufferHolds(a, BufferReason.ClockSkew);
        Assert.True(entry.Change.Hlc == a.Hlc, "T-3, T-4: the buffered change keeps the HLC its origin stamped; skew is deferred, not rewritten.");
        Assert.True(deferring.LastHlc == clockBefore, "T-3: a change buffered for skew does not move the receiver's clock.");
        Assert.True(AssertAppliedOf(deferring, streamA) < a.Coordinates.Sequence, "T-4: the applied watermark does not pass a change deferred for skew.");
        Assert.Equal(titleBefore, (await w.Registers(w.B)).Pages[page.Id].Title);
        var alerts = (await w.Report(w.B)).AssertAlertActive(AlertKind.ClockSkewDeferred);
        Assert.Contains(alerts, alert => alert.Origin == siteA);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.HlcAheadOfWallClock);

        await w.Elapse(TimeSpan.FromSeconds(31));
        var retry = await w.Pull(w.B, w.A);

        retry.FromBufferOf(a).AssertDisposition(ChangeDisposition.Applied, "A's write at B, now 59 s ahead").AssertMovedClock(true, "A's write at B");
        Assert.Equal(new Register<string>("a", a.Hlc), (await w.Registers(w.B)).Pages[page.Id].Title);
        Assert.Equal(a.Hlc, (await w.StoredChange(w.B, a))!.Envelope.Hlc);
        var applied = await w.Replication(w.B);
        Assert.True(applied.LastHlc >= a.Hlc, "T-3: the receiver's clock advances with every change that passed the skew check.");
        Assert.True(AssertAppliedOf(applied, streamA) >= a.Coordinates.Sequence, "D-5, T-4: once the deferred change is applied the watermark passes it.");
        applied.AssertBufferEmpty();
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.ClockSkewDeferred);

        var b = (await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Title = "b" })).Last();
        var x = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Position = "x" })).Last();
        await w.Settle();

        Assert.True(b.Hlc > a.Hlc, "T-3: the receiver's follow-up write is stamped after the change it applied, so it is not dropped as superseded.");
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = (await w.Registers(site)).Pages[page.Id];
            Assert.Equal(new Register<string>("b", b.Hlc), registers.Title);
            Assert.Equal(new Register<string>("x", x.Hlc), registers.Position);
        }

        (await w.Disposition(w.A, b)).AssertDisposition(ChangeDisposition.Applied, "B's follow-up write at A");
        (await w.Disposition(w.B, x)).AssertDisposition(ChangeDisposition.Applied, "A's later write at B");
        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    [CaseTheory("C-002", "T-3", "T-4")]
    [InlineData(60_000, false)]
    [InlineData(60_001, true)]
    public async Task C002_a_change_exactly_the_bound_ahead_of_the_reference_time_is_applied_and_one_millisecond_more_is_deferred(
        int aheadMilliseconds, bool deferred)
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;

        await w.Skew(w.A, TimeSpan.FromMilliseconds(aheadMilliseconds));
        var a = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "a" })).Last();
        var reference = await ReferenceTimeMilliseconds(w, w.B);
        var clockBefore = (await w.Replication(w.B)).LastHlc;
        AssertSetup(a.Hlc.PhysicalMilliseconds - reference == aheadMilliseconds, $"A's write is {aheadMilliseconds} ms ahead of B's reference time");

        var got = (await w.Pull(w.B, w.A)).Got(a);

        if (deferred)
        {
            got.AssertBuffered(BufferReason.ClockSkew, "a write one millisecond past the bound").AssertMovedClock(false);
            Assert.True((await w.Replication(w.B)).LastHlc == clockBefore, "T-3: a change buffered for skew does not move the receiver's clock.");
            var report = await w.Report(w.B);
            Assert.Contains(report.AssertAlertActive(AlertKind.ClockSkewDeferred), alert => alert.Origin == siteA);
            report.AssertNoActiveAlert(AlertKind.HlcAheadOfWallClock);
        }
        else
        {
            got.AssertDisposition(ChangeDisposition.Applied, "a write exactly the bound ahead (T-4 defers only more than the bound)").AssertMovedClock(true);
            Assert.True((await w.Replication(w.B)).LastHlc >= a.Hlc, "T-3: the receiver's clock advances to a change that passed the skew check.");
            Assert.Equal(new Register<string>("a", a.Hlc), (await w.Registers(w.B)).Pages[page.Id].Title);
            (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.ClockSkewDeferred);
        }
    }

    [CaseTheory("C-002", "T-3", "T-4")]
    [InlineData(60_000, false)]
    [InlineData(60_001, true)]
    public async Task C002_the_reference_time_is_the_receivers_wall_clock_when_that_is_later_than_its_last_hlc(int aheadMilliseconds, bool deferred)
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();

        // B stamps and receives nothing for ten minutes, so its wall clock is the later term.
        await w.Elapse(TimeSpan.FromMinutes(10));
        await w.Skew(w.A, TimeSpan.FromMilliseconds(aheadMilliseconds));
        var a = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "a" })).Last();
        var atB = await w.Replication(w.B);
        var wallB = Ms(atB.Clocks.WallClock);
        AssertSetup(atB.LastHlc is { } last && last.PhysicalMilliseconds < wallB, "B's wall clock is later than the physical component of its last HLC");
        AssertSetup(a.Hlc.PhysicalMilliseconds - wallB == aheadMilliseconds, $"A's write is {aheadMilliseconds} ms ahead of B's wall clock");
        AssertSetup(a.Hlc.PhysicalMilliseconds - atB.LastHlc!.Value.PhysicalMilliseconds > Bound.TotalMilliseconds, "A's write is beyond the bound of B's last HLC alone");

        var got = (await w.Pull(w.B, w.A)).Got(a);

        if (deferred)
        {
            got.AssertBuffered(BufferReason.ClockSkew, "a write one millisecond past the bound of B's wall clock").AssertMovedClock(false);
        }
        else
        {
            got.AssertDisposition(ChangeDisposition.Applied, "a write within the bound of B's wall clock, though far past its last HLC").AssertMovedClock(true);
            Assert.Equal(new Register<string>("a", a.Hlc), (await w.Registers(w.B)).Pages[page.Id].Title);
        }
    }

    [CaseTheory("C-002", "T-3", "T-4")]
    [InlineData(60_000, false)]
    [InlineData(60_001, true)]
    public async Task C002_the_reference_time_is_the_physical_component_of_the_receivers_last_hlc_when_that_is_ahead_of_its_wall_clock(
        int aheadMilliseconds, bool deferred)
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();

        // B accepts a change exactly the bound ahead, which carries its clock ahead of its wall clock.
        await w.Skew(w.A, Bound);
        var first = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "first" })).Last();
        (await w.Pull(w.B, w.A)).Got(first).AssertDisposition(ChangeDisposition.Applied, "setup: a write exactly the bound ahead at B");

        // A's clock alone runs on (no jump, so T-5 has nothing to refuse).
        await w.Elapse(w.A, TimeSpan.FromMilliseconds(aheadMilliseconds));
        var a = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "second" })).Last();
        var atB = await w.Replication(w.B);
        var wallB = Ms(atB.Clocks.WallClock);
        AssertSetup(atB.LastHlc is { } last && last.PhysicalMilliseconds > wallB, "the physical component of B's last HLC is later than its wall clock");
        AssertSetup(a.Hlc.PhysicalMilliseconds - atB.LastHlc!.Value.PhysicalMilliseconds == aheadMilliseconds, $"A's write is {aheadMilliseconds} ms ahead of B's last HLC");
        AssertSetup(a.Hlc.PhysicalMilliseconds - wallB > Bound.TotalMilliseconds, "A's write is beyond the bound of B's wall clock alone");

        var got = (await w.Pull(w.B, w.A)).Got(a);

        if (deferred)
        {
            got.AssertBuffered(BufferReason.ClockSkew, "a write one millisecond past the bound of B's last HLC").AssertMovedClock(false);
            Assert.Equal(new Register<string>("first", first.Hlc), (await w.Registers(w.B)).Pages[page.Id].Title);
        }
        else
        {
            got.AssertDisposition(ChangeDisposition.Applied, "a write within the bound of B's last HLC, though past the bound of its wall clock").AssertMovedClock(true);
            Assert.Equal(new Register<string>("second", a.Hlc), (await w.Registers(w.B)).Pages[page.Id].Title);
        }
    }

    [CaseFact("C-002", "T-3", "T-4")]
    public async Task C002_a_deferred_change_is_retried_every_cycle_and_applies_once_the_receivers_clock_brings_it_exactly_to_the_bound()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var streamA = await w.CurrentStream(w.A);

        await w.Skew(w.A, TimeSpan.FromSeconds(90));
        var a = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "a" })).Last();
        (await w.Pull(w.B, w.A)).Got(a).AssertBuffered(BufferReason.ClockSkew, "setup: A's write at B");

        // Cycles with no time passing: still deferred, held once, the watermark still before it.
        await w.Settle();
        await w.Settle();
        var stillDeferring = await w.Replication(w.B);
        Assert.Single(stillDeferring.Buffer, e => e.Change.Id == a.Id && e.Reason == BufferReason.ClockSkew);
        Assert.True(AssertAppliedOf(stillDeferring, streamA) < a.Coordinates.Sequence, "T-4: the applied watermark does not pass a deferred change.");
        Assert.Contains((await w.Report(w.B)).AssertAlertActive(AlertKind.ClockSkewDeferred), alert => alert.Origin == siteA);

        // One millisecond short of the bound: still deferred at the next cycle.
        await w.Elapse(TimeSpan.FromMilliseconds(29_999));
        AssertSetup(a.Hlc.PhysicalMilliseconds - await ReferenceTimeMilliseconds(w, w.B) == 60_001, "A's write is 60.001 s ahead of B's reference time");
        var shortReports = await w.Settle();
        Assert.Null(shortReports.Select(r => r.FromBufferOf(a)).LastOrDefault(d => d is not null));
        (await w.Replication(w.B)).AssertBufferHolds(a, BufferReason.ClockSkew);

        // Exactly the bound: applied at the next cycle, without an override.
        await w.Elapse(TimeSpan.FromMilliseconds(1));
        AssertSetup(a.Hlc.PhysicalMilliseconds - await ReferenceTimeMilliseconds(w, w.B) == 60_000, "A's write is exactly 60 s ahead of B's reference time");
        var reports = await w.Settle();

        reports.Got(a).AssertDisposition(ChangeDisposition.Applied, "A's write at B, once exactly the bound ahead").AssertMovedClock(true);
        var applied = await w.Replication(w.B);
        applied.AssertBufferEmpty();
        Assert.True(AssertAppliedOf(applied, streamA) >= a.Coordinates.Sequence, "D-5, T-4: once applied, the watermark passes the change.");
        Assert.True(applied.LastHlc >= a.Hlc, "T-3: the change, having passed the skew check, moves the clock.");
        Assert.Equal(new Register<string>("a", a.Hlc), (await w.Registers(w.B)).Pages[page.Id].Title);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.ClockSkewDeferred);
        Assert.DoesNotContain((await w.Registers(w.B)).AuditEvents.Values, e => e.Action == AuditActions.SkewAccepted);
    }

    [CaseFact("C-002", "T-3", "T-4")]
    public async Task C002_later_changes_of_a_deferred_stream_are_deferred_each_on_its_own_and_apply_in_sequence_order_when_time_catches_up()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var streamA = await w.CurrentStream(w.A);
        var clockBefore = (await w.Replication(w.B)).LastHlc;

        await w.Skew(w.A, TimeSpan.FromSeconds(90));
        var a1 = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "1" })).Last();
        var a2 = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Position = "z" })).Last();
        var a3 = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "3" })).Last();
        var pull = await w.Pull(w.B, w.A);

        foreach (var change in new[] { a1, a2, a3 })
        {
            pull.Got(change).AssertBuffered(BufferReason.ClockSkew, $"A's change {change.Coordinates.Sequence} at B").AssertMovedClock(false);
        }

        var deferring = await w.Replication(w.B);
        Assert.True(deferring.LastHlc == clockBefore, "T-3: changes buffered for skew do not move the receiver's clock.");
        Assert.True(AssertAppliedOf(deferring, streamA) < a1.Coordinates.Sequence, "T-4: the applied watermark stops before the first deferred change.");

        await w.Elapse(TimeSpan.FromSeconds(31));
        var retry = await w.Pull(w.B, w.A);

        var order = new[] { a1, a2, a3 }
            .Select(change => retry.FromBuffer.ToList().FindIndex(d => d.Change.Id == change.Id))
            .ToList();
        Assert.All(order, index => Assert.True(index >= 0, "T-4: every deferred change of the stream is retried and leaves the buffer."));
        Assert.True(order[0] < order[1] && order[1] < order[2], "D-7: the changes of one stream are applied in sequence order.");
        foreach (var change in new[] { a1, a2, a3 })
        {
            retry.FromBufferOf(change).AssertDisposition(ChangeDisposition.Applied).AssertMovedClock(true);
        }

        var registers = (await w.Registers(w.B)).Pages[page.Id];
        Assert.Equal(new Register<string>("3", a3.Hlc), registers.Title);
        Assert.Equal(new Register<string>("z", a2.Hlc), registers.Position);
        var applied = await w.Replication(w.B);
        Assert.True(AssertAppliedOf(applied, streamA) >= a3.Coordinates.Sequence, "D-5, T-4: the watermark passes every applied change.");
        Assert.True(applied.LastHlc >= a3.Hlc, "T-3: the clock advances to the last change applied.");
        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    // Needs the purge (P0-13), so it is attached to the X-2 case of a late edit after a purge.
    [CaseFact("C-041", "X-2")]
    public async Task C041_a_no_op_of_a_purged_entity_is_never_buffered_for_skew_and_does_not_move_the_clock_while_a_deferred_change_still_holds_the_watermark()
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, p, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var q = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Q", "Text"))).Value.Page;
        await w.Settle();
        var streamA = await w.CurrentStream(w.A);
        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(q), "removed at B"));
        var clockBefore = (await w.Replication(w.B)).LastHlc;

        await w.Skew(w.A, TimeSpan.FromSeconds(90));
        var deferred = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, p) { Title = "ahead" })).Last();
        var noOp = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, q) { Title = "ahead, of a purged page" })).Last();
        await w.Heal(w.A, w.B);
        var pull = await w.Pull(w.B, w.A);

        pull.Got(deferred).AssertBuffered(BufferReason.ClockSkew, "A's write to p at B").AssertMovedClock(false);
        var got = pull.Got(noOp).AssertDisposition(ChangeDisposition.NoOpPurged, "A's write to the purged q at B").AssertMovedClock(false);
        Assert.Null(got.Buffered);
        var atB = await w.Replication(w.B);
        Assert.Null(atB.BufferEntryOf(noOp));
        Assert.True(atB.LastHlc == clockBefore, "T-3: neither a change buffered for skew nor a no-op of X-2 moves the receiver's clock.");
        Assert.True(AssertAppliedOf(atB, streamA) < deferred.Coordinates.Sequence, "T-4: the watermark stays before the deferred change, though a later change was recorded.");

        await w.Elapse(TimeSpan.FromSeconds(31));
        (await w.Pull(w.B, w.A)).FromBufferOf(deferred).AssertDisposition(ChangeDisposition.Applied, "A's write to p at B").AssertMovedClock(true);
        Assert.True(AssertAppliedOf(await w.Replication(w.B), streamA) >= noOp.Coordinates.Sequence, "D-5: with nothing buffered the watermark passes the no-op too.");
        await w.AssertFreshOk(w.A, w.B);
    }

    // Needs the purge and its stubs (P0-13), so it is attached to the X-2 case of a stub met before its purge.
    [CaseFact("C-084", "X-2", "X-1")]
    public async Task C084_a_stub_stamped_ahead_is_a_no_op_never_buffered_for_skew_while_the_purge_behind_it_is_deferred_until_time_catches_up()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var clockBefore = (await w.Replication(w.B)).LastHlc;

        await w.Skew(w.A, TimeSpan.FromHours(1));
        var edit = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "ahead, then expunged" })).Last();
        var expunge = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed at A"));
        var purge = expunge.Changes[0];
        var pull = await w.Pull(w.B, w.A);

        pull.Got(edit).AssertDisposition(ChangeDisposition.NoOpStub, "A's stubbed edit at B").AssertMovedClock(false);
        Assert.Equal(StoredForm.Stub, (await w.StoredChange(w.B, edit))!.Form);
        pull.Got(purge).AssertBuffered(BufferReason.ClockSkew, "A's purge at B: a purge is never a no-op, so it meets the skew check").AssertMovedClock(false);
        var deferring = await w.Replication(w.B);
        Assert.True(deferring.LastHlc == clockBefore, "T-3: a stub and a change buffered for skew do not move the receiver's clock.");
        Assert.True((await w.Registers(w.B)).Pages.ContainsKey(page.Id), "T-4: the deferred purge is not applied.");
        var report = await w.Report(w.B);
        Assert.Contains(report.AssertAlertActive(AlertKind.ClockSkewDeferred), alert => alert.Origin == siteA);
        report.AssertNoActiveAlert(AlertKind.HlcAheadOfWallClock);

        await w.Elapse(TimeSpan.FromHours(1));
        var retry = await w.Pull(w.B, w.A);

        retry.FromBufferOf(purge).AssertDisposition(ChangeDisposition.Applied, "A's purge at B, once time caught up").AssertMovedClock(true);
        var registers = await w.Registers(w.B);
        Assert.True(registers.PurgeSet.ContainsKey(page.Id), "X-1: the purge, once applied, puts the page in the purge set.");
        Assert.False(registers.Pages.ContainsKey(page.Id), "X-5: the purge removed the page's rows.");
        (await w.Replication(w.B)).AssertBufferEmpty();
        await w.AssertFreshOk(w.A, w.B);
    }

    [CaseFact("C-002", "T-3", "T-4")]
    public async Task C002_the_receivers_own_writes_while_it_defers_are_stamped_from_its_own_clock_reach_the_origin_and_lose_to_the_deferred_change_once_it_applies()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();

        await w.Skew(w.A, TimeSpan.FromSeconds(90));
        var a = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "a" })).Last();
        (await w.Pull(w.B, w.A)).Got(a).AssertBuffered(BufferReason.ClockSkew, "setup: A's write at B");

        var b = (await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Title = "b" })).Last();
        Assert.True(b.Hlc < a.Hlc, "T-3: a change buffered for skew does not carry the receiver's clock, so the receiver's write is stamped from its own clock.");
        Assert.Equal(new Register<string>("b", b.Hlc), (await w.Registers(w.B)).Pages[page.Id].Title);

        // The other stream: B's changes reach A, which defers nothing (they are behind its clock).
        var atA = await w.Pull(w.A, w.B);
        atA.Got(b).AssertDisposition(ChangeDisposition.Superseded, "B's older title at A").AssertMovedClock(true);
        (await w.Replication(w.A)).AssertBufferEmpty();
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.ClockSkewDeferred);

        await w.Elapse(TimeSpan.FromSeconds(31));
        (await w.Pull(w.B, w.A)).FromBufferOf(a).AssertDisposition(ChangeDisposition.Applied, "A's write at B, landing after B's own").AssertMovedClock(true);

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(new Register<string>("a", a.Hlc), (await w.Registers(site)).Pages[page.Id].Title);
        }

        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    [CaseTheory("C-002", "T-3", "T-4")]
    [InlineData(50, false)]
    [InlineData(90, true)]
    public async Task C002_the_skew_check_comes_before_the_check_for_an_unknown_operation_and_a_change_that_passes_it_moves_the_clock_though_it_is_buffered(
        int aheadSeconds, bool deferred)
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Page, OperationKind.Update));

        await w.Skew(w.A, TimeSpan.FromSeconds(aheadSeconds));
        var a = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "a" })).Last();
        var clockBefore = (await w.Replication(w.B)).LastHlc;
        var got = (await w.Pull(w.B, w.A)).Got(a);

        if (deferred)
        {
            got.AssertBuffered(BufferReason.ClockSkew, "an unknown operation stamped beyond the bound").AssertMovedClock(false);
            Assert.True((await w.Replication(w.B)).LastHlc == clockBefore, "T-3: a change buffered for skew does not move the clock.");
        }
        else
        {
            got.AssertBuffered(BufferReason.UnknownOperation, "an unknown operation stamped within the bound").AssertMovedClock(true);
            Assert.True((await w.Replication(w.B)).LastHlc >= a.Hlc, "T-3: a change that passed the skew check moves the clock whatever becomes of it.");
        }
    }

    [CaseTheory("C-002", "T-3", "T-4")]
    [InlineData(50, false)]
    [InlineData(90, true)]
    public async Task C002_the_skew_check_comes_before_the_dependency_check_and_a_change_that_passes_it_moves_the_clock_though_it_waits_for_a_dependency(
        int aheadSeconds, bool deferred)
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var neverArrives = new EntityRef(EntityKind.Page, new EntityId(Guid.Parse("00000000-0000-7000-8000-0000000000d1")));

        await w.Skew(w.A, TimeSpan.FromSeconds(aheadSeconds));
        var a = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "a" })).Last();
        var clockBefore = (await w.Replication(w.B)).LastHlc;

        // A's write, forged with a dependency that will never arrive, given to B; A's own write is never
        // pulled. The forgery is "the same change under a new identifier", so it carries the original's
        // HLC, which the setup assertion below states.
        var report = await w.DeliverForged(w.B, a, new Forgery.ExtraDependency(neverArrives));
        var forged = Assert.Single(report.Delivered);
        AssertSetup(forged.Change.Hlc == a.Hlc, "the forged change to keep the HLC of the change it was built from");

        if (deferred)
        {
            forged.AssertBuffered(BufferReason.ClockSkew, "a change beyond the bound that also waits for a dependency").AssertMovedClock(false);
            Assert.True((await w.Replication(w.B)).LastHlc == clockBefore, "T-3: a change buffered for skew does not move the clock.");
        }
        else
        {
            forged.AssertBuffered(BufferReason.MissingDependencies, "a change within the bound that waits for a dependency").AssertMovedClock(true);
            Assert.True((await w.Replication(w.B)).LastHlc >= forged.Change.Hlc, "T-3: a change that passed the skew check moves the clock though it is buffered for a dependency.");
        }
    }

    [CaseTheory("C-002", "T-3", "T-4")]
    [InlineData(60_000, false)]
    [InlineData(60_001, true)]
    public async Task C002_the_reference_time_is_carried_by_the_receivers_own_last_write_when_its_wall_clock_has_gone_back(int aheadMilliseconds, bool deferred)
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();

        var siteA = (await w.Replication(w.A)).Site;
        var lastReceived = (await w.Log(w.B)).Changes
            .Where(c => c.Envelope.Coordinates.Origin == siteA)
            .Max(c => c.Envelope.Hlc.PhysicalMilliseconds);

        // B's clock alone runs 30 s on, so its own write is stamped 30 s after the last HLC it received;
        // then B's wall clock goes back two minutes (T-5 needs no guard). Only B's own last HLC is
        // within reach of A's write: the last HLC B received is 30 s further back.
        await w.Elapse(w.B, TimeSpan.FromSeconds(30));
        var own = (await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Position = "b" })).Last();
        await w.Clock(w.B, new ClockStep.JumpWallClock(-TimeSpan.FromMinutes(2)));
        await w.Skew(w.A, TimeSpan.FromSeconds(30) + TimeSpan.FromMilliseconds(aheadMilliseconds));
        var a = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "a" })).Last();
        var atB = await w.Replication(w.B);
        AssertSetup(atB.LastHlc == own.Hlc, "B's last HLC to be the one its own write stamped");
        AssertSetup(own.Hlc.PhysicalMilliseconds - lastReceived == 30_000, "B's own write is stamped 30 s after the last HLC B received");
        AssertSetup(a.Hlc.PhysicalMilliseconds - own.Hlc.PhysicalMilliseconds == aheadMilliseconds, $"A's write is {aheadMilliseconds} ms ahead of B's own last write");
        AssertSetup(a.Hlc.PhysicalMilliseconds - lastReceived > Bound.TotalMilliseconds, "A's write is beyond the bound of the last HLC B received");
        AssertSetup(a.Hlc.PhysicalMilliseconds - Ms(atB.Clocks.WallClock) > Bound.TotalMilliseconds, "A's write is beyond the bound of B's wall clock alone");

        var got = (await w.PullThrough(w.B, w.A, a)).Got(a);

        if (deferred)
        {
            got.AssertBuffered(BufferReason.ClockSkew, "a write one millisecond past the bound of B's own last write").AssertMovedClock(false);
        }
        else
        {
            got.AssertDisposition(ChangeDisposition.Applied, "a write within the bound of B's own last write").AssertMovedClock(true);
        }
    }

    // Needs D-4 (P0-15), so it is attached to the D-4 case of a set for a space the site does not serve.
    [CaseTheory("C-076", "D-4")]
    [InlineData(50, false)]
    [InlineData(90, true)]
    public async Task C076_an_embedding_set_for_a_space_the_receiver_does_not_serve_is_judged_for_skew_before_it_is_discarded(int aheadSeconds, bool deferred)
    {
        await using var w = await SpecWorld.TwoSites();
        var space = (await w.ActAssertCommitted(new CreateEmbeddingSpace(
            w.A, w.Admin, new EmbeddingSpaceSpec(ModelBackend.Builtin, "model-file-hash", "settings", 4)))).Value;
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(
            w.A, w.Admin, new ModelProfileSpec("Embedding", ModelRole.Embedding, ModelBackend.Builtin, "model-file-hash") { EmbeddingSpace = space }))).Value;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(
            w.A, w.Admin, new ChunkingSettings("words", 200, 400, 20)))).Value;
        await w.ActAssertCommitted(new SetGlobalSetting(w.A, w.Admin, SettingKeys.ActiveChunkingConfigurationId, configuration.Id.ToString()));
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var generation = (await w.ActAssertCommitted(new PublishGeneration(
            w.A, w.Jobs, revision, page, 1, 1, configuration, new ValueList<string>(["first", "second"])))).Value.Generation;
        await w.Settle();

        await w.Skew(w.A, TimeSpan.FromSeconds(aheadSeconds));
        var set = (await w.ActAssertCommitted(new PublishEmbeddings(w.A, w.Jobs, revision, page, generation, space))).Last();
        var clockBefore = (await w.Replication(w.B)).LastHlc;
        var got = (await w.Pull(w.B, w.A)).Got(set);

        if (deferred)
        {
            got.AssertBuffered(BufferReason.ClockSkew, "an embedding set stamped beyond the bound").AssertMovedClock(false);
            Assert.True((await w.Replication(w.B)).LastHlc == clockBefore, "T-3: a change buffered for skew does not move the clock.");
        }
        else
        {
            got.AssertDisposition(ChangeDisposition.Discarded(3), "an embedding set for a space B does not serve").AssertMovedClock(true);
            Assert.True((await w.Replication(w.B)).LastHlc >= set.Hlc, "T-3: a discarded set passed the skew check, so it moves the clock.");
        }
    }

    private static long Ms(DateTimeOffset time) => time.ToUnixTimeMilliseconds();

    // T-4's reference time as the receiver reads it now: the later of its wall clock and the
    // physical component of its own last HLC. Used only to state a test's setup precisely.
    private static async Task<long> ReferenceTimeMilliseconds(SpecWorld w, SiteRef receiver)
    {
        var replication = await w.Replication(receiver);
        var wall = Ms(replication.Clocks.WallClock);
        return replication.LastHlc is { } last ? Math.Max(wall, last.PhysicalMilliseconds) : wall;
    }

    private static Sequence AssertAppliedOf(ReplicationState replication, OriginStream stream)
    {
        var cursor = replication.CursorOf(stream);
        Assert.NotNull(cursor);
        return cursor.Applied;
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}; the world did not move as the test arranged (T-3 stamps a write with the later of the wall clock and the last HLC).");
}
