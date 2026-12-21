using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P1A_0;

// Rules I-7, D-10 and I-10 as decision 106 completes them. A mark is reached when the stream's applied
// watermark reaches it. A seed opens short of a mark in one case: it has received every stream to its
// mark, and every change at or below a mark that it holds in the buffer waits for a missing dependency,
// for no entity that a buffered purge names, and is one that the exporter's current incarnation says it
// holds in the buffer for a missing dependency as well. It opens at once and not degraded, its marks and
// watermarks as they were and the changes in the buffer, and it reports those changes as lost history
// from then; the exporter reports them at the bound. A restore that is not a seed never opens so: it is
// reported and seeded, and that seed opens. Whatever reports how far a side has received a stream names
// the changes of it that the side holds in the buffer for a missing dependency.
// Cases: C-145 to C-148.
//
// The bound of D-10 is 24 hours. Reports are read 23 hours and 25 hours after the change was stored,
// never at the bound itself.
public sealed class SeedOverWaitingChangeTests
{
    private static readonly TimeSpan BeforeTheBound = TimeSpan.FromHours(23);
    private static readonly TimeSpan PastTheBound = TimeSpan.FromHours(25);

    // ---- C-145 -----------------------------------------------------------------------------------

    // The history (see PeerWaitsForWhatNoInstanceServes): A#2 holds B's update of a page in its buffer,
    // the page having been lost with A's first instance and with B's. B is seeded from A#2 and stopped
    // before its replay, the mark of B's first stream at what A#2 has received. The replay brings the
    // update, which waits at B#2 as it does at A#2. B#2 opens at once, not degraded, and may write; its
    // mark is as it was and its applied watermark is below the update. It reports the update as lost
    // history from that moment, also after a restart. A#2 reports it 25 hours after it stored it and not
    // after 23. Both keep it in the buffer.
    [CaseFact("C-145", "I-7", "D-10", "I-10", Phase = "1A")]
    public async Task C145_a_seed_opens_over_a_change_its_exporter_holds_waiting_too_and_reports_it_at_once_while_the_exporter_reports_it_at_the_bound()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await PeerWaitsForWhatNoInstanceServes(w);

        var b2 = await SeedAndReplay(w, h);
        (await w.Replication(b2)).AssertBufferHolds(h.Waiting, BufferReason.MissingDependencies);
        var opened = await w.Act(new CompleteRestore(b2));

        Assert.Equal(RestoreStep.Open, opened.Step);
        Assert.Null(opened.Refusal);
        await AssertOpenOverTheChange(w, h, b2);
        AssertLostHistory(await w.Report(b2), h);
        (await w.Report(h.Peer)).AssertNoActiveAlert(AlertKind.LostHistory);
        await w.ActAssertCommitted(new CreateProject(b2, w.Admin, "seeded", "Written by the seeded site"));

        await w.StopInstance(b2);
        await w.StartInstance(b2);
        AssertLostHistory(await w.Report(b2), h);

