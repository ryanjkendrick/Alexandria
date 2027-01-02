using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// The receiver's side of the clock (P0-10) driven directly on two site services, for what the
// specification tests cannot reach: the refusals of the override and that a refused override passes
// nothing; the override's audit event stamped above what it accepted, and its alert standing until
// the wall clock catches up; and a change released from skew deferral to wait for a dependency,
// which waits from its release (D-10). A change stamped ahead is given to B out of stream, with A's
// coordinates far beyond its head, since A's own guard would refuse to stamp from a jumped clock.
public sealed partial class ExchangeTests
{
    private static readonly TimeSpan Ninety = TimeSpan.FromSeconds(90);

    [Fact]
    public async Task The_override_is_refused_where_a_write_is_and_then_passes_nothing_and_is_invalid_for_this_site_or_an_origin_with_nothing_deferred()
    {
        await using var pair = await Pair.Create();
        var template = await UpdateAtAAndPullToB(pair);

        AssertInvalid(await pair.B.Site.AcceptSkew(pair.Administrator, SiteA, Cancel));
        var ahead = Ahead(template, pair.B.Clock.GetUtcNow() + Ninety, 1);
        var received = Assert.Single((await pair.B.Site.ReceiveOutOfStream(ahead, Cancel)).Received);
        Assert.Equal((BufferReason.ClockSkew, false), (received.Buffered, received.MovedClock));
        var clockBefore = (await pair.B.Read(r => r.Counter(default)))!.LastHlc;

        AssertInvalid(await pair.B.Site.AcceptSkew(pair.Administrator, SiteB, Cancel));
        pair.B.Clock.JumpWall(TimeSpan.FromMinutes(2));
        var refused = await pair.B.Site.AcceptSkew(pair.Administrator, SiteA, Cancel);
        Assert.Equal(ReadOnlyCause.ClockJumped, refused.Refusal?.ReadOnly);
        Assert.Equal(BufferReason.ClockSkew, Assert.Single(await pair.B.Read(r => r.Buffer(default))).Reason);
        Assert.Equal(clockBefore, (await pair.B.Read(r => r.Counter(default)))!.LastHlc);

        pair.B.Clock.JumpWall(-TimeSpan.FromMinutes(2));
        var accepted = await pair.B.Site.AcceptSkew(pair.Administrator, SiteA, Cancel);

        var result = accepted.AssertCommitted();
        Assert.Equal(1, result.Passed);
        Assert.Equal(ChangeDisposition.Applied, Assert.Single(result.FromBuffer).Disposition);
        Assert.Empty(await pair.B.Read(r => r.Buffer(default)));
        Assert.True(accepted.Hlc > ahead.Hlc, "T-6: the override's own audit event is stamped above every change it accepted.");
        Assert.Equal(accepted.Hlc, (await pair.B.Read(r => r.Counter(default)))!.LastHlc);
        var audit = Assert.Single(await pair.B.Read(r => r.AuditEvents(AuditActions.SkewAccepted, SiteB, default)));
        Assert.Equal((EntityKind.Site, new EntityId(SiteA.Value)), (audit.TargetType, audit.TargetId));
    }

    [Fact]
    public async Task The_overrides_alert_names_the_origin_and_stands_until_the_wall_clock_catches_up_with_what_it_accepted()
    {
        await using var pair = await Pair.Create();
        var template = await UpdateAtAAndPullToB(pair);
        await pair.B.Site.ReceiveOutOfStream(Ahead(template, pair.B.Clock.GetUtcNow() + Ninety, 1), Cancel);
        var deferred = Assert.Single((await pair.B.Site.ObserveReport(Cancel)).Alerts, a => a.Kind == SiteAlertKind.ClockSkewDeferred);
        Assert.Equal(SiteA, deferred.Origin);
        Assert.Single(deferred.Changes);

        (await pair.B.Site.AcceptSkew(pair.Administrator, SiteA, Cancel)).AssertCommitted();

        var report = await pair.B.Site.ObserveReport(Cancel);
        Assert.Equal(SiteA, Assert.Single(report.Alerts, a => a.Kind == SiteAlertKind.SkewAccepted).Origin);
        Assert.DoesNotContain(report.Alerts, a => a.Kind == SiteAlertKind.ClockSkewDeferred);
        var ahead = Assert.Single(report.Alerts, a => a.Kind == SiteAlertKind.HlcAheadOfWallClock);
        Assert.Equal((SiteA, Ninety), (ahead.Origin, ahead.Figure));

        // B writes on its logical counter meanwhile: its own stamp carries the clock no further ahead.
        (await pair.B.Site.CreateProject(pair.Administrator, "b", "At B", Cancel)).AssertCommitted();
        report = await pair.B.Site.ObserveReport(Cancel);
        Assert.Equal(SiteA, Assert.Single(report.Alerts, a => a.Kind == SiteAlertKind.HlcAheadOfWallClock).Origin);

        pair.B.Clock.Advance(Ninety - TimeSpan.FromMilliseconds(1));
        Assert.Contains((await pair.B.Site.ObserveReport(Cancel)).Alerts, a => a.Kind == SiteAlertKind.SkewAccepted);

        // Decision 47: it stands until the wall clock has passed the audit event's HLC, so through
        // the millisecond of that HLC, and is gone a millisecond later.
        pair.B.Clock.Advance(TimeSpan.FromMilliseconds(1));
        report = await pair.B.Site.ObserveReport(Cancel);
        Assert.Contains(report.Alerts, a => a.Kind == SiteAlertKind.SkewAccepted);
        Assert.Equal(TimeSpan.Zero, report.HlcAheadOfWallClock);

        pair.B.Clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.DoesNotContain((await pair.B.Site.ObserveReport(Cancel)).Alerts, a => a.Kind == SiteAlertKind.SkewAccepted);
    }

