using System.Text.Json.Nodes;
using Alexandria.Core;
using Alexandria.Core.Clocks;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Product;

namespace Alexandria.Replication.Tests.Product;

// The exchange of P0-9 driven directly on two site services, for what the specification tests cannot
// reach: what a responder serves and refuses, and that it decides again in the transaction of its
// answer; a batch abandoned before it commits; a received change that is no evidence about a
// rebooted clock (the lead's ruling on T-5); a change whose payload this build cannot read; a change
// above a fence, which the received cursor does not pass; and a local creation of a derived row the
// site holds already, which writes what differs and nothing else.
public sealed partial class ExchangeTests
{
    private static readonly SiteId SiteA = new(Guid.Parse("0a000000-0000-0000-0000-00000000000a"));
    private static readonly SiteId SiteB = new(Guid.Parse("0b000000-0000-0000-0000-00000000000b"));
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_pull_takes_the_peers_stream_in_batches_to_its_head_and_a_second_pull_brings_nothing()
    {
        await using var pair = await Pair.Create();
        for (var i = 0; i < 250; i++)
        {
            (await pair.A.Site.CreateProject(pair.Administrator, $"p{i}", $"Project {i}", Cancel)).AssertCommitted();
        }

        var first = await pair.B.Site.Pull(SiteA, pair.LinkFromBToA, Cancel);
        var second = await pair.B.Site.Pull(SiteA, pair.LinkFromBToA, Cancel);

        Assert.Equal(ExchangeOutcome.Completed, first.Outcome);
        Assert.Equal(250, first.Delivered.Count);
        Assert.All(first.Delivered, d => Assert.Equal(ChangeDisposition.Applied, d.Disposition));
        Assert.Equal(Enumerable.Range(1, 250).Select(i => first.Delivered[0].Coordinates.Sequence.Value + i - 1), first.Delivered.Select(d => d.Coordinates.Sequence.Value));
        Assert.Empty(second.Delivered);
        var head = (await pair.A.Read(r => r.Counter(default)))!.Head;
        var cursor = Assert.Single(await pair.B.Read(r => r.Cursors(default)), c => c.OriginSite == SiteA);
        Assert.Equal((head, head), (cursor.ReceivedSequence, cursor.AppliedWatermark));
        Assert.Equal(250, (await pair.B.Read(r => r.All<ProjectRow>(default))).Count);
    }

    [Fact]
    public async Task The_responder_serves_a_stream_in_order_up_to_what_it_holds_and_never_a_change_stored_beyond_it()
    {
        await using var pair = await Pair.Create();
        for (var i = 0; i < 5; i++)
        {
            (await pair.A.Site.CreateProject(pair.Administrator, $"p{i}", $"Project {i}", Cancel)).AssertCommitted();
        }

        await pair.B.Site.Pull(SiteA, pair.LinkFromBToA, Cancel);
        var stream = (await pair.A.Read(r => r.Counter(default)))!.Stream!.Value;
        var last = (await pair.A.Read(r => r.Changes(default)))[^1].ToEnvelope();
        var forged = new ChangeEnvelope(
            new ChangeId(Guid.Parse("01900000-0000-7000-8000-0000000f0001")),
            last.Coordinates with { Sequence = new Sequence(1L << 62) },
            last.Hlc,
            last.CreatedAt,
            last.EntityType,
            last.EntityId,
            last.PurgeScope,
            last.Operation,
            last.Payload,
            last.Dependencies,
            last.ActorId,
            last.BlobHashes,
            isStub: false);
        var received = Assert.Single((await pair.B.Site.ReceiveOutOfStream(forged, Cancel)).Received);
        Assert.Equal(ChangeDisposition.Rejected(RejectionReason.Fault), received.Disposition);

        // B was seeded, so it holds A's stream from its starting cursor and no row below it: asked
        // from below, it serves nothing rather than a batch that starts above a gap (P0-16); asked
        // from where it holds the stream, it serves it in order up to what it holds.
        var lowest = (await pair.B.Read(r => r.LowestChanges(default)))[stream];
        Assert.True(lowest.Value > 1, "Setup: the seeded site holds no row of the stream's start.");
        Assert.Empty((await Ask(pair.B.Site, SiteA, new ChangesRequest(Start, stream, Sequence.Zero, new Sequence(long.MaxValue), 1000))).Changes);
        var answer = await Ask(pair.B.Site, SiteA, new ChangesRequest(Start, stream, new Sequence(lowest.Value - 1), new Sequence(long.MaxValue), 1000));
        var held = (await pair.B.Read(r => r.Cursor(stream, default)))!.ReceivedSequence;
        Assert.Equal(held, answer.Changes[^1].Coordinates.Sequence);
        Assert.DoesNotContain(answer.Changes, c => c.Id == forged.Id);
        Assert.Equal(answer.Changes.Select(c => c.Coordinates.Sequence).Order(), answer.Changes.Select(c => c.Coordinates.Sequence));

        var limited = await Ask(pair.A.Site, SiteB, new ChangesRequest(Start, stream, new Sequence(2), new Sequence(5), 2));
        Assert.Equal([3L, 4L], limited.Changes.Select(c => c.Coordinates.Sequence.Value));
    }

