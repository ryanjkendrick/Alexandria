using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// The restore state machine of P0-11 driven directly on site services, for what the simulation
// cannot reach: a restore interrupted between its load and its adoption, which starting the service
// resumes from the database alone; a restore that rejoins with its peer out of reach and no
// acknowledgement to open degraded, which waits and captures its high-water mark once completing it
// reaches the peer; and the refusals of replication enable.
public sealed partial class ExchangeTests
{
    [Fact]
    public async Task A_restore_interrupted_between_its_load_and_its_adoption_adopts_when_the_service_starts_again()
    {
        await using var pair = await Pair.Create();
        await pair.A.Site.Pull(SiteB, pair.LinkFromAToB, Cancel);
        (await pair.A.Site.CreateProject(pair.Administrator, "p", "P", Cancel)).AssertCommitted();
        await pair.B.Site.Pull(SiteA, pair.LinkFromBToA, Cancel);
        var backedUp = (await pair.A.Read(r => r.Counter(default)))!;
        await using var restored = await Instance.Create(SiteA, "A", seed: 7);
        pair.A.CopyDatabaseTo(restored);

        using var interruption = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            restored.Site.RestoreBackup(new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: false, StopBeforeReplay: true), new Interrupting(interruption), interruption.Token));

        // Loaded and not adopted: no incarnation, nothing written under the old one (I-9), and the
        // cursor of the incarnation the backup last wrote under at what it reached (I-7).
        var loaded = (await restored.Read(r => r.Counter(default)))!;
        Assert.Null(loaded.Incarnation);
        Assert.Equal(backedUp.LastHlc, loaded.LastHlc);
        Assert.Equal(RestorePhase.Loaded, (await restored.Read(r => r.State(default)))!.RestorePhase);
        Assert.Equal((await pair.A.Read(r => r.Changes(default))).Count, (await restored.Read(r => r.Changes(default))).Count);
        var oldStream = backedUp.Stream!.Value;
        var cursor = Assert.Single(await restored.Read(r => r.Cursors(default)), c => c.Stream == oldStream);
        Assert.Equal((backedUp.Head, backedUp.Head), (cursor.ReceivedSequence, cursor.AppliedWatermark));
        Assert.Null((await restored.Site.ObserveReplication(Cancel)).CurrentIncarnation);

        await restored.Site.Stop(Cancel);
        await restored.Site.Start(new Link(pair.B.Site, SiteA), Cancel);

        var adopted = (await restored.Read(r => r.Counter(default)))!;
        Assert.NotNull(adopted.Incarnation);
        Assert.NotEqual(oldStream.Incarnation, adopted.Incarnation);
        Assert.Equal(RestorePhase.Adopted, (await restored.Read(r => r.State(default)))!.RestorePhase);
        var own = Assert.Single(await restored.Read(r => r.All<SiteRow>(default)), s => s.Id == SiteA);
        Assert.Equal(adopted.Incarnation, own.CurrentIncarnation);
        Assert.Equal(backedUp.Head, own.RetiredIncarnations[oldStream.Incarnation]);
        Assert.All(
            (await restored.Read(r => r.Changes(default))).Where(c => c.OriginSite == SiteA && c.OriginIncarnation != oldStream.Incarnation),
            c => Assert.Equal(adopted.Incarnation, c.OriginIncarnation));
        Assert.Equal(RestorePhase.Open, (await restored.Site.CompleteRestore(new Link(pair.B.Site, SiteA), Cancel)).Phase);
    }

    [Fact]
    public async Task A_restore_that_rejoins_with_its_peer_out_of_reach_and_no_acknowledgement_waits_and_captures_its_mark_once_the_peer_answers()
    {
        await using var pair = await Pair.Create();
        await pair.A.Site.Pull(SiteB, pair.LinkFromAToB, Cancel);
        await using var restored = await Instance.Create(SiteA, "A", seed: 8);
        pair.A.CopyDatabaseTo(restored);
        var written = (await pair.B.Site.CreateProject(pair.Administrator, "b", "At B after the backup", Cancel)).Changes.Single();

        var backedUp = (await pair.A.Read(r => r.Counter(default)))!;
        var progress = await restored.Site.RestoreBackup(new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: false, StopBeforeReplay: false), new Unreachable(), Cancel);

        Assert.Equal(RestorePhase.Adopted, progress.Phase);
        Assert.True((await restored.Read(r => r.State(default)))!.MarkPending);

        // With the peer out of reach the fence of the backup's incarnation is what the site holds
        // of it, its cursor (I-3, I-7).
        var own = Assert.Single(await restored.Read(r => r.All<SiteRow>(default)), s => s.Id == SiteA);
        var heldCursor = Assert.Single(await restored.Read(r => r.Cursors(default)), c => c.Stream == backedUp.Stream);
        Assert.Equal(heldCursor.ReceivedSequence, own.RetiredIncarnations[backedUp.Incarnation!.Value]);
        Assert.Equal(backedUp.Head, heldCursor.ReceivedSequence);
        Assert.Equal((RestorePhase.Replaying, ServiceMode.Maintenance), Of(await restored.Site.CompleteRestore(Cancel)));
        Assert.Equal((RestorePhase.Replaying, ServiceMode.Maintenance), Of(await restored.Site.CompleteRestore(new Unreachable(), Cancel)));

        // The peer answers: the mark is B's head now, which the replay has still to reach.
        var link = new Link(pair.B.Site, SiteA);
        Assert.Equal((RestorePhase.Replaying, ServiceMode.Maintenance), Of(await restored.Site.CompleteRestore(link, Cancel)));
        var state = (await restored.Read(r => r.State(default)))!;
        Assert.False(state.MarkPending);
        Assert.Equal(written.Coordinates.Sequence, state.HighWaterMark[written.Coordinates.Stream]);

        Assert.Equal(ExchangeOutcome.Completed, (await restored.Site.Pull(SiteB, link, Cancel)).Outcome);
        Assert.Equal((RestorePhase.Open, ServiceMode.Open), Of(await restored.Site.CompleteRestore(link, Cancel)));

        static (RestorePhase, ServiceMode) Of(RestoreProgress p) => (p.Phase, p.Mode);
    }

    [Fact]
    public async Task Replication_enable_is_invalid_unless_the_site_was_opened_isolated_and_leaves_it_isolated_while_the_peer_cannot_be_asked()
    {
        await using var pair = await Pair.Create();
        await pair.A.Site.Pull(SiteB, pair.LinkFromAToB, Cancel);
        await using var restored = await Instance.Create(SiteA, "A", seed: 9);
        pair.A.CopyDatabaseTo(restored);
        var link = new Link(pair.B.Site, SiteA);

        var isolated = await restored.Site.RestoreBackup(new RestoreOptions(Rejoin: false, OpenDegradedIfUnreachable: false, StopBeforeReplay: false), link, Cancel);

        Assert.Equal((RestorePhase.Open, ServiceMode.OpenIsolated), (isolated.Phase, isolated.Mode));
        var incarnation = (await restored.Read(r => r.Counter(default)))!.Incarnation;

        // Opened isolated, it neither pulls nor answers.
        Assert.Equal(ExchangeOutcome.Unreachable, (await restored.Site.OpenPull(SiteB, link, Cancel)).Outcome);
        Assert.Equal(RefusalReason.NotServing, Assert.IsType<RefusedAnswer>(ReplicationMessage.FromBytes(
            await restored.Site.Respond(SiteB, new IncarnationsRequest(Start).ToBytes(), Cancel))).Reason);

        var invalid = await pair.A.Site.EnableReplication(pair.LinkFromAToB, Cancel);
        Assert.Equal(WriteRefusal.Invalid, invalid.Refusal);

        var unreachable = await restored.Site.EnableReplication(new Unreachable(), Cancel);
        Assert.Equal((RestorePhase.Open, ServiceMode.OpenIsolated, null), (unreachable.Phase, unreachable.Mode, unreachable.Refusal));
        Assert.Equal(ServiceMode.OpenIsolated, (await restored.Read(r => r.State(default)))!.Mode);

        // With the peer asked, and no incarnation of this site there adopted above it, the isolated
        // incarnation stays, and the site goes back to maintenance for its replay.
        var enabled = await restored.Site.EnableReplication(link, Cancel);
        Assert.Equal((RestorePhase.Adopted, incarnation), (enabled.Phase, enabled.Incarnation));
        Assert.Equal(ServiceMode.Maintenance, (await restored.Read(r => r.State(default)))!.Mode);
        await restored.Site.Pull(SiteB, link, Cancel);
        Assert.Equal((RestorePhase.Open, ServiceMode.Open), Of(await restored.Site.CompleteRestore(link, Cancel)));
        Assert.Equal(incarnation, (await restored.Read(r => r.Counter(default)))!.Incarnation);

        static (RestorePhase, ServiceMode) Of(RestoreProgress p) => (p.Phase, p.Mode);
    }

    // T-5 at an adoption judges the time against the last HLC the loaded rows hold, before the
    // peer's adoption HLCs are merged (item 10). The peer reports an incarnation of this site adopted
    // ten minutes after the backup's last HLC, and its clock in the answer disagrees; the restored
    // machine's wall clock is five minutes past the backup's last HLC with its flag off: within the
    // bound of the merged clock, beyond it of the loaded rows, so the adoption is refused.
    [Fact]
    public async Task An_adoption_is_judged_against_the_last_hlc_its_loaded_rows_hold_and_not_against_the_clock_merged_with_the_peers()
    {
        await using var pair = await Pair.Create();
        await pair.A.Site.Pull(SiteB, pair.LinkFromAToB, Cancel);
        await using var restored = await Instance.Create(SiteA, "A", seed: 10);
        pair.A.CopyDatabaseTo(restored);
        var loadedHlc = (await pair.A.Read(r => r.Counter(default)))!.LastHlc!.Value;
        var other = new IncarnationId(Guid.Parse("0a000000-0000-0000-0000-0000000000a2"));
        var merged = new Hlc(loadedHlc.PhysicalMilliseconds + (long)TimeSpan.FromMinutes(10).TotalMilliseconds, 0, SiteA, other);
        var answer = new IncarnationsAnswer(Start - TimeSpan.FromHours(1), [new ReportedIncarnation(SiteA, other, true, new Sequence(3), merged, null)]);
        restored.Clock.JumpWall(TimeSpan.FromMinutes(5));
        restored.Clock.IsSynchronised = false;

        var progress = await restored.Site.RestoreBackup(new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: false, StopBeforeReplay: true), new Answering(answer.ToBytes()), Cancel);

        Assert.Equal((RestorePhase.Loaded, WriteRefusal.ReadOnlyBecause(ReadOnlyCause.ClockUncorroborated)), (progress.Phase, progress.Refusal));
        Assert.Null((await restored.Read(r => r.Counter(default)))!.Incarnation);
    }

    // The exchange in which an instance fences itself reports it, and the next does not (I-8): as
    // responder, a stale copy of A answering B; as puller, another stale copy pulling from B.
    [Fact]
    public async Task The_exchange_in_which_an_instance_fences_itself_reports_it_and_the_next_exchange_does_not()
    {
        await using var pair = await Pair.Create();
        await pair.A.Site.Pull(SiteB, pair.LinkFromAToB, Cancel);
        await using var stalePuller = await Instance.Create(SiteA, "A", seed: 15);
        await using var restored = await Instance.Create(SiteA, "A", seed: 16);
        pair.A.CopyDatabaseTo(stalePuller);
        pair.A.CopyDatabaseTo(restored);
        await stalePuller.Site.Start(Cancel);
        var link = new Link(pair.B.Site, SiteA);
        await restored.Site.RestoreBackup(new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: false, StopBeforeReplay: true), link, Cancel);
        Assert.Equal(ExchangeOutcome.Completed, (await restored.Site.OpenPull(SiteB, link, Cancel)).Outcome);

        var first = await pair.B.Site.Pull(SiteA, pair.LinkFromBToA, Cancel);
        var second = await pair.B.Site.Pull(SiteA, pair.LinkFromBToA, Cancel);
        Assert.Equal((true, false), (first.ResponderFenced, second.ResponderFenced));

        var asPuller = await stalePuller.Site.Pull(SiteB, link, Cancel);
        var nextAsPuller = await stalePuller.Site.Pull(SiteB, link, Cancel);
        Assert.Equal((true, false), (asPuller.PullerFenced, nextAsPuller.PullerFenced));
        Assert.Contains((await stalePuller.Site.ObserveReport(Cancel)).Alerts, a => a.Kind == SiteAlertKind.SelfFenced);
    }

    // A fence of zero is a fence (I-1): B retires a restore's incarnation of which it received
    // nothing, at zero. Its first change is then rejected at admission, and a responder that reports
    // it current and held to 5 has none of it selected.
    [Fact]
    public async Task A_fence_of_zero_is_a_fence_at_admission_and_at_selection()
    {
        await using var pair = await Pair.Create();
        await pair.A.Site.Pull(SiteB, pair.LinkFromAToB, Cancel);
        await using var lower = await Instance.Create(SiteA, "A", seed: 17);
        await using var higher = await Instance.Create(SiteA, "A", seed: 18);
        pair.A.CopyDatabaseTo(lower);
        pair.A.CopyDatabaseTo(higher);
        var link = new Link(pair.B.Site, SiteA);
        var stop = new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: false, StopBeforeReplay: true);
        await lower.Site.RestoreBackup(stop, link, Cancel);
        await lower.Site.OpenPull(SiteB, link, Cancel);
        higher.Clock.Advance(TimeSpan.FromMinutes(1));
        await higher.Site.RestoreBackup(stop, link, Cancel);
        await higher.Site.OpenPull(SiteB, link, Cancel);
        var lowerCounter = (await lower.Read(r => r.Counter(default)))!;
        var lowerIncarnation = lowerCounter.Incarnation!.Value;
        var aAtB = Assert.Single(await pair.B.Read(r => r.All<SiteRow>(default)), s => s.Id == SiteA);
        Assert.Equal(Sequence.Zero, aAtB.RetiredIncarnations[lowerIncarnation]);

        var firstOfLower = (await lower.Read(r => r.Changes(default))).First(c => c.OriginIncarnation == lowerIncarnation).ToEnvelope();
        var admitted = Assert.Single((await pair.B.Site.ReceiveOutOfStream(firstOfLower, Cancel)).Received);
        Assert.Equal(ChangeDisposition.Rejected(RejectionReason.AboveFence), admitted.Disposition);

        var own = Assert.Single(await lower.Read(r => r.All<SiteRow>(default)), s => s.Id == SiteA);
        var claim = new PullAnswer(Start, ReplicationProtocol.Version, RulesStated.Of(pair.B.Site.Build.Rules),
            [new ReportedIncarnation(SiteA, lowerIncarnation, true, new Sequence(5), own.CurrentIncarnationHlc, null)]);
        var handshake = await pair.B.Site.OpenPull(SiteA, new Answering(claim.ToBytes()), Cancel);
        Assert.Equal(ExchangeOutcome.Completed, handshake.Outcome);
        Assert.DoesNotContain(handshake.Streams, s => s.Stream == new OriginStream(SiteA, lowerIncarnation));
    }

    // The fresh adoption of replication enable is an ordinary write of a running site (lead's
    // ruling on choice 4): its wall clock jumped two minutes within the boot, so it is refused as a
    // jump, though judged as after a reboot the operating system's flag would have accepted it.
    [Fact]
    public async Task The_fresh_adoption_of_replication_enable_is_judged_as_an_ordinary_write_of_a_running_site()
    {
        await using var pair = await Pair.Create();
        await pair.A.Site.Pull(SiteB, pair.LinkFromAToB, Cancel);
        await using var isolated = await Instance.Create(SiteA, "A", seed: 19);
        await using var higher = await Instance.Create(SiteA, "A", seed: 20);
        pair.A.CopyDatabaseTo(isolated);
        pair.A.CopyDatabaseTo(higher);
        var link = new Link(pair.B.Site, SiteA);
        Assert.Equal(ServiceMode.OpenIsolated, (await isolated.Site.RestoreBackup(new RestoreOptions(false, false, false), link, Cancel)).Mode);
        var incarnation = (await isolated.Read(r => r.Counter(default)))!.Incarnation;
        higher.Clock.Advance(TimeSpan.FromMinutes(1));
        await higher.Site.RestoreBackup(new RestoreOptions(true, false, true), link, Cancel);
        await higher.Site.OpenPull(SiteB, link, Cancel);
        isolated.Clock.JumpWall(TimeSpan.FromMinutes(2));

        var enabled = await isolated.Site.EnableReplication(link, Cancel);

        Assert.Equal(WriteRefusal.ReadOnlyBecause(ReadOnlyCause.ClockJumped), enabled.Refusal);
        Assert.Equal(ServiceMode.OpenIsolated, (await isolated.Read(r => r.State(default)))!.Mode);
        Assert.Equal(incarnation, (await isolated.Read(r => r.Counter(default)))!.Incarnation);

        isolated.Clock.JumpWall(-TimeSpan.FromMinutes(2));
        var fresh = await isolated.Site.EnableReplication(link, Cancel);
        Assert.Equal(RestorePhase.Adopted, fresh.Phase);
        Assert.NotEqual(incarnation, fresh.Incarnation);
    }

    /// <summary>A link that answers every request with the same bytes.</summary>
    private sealed class Answering(byte[] answer) : IPeerLink
    {
        public Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(answer);
    }

    /// <summary>A link through which nothing is ever answered: the peer is out of reach.</summary>
    private sealed class Unreachable : IPeerLink
    {
        public Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);
    }

    /// <summary>A link whose first request is interrupted, as a crash in the middle of a procedure would interrupt it.</summary>
    private sealed class Interrupting(CancellationTokenSource interruption) : IPeerLink
    {
        public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken)
        {
            await interruption.CancelAsync();
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }
}