    [Fact]
    public async Task A_change_released_from_skew_deferral_that_waits_for_a_dependency_waits_from_its_release_and_has_moved_the_clock()
    {
        await using var pair = await Pair.Create();
        var template = await UpdateAtAAndPullToB(pair);
        var absent = new EntityRef(EntityKind.Page, new EntityId(Guid.Parse("01900000-0000-7000-8000-0000000d0001")));
        var deferredAt = pair.B.Clock.GetUtcNow();
        var ahead = Ahead(template, deferredAt + Ninety, 1, absent);
        await pair.B.Site.ReceiveOutOfStream(ahead, Cancel);
        Assert.Equal((BufferReason.ClockSkew, deferredAt), Single(await pair.B.Read(r => r.Buffer(default))));
        var deferredRunTime = Assert.Single(await pair.B.Read(r => r.Buffer(default))).BufferedRunTime;

        pair.B.Clock.Advance(TimeSpan.FromSeconds(31));
        var handshake = await pair.B.Site.OpenPull(SiteA, pair.LinkFromBToA, Cancel);

        Assert.Empty(handshake.FromBuffer);
        var entry = Assert.Single(await pair.B.Read(r => r.Buffer(default)));
        Assert.Equal((BufferReason.MissingDependencies, deferredAt + TimeSpan.FromSeconds(31)), (entry.Reason, entry.ReceivedAt));
        Assert.Equal(deferredRunTime.Elapsed + TimeSpan.FromSeconds(31), entry.BufferedRunTime.Elapsed);
        Assert.Equal([absent], entry.MissingDependencies);
        Assert.Equal(ahead.Hlc, (await pair.B.Read(r => r.Counter(default)))!.LastHlc);

        static (BufferReason, DateTimeOffset) Single(IReadOnlyList<BufferedChangeRow> buffer)
        {
            var only = Assert.Single(buffer);
            return (only.Reason, only.ReceivedAt);
        }
    }

    // T-3, D-5: the change waits for a creation of a later sequence, which no origin writes, so that one transaction
    // passes it, has it wait and releases it. On each route out of the skew buffer: a handshake judges the whole of it, a
    // batch what its stream has deferred, and the override what it accepted.
    [Theory]
    [InlineData("handshake")]
    [InlineData("batch")]
    [InlineData("accept-skew")]
    public async Task A_change_released_from_skew_deferral_that_waits_and_leaves_the_buffer_in_one_transaction_says_that_it_moved_the_clock(string route)
    {
        await using var pair = await Pair.Create();
        var template = await UpdateAtAAndPullToB(pair);
        var label = (await pair.A.Site.CreateLabel(pair.Administrator, "in the batch", Cancel)).Changes[0];
        var made = await pair.A.Site.CreateProject(pair.Administrator, "later", "Later", Cancel);
        var creation = made.Changes.Single(c => c.Entity == made.AssertCommitted());
        var at = pair.B.Clock.GetUtcNow() + Ninety;
        var waits = Ahead(template, at, 1, creation.Entity);
        var later = Ahead(creation, at, 2);
        var span = Assert.Single((await pair.B.Site.OpenPull(SiteA, pair.LinkFromBToA, Cancel)).Streams, s => s.Stream.Site == SiteA);
        await pair.B.Site.ReceiveOutOfStream(waits, Cancel);
        await pair.B.Site.ReceiveOutOfStream(later, Cancel);
        Assert.All(await pair.B.Read(r => r.Buffer(default)), e => Assert.Equal(BufferReason.ClockSkew, e.Reason));

        var left = route switch
        {
            "handshake" => await ByAHandshake(),
            "batch" => await ByABatch(),
            _ => (await pair.B.Site.AcceptSkew(pair.Administrator, SiteA, Cancel)).AssertCommitted().FromBuffer,
        };

        Assert.Equal([(later.Id, true), (waits.Id, true)], left.Select(r => (r.Id, r.MovedClock)));
        Assert.All(left, r => Assert.Equal(ChangeDisposition.Applied, r.Disposition));

        async Task<IReadOnlyList<ReceivedChange>> ByAHandshake()
        {
            pair.B.Clock.Advance(Ninety);
            return (await pair.B.Site.OpenPull(SiteA, pair.LinkFromBToA, Cancel)).FromBuffer;
        }

        async Task<IReadOnlyList<ReceivedChange>> ByABatch()
        {
            pair.B.Clock.Advance(Ninety);
            var batch = await pair.B.Site.PullChanges(SiteA, pair.LinkFromBToA, span.Stream, span.Through, 1, null, null, Cancel);
            Assert.Equal(label.Id, Assert.Single(batch.Delivered).Id);
            return batch.FromBuffer;
        }
    }