    [Fact]
    public async Task A_responder_in_maintenance_serves_no_one_once_it_has_checked_who_is_calling()
    {
        await using var a = await Instance.Create(SiteA, "A", seed: 21);
        await using var b = await Instance.Create(SiteB, "B", seed: 22);
        var bootstrap = await a.Site.Initialise(Cancel);
        (await a.Site.RegisterPeer(bootstrap.Administrator, SiteB, Cancel)).AssertCommitted();
        await b.Site.LoadSeed((await a.Site.ExportSeed(Cancel)).Seed!, new Link(a.Site, SiteB), Cancel);
        var stranger = new SiteId(Guid.Parse("0c000000-0000-0000-0000-00000000000c"));

        Assert.Equal(RefusalReason.NotRegistered, Refusal(await b.Site.Respond(stranger, new IncarnationsRequest(Start).ToBytes(), Cancel)));
        Assert.Equal(RefusalReason.NotServing, Refusal(await b.Site.Respond(SiteA, new IncarnationsRequest(Start).ToBytes(), Cancel)));
        Assert.Equal(ExchangeOutcome.Unreachable, (await a.Site.OpenPull(SiteB, new Link(b.Site, SiteA), Cancel)).Outcome);

        await b.Site.CompleteRestore(Cancel);
        Assert.Equal(ExchangeOutcome.Completed, (await a.Site.OpenPull(SiteB, new Link(b.Site, SiteA), Cancel)).Outcome);

        static RefusalReason Refusal(byte[] answer) => Assert.IsType<RefusedAnswer>(ReplicationMessage.FromBytes(answer)).Reason;
    }

    [Fact]
    public async Task A_batch_abandoned_before_it_commits_keeps_nothing_it_applied_and_moves_no_cursor_or_clock()
    {
        await using var pair = await Pair.Create();
        for (var i = 0; i < 4; i++)
        {
            (await pair.A.Site.CreateProject(pair.Administrator, $"p{i}", $"Project {i}", Cancel)).AssertCommitted();
        }

        var before = await pair.B.Read(async r => (await r.Counter(default), await r.Cursors(default), await r.Changes(default)));
        var handshake = await pair.B.Site.OpenPull(SiteA, pair.LinkFromBToA, Cancel);
        var span = Assert.Single(handshake.Streams, s => s.Stream.Site == SiteA);

        await Assert.ThrowsAsync<AbandonedException>(() =>
            pair.B.Site.PullChanges(SiteA, pair.LinkFromBToA, span.Stream, span.Through, null, new AbandonAfter(2), null, Cancel));

        var after = await pair.B.Read(async r => (await r.Counter(default), await r.Cursors(default), await r.Changes(default)));
        Assert.Equal(before.Item1!.LastHlc, after.Item1!.LastHlc);
        Assert.Equal(before.Item2, after.Item2);
        Assert.Equal(before.Item3.Count, after.Item3.Count);
    }