        await w.Elapse(BeforeTheBound);
        (await w.Report(h.Peer)).AssertNoActiveAlert(AlertKind.LostHistory);
        await w.Elapse(PastTheBound - BeforeTheBound);
        AssertLostHistory(await w.Report(h.Peer), h);
        AssertLostHistory(await w.Report(b2), h);
        await AssertOpenOverTheChange(w, h, b2);
        (await w.Replication(h.Peer)).AssertBufferHolds(h.Waiting, BufferReason.MissingDependencies);
    }

    // The same without a stop: the seed's own replay ends open, and a second seed from the same exporter
    // opens in the same way. The two sites then exchange as any two do, and what B#3 writes reaches A#2.
    [CaseFact("C-145", "I-7", "D-10", Phase = "1A")]
    public async Task C145_every_seed_from_that_exporter_opens_in_one_step_and_the_sites_go_on_exchanging()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await PeerWaitsForWhatNoInstanceServes(w);

        var first = await w.SeedFrom(h.Peer, w.B);
        Assert.Equal(RestoreStep.Open, first.Step);
        var second = await w.SeedFrom(h.Peer, first.Instance);

        Assert.Equal(RestoreStep.Open, second.Step);
        await AssertOpenOverTheChange(w, h, second.Instance);
        AssertLostHistory(await w.Report(second.Instance), h);
        var written = (await w.ActAssertCommitted(new CreateProject(second.Instance, w.Admin, "seeded", "Written by the seeded site"))).Last();
        (await w.Pull(h.Peer, second.Instance)).Got(written).AssertDisposition(ChangeDisposition.Applied, "what the seeded site wrote, at the exporter");
        (await w.Pull(second.Instance, h.Peer)).AssertExchange(ExchangeResult.Completed);
        await AssertOpenOverTheChange(w, h, second.Instance);
    }

    // ---- C-146 -----------------------------------------------------------------------------------

    // After C-145 B's first instance, which holds the page, runs again. A#2 pulls from it, once B#2 has
    // reported to A#2 (I-10), and applies the page and then the update; B#2 pulls from A#2 and does the
    // same. Nothing waits at either, neither reports lost history, and the two agree.
    [CaseFact("C-146", "D-10", "D-5", "I-7", Phase = "1A")]
    public async Task C146_once_an_instance_that_holds_the_dependency_is_reached_each_site_applies_it_and_then_the_change_that_waited()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await PeerWaitsForWhatNoInstanceServes(w);
        var b2 = await SeedAndReplay(w, h);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(b2))).Step);
        (await w.Pull(h.Peer, b2)).AssertExchange(ExchangeResult.Completed);

        await w.StartInstance(w.B);
        await AssertAppliesTheDependencyAndThenTheChange(w, h, h.Peer, w.B);
        await AssertAppliesTheDependencyAndThenTheChange(w, h, b2, h.Peer);

        await w.StopInstance(w.B);
        (await w.Pull(h.Peer, b2)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(b2, h.Peer)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal((await w.Registers(h.Peer)).Pages[h.Missing.Id], (await w.Registers(b2)).Pages[h.Missing.Id]);
        await w.AssertFreshOk(h.Peer, b2);
    }

    // ---- C-147 -----------------------------------------------------------------------------------

    // B writes two updates of the page, the second with its clock two hours ahead. A#2 holds the first
    // waiting for the page and the second for clock skew, and so does not name the second. At B#2, whose
    // clock is ahead as B's was, both wait for the page. One change the exporter does not name is enough:
    // B#2 stays in replay, and reports nothing before the bound.
    [CaseFact("C-147", "I-7", "D-10", Phase = "1A")]
    public async Task C147_a_seed_kept_short_by_a_change_its_exporter_does_not_name_beside_one_it_does_stays_in_replay()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await PeerWaitsForWhatNoInstanceServes(w, new Shape { SecondUpdateAhead = TimeSpan.FromHours(2) });
        AssertSetup((await w.Replication(h.Peer)).Buffer.Single(b => b.Change.Id == h.Last.Id).Reason == BufferReason.ClockSkew, "A#2 to hold the second update for skew");

        var b2 = await SeedAndReplay(w, h);

        var atB = await w.Replication(b2);
        atB.AssertBufferHolds(h.Waiting, BufferReason.MissingDependencies);
        atB.AssertBufferHolds(h.Last, BufferReason.MissingDependencies);
        await AssertStaysInReplay(w, b2);
        (await w.Report(b2)).AssertNoActiveAlert(AlertKind.LostHistory);
    }

    // The exporter names the change, and at the seed it waits for something else. Skew: the seed was
    // exported before B wrote the update, and B#2's clock is two hours behind, so that B#2 defers it.
    // Unknown: B's build does not know an update of a page.
    [CaseTheory("C-147", "I-7", "D-10", Phase = "1A")]
    [InlineData(BufferReason.ClockSkew)]
    [InlineData(BufferReason.UnknownOperation)]
    public async Task C147_a_seed_at_which_the_change_waits_for_clock_skew_or_as_unknown_stays_in_replay(BufferReason reason)
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await PeerWaitsForWhatNoInstanceServes(w, new Shape { ProjectAfter = false, SeedBeforeTheUpdate = true });
        TimeSpan? offset = null;
        if (reason == BufferReason.ClockSkew)
        {
            offset = -TimeSpan.FromHours(2);
        }
        else
        {
            await w.StartInstance(w.B);
            await w.SetBuild(w.B, Builds.Unknown(EntityKind.Page, OperationKind.Update));
        }

        var b2 = (await w.Act(new SeedSite(h.Seed!, w.B) { StopBeforeReplay = true, WallClockOffset = offset })).Instance;
        (await w.Pull(b2, h.Peer)).AssertExchange(ExchangeResult.Completed);

        (await w.Replication(h.Peer)).AssertBufferHolds(h.Waiting, BufferReason.MissingDependencies);
        var atB = await w.Replication(b2);
        atB.AssertBufferHolds(h.Waiting, reason);
        Assert.Equal(h.Last.Coordinates.Sequence, atB.CursorOf(h.StreamB)?.Received);
        await AssertStaysInReplay(w, b2);
        (await w.Report(b2)).AssertNoActiveAlert(AlertKind.LostHistory);
    }

    // B wrote a project after the update. B#2, completed before any of its replay, stays in replay; so it
    // does when it has received the update, which A#2 names, and not yet the project, which its mark asks
    // for. Once it has received the stream to its mark it opens.
    [CaseFact("C-147", "I-7", "D-10", Phase = "1A")]
    public async Task C147_a_seed_that_has_not_received_a_stream_to_its_mark_stays_in_replay_until_it_has()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await PeerWaitsForWhatNoInstanceServes(w);
        var seeded = await w.SeedFrom(h.Peer, w.B, stop: true);
        AssertSetup(seeded.Step == RestoreStep.Adopted, $"B#2 to stop before its replay: {seeded.Step}");
        var b2 = seeded.Instance;
        await AssertStaysInReplay(w, b2);

        await w.PullThrough(b2, h.Peer, h.Waiting);
        var atB = await w.Replication(b2);
        atB.AssertBufferHolds(h.Waiting, BufferReason.MissingDependencies);
        Assert.Equal(h.Waiting.Coordinates.Sequence, atB.CursorOf(h.StreamB)?.Received);
        Assert.Equal(h.Last.Coordinates.Sequence, atB.HighWaterMark[h.StreamB]);
        await AssertStaysInReplay(w, b2);

        (await w.Pull(b2, h.Peer)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(b2))).Step);
    }

    // ---- C-148 -----------------------------------------------------------------------------------

    // B is restored, rejoining, from a backup taken before it received the page. Its replay brings its own
    // first instance's update, which waits for the page as it does at A#2. B#2 does not open, however often
    // it is completed, and reports the update once the bound has passed, not before. B is then seeded from
    // A#2, and that seed opens, and reports the update at once.
    [CaseFact("C-148", "I-7", "D-10", "I-6", Phase = "1A")]
    public async Task C148_a_restore_kept_short_by_a_change_its_peer_holds_waiting_too_does_not_open_and_is_reported_and_the_seed_that_follows_opens()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await PeerWaitsForWhatNoInstanceServes(w);

        var restored = await w.Restore(new RestoreBackup(h.BackupB) { Rejoin = true });

        Assert.Equal(RestoreStep.Replaying, restored.Step);
        var b2 = restored.Instance;
        var atB = await w.Replication(b2);
        atB.AssertBufferHolds(h.Waiting, BufferReason.MissingDependencies);
        Assert.Equal(h.Last.Coordinates.Sequence, atB.CursorOf(h.StreamB)?.Received);
        await AssertStaysInReplay(w, b2);

        await w.Elapse(BeforeTheBound);
        (await w.Report(b2)).AssertNoActiveAlert(AlertKind.LostHistory);
        await w.Elapse(PastTheBound - BeforeTheBound);
        AssertLostHistory(await w.Report(b2), h);
        (await w.Pull(b2, h.Peer)).AssertExchange(ExchangeResult.Completed);
        await AssertStaysInReplay(w, b2);

        var seeded = await w.SeedFrom(h.Peer, b2);

        Assert.Equal(RestoreStep.Open, seeded.Step);
        await AssertOpenOverTheChange(w, h, seeded.Instance);
        AssertLostHistory(await w.Report(seeded.Instance), h);
    }

    // ---- Setups and assertions -------------------------------------------------------------------

    /// <summary>What varies in <see cref="PeerWaitsForWhatNoInstanceServes"/>.</summary>
    internal sealed record Shape
    {
        /// <summary>B writes a project after the update; it applies at A#2, above the update that waits.</summary>
        public bool ProjectAfter { get; init; } = true;

        /// <summary>B then writes a second update of the page in place of the project, its clock this far ahead.</summary>
        public TimeSpan? SecondUpdateAhead { get; init; }

        /// <summary>A seed is exported at A#2 ten minutes before B writes the update.</summary>
        public bool SeedBeforeTheUpdate { get; init; }
    }

    /// <summary>What <see cref="PeerWaitsForWhatNoInstanceServes"/> leaves: the page that is missing, B's update of it that waits, and the last change B's first instance wrote.</summary>
    internal sealed record WaitingHistory(
        SiteRef Peer, SiteId SiteB, OriginStream StreamB, EntityRef Missing, ChangeRef Waiting, ChangeRef Last, BackupRef BackupA, BackupRef BackupB, SeedRef? Seed);

    /// <summary>
    /// The peer of site B holds in its buffer a change of B's first stream that waits for a page no running instance holds. A is backed up, and so is B; A then writes a
    /// page, which B receives. A#2 is restored, rejoining, from the backup while B is out of reach, opens degraded, and the page's stream is lost with A#1. B writes an
    /// update of the page, and A#2 pulls B's stream alone: the update waits for the page. B#1, the one instance that holds the page, is stopped.
    /// </summary>
    internal static async Task<WaitingHistory> PeerWaitsForWhatNoInstanceServes(SpecWorld w, Shape? shape = null)
    {
        shape ??= new Shape();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p", "P"))).Value;
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var streamB = await w.CurrentStream(w.B);
        var backupA = await w.TakeBackup(w.A);
        var backupB = await w.TakeBackup(w.B);
        var missing = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Missing", "Lost with A's first instance"))).Value.Page;
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);

        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backupA) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"A#2 to open degraded, B being out of reach: {restored.Step}");
        var a2 = restored.Instance;
        SeedRef? seed = null;
        if (shape.SeedBeforeTheUpdate)
        {
            seed = await w.ExportSeed(a2);
            await w.Elapse(TimeSpan.FromMinutes(10));
        }

        var waiting = Assert.Single((await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, missing) { Title = "Waits" })).Changes);
        var last = waiting;
        if (shape.SecondUpdateAhead is { } ahead)
        {
            await w.Skew(w.B, ahead);
            last = (await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, missing) { Title = "Waits too" })).Last();
        }
        else if (shape.ProjectAfter)
        {
            last = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "after", "Written after the update"))).Last();
        }

        await w.Heal(a2, w.B);
        await w.PullThrough(a2, w.B, last);
        await w.StopInstance(w.B);
        var atA = await w.Replication(a2);
        Assert.Contains(missing, atA.AssertBufferHolds(waiting, BufferReason.MissingDependencies).MissingDependencies);
        AssertSetup(atA.CursorOf(streamB)?.Received == last.Coordinates.Sequence, "A#2 to have received all that B#1 wrote");
        AssertSetup(atA.CursorOf(streamB)?.Applied.Value == waiting.Coordinates.Sequence.Value - 1, "A#2's applied watermark to be held below the update");
        AssertSetup(!(await w.Registers(a2)).Pages.ContainsKey(missing.Id), "A#2 not to hold the page");
        return new WaitingHistory(a2, siteB, streamB, missing, waiting, last, backupA, backupB, seed);
    }

    /// <summary>B is seeded from its peer, stopped before its replay, and pulls everything; its mark of its own first stream is what the peer has received.</summary>
    internal static async Task<SiteRef> SeedAndReplay(SpecWorld w, WaitingHistory h)
    {
        var seeded = await w.SeedFrom(h.Peer, w.B, stop: true);
        AssertSetup(seeded.Step == RestoreStep.Adopted, $"the seed to stop before its replay: {seeded.Step}");
        AssertSetup((await w.Replication(seeded.Instance)).HighWaterMark[h.StreamB] == h.Last.Coordinates.Sequence, "the mark of B's first stream to be what A#2 has received");
        (await w.Pull(seeded.Instance, h.Peer)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Replication(seeded.Instance)).CursorOf(h.StreamB)?.Received == h.Last.Coordinates.Sequence, "the seed to receive B's first stream to its mark");
        return seeded.Instance;
    }

    /// <summary>The instance is open, not degraded, short of its mark: mark and received at the last change, applied below the one that waits, which is in the buffer.</summary>
    internal static async Task AssertOpenOverTheChange(SpecWorld w, WaitingHistory h, SiteRef instance)
    {
        var state = await w.Replication(instance);
        Assert.Equal(SiteMode.Open, state.Mode);
        Assert.Null(state.ReadOnly);
        Assert.Equal(h.Last.Coordinates.Sequence, state.HighWaterMark[h.StreamB]);
        Assert.Equal(h.Last.Coordinates.Sequence, state.CursorOf(h.StreamB)?.Received);
        Assert.Equal(new Sequence(h.Waiting.Coordinates.Sequence.Value - 1), state.CursorOf(h.StreamB)?.Applied);
        Assert.Equal([h.Missing], state.AssertBufferHolds(h.Waiting, BufferReason.MissingDependencies).MissingDependencies);
    }

    /// <summary>The completion leaves the instance in maintenance, replaying.</summary>
    internal static async Task AssertStaysInReplay(SpecWorld w, SiteRef instance)
    {
        Assert.Equal(RestoreStep.Replaying, (await w.Act(new CompleteRestore(instance))).Step);
        Assert.Equal(SiteMode.Maintenance, (await w.Replication(instance)).Mode);
    }

    /// <summary>One report of lost history: it names site B, the change that waits and the page it waits for.</summary>
    internal static void AssertLostHistory(SiteReport report, WaitingHistory h)
    {
        var lost = Assert.Single(report.AssertAlertActive(AlertKind.LostHistory));
        Assert.Equal(h.SiteB, lost.Origin);
        Assert.Equal([h.Waiting.Id], lost.Changes.Select(c => c.Id));
        Assert.Equal([h.Missing], lost.Subjects);
    }

    private static async Task AssertAppliesTheDependencyAndThenTheChange(SpecWorld w, WaitingHistory h, SiteRef puller, SiteRef from)
    {
        (await w.Pull(puller, from)).FromBufferOf(h.Waiting).AssertDisposition(ChangeDisposition.Applied, $"the update that waited at {puller}, once the page is there");
        (await w.Replication(puller)).AssertBufferEmpty();
        Assert.Equal(new Register<string>("Waits", h.Waiting.Hlc), (await w.Registers(puller)).Pages[h.Missing.Id].Title);
        Assert.Equal(h.Last.Coordinates.Sequence, (await w.Replication(puller)).CursorOf(h.StreamB)?.Applied);
        (await w.Report(puller)).AssertNoActiveAlert(AlertKind.LostHistory);
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}.");
}
