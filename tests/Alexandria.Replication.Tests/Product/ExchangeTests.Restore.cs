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

        var progress = await restored.Site.RestoreBackup(new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: false, StopBeforeReplay: false), new Unreachable(), Cancel);

        Assert.Equal(RestorePhase.Adopted, progress.Phase);
        Assert.True((await restored.Read(r => r.State(default)))!.MarkPending);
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