    [Fact]
    public async Task A_received_change_applied_while_a_rebooted_time_awaits_corroboration_moves_the_hlc_and_leaves_the_time_awaiting()
    {
        await using var pair = await Pair.Create();
        await pair.A.Site.Pull(SiteB, pair.LinkFromAToB, Cancel);
        await pair.B.Site.Pull(SiteA, pair.LinkFromBToA, Cancel);
        var twoHours = TimeSpan.FromHours(2);

        // B reboots for two hours with its clock unsynchronised: its time awaits corroboration.
        await pair.B.Site.Stop(Cancel);
        pair.B.Clock.Reboot(twoHours);
        pair.B.Clock.IsSynchronised = false;
        await pair.B.Site.Start(Cancel);
        Assert.Equal(WriteRefusal.ReadOnlyBecause(ReadOnlyCause.ClockUncorroborated), (await pair.B.Site.CreateProject(pair.Administrator, "b1", "B", Cancel)).Refusal);

        // A writes at the same moment, then its clock is set two hours back: its answer disagrees with
        // B's clock, while the HLC of the change it serves is close to B's wall clock.
        pair.A.Clock.Advance(twoHours);
        var written = (await pair.A.Site.CreateProject(pair.Administrator, "a1", "A", Cancel)).Changes.Single();
        pair.A.Clock.JumpWall(-twoHours);
        var pulled = await pair.B.Site.Pull(SiteA, pair.LinkFromBToA, Cancel);

        Assert.Equal(ChangeDisposition.Applied, Assert.Single(pulled.Delivered).Disposition);
        Assert.True((await pair.B.Read(r => r.Counter(default)))!.LastHlc >= written.Hlc, "T-3: the received change moved B's HLC.");
        Assert.Equal(WriteRefusal.ReadOnlyBecause(ReadOnlyCause.ClockUncorroborated), (await pair.B.Site.CreateProject(pair.Administrator, "b2", "B", Cancel)).Refusal);

        // Once the peer's clock agrees within the bound, the exchange corroborates B's time.
        pair.A.Clock.JumpWall(twoHours);
        await pair.B.Site.OpenPull(SiteA, pair.LinkFromBToA, Cancel);
        var accepted = await pair.B.Site.CreateProject(pair.Administrator, "b3", "B", Cancel);
        Assert.True(accepted.IsCommitted, $"T-5: the peer's clock corroborated B's time, but the write was refused: {accepted.Refusal}.");
        Assert.True(accepted.Hlc > written.Hlc, "T-3: B stamps above every HLC it received.");
    }

    [Fact]
    public async Task A_change_whose_payload_this_build_cannot_read_waits_as_unknown_holds_the_applied_watermark_and_breaks_no_later_exchange()
    {
        await using var pair = await Pair.Create();
        var before = (await pair.A.Site.CreateProject(pair.Administrator, "p0", "Project 0", Cancel)).Changes.Single();
        var unreadable = (await pair.A.Site.CreateProject(pair.Administrator, "p1", "Project 1", Cancel)).Changes.Single();
        var project = unreadable.Entity.Id;
        var dependent = (await pair.A.Site.UpdateProject(pair.Administrator, project, new ProjectEdit(null, new FieldValue<string>("Renamed"), null, null), Cancel)).Changes.Single();
        var after = (await pair.A.Site.CreateProject(pair.Administrator, "p3", "Project 3", Cancel)).Changes.Single();

        // The link delivers the creation of p1 with a number where its name, text, is expected.
        var link = new Tampering(pair.A.Site, SiteB, unreadable.Id, json => json["Name"] = 42);
        var pulled = await pair.B.Site.Pull(SiteA, link, Cancel);

        Assert.Equal(ExchangeOutcome.Completed, pulled.Outcome);
        var delivered = pulled.Delivered.ToDictionary(d => d.Id);
        Assert.Equal(BufferReason.UnknownOperation, delivered[unreadable.Id].Buffered);
        Assert.Equal(BufferReason.MissingDependencies, delivered[dependent.Id].Buffered);
        Assert.Equal(ChangeDisposition.Applied, delivered[before.Id].Disposition);
        Assert.Equal(ChangeDisposition.Applied, delivered[after.Id].Disposition);
        var cursor = Assert.Single(await pair.B.Read(r => r.Cursors(default)), c => c.OriginSite == SiteA);
        Assert.Equal(after.Coordinates.Sequence, cursor.ReceivedSequence);
        Assert.Equal(unreadable.Coordinates.Sequence.Value - 1, cursor.AppliedWatermark.Value);
        var alert = Assert.Single((await pair.B.Site.ObserveReport(Cancel)).Alerts, a => a.Kind == SiteAlertKind.BufferedUnknown);
        Assert.Equal([unreadable.Id], alert.Changes.Select(c => c.Id));

        // The handshake of every later exchange judges the whole buffer again, the unreadable change
        // in it, which goes on waiting; nothing throws.
        var handshake = await pair.B.Site.OpenPull(SiteA, pair.LinkFromBToA, Cancel);
        var again = await pair.B.Site.Pull(SiteA, pair.LinkFromBToA, Cancel);

        Assert.Equal((ExchangeOutcome.Completed, ExchangeOutcome.Completed), (handshake.Outcome, again.Outcome));
        Assert.Empty(handshake.FromBuffer);
        Assert.Empty(again.FromBuffer);
        var buffer = (await pair.B.Read(r => r.Buffer(default))).ToDictionary(b => b.ChangeId, b => b.Reason);
        Assert.Equal(BufferReason.UnknownOperation, buffer[unreadable.Id]);
        Assert.Equal(BufferReason.MissingDependencies, buffer[dependent.Id]);
        Assert.Equal(unreadable.Coordinates.Sequence.Value - 1, Assert.Single(await pair.B.Read(r => r.Cursors(default)), c => c.OriginSite == SiteA).AppliedWatermark.Value);
        Assert.Equal(["Project 0", "Project 3"], (await pair.B.Read(r => r.All<ProjectRow>(default))).Select(p => p.Name).Order());
    }