    [Fact]
    public async Task A_change_held_for_skew_is_judged_again_before_the_next_batch_of_its_stream_so_no_later_change_overtakes_it()
    {
        await using var pair = await Pair.Create();
        var project = (await UpdateAtAAndPullToB(pair)).EntityId;

        // A's clock alone runs 61 s on, so it is ahead without a jump its guard would refuse.
        pair.A.Clock.Advance(TimeSpan.FromSeconds(61));
        var first = (await pair.A.Site.UpdateProject(pair.Administrator, project, new ProjectEdit(null, new FieldValue<string>("1"), null, null), Cancel)).Changes[^1];
        var second = (await pair.A.Site.UpdateProject(pair.Administrator, project, new ProjectEdit(null, new FieldValue<string>("2"), null, null), Cancel)).Changes[^1];
        Assert.Equal(first.Hlc.PhysicalMilliseconds, second.Hlc.PhysicalMilliseconds);
        var span = Assert.Single((await pair.B.Site.OpenPull(SiteA, pair.LinkFromBToA, Cancel)).Streams, s => s.Stream.Site == SiteA);

        var batch1 = await pair.B.Site.PullChanges(SiteA, pair.LinkFromBToA, span.Stream, span.Through, 1, null, null, Cancel);
        Assert.Equal((first.Id, BufferReason.ClockSkew), (Assert.Single(batch1.Delivered).Id, batch1.Delivered[0].Buffered));

        pair.B.Clock.Advance(TimeSpan.FromSeconds(1));
        var batch2 = await pair.B.Site.PullChanges(SiteA, pair.LinkFromBToA, span.Stream, span.Through, 1, null, null, Cancel);

        var released = Assert.Single(batch2.FromBuffer);
        Assert.Equal((first.Id, ChangeDisposition.Applied), (released.Id, released.Disposition));
        Assert.Equal((second.Id, ChangeDisposition.Applied), (Assert.Single(batch2.Delivered).Id, batch2.Delivered[0].Disposition));
        Assert.Equal(ChangeDisposition.Applied, (await pair.B.Read(r => r.ChangeById(first.Id, default)))!.StoredDisposition);
        Assert.Empty(await pair.B.Read(r => r.Buffer(default)));
    }

    [Fact]
    public async Task The_override_passes_and_counts_only_changes_deferred_for_skew_so_an_origin_with_only_an_unknown_change_is_invalid()
    {
        await using var pair = await Pair.Create();
        var template = await UpdateAtAAndPullToB(pair);
        pair.B.Site.SetBuild(BuildProfile.Current with { UnknownChangeTypes = new ValueSet<ChangeType>([template.Type]) });
        var unknown = Assert.Single((await pair.B.Site.ReceiveOutOfStream(Ahead(template, pair.B.Clock.GetUtcNow(), 1), Cancel)).Received);
        Assert.Equal(BufferReason.UnknownOperation, unknown.Buffered);

        AssertInvalid(await pair.B.Site.AcceptSkew(pair.Administrator, SiteA, Cancel));

        Assert.Equal(BufferReason.UnknownOperation, Assert.Single(await pair.B.Read(r => r.Buffer(default))).Reason);
        Assert.Empty(await pair.B.Read(r => r.AuditEvents(AuditActions.SkewAccepted, SiteB, default)));
    }