    // A member this build does not know, at the top of the payload or within a field, is one a
    // later build added: applied without it, the change would leave that field different here for
    // good. A null where the type allows none, or a constructor parameter left out, is a payload the
    // type does not describe. Each makes the change one this build cannot apply (D-9).
    [Theory]
    [InlineData("a member this build does not know")]
    [InlineData("a member this build does not know, within a field")]
    [InlineData("a null where the type allows none")]
    [InlineData("a constructor parameter left out")]
    public async Task A_change_whose_payload_is_not_exactly_of_its_type_waits_as_unknown_and_its_stream_goes_on(string tampering)
    {
        await using var pair = await Pair.Create();
        var created = (await pair.A.Site.CreateProject(pair.Administrator, "p1", "Project 1", Cancel)).Changes.Single();
        var renamed = (await pair.A.Site.UpdateProject(pair.Administrator, created.Entity.Id, new ProjectEdit(null, new FieldValue<string>("Renamed"), null, null), Cancel)).Changes.Single();
        var after = (await pair.A.Site.CreateProject(pair.Administrator, "p2", "Project 2", Cancel)).Changes.Single();
        var (target, rewrite) = tampering switch
        {
            "a member this build does not know" => (created, (Action<JsonObject>)(json => json["Colour"] = "blue")),
            "a member this build does not know, within a field" => (renamed, json => json["Name"]!.AsObject()["Colour"] = "blue"),
            "a null where the type allows none" => (created, json => json["Name"] = null),
            _ => (created, json => Assert.True(json.Remove("Description"))),
        };

        var pulled = await pair.B.Site.Pull(SiteA, new Tampering(pair.A.Site, SiteB, target.Id, rewrite), Cancel);

        Assert.Equal(ExchangeOutcome.Completed, pulled.Outcome);
        var delivered = pulled.Delivered.ToDictionary(d => d.Id);
        Assert.Equal(BufferReason.UnknownOperation, delivered[target.Id].Buffered);
        Assert.Equal(ChangeDisposition.Applied, delivered[after.Id].Disposition);
        var cursor = Assert.Single(await pair.B.Read(r => r.Cursors(default)), c => c.OriginSite == SiteA);
        Assert.Equal(after.Coordinates.Sequence, cursor.ReceivedSequence);
        Assert.Equal(target.Coordinates.Sequence.Value - 1, cursor.AppliedWatermark.Value);
        var alert = Assert.Single((await pair.B.Site.ObserveReport(Cancel)).Alerts, a => a.Kind == SiteAlertKind.BufferedUnknown);
        Assert.Equal([target.Id], alert.Changes.Select(c => c.Id));
        Assert.DoesNotContain(await pair.B.Read(r => r.All<ProjectRow>(default)), p => p.Name == "Renamed");
    }

    [Fact]
    public async Task A_change_above_the_fence_of_a_retired_incarnation_ends_its_batch_and_the_received_cursor_does_not_pass_it()
    {
        await using var pair = await Pair.Create();
        (await pair.B.Site.CreateProject(pair.Administrator, "old1", "Old 1", Cancel)).AssertCommitted();
        await pair.A.Site.Pull(SiteB, pair.LinkFromAToB, Cancel);
        var old = (await pair.B.Read(r => r.Counter(default)))!;
        var oldStream = old.Stream!.Value;
        var fence = old.Head;

        // B is rebuilt from a seed of A while its old incarnation goes on writing: the rebuilt site
        // retires the old one at what A held of it (I-2), and A learns the fence from it.
        await using var rebuilt = await Instance.Create(SiteB, "B", seed: 3);
        await rebuilt.Site.LoadSeed((await pair.A.Site.ExportSeed(Cancel)).Seed!, new Link(pair.A.Site, SiteB), Cancel);
        Assert.Equal(RestorePhase.Open, (await rebuilt.Site.CompleteRestore(Cancel)).Phase);
        var beyond = (await pair.B.Site.CreateProject(pair.Administrator, "old2", "Old 2", Cancel)).Changes.Single();
        (await pair.B.Site.CreateProject(pair.Administrator, "old3", "Old 3", Cancel)).AssertCommitted();
        Assert.Equal(ExchangeOutcome.Completed, (await pair.A.Site.Pull(SiteB, new Link(rebuilt.Site, SiteA), Cancel)).Outcome);
        var bAtA = Assert.Single(await pair.A.Read(r => r.All<SiteRow>(default)), s => s.Id == SiteB);
        Assert.Equal(fence, bAtA.RetiredIncarnations[oldStream.Incarnation]);
        var oldHead = (await pair.B.Read(r => r.Counter(default)))!.Head;

        // A batch asked for beyond the fence, as no handshake of this build selects it: what the old
        // incarnation serves above the fence is rejected at admission, and the batch ends there.
        var batch = await pair.A.Site.PullChanges(SiteB, pair.LinkFromAToB, oldStream, oldHead, null, null, null, Cancel);

        var rejected = Assert.Single(batch.Delivered);
        Assert.Equal(beyond.Id, rejected.Id);
        Assert.Equal(ChangeDisposition.Rejected(RejectionReason.AboveFence), rejected.Disposition);
        Assert.Equal(fence, (await pair.A.Read(r => r.Cursor(oldStream, default)))!.ReceivedSequence);
        Assert.Contains((await pair.A.Site.ObserveReport(Cancel)).Alerts, a => a.Kind == SiteAlertKind.ChangeRejected && a.Changes.Any(c => c.Id == beyond.Id));
        Assert.DoesNotContain(await pair.A.Read(r => r.All<ProjectRow>(default)), p => p.Name is "Old 2" or "Old 3");

        // Asked for again, it is turned away again, the cursor stays, and its rejection stays one
        // record, the first.
        var first = Assert.Single(await pair.A.Read(r => r.Rejections(default)));
        pair.A.Clock.Advance(TimeSpan.FromSeconds(5));
        var again = await pair.A.Site.PullChanges(SiteB, pair.LinkFromAToB, oldStream, oldHead, null, null, null, Cancel);
        Assert.Equal((beyond.Id, ChangeDisposition.Rejected(RejectionReason.AboveFence)), (Assert.Single(again.Delivered).Id, again.Delivered[0].Disposition));
        Assert.Equal(fence, (await pair.A.Read(r => r.Cursor(oldStream, default)))!.ReceivedSequence);
        Assert.Equal(first, Assert.Single(await pair.A.Read(r => r.Rejections(default))));

        // The product's loop merges before it selects and admits (P0-11): its request tells the old
        // incarnation that it is retired, which fences itself at what it wrote and reports that
        // fence; A raises its own and takes the rest, and no batch meets a fence.
        var pulled = await pair.A.Site.Pull(SiteB, pair.LinkFromAToB, Cancel);
        Assert.Equal(ExchangeOutcome.Completed, pulled.Outcome);
        Assert.True(pulled.ResponderFenced);
        Assert.All(pulled.Delivered, d => Assert.Equal(ChangeDisposition.Applied, d.Disposition));
        Assert.Contains(pulled.Delivered, d => d.Id == beyond.Id);
        Assert.Equal(oldHead, (await pair.A.Read(r => r.Cursor(oldStream, default)))!.ReceivedSequence);
        bAtA = Assert.Single(await pair.A.Read(r => r.All<SiteRow>(default)), s => s.Id == SiteB);
        Assert.Equal(oldHead, bAtA.RetiredIncarnations[oldStream.Incarnation]);
        Assert.Equal(2, (await pair.A.Read(r => r.All<ProjectRow>(default))).Count(p => p.Name is "Old 2" or "Old 3"));
        var refused = await pair.B.Site.CreateProject(pair.Administrator, "old4", "Old 4", Cancel);
        Assert.Equal(ReadOnlyCause.IncarnationRetired, refused.Refusal?.ReadOnly);

        // Admitted under the raised fence, the change's rejection above the fence was no fault (D-5):
        // its record went in the transaction that admitted it, and the alert with it.
        Assert.Empty(await pair.A.Read(r => r.Rejections(default)));
        Assert.DoesNotContain((await pair.A.Site.ObserveReport(Cancel)).Alerts, a => a.Kind == SiteAlertKind.ChangeRejected);
    }