    [Fact]
    public async Task A_change_that_leaves_unknown_buffering_to_wait_for_a_dependency_waits_from_then()
    {
        await using var pair = await Pair.Create();
        var template = await UpdateAtAAndPullToB(pair);
        var absent = new EntityRef(EntityKind.Page, new EntityId(Guid.Parse("01900000-0000-7000-8000-0000000d0002")));
        pair.B.Site.SetBuild(BuildProfile.Current with { UnknownChangeTypes = new ValueSet<ChangeType>([template.Type]) });
        var bufferedAt = pair.B.Clock.GetUtcNow();
        await pair.B.Site.ReceiveOutOfStream(Ahead(template, bufferedAt, 1, absent), Cancel);
        var before = Assert.Single(await pair.B.Read(r => r.Buffer(default)));
        Assert.Equal((BufferReason.UnknownOperation, bufferedAt), (before.Reason, before.ReceivedAt));

        pair.B.Site.SetBuild(BuildProfile.Current);
        pair.B.Clock.Advance(TimeSpan.FromSeconds(31));
        await pair.B.Site.OpenPull(SiteA, pair.LinkFromBToA, Cancel);

        var entry = Assert.Single(await pair.B.Read(r => r.Buffer(default)));
        Assert.Equal((BufferReason.MissingDependencies, bufferedAt + TimeSpan.FromSeconds(31)), (entry.Reason, entry.ReceivedAt));
        Assert.Equal(before.BufferedRunTime.Elapsed + TimeSpan.FromSeconds(31), entry.BufferedRunTime.Elapsed);
    }

    [Fact]
    public async Task A_stub_stamped_beyond_the_bound_is_a_no_op_before_the_skew_check_and_neither_buffered_nor_moving_the_clock()
    {
        await using var pair = await Pair.Create();
        var template = await UpdateAtAAndPullToB(pair);
        var clockBefore = (await pair.B.Read(r => r.Counter(default)))!.LastHlc;
        var at = pair.B.Clock.GetUtcNow() + Ninety;
        var stub = new ChangeEnvelope(
            new ChangeId(Guid.Parse("01900000-0000-7000-8000-00000005ab01")),
            template.Coordinates with { Sequence = new Sequence((1L << 62) + 1) },
            new Hlc(at.ToUnixTimeMilliseconds(), 0, template.Hlc.Site, template.Hlc.Incarnation),
            at,
            template.EntityType,
            template.EntityId,
            template.PurgeScope,
            template.Operation,
            payload: null,
            ValueSet<EntityRef>.Empty,
            actorId: null,
            ValueSet<ContentHash>.Empty,
            isStub: true);

        var received = Assert.Single((await pair.B.Site.ReceiveOutOfStream(stub, Cancel)).Received);

        Assert.Equal((ChangeDisposition.NoOpStub, (BufferReason?)null, false), (received.Disposition, received.Buffered, received.MovedClock));
        Assert.Empty(await pair.B.Read(r => r.Buffer(default)));
        Assert.Equal(clockBefore, (await pair.B.Read(r => r.Counter(default)))!.LastHlc);
    }

    /// <summary>A's project created and renamed, both pulled by B; returns the rename, the template of what is given to B ahead.</summary>
    private static async Task<ChangeEnvelope> UpdateAtAAndPullToB(Pair pair)
    {
        var project = (await pair.A.Site.CreateProject(pair.Administrator, "p", "Project", Cancel)).AssertCommitted();
        var rename = await pair.A.Site.UpdateProject(pair.Administrator, project.Id, new ProjectEdit(null, new FieldValue<string>("Renamed"), null, null), Cancel);
        rename.AssertCommitted();
        Assert.Equal(ExchangeOutcome.Completed, (await pair.B.Site.Pull(SiteA, pair.LinkFromBToA, Cancel)).Outcome);
        return rename.Changes[^1];
    }

    /// <summary>The template again under a new identifier, far beyond A's head, stamped at <paramref name="at"/> by A.</summary>
    private static ChangeEnvelope Ahead(ChangeEnvelope template, DateTimeOffset at, int number, EntityRef? dependency = null) =>
        new(
            new ChangeId(new Guid(0x01900000, 0, 0x7000, [0x80, 0, 0, 0, 0, 0x5c, 0xe0, (byte)number])),
            template.Coordinates with { Sequence = new Sequence((1L << 62) + number) },
            new Hlc(at.ToUnixTimeMilliseconds(), 0, template.Hlc.Site, template.Hlc.Incarnation),
            at,
            template.EntityType,
            template.EntityId,
            template.PurgeScope,
            template.Operation,
            template.Payload,
            dependency is { } needed ? template.Dependencies.Add(needed) : template.Dependencies,
            template.ActorId,
            template.BlobHashes,
            isStub: false);

    private static void AssertInvalid<T>(LocalWriteOutcome<T> outcome) => Assert.Equal(WriteRefusalKind.Invalid, outcome.Refusal?.Kind);
}