    [Fact]
    public async Task A_responder_decides_again_in_the_transaction_of_its_answer_whether_to_answer_at_all()
    {
        foreach (var deregistered in new[] { true, false })
        {
            var expected = deregistered ? RefusalReason.Deregistered : RefusalReason.NotServing;
            Func<ISiteStore, Task> between = deregistered
                ? store => store.Transactions.Run(new Rewrite(async w => await w.Put((await w.Peers(default)).Single(p => p.Site == SiteA) with { DeregisteredAt = Start }, default)), default)
                : store => store.Transactions.Run(new Rewrite(async w => await w.Put((await w.State(default))! with { Mode = ServiceMode.Maintenance }, default)), default);

            // The incarnation call and a batch: each read transaction checks again.
            await using (var pair = await Pair.Create())
            {
                pair.B.AfterNextRead(between);
                Assert.Equal(expected, Refusal(await pair.B.Site.Respond(SiteA, new IncarnationsRequest(Start).ToBytes(), Cancel)));
            }

            await using (var pair = await Pair.Create())
            {
                var stream = (await pair.B.Read(r => r.Counter(default)))!.Stream!.Value;
                pair.B.AfterNextRead(between);
                var request = new ChangesRequest(Start, stream, Sequence.Zero, new Sequence(long.MaxValue), 10);
                Assert.Equal(expected, Refusal(await pair.B.Site.Respond(SiteA, request.ToBytes(), Cancel)));
            }

            // The handshake: refused under the exclusion, recording nothing of the caller's report.
            await using (var pair = await Pair.Create())
            {
                var before = Assert.Single(await pair.B.Read(r => r.Peers(default)), p => p.Site == SiteA);
                var link = new Link(pair.B.Site, SiteA) { BeforeSend = () => pair.B.AfterNextRead(between) };
                var handshake = await pair.A.Site.OpenPull(SiteB, link, Cancel);

                Assert.Equal(deregistered ? ExchangeOutcome.RefusedDeregistered : ExchangeOutcome.Unreachable, handshake.Outcome);
                var after = Assert.Single(await pair.B.Read(r => r.Peers(default)), p => p.Site == SiteA);
                Assert.Equal(before.LastReportedIncarnations, after.LastReportedIncarnations);
                Assert.Equal(before.LastReportedWatermarks, after.LastReportedWatermarks);
            }
        }

        static RefusalReason Refusal(byte[] answer) => Assert.IsType<RefusedAnswer>(ReplicationMessage.FromBytes(answer)).Reason;
    }

    [Fact]
    public async Task A_local_creation_of_a_derived_row_the_site_holds_writes_what_differs_and_nothing_else_and_returns_the_row()
    {
        await using var pair = await Pair.Create();
        var site = pair.A.Site;
        var label = (await site.CreateLabel(pair.Administrator, "Release", Cancel)).Result;
        var directory = new PrincipalRequest(PrincipalKind.User, "Ada") { IdentityProvider = "ad", Realm = "corp", ExternalId = "u1" };
        var principal = (await site.CreatePrincipal(pair.Administrator, directory, Cancel)).Result;
        var logged = (await pair.A.Read(r => r.Changes(default))).Count;

        // A label holds nothing its identifier does not derive: created again, it writes nothing.
        var labelAgain = await site.CreateLabel(pair.Administrator, "release", Cancel);
        Assert.Equal((label, 0), (labelAgain.Result, labelAgain.Changes.Count));

        // A directory principal created again with the same name writes nothing.
        var same = await site.CreatePrincipal(pair.Administrator, directory, Cancel);
        Assert.Equal((principal, 0), (same.Result, same.Changes.Count));
        Assert.Equal(logged, (await pair.A.Read(r => r.Changes(default))).Count);

        // Created again with another name, it is an update of that register, logged as the update
        // it is, with no audit event.
        var renamed = await site.CreatePrincipal(pair.Administrator, directory with { DisplayName = "Ada Lovelace" }, Cancel);
        Assert.Equal(principal, renamed.Result);
        var update = Assert.Single(renamed.Changes);
        Assert.Equal((EntityKind.Principal, OperationKind.Update, principal.Id), (update.EntityType, update.Operation, update.EntityId));
        Assert.Equal(logged + 1, (await pair.A.Read(r => r.Changes(default))).Count);
        var row = Assert.Single(await pair.A.Read(r => r.All<PrincipalRow>(default)), p => p.Id == principal.Id);
        Assert.Equal("Ada Lovelace", row.DisplayName);

        // B applies the update as any other.
        var pulled = await pair.B.Site.Pull(SiteA, pair.LinkFromBToA, Cancel);
        Assert.Equal(ChangeDisposition.Applied, Assert.Single(pulled.Delivered, d => d.Id == update.Id).Disposition);
        Assert.Equal("Ada Lovelace", Assert.Single(await pair.B.Read(r => r.All<PrincipalRow>(default)), p => p.Id == principal.Id).DisplayName);
    }

    private static async Task<ChangesAnswer> Ask(SiteService responder, SiteId caller, ChangesRequest request) =>
        Assert.IsType<ChangesAnswer>(ReplicationMessage.FromBytes(await responder.Respond(caller, request.ToBytes(), Cancel)));

    /// <summary>Two sites as a world starts: A initialised and registering B, B seeded from A and open.</summary>
    private sealed class Pair : IAsyncDisposable
    {
        private Pair(Instance a, Instance b, EntityRef administrator)
        {
            A = a;
            B = b;
            Administrator = administrator;
        }

        public Instance A { get; }

        public Instance B { get; }

        public EntityRef Administrator { get; }

        public IPeerLink LinkFromBToA => new Link(A.Site, SiteB);

        public IPeerLink LinkFromAToB => new Link(B.Site, SiteA);

        public static async Task<Pair> Create()
        {
            var a = await Instance.Create(SiteA, "A", seed: 1);
            var b = await Instance.Create(SiteB, "B", seed: 2);
            var bootstrap = await a.Site.Initialise(Cancel);
            (await a.Site.RegisterPeer(bootstrap.Administrator, SiteB, Cancel)).AssertCommitted();
            await b.Site.LoadSeed((await a.Site.ExportSeed(Cancel)).Seed!, new Link(a.Site, SiteB), Cancel);
            Assert.Equal(RestorePhase.Open, (await b.Site.CompleteRestore(Cancel)).Phase);
            return new Pair(a, b, bootstrap.Administrator);
        }

        public async ValueTask DisposeAsync()
        {
            await A.DisposeAsync();
            await B.DisposeAsync();
        }
    }

    private sealed class Instance : IAsyncDisposable
    {
        private readonly ISiteDatabaseProvider _databases;
        private readonly SiteDatabase _database;
        private readonly Interleaving _interleaving;

        private Instance(ISiteDatabaseProvider databases, SiteDatabase database, EfSiteStore store, Interleaving interleaving, SiteService site, TestClock clock)
        {
            _databases = databases;
            _database = database;
            _interleaving = interleaving;
            Store = store;
            Site = site;
            Clock = clock;
        }

        public EfSiteStore Store { get; }

        public SiteService Site { get; }

        public TestClock Clock { get; }

        /// <summary>A site's service on a new database of the run's provider (<see cref="TestDatabases"/>).</summary>
        public static async Task<Instance> Create(SiteId site, string name, int seed)
        {
            var databases = TestDatabases.Provider;
            var instance = On(databases, await databases.Create(), site, name, seed);
            await instance.Store.CreateSchema(Cancel);
            return instance;
        }

        private static Instance On(ISiteDatabaseProvider databases, SiteDatabase database, SiteId site, string name, int seed)
        {
            var store = new EfSiteStore(ProductSite.SettingsOf(database));
            var clock = new TestClock(seed);
            var random = new TestRandom(seed);
            var environment = new SiteEnvironment(site, name, clock, clock, clock, new Version7IdentifierSource(clock, random), random)
            {
                PasswordIterations = 1_000,
            };
            var interleaving = new Interleaving(store);
            return new Instance(databases, database, store, interleaving, new SiteService(environment, interleaving), clock);
        }

        public Task<T> Read<T>(Func<ISiteReader, Task<T>> read) => Store.Read(read, Cancel);

        /// <summary>Runs <paramref name="step"/> against the store once the site's next plain read has returned.</summary>
        public void AfterNextRead(Func<ISiteStore, Task> step) => _interleaving.Arm(step);

        /// <summary>
        /// A new instance on a copy of this instance's whole database, as a backup restored there would be,
        /// with a service of its own whose clock and chance come from <paramref name="seed"/>.
        /// </summary>
        public async Task<Instance> Copy(SiteId site, string name, int seed)
        {
            var snapshot = await _databases.Snapshot(_database);
            await using (snapshot)
            {
                return On(_databases, await _databases.Restore(snapshot), site, name, seed);
            }
        }

        public ValueTask DisposeAsync() => _database.DisposeAsync();
    }

    /// <summary>A wall clock, the monotonic readings of the current boot and the flag, moved only by the test.</summary>
    private sealed class TestClock(int machine) : TimeProvider, IMonotonicClock, IClockSynchronisation
    {
        private DateTimeOffset _wall = Start;
        private TimeSpan _sinceBoot;
        private int _boots;

        public BootId CurrentBoot => new(new Guid(machine, (short)_boots, 1, [0xb0, 0, 0, 0, 0, 0, 0, 1]));

        public TimeSpan SinceBootIncludingSuspend => _sinceBoot;

        public TimeSpan SinceBootAwake => _sinceBoot;

        public bool IsSynchronised { get; set; } = true;

        public override DateTimeOffset GetUtcNow() => _wall;

        public void Advance(TimeSpan duration)
        {
            _wall += duration;
            _sinceBoot += duration;
        }

        public void JumpWall(TimeSpan offset) => _wall += offset;

        public void Reboot(TimeSpan downtime)
        {
            _wall += downtime;
            _sinceBoot = TimeSpan.Zero;
            _boots++;
        }
    }

    private sealed class TestRandom(int seed) : IRandomSource
    {
        private readonly Random _random = new(seed);

        public void Fill(Span<byte> destination) => _random.NextBytes(destination);
    }

    private sealed class Link(SiteService peer, SiteId caller) : IPeerLink
    {
        public Action? BeforeSend { get; init; }

        public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken)
        {
            BeforeSend?.Invoke();
            return await peer.Respond(caller, request, cancellationToken);
        }
    }

    /// <summary>A link that delivers one change with its payload rewritten.</summary>
    private sealed class Tampering(SiteService peer, SiteId caller, ChangeId target, Action<JsonObject> rewrite) : IPeerLink
    {
        public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken)
        {
            var answer = await peer.Respond(caller, request, cancellationToken);
            if (ReplicationMessage.FromBytes(answer) is not ChangesAnswer changes)
            {
                return answer;
            }

            return (changes with { Changes = [.. changes.Changes.Select(c => c.Id == target ? c with { Payload = Rewritten(c.Payload!) } : c)] }).ToBytes();
        }

        private string Rewritten(string payload)
        {
            var json = JsonNode.Parse(payload)!.AsObject();
            Assert.True(json.ContainsKey("Name"), payload);
            rewrite(json);
            return json.ToJsonString();
        }
    }

    /// <summary>A store that runs one step of the test's between a plain read of the site and what follows it.</summary>
    private sealed class Interleaving(ISiteStore inner) : ISiteStore
    {
        private Func<ISiteStore, Task>? _next;

        public ISequenceAllocator Transactions => inner.Transactions;

        public void Arm(Func<ISiteStore, Task> step) => _next = step;

        public Task CreateSchema(CancellationToken cancellationToken) => inner.CreateSchema(cancellationToken);

        public Task<LogTruncation> TruncateLog(CancellationToken cancellationToken) => inner.TruncateLog(cancellationToken);

        public async Task<T> Read<T>(Func<ISiteReader, Task<T>> read, CancellationToken cancellationToken)
        {
            var result = await inner.Read(read, cancellationToken);
            if (Interlocked.Exchange(ref _next, null) is { } step)
            {
                await step(inner);
            }

            return result;
        }

        public Task<T> ReadConsistent<T>(Func<ISiteReader, Task<T>> read, CancellationToken cancellationToken) =>
            inner.ReadConsistent(read, cancellationToken);
    }

    /// <summary>A write of the test's own, committed under the exclusion.</summary>
    private sealed class Rewrite(Func<ISiteWriter, Task> write) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            await write(writer);
            return TransactionEnd<bool>.Committed(true, null);
        }
    }

    private sealed class AbandonAfter(int count) : IBatchObserver
    {
        public void Judged(int judged, int total)
        {
            if (judged >= count)
            {
                throw new AbandonedException();
            }
        }
    }

    private sealed class AbandonedException : Exception;
}
