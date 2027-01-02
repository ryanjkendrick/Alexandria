using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Seeds;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// I-10 and I-3 driven directly on two site services, for what the specification tests cannot reach:
// the two sentences decision 92 added to I-3; a change buffered or rejected at the position a report
// names; a row pruned there; a local write that commits between the peer's report and the comparison;
// a pull of a stream asked with no handshake before it; a received cursor that keeps no identifier,
// as one written before identifiers were kept; which instance of the peer is heard of a stream the
// instance does not write under, asked for a batch either way and at a load (decision 97); and, from
// the review of P1A-0 and finding 162 (decision 98), a batch answered after the instance stopped, the
// merge of the sender's own report before it is judged, the refusal an instance gone back gives, the
// comparisons made as a mark is taken and at an enabling, the registration at an enabling, and the
// seed an instance gone back does not give.
public sealed class GoneBackDirectTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // I-3, first sentence: the received sequence a fence is set from counts what the transaction in
    // hand has admitted of that stream, without a gap above the cursor, before the cursor moves.
    [Fact]
    public async Task A_fence_set_in_a_transaction_counts_what_it_has_admitted_of_the_stream()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        await b.PullFrom(a);
        var stream = (await a.Read(r => r.Counter(default)))!.Stream!.Value;
        var held = (await b.Read(r => r.Cursor(stream, default)))!.ReceivedSequence;
        var last = (await a.Read(r => r.Changes(default))).Last(c => c.Coordinates.Stream == stream).ToEnvelope();

        var seen = await b.Store.Transactions.Run(new Admitting(stream, Next(last, held.Value + 1), Next(last, held.Value + 3)), Cancel);

        Assert.Equal((held, new Sequence(held.Value + 1), new Sequence(held.Value + 1)), seen);
    }

    // I-3, second sentence: a transaction that would commit a fence below the received cursor beside
    // it is refused at its commit, and keeps nothing.
    [Fact]
    public async Task No_transaction_commits_a_fence_below_the_received_cursor_beside_it()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        await b.PullFrom(a);
        var stream = (await a.Read(r => r.Counter(default)))!.Stream!.Value;
        var held = (await b.Read(r => r.Cursor(stream, default)))!.ReceivedSequence;
        AssertSetup(held.Value > 1, "B to have received A's stream");

        var below = new Sequence(held.Value - 1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => b.Store.Transactions.Run(new Retiring(stream, below), Cancel));

        var row = Assert.Single(await b.Read(r => r.Sites(default)), s => s.Id == DirectSite.SiteA);
        Assert.False(row.RetiredIncarnations.ContainsKey(stream.Incarnation));
    }

    // I-3, second sentence, at the instance's own stream: what it has received of it is what it wrote
    // (finding 160).
    [Fact]
    public async Task No_transaction_commits_a_fence_of_the_instances_own_incarnation_below_its_head()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        var counter = (await a.Read(r => r.Counter(default)))!;

        await Assert.ThrowsAsync<InvalidOperationException>(() => a.Store.Transactions.Run(new Retiring(counter.Stream!.Value, new Sequence(counter.Head.Value - 1)), Cancel));
        Assert.DoesNotContain((await a.Site.ObserveReport(Cancel)).Alerts, x => x.Kind == SiteAlertKind.SelfFenced);

        await a.Store.Transactions.Run(new Retiring(counter.Stream!.Value, counter.Head), Cancel);
        Assert.Contains((await a.Site.ObserveReport(Cancel)).Alerts, x => x.Kind == SiteAlertKind.SelfFenced);
    }

    // I-8 and I-10: an instance that fenced itself and then finds that it has gone back raises both
    // alerts, since each stands for good (finding 159).
    [Fact]
    public async Task An_instance_fenced_and_then_gone_back_raises_both_alerts()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await using var backup = await a.Backup();
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        await b.PullFrom(a);
        await backup.Site.Start(Cancel);
        var counter = (await backup.Read(r => r.Counter(default)))!;
        await backup.Store.Transactions.Run(new Retiring(counter.Stream!.Value, counter.Head), Cancel);

        Assert.Equal(ExchangeOutcome.GoneBack, (await backup.PullFrom(b)).Outcome);

        var alerts = (await backup.Site.ObserveReport(Cancel)).Alerts.Select(x => x.Kind).ToList();
        Assert.Single(alerts, SiteAlertKind.GoneBack);
        Assert.Single(alerts, SiteAlertKind.SelfFenced);
    }

    // I-10: a change buffered, or rejected, at the position the peer's cursor reached is the change the
    // origin holds there, and the cursor keeps its identifier: neither side stops in either direction.
    // Once the origin is put back and writes another change there, the same report stops it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_change_buffered_or_rejected_at_the_reported_position_is_named_by_its_identifier(bool buffered)
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        var earlierWrite = (await a.Site.CreateProject(admin, "p0", "P", Cancel)).Changes;
        await b.PullFrom(a);
        await using var backup = await a.Backup();
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        var stream = (await a.Read(r => r.Counter(default)))!.Stream!.Value;
        var head = (await a.Read(r => r.Counter(default)))!.Head;
        var atHead = (await a.Read(r => r.ChangeAt(new Coordinates(stream.Site, stream.Incarnation, head), default)))!;
        var earlier = earlierWrite.First(c => c.EntityType == atHead.EntityType);

        // Buffered: the change waits for an entity that never comes. Rejected: it creates, under its
        // own coordinates, a row B holds already from an earlier change (D-7 case 3).
        var spoilt = new RewritingLink(new DirectLink(a.Site, DirectSite.SiteB), c => c.Id == atHead.Id
            ? buffered
                ? c with { Dependencies = c.Dependencies.Add(new EntityRef(EntityKind.Project, new EntityId(Guid.Parse("01900000-0000-7000-8000-0000000f00aa")))) }
                : c with { EntityId = earlier.EntityId, Payload = earlier.Payload, Dependencies = earlier.Dependencies }
            : c);
        var pulled = await b.Site.Pull(DirectSite.SiteA, spoilt, Cancel);
        var judged = Assert.Single(pulled.Delivered, d => d.Id == atHead.Id);
        AssertSetup(buffered ? judged.Buffered is not null : judged.Disposition?.Kind == DispositionKind.Rejected, $"the change at A's head to be {(buffered ? "buffered" : "rejected")} at B ({judged.Disposition})");
        var cursor = (await b.Read(r => r.Cursor(stream, default)))!;
        Assert.Equal((head, atHead.Id), (cursor.ReceivedSequence, cursor.ReceivedChangeId));

        Assert.Equal(ExchangeOutcome.Completed, (await a.PullFrom(b)).Outcome);
        Assert.Equal(ExchangeOutcome.Completed, (await b.PullFrom(a)).Outcome);
        Assert.False(await GoneBack(a));
        Assert.False(await GoneBack(b));

        // A put back, writing another change at the same position, is shown by the same report.
        await backup.Site.Start(Cancel);
        (await backup.Site.CreateProject(admin, "p2", "Q", Cancel)).AssertCommitted();
        AssertSetup((await backup.Read(r => r.Counter(default)))!.Head == head, "the put-back instance to write at the same position");
        Assert.Equal(ExchangeOutcome.GoneBack, (await backup.PullFrom(b)).Outcome);
        Assert.True(await GoneBack(backup));
        Assert.False(await GoneBack(b));
    }

    // I-10: where the instance no longer holds a row at the position a report names, nothing is
    // concluded: the origin pruned the change at its head that its peer reports.
    [Fact]
    public async Task A_row_pruned_at_the_reported_position_stops_neither_side()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        await Settle(a, b);
        Advance(TimeSpan.FromDays(91), a, b);
        await Settle(a, b);
        await a.Site.PruneChangeLog(Cancel);
        var counter = (await a.Read(r => r.Counter(default)))!;
        AssertSetup(
            await a.Read(r => r.ChangeAt(new Coordinates(counter.Stream!.Value.Site, counter.Stream!.Value.Incarnation, counter.Head), default)) is null,
            "A to have pruned the change at its head");
        AssertSetup((await b.Read(r => r.Cursor(counter.Stream!.Value, default)))!.ReceivedSequence == counter.Head, "B to have received A's stream to its head");

        Assert.Equal(ExchangeOutcome.Completed, (await a.PullFrom(b)).Outcome);
        Assert.Equal(ExchangeOutcome.Completed, (await b.PullFrom(a)).Outcome);
        Assert.False(await GoneBack(a));
        Assert.False(await GoneBack(b));
    }

    // I-10: the head the comparison reads is the one under the exclusion after the report arrived. A
    // local write of the puller commits while its request is with the peer, and the peer, pulling
    // meanwhile, receives it and reports it: the report is beyond the head the puller had when it asked,
    // and still no evidence that it went back.
    [Fact]
    public async Task A_local_write_committed_between_the_peers_report_and_the_comparison_stops_no_one()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        var meanwhile = new BeforeAnswerLink(new DirectLink(b.Site, DirectSite.SiteA), async () =>
        {
            (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
            await b.PullFrom(a);
        });

        var pulled = await a.Site.OpenPull(DirectSite.SiteB, meanwhile, Cancel);

        var head = (await a.Read(r => r.Counter(default)))!;
        AssertSetup((await b.Read(r => r.Cursor(head.Stream!.Value, default)))!.ReceivedSequence == head.Head, "B to have received the write made meanwhile");
        Assert.Equal(ExchangeOutcome.Completed, pulled.Outcome);
        Assert.False(await GoneBack(a));
    }

    // I-10 and I-9: a pull of a stream asked with no handshake before it judges for itself whether the
    // site takes part. One that has gone back asks nothing. One put back, asked with no handshake by
    // its peer from beyond what it has written, stops and serves nothing.
    [Fact]
    public async Task A_pull_of_a_stream_with_no_handshake_before_it_is_safe_on_either_side()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await using var backup = await a.Backup();
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        var stream = (await a.Read(r => r.Counter(default)))!.Stream!.Value;
        var through = new Sequence(long.MaxValue);

        // A pull of a stream alone, with no handshake: it names the change received, and nothing stops.
        var single = await b.Site.PullChanges(DirectSite.SiteA, new DirectLink(a.Site, DirectSite.SiteB), stream, through, null, null, null, Cancel);
        Assert.Equal(ExchangeOutcome.Completed, single.Outcome);
        Assert.NotEmpty(single.Delivered);
        Assert.False(await GoneBack(a));

        // The instance put back is asked by B, with no handshake, from beyond what it has written.
        await backup.Site.Start(Cancel);
        var counted = new BeforeAnswerLink(new DirectLink(backup.Site, DirectSite.SiteB), () => Task.CompletedTask);
        var asked = await b.Site.PullChanges(DirectSite.SiteA, counted, stream, through, null, null, null, Cancel);
        Assert.NotEqual(ExchangeOutcome.Completed, asked.Outcome);
        Assert.Empty(asked.Delivered);
        Assert.True(await GoneBack(backup));
        Assert.False(await GoneBack(b));

        // Having gone back, it asks nothing, with no handshake either.
        var bStream = (await b.Read(r => r.Counter(default)))!.Stream!.Value;
        var none = new BeforeAnswerLink(new DirectLink(b.Site, DirectSite.SiteA), () => Task.CompletedTask);
        var refused = await backup.Site.PullChanges(DirectSite.SiteB, none, bStream, through, null, null, null, Cancel);
        Assert.Equal(ExchangeOutcome.Unreachable, refused.Outcome);
        Assert.Equal(0, none.Asked);
    }

    // I-10 (decision 96): a received cursor that keeps no identifier, as one written before identifiers
    // were kept, is no evidence of another change at its sequence: an instance put back that wrote
    // another change there is not stopped by its report, in either direction, and neither is the peer.
    // Beyond the head the sequence alone is evidence: an instance put back below it stops, whichever
    // side asks.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_cursor_with_no_identifier_concludes_nothing_at_or_below_the_head_and_stops_above_it(bool puttBackPulls)
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await using var rewritten = await a.Backup();
        await using var behind = await a.Backup();
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        await b.PullFrom(a);
        var stream = (await a.Read(r => r.Counter(default)))!.Stream!.Value;
        await b.Store.Transactions.Run(new Rewrite(async w => await w.Put((await w.Cursor(stream, Cancel))! with { ReceivedChangeId = null }, Cancel)), Cancel);
        var received = (await b.Read(r => r.Cursor(stream, default)))!.ReceivedSequence;

        // Put back and rewritten to the same position: another change at the cursor, which names none.
        await rewritten.Site.Start(Cancel);
        (await rewritten.Site.CreateProject(admin, "p2", "Q", Cancel)).AssertCommitted();
        AssertSetup((await rewritten.Read(r => r.Counter(default)))!.Head == received, "the rewritten instance to have written to B's cursor exactly");
        Assert.Equal(ExchangeOutcome.Completed, (await b.PullFrom(rewritten)).Outcome);
        Assert.Equal(ExchangeOutcome.Completed, (await rewritten.PullFrom(b)).Outcome);
        Assert.False(await GoneBack(rewritten));
        Assert.False(await GoneBack(b));

        // Put back below the cursor: B has received more than it has written.
        await behind.Site.Start(Cancel);
        AssertSetup((await behind.Read(r => r.Counter(default)))!.Head < received, "the put-back instance to be behind what B received of its stream");
        var outcome = puttBackPulls ? (await behind.PullFrom(b)).Outcome : (await b.PullFrom(behind)).Outcome;
        Assert.Equal(puttBackPulls ? ExchangeOutcome.GoneBack : ExchangeOutcome.Unreachable, outcome);
        Assert.True(await GoneBack(behind));
        Assert.False(await GoneBack(b));
    }

    // I-10 (decision 96): a seed gives with each starting cursor the identifier of the change there,
    // and the seeded site keeps it. A site seeded from its peer, which receives nothing more, finds that
    // peer when it has gone back and written past the seed's head.
    [Fact]
    public async Task A_seeded_site_that_receives_nothing_more_finds_a_peer_put_back_that_wrote_past_the_seeds_head()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await using var putBack = await a.Backup();
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        var stream = (await a.Read(r => r.Counter(default)))!.Stream!.Value;
        var seedHead = (await a.Read(r => r.Counter(default)))!.Head;
        var atSeedHead = (await a.Read(r => r.ChangeAt(new Coordinates(stream.Site, stream.Incarnation, seedHead), default)))!;
        await using var seeded = await b.NewInstance();
        await seeded.Site.LoadSeed((await a.Site.ExportSeed(Cancel)).Seed!, new DirectLink(a.Site, DirectSite.SiteB), Cancel);
        AssertSetup((await seeded.Site.CompleteRestore(Cancel)).Phase == RestorePhase.Open, "the seeded instance to open");
        var cursor = (await seeded.Read(r => r.Cursor(stream, default)))!;
        Assert.Equal((seedHead, atSeedHead.Id), (cursor.ReceivedSequence, cursor.ReceivedChangeId));

        await putBack.Site.Start(Cancel);
        for (var i = 0; (await putBack.Read(r => r.Counter(default)))!.Head <= seedHead; i++)
        {
            (await putBack.Site.CreateProject(admin, $"q{i}", "Q", Cancel)).AssertCommitted();
        }

        Assert.Equal(ExchangeOutcome.GoneBack, (await putBack.PullFrom(seeded)).Outcome);
        Assert.True(await GoneBack(putBack));
        Assert.False(await GoneBack(seeded));
    }

    // I-10: the load of a seed compares what the exporter answers its call with "the change ... at the stream's log start", where the seed's
    // cursor has its log start (K-1): "the restore stops before it adopts". The seed is of before both sites were put back, and names a
    // change of B's in the place of which B has written, and A received, another since.
    // Catches: a load that compares nothing where what is loaded is a seed, so that B adopts, tells A of it, and goes on beside a log of
    // A's that has parted from its own.
    [Fact]
    public async Task A_seed_taken_before_both_sites_were_put_back_stops_at_its_load_before_it_adopts()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await using var aPutBack = await a.Backup();
        await using var bPutBack = await b.Backup();
        (await b.Site.CreateProject(admin, "x", "X", Cancel)).AssertCommitted();
        var written = (await b.Read(r => r.Counter(default)))!;
        var stream = written.Stream!.Value;
        await a.PullFrom(b);
        var seed = (await a.Site.ExportSeed(Cancel)).Seed!;
        var x = Assert.Single(SeedDocument.FromBytes(seed).StartingCursors, c => c.Stream == stream);

        await aPutBack.Site.Start(Cancel);
        await bPutBack.Site.Start(Cancel);
        (await bPutBack.Site.CreateProject(admin, "y", "Y", Cancel)).AssertCommitted();
        await aPutBack.PullFrom(bPutBack);
        var y = (await aPutBack.Read(r => r.Cursor(stream, default)))!;
        AssertSetup(x.Sequence == written.Head && y.ReceivedSequence == x.Sequence, "both histories to end at one sequence");
        AssertSetup(x.ChangeId is not null && y.ReceivedChangeId is not null && x.ChangeId != y.ReceivedChangeId, "the two to name different changes there");
        var before = (await aPutBack.Read(r => r.Sites(default)), await aPutBack.Read(r => r.Peers(default)), await aPutBack.Read(r => r.State(default)));

        await using var seeded = await bPutBack.NewInstance();
        var loaded = await seeded.Site.LoadSeed(seed, new DirectLink(aPutBack.Site, DirectSite.SiteB), Cancel);

        Assert.Equal((true, RestorePhase.Loaded, WriteRefusal.NotAdopted, null), (loaded.GoneBack, loaded.Phase, loaded.Refusal, loaded.Incarnation));
        Assert.Null((await seeded.Read(r => r.Counter(default)))!.Incarnation);
        Assert.True((await seeded.Site.CompleteRestore(new DirectLink(aPutBack.Site, DirectSite.SiteB), Cancel)).GoneBack);
        Assert.Equal(before.Item1, await aPutBack.Read(r => r.Sites(default)));
        Assert.Equal(before.Item2, await aPutBack.Read(r => r.Peers(default)));
        Assert.Equal(before.Item3, await aPutBack.Read(r => r.State(default)));
        Assert.False(await GoneBack(aPutBack));
    }

    // K-4 (decisions 95 and 96): A, backed up before it registered B, is restored rejoining with B out
    // of reach and opens degraded, waiting to register B. B's first answer registers it in the
    // handshake's own transaction, so that what the answer reports is recorded on the new row.
    [Fact]
    public async Task The_answer_that_registers_the_peer_a_restore_waits_for_is_recorded_on_its_row()
    {
        var (a, b, a2, _) = await RestoredBeforeRegistration();
        await using var siteA = a;
        await using var siteB = b;
        await using var restored = a2;

        Assert.Equal(ExchangeOutcome.Completed, (await restored.PullFrom(b)).Outcome);

        var row = Assert.Single(await restored.Read(r => r.Peers(default)), p => p.Site == DirectSite.SiteB);
        Assert.True(row.IsPeer);
        Assert.NotNull(row.LastSuccessAt);
        Assert.NotEmpty(row.LastReportedHeads);
        Assert.Null((await restored.Read(r => r.State(default)))!.PeerToRegister);
    }

    // K-4 (decision 96): an operator who registers by hand the peer a restore waits for ends the wait;
    // once that peer is deregistered, which it never answered, the site purges as one with no peer.
    [Fact]
    public async Task A_peer_registered_by_hand_ends_the_wait_and_once_deregistered_retention_purges()
    {
        var (a, b, a2, admin) = await RestoredBeforeRegistration();
        await using var siteA = a;
        await using var siteB = b;
        await using var restored = a2;
        var project = (await restored.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        var (page, _) = (await restored.Site.CreatePage(admin, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        (await restored.Site.Delete(admin, page, Cancel)).AssertCommitted();
        restored.Clock.Advance(TimeSpan.FromDays(91));
        AssertSetup((await restored.Site.RunRetention(Cancel)).Purged.Count == 0, "the waiting site to purge nothing");

        (await restored.Site.RegisterPeer(admin, DirectSite.SiteB, Cancel)).AssertCommitted();
        Assert.Null((await restored.Read(r => r.State(default)))!.PeerToRegister);
        (await restored.Site.DeregisterPeer(admin, DirectSite.SiteB, Cancel)).AssertCommitted();

        Assert.Contains(page, (await restored.Site.RunRetention(Cancel)).Purged);
    }

    // I-10 (decision 97): a responder's word that it holds another change, asked with no handshake
    // before it, is heard of the stream the instance writes under from any instance of the peer, and
    // of another stream of its own site only from the peer's current incarnation. Told of it by any
    // other, or by an answer that names no sender, the instance goes on and the batch completes empty.
    [Theory]
    [InlineData(false, Sender.Older, false)]
    [InlineData(false, Sender.None, false)]
    [InlineData(false, Sender.Current, true)]
    [InlineData(true, Sender.None, true)]
    public async Task A_word_of_another_change_is_heard_of_a_stream_not_written_under_only_from_the_peers_current_incarnation(
        bool writtenUnder, Sender sender, bool stops)
    {
        var (a, b, _) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        var stream = writtenUnder
            ? (await a.Read(r => r.Counter(default)))!.Stream!.Value
            : new OriginStream(DirectSite.SiteA, new IncarnationId(Guid.Parse("01900000-0000-7000-8000-0000000f00b1")));
        var link = new HoldsAnotherLink(await SenderOf(b, sender));

        var pulled = await a.Site.PullChanges(DirectSite.SiteB, link, stream, new Sequence(long.MaxValue), null, null, null, Cancel);

        Assert.Equal(stops ? ExchangeOutcome.GoneBack : ExchangeOutcome.Completed, pulled.Outcome);
        Assert.Empty(pulled.Delivered);
        Assert.Equal(stops, await GoneBack(a));
        var request = Assert.IsType<ChangesRequest>(ReplicationMessage.FromBytes(link.Asked!));
        Assert.Equal((await a.Read(r => r.Counter(default)))!.Incarnation, request.Reporter);

        // Decision 98: an instance known to be older of the peer, telling of another change of a
        // stream not written under, raises the alert that the stream has parted, at the sequence asked.
        await AssertParted(a, sender == Sender.Older ? new Coordinates(stream.Site, stream.Incarnation, request.After) : null);
    }

    // I-10 (decision 97), the responder's side: a restored instance asked for its own retired stream,
    // with no handshake, from a position where it holds another change than the request names, has
    // gone back where the puller is the peer's current incarnation; asked so by any other, or by a
    // request that names no sender, it goes on, serves nothing of that stream and says that it holds
    // another change there (decision 104).
    [Theory]
    [InlineData(Sender.Older, false)]
    [InlineData(Sender.None, false)]
    [InlineData(Sender.Current, true)]
    public async Task A_request_naming_another_change_of_a_stream_not_written_under_is_heard_only_from_the_peers_current_incarnation(Sender sender, bool stops)
    {
        var (a, b, _) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        var retired = (await b.Read(r => r.Counter(default)))!;
        await using var b2 = await b.Backup();
        await b2.Site.RestoreBackup(new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: false, StopBeforeReplay: false) { Peer = DirectSite.SiteA }, new DirectLink(a.Site, DirectSite.SiteB), Cancel);
        await b2.PullFrom(a);
        AssertSetup((await b2.Site.CompleteRestore(Cancel)).Phase == RestorePhase.Open, "B's restore to open");
        AssertSetup((await b2.Read(r => r.Counter(default)))!.Stream != retired.Stream, "B's restore to write under a new incarnation");

        var request = new ChangesRequest(b2.Clock.GetUtcNow(), retired.Stream!.Value, retired.Head, new Sequence(long.MaxValue), 10)
        {
            AfterChangeId = new ChangeId(Guid.Parse("01900000-0000-7000-8000-0000000f00b2")),
            Reporter = await SenderOf(a, sender),
        };
        var answer = ReplicationMessage.FromBytes(await b2.Site.Respond(DirectSite.SiteA, request.ToBytes(), Cancel));

        if (stops)
        {
            Assert.Equal(RefusalReason.NotServing, Assert.IsType<RefusedAnswer>(answer).Reason);
        }
        else
        {
            var changes = Assert.IsType<ChangesAnswer>(answer);
            Assert.Empty(changes.Changes);
            Assert.True(changes.HoldsAnother); // Decision 104: it says so, concluding nothing of itself.
        }

        Assert.Equal(stops, await GoneBack(b2));
        await AssertParted(b2, sender == Sender.Older ? new Coordinates(retired.Stream!.Value.Site, retired.Stream!.Value.Incarnation, retired.Head) : null);
    }

    // I-10 (decision 97), a load before its adoption: it writes under no incarnation, so the answer to
    // its incarnation call shows its loaded rows have gone back only where the instance that answers is
    // the peer's current incarnation. An older instance's answer, or one that names no sender, is no
    // evidence, and the restore adopts.
    [Theory]
    [InlineData(Sender.Older, false)]
    [InlineData(Sender.None, false)]
    [InlineData(Sender.Current, true)]
    public async Task A_load_hears_another_change_of_its_loaded_stream_only_from_the_peers_current_incarnation(Sender sender, bool stops)
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        await Settle(a, b);
        var loaded = (await a.Read(r => r.Counter(default)))!.Stream!.Value;
        await using var restored = await a.Backup();
        var forged = new ChangeId(Guid.Parse("01900000-0000-7000-8000-0000000f00b3"));
        var reporter = await SenderOf(b, sender);
        var link = new RewritingIncarnationsLink(new DirectLink(b.Site, DirectSite.SiteA), answer => answer with
        {
            Incarnations = [.. answer.Incarnations.Select(i => i.Stream == loaded ? i with { HeadChangeId = forged } : i)],
            Reporter = reporter,
        });

        var progress = await restored.Site.RestoreBackup(new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: false, StopBeforeReplay: true) { Peer = DirectSite.SiteB }, link, Cancel);

        Assert.Equal(stops, progress.GoneBack);
        Assert.Equal(stops, await GoneBack(restored));
        Assert.Equal(stops, (await restored.Read(r => r.Counter(default)))!.Incarnation is null);
    }

    // I-10 (finding 162): an instance that has gone back applies nothing of an exchange that was under
    // way when it stopped. A, put back, asks B for B's stream; before B answers, B pulls from A, whose
    // report shows A has gone back, and A stops. B's answer then arrives, and nothing of it is applied.
    [Fact]
    public async Task A_batch_answered_after_the_instance_stopped_is_not_applied()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        await using var putBack = await a.Backup();
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        await b.PullFrom(a);
        (await b.Site.CreateProject(admin, "q1", "Q", Cancel)).AssertCommitted();
        await putBack.Site.Start(Cancel);
        var streamB = (await b.Read(r => r.Counter(default)))!.Stream!.Value;
        var before = (await putBack.Read(r => r.Cursor(streamB, default)))?.ReceivedSequence;
        var link = new BeforeAnswerLink(new DirectLink(b.Site, DirectSite.SiteA), async () => await b.PullFrom(putBack));

        var pulled = await putBack.Site.PullChanges(DirectSite.SiteB, link, streamB, new Sequence(long.MaxValue), null, null, null, Cancel);

        AssertSetup(await GoneBack(putBack), "the instance put back to have stopped while its request was with B");
        Assert.Equal(ExchangeOutcome.Unreachable, pulled.Outcome);
        Assert.Empty(pulled.Delivered);
        Assert.Equal(before, (await putBack.Read(r => r.Cursor(streamB, default)))?.ReceivedSequence);
    }

    // I-10 (decision 97; the review of P1A-0): the sender is judged the peer's current incarnation once
    // what its own message says of incarnations is merged. B is restored as B#2; A's backup, taken
    // before A heard of B#2, is restored, and the answer to its incarnation call, from B#2, is the
    // first it hears of B#2. That answer names another change at the loaded stream, and the load stops.
    [Fact]
    public async Task The_answer_that_first_tells_of_the_peers_new_incarnation_is_heard_as_that_incarnations()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        await Settle(a, b);
        var loaded = (await a.Read(r => r.Counter(default)))!.Stream!.Value;
        await using var restored = await a.Backup();
        await using var b2 = await b.Backup();
        await b2.Site.RestoreBackup(new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: false, StopBeforeReplay: false) { Peer = DirectSite.SiteA }, new DirectLink(a.Site, DirectSite.SiteB), Cancel);
        await b2.PullFrom(a);
        AssertSetup((await b2.Site.CompleteRestore(Cancel)).Phase == RestorePhase.Open, "B#2 to open");
        var known = (await restored.Read(r => r.Find<SiteRow>(new EntityId(DirectSite.SiteB.Value), default)))!;
        AssertSetup(known.CurrentIncarnation != (await b2.Read(r => r.Counter(default)))!.Incarnation, "A's backup to know nothing of B#2");
        var forged = new ChangeId(Guid.Parse("01900000-0000-7000-8000-0000000f00b4"));
        var link = new RewritingIncarnationsLink(new DirectLink(b2.Site, DirectSite.SiteA), answer => answer with
        {
            Incarnations = [.. answer.Incarnations.Select(i => i.Stream == loaded ? i with { HeadChangeId = forged } : i)],
        });

        var progress = await restored.Site.RestoreBackup(new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: false, StopBeforeReplay: true) { Peer = DirectSite.SiteB }, link, Cancel);

        Assert.True(progress.GoneBack);
        Assert.True(await GoneBack(restored));
    }

    // I-10 (decision 97; the review of P1A-0): a sender whose own message reports its incarnation
    // retired, as a fenced instance's does, is not the peer's current incarnation, though this site
    // knew it as current until then. Its word of another change at the loaded stream is no evidence,
    // and the load adopts.
    [Fact]
    public async Task A_sender_that_reports_itself_retired_is_not_heard_as_the_peers_current_incarnation()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        await Settle(a, b);
        var loaded = (await a.Read(r => r.Counter(default)))!.Stream!.Value;
        var streamB = (await b.Read(r => r.Counter(default)))!.Stream!.Value;
        await using var restored = await a.Backup();
        var forged = new ChangeId(Guid.Parse("01900000-0000-7000-8000-0000000f00b5"));
        var link = new RewritingIncarnationsLink(new DirectLink(b.Site, DirectSite.SiteA), answer => answer with
        {
            Incarnations =
            [
                .. answer.Incarnations.Select(i =>
                    i.Stream == loaded ? i with { HeadChangeId = forged }
                    : i.Stream == streamB ? i with { IsCurrent = false, AdoptionHlc = null, Fence = i.Head }
                    : i),
            ],
        });

        var progress = await restored.Site.RestoreBackup(new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: false, StopBeforeReplay: true) { Peer = DirectSite.SiteB }, link, Cancel);

        Assert.False(progress.GoneBack);
        Assert.False(await GoneBack(restored));
        Assert.NotNull((await restored.Read(r => r.Counter(default)))!.Incarnation);
    }

    // I-10: an instance that has gone back takes part in no exchange, and answers every request, the
    // incarnation call and a batch alike, that it serves no one, which tells the caller nothing.
    [Fact]
    public async Task An_instance_gone_back_answers_every_request_that_it_serves_no_one()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        await using var putBack = await a.Backup();
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        await b.PullFrom(a);
        await putBack.Site.Start(Cancel);
        await b.PullFrom(putBack);
        AssertSetup(await GoneBack(putBack), "the instance put back to have stopped");
        var streamB = (await b.Read(r => r.Counter(default)))!.Stream!.Value;
        var now = b.Clock.GetUtcNow();

        var call = ReplicationMessage.FromBytes(await putBack.Site.Respond(DirectSite.SiteB, new IncarnationsRequest(now).ToBytes(), Cancel));
        var batch = ReplicationMessage.FromBytes(await putBack.Site.Respond(
            DirectSite.SiteB, new ChangesRequest(now, streamB, Sequence.Zero, new Sequence(long.MaxValue), 10).ToBytes(), Cancel));

        Assert.Equal(RefusalReason.NotServing, Assert.IsType<RefusedAnswer>(call).Reason);
        Assert.Equal(RefusalReason.NotServing, Assert.IsType<RefusedAnswer>(batch).Reason);
        Assert.Equal(ExchangeOutcome.Unreachable, (await b.PullFrom(putBack)).Outcome);
    }

    // I-10 (decisions 94 and 97; the review of P1A-0): the answer to the call an enabling makes is
    // compared with the site's log before anything else it brings is used. A is restored isolated with
    // B out of reach, and enabled: B's answer names another change at the loaded stream, and the
    // enabling stops where it stands, before any exchange.
    [Fact]
    public async Task An_enabling_whose_answer_shows_the_loaded_rows_have_gone_back_stops()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        await Settle(a, b);
        var loaded = (await a.Read(r => r.Counter(default)))!.Stream!.Value;
        await using var restored = await a.Backup();
        var isolated = await restored.Site.RestoreBackup(new RestoreOptions(Rejoin: false, OpenDegradedIfUnreachable: false, StopBeforeReplay: false) { Peer = DirectSite.SiteB }, new Unanswered(), Cancel);
        AssertSetup(isolated.Mode == ServiceMode.OpenIsolated, $"the restore to open isolated ({isolated.Phase}, {isolated.Mode})");

        var enabled = await restored.Site.EnableReplication(ForgingAt(b, loaded), Cancel);

        Assert.True(enabled.GoneBack);
        Assert.True(await GoneBack(restored));
        Assert.Equal(RestorePhase.Replaying, (await restored.Read(r => r.State(default)))!.RestorePhase);
    }

    // I-10 (decision 94; the review of P1A-0): the answer from which a restore whose peer was out of
    // reach at its adoption takes its mark is compared with the site's log first. A is restored,
    // rejoining, with B out of reach; completed once B answers, the answer names another change at the
    // loaded stream, and the restore stops before it takes the mark.
    [Fact]
    public async Task A_mark_taken_from_an_answer_that_shows_the_loaded_rows_have_gone_back_is_not_taken()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        await Settle(a, b);
        var loaded = (await a.Read(r => r.Counter(default)))!.Stream!.Value;
        await using var restored = await a.Backup();
        await restored.Site.RestoreBackup(new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: false, StopBeforeReplay: true) { Peer = DirectSite.SiteB }, new Unanswered(), Cancel);
        AssertSetup((await restored.Read(r => r.State(default)))!.MarkPending, "the restore's mark to be pending");

        var completed = await restored.Site.CompleteRestore(ForgingAt(b, loaded), Cancel);

        Assert.True(completed.GoneBack);
        Assert.True(await GoneBack(restored));
        Assert.True((await restored.Read(r => r.State(default)))!.MarkPending);
    }

    // K-4 (decision 95): enabling after an isolated restore registers the peer that answers the call
    // it makes, where the site's rows hold no row for it, a restore pointed at no peer included. The
    // two sites were initialised apart, so that B holds A's stream from its start; A's backup is taken
    // before they registered each other.
    [Fact]
    public async Task Enabling_registers_the_peer_that_answers_where_the_rows_hold_no_row_for_it()
    {
        await using var a = await DirectSite.Create(DirectSite.SiteA, "A", 1);
        await using var b = await DirectSite.Create(DirectSite.SiteB, "B", 2);
        var adminA = (await a.Site.Initialise(Cancel)).Administrator;
        var adminB = (await b.Site.Initialise(Cancel)).Administrator;
        await using var before = await a.Backup();
        (await a.Site.RegisterPeer(adminA, DirectSite.SiteB, Cancel)).AssertCommitted();
        (await b.Site.RegisterPeer(adminB, DirectSite.SiteA, Cancel)).AssertCommitted();
        await Settle(a, b);
        var link = new DirectLink(b.Site, DirectSite.SiteA);
        var isolated = await before.Site.RestoreBackup(new RestoreOptions(Rejoin: false, OpenDegradedIfUnreachable: false, StopBeforeReplay: false), link, Cancel);
        AssertSetup(isolated.Mode == ServiceMode.OpenIsolated, $"the restore to open isolated ({isolated.Phase}, {isolated.Mode})");
        AssertSetup((await before.Read(r => r.Peers(default))).Count == 0 && (await before.Read(r => r.State(default)))!.PeerToRegister is null, "the restore to hold no row for B and wait for no peer");

        var enabled = await before.Site.EnableReplication(link, Cancel);

        Assert.Null(enabled.Refusal);
        Assert.False(enabled.PrunedHistory);
        var row = Assert.Single(await before.Read(r => r.Peers(default)));
        Assert.Equal(DirectSite.SiteB, row.Site);
        Assert.True(row.IsPeer);
    }

    // I-10 (decision 95): an instance that has gone back gives no seed, which would carry the state its
    // peer has passed to that peer: the export is refused as read-only because it has gone back.
    [Fact]
    public async Task An_instance_gone_back_gives_no_seed()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        await using var putBack = await a.Backup();
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        await b.PullFrom(a);
        await putBack.Site.Start(Cancel);
        await b.PullFrom(putBack);
        AssertSetup(await GoneBack(putBack), "the instance put back to have stopped");

        var export = await putBack.Site.ExportSeed(Cancel);

        Assert.Null(export.Seed);
        Assert.Equal(WriteRefusal.ReadOnlyBecause(ReadOnlyCause.GoneBack), export.Refusal);
    }

    // I-10 (decision 98): of a stream of its own site that it does not write under, an instance asks an
    // older instance of its peer for nothing, in a handshake's selection, and admits nothing from one,
    // in a batch asked with no handshake, until the peer's current incarnation has reported to it. B is
    // restored beside its running instance; A's backup, which knows B#2, is restored after A wrote a
    // project that only the older B received. Once B#2 has reported, holding no more of A's old stream
    // than the restore does, the older B is asked as before and what it holds beyond is taken.
    [Fact]
    public async Task Nothing_of_a_stream_not_written_under_is_asked_of_or_taken_from_an_older_instance_before_the_current_one_reports()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        await Settle(a, b);
        await using var b2 = await b.Backup();
        await b2.Site.RestoreBackup(new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: false, StopBeforeReplay: false) { Peer = DirectSite.SiteA }, new DirectLink(a.Site, DirectSite.SiteB), Cancel);
        await b2.PullFrom(a);
        AssertSetup((await b2.Site.CompleteRestore(Cancel)).Phase == RestorePhase.Open, "B#2 to open");
        var oldA = (await a.Read(r => r.Counter(default)))!.Stream!.Value;
        await using var restored = await a.Backup();
        (await a.Site.CreateProject(admin, "p2", "Q", Cancel)).AssertCommitted();
        await b.PullFrom(a);
        var older = new DirectLink(b.Site, DirectSite.SiteA);
        await restored.Site.RestoreBackup(new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: false, StopBeforeReplay: true) { Peer = DirectSite.SiteB }, older, Cancel);
        var loaded = (await restored.Read(r => r.Cursor(oldA, default)))!.ReceivedSequence;
        AssertSetup((await b.Read(r => r.Cursor(oldA, default)))!.ReceivedSequence > loaded, "the older B to hold more of A's old stream than the restore");

        var handshake = await restored.Site.OpenPull(DirectSite.SiteB, older, Cancel);
        var batch = await restored.Site.PullChanges(DirectSite.SiteB, older, oldA, new Sequence(long.MaxValue), null, null, null, Cancel);

        Assert.Equal(ExchangeOutcome.Completed, handshake.Outcome);
        Assert.DoesNotContain(handshake.Streams, s => s.Stream == oldA);
        Assert.Equal(ExchangeOutcome.Completed, batch.Outcome);
        Assert.Empty(batch.Delivered);
        Assert.Equal(loaded, (await restored.Read(r => r.Cursor(oldA, default)))!.ReceivedSequence);

        Assert.Equal(ExchangeOutcome.Completed, (await restored.PullFrom(b2)).Outcome);
        Assert.Contains((await restored.Site.OpenPull(DirectSite.SiteB, older, Cancel)).Streams, s => s.Stream == oldA);
        Assert.NotEmpty((await restored.Site.PullChanges(DirectSite.SiteB, older, oldA, new Sequence(long.MaxValue), null, null, null, Cancel)).Delivered);
    }

    // I-10 (decision 98): the alert of a parted stream is site-local, stands for good, and is kept
    // through a restore of a backup; a seed carries none. A is told by an older instance of B of another
    // change of a stream of A's that it does not write under, is backed up, and the backup restored;
    // a seed of A rebuilds B.
    [Fact]
    public async Task The_alert_of_a_parted_stream_is_kept_by_a_restore_and_not_carried_by_a_seed()
    {
        var (a, b, _) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        var stream = new OriginStream(DirectSite.SiteA, new IncarnationId(Guid.Parse("01900000-0000-7000-8000-0000000f00b7")));
        await a.Site.PullChanges(DirectSite.SiteB, new HoldsAnotherLink(await SenderOf(b, Sender.Older)), stream, new Sequence(long.MaxValue), null, null, null, Cancel);
        var told = new Coordinates(stream.Site, stream.Incarnation, Sequence.Zero);
        await AssertParted(a, told);
        await using var restored = await a.Backup();
        await using var seeded = await b.NewInstance();

        await restored.Site.RestoreBackup(new RestoreOptions(Rejoin: false, OpenDegradedIfUnreachable: false, StopBeforeReplay: false) { Peer = DirectSite.SiteB }, new Unanswered(), Cancel);
        await seeded.Site.LoadSeed((await a.Site.ExportSeed(Cancel)).Seed!, new DirectLink(a.Site, DirectSite.SiteB), Cancel);

        await AssertParted(restored, told);
        await AssertParted(seeded, null);
    }

    /// <summary>A link to <paramref name="peer"/> whose answers to the incarnation call name another change at the head of <paramref name="stream"/>.</summary>
    private static RewritingIncarnationsLink ForgingAt(DirectSite peer, OriginStream stream) =>
        new(new DirectLink(peer.Site, DirectSite.SiteA), answer => answer with
        {
            Incarnations = [.. answer.Incarnations.Select(i => i.Stream == stream ? i with { HeadChangeId = new ChangeId(Guid.Parse("01900000-0000-7000-8000-0000000f00b6")) } : i)],
        });

    /// <summary>
    /// Two sites as a world starts, A backed up before it registered B; and that backup restored
    /// rejoining, pointed at B, with B out of reach, opened degraded on the operator's acknowledgement.
    /// </summary>
    private static async Task<(DirectSite A, DirectSite B, DirectSite Restored, EntityRef Administrator)> RestoredBeforeRegistration()
    {
        var a = await DirectSite.Create(DirectSite.SiteA, "A", 1);
        var b = await DirectSite.Create(DirectSite.SiteB, "B", 2);
        var bootstrap = await a.Site.Initialise(Cancel);
        var before = await a.Backup();
        (await a.Site.RegisterPeer(bootstrap.Administrator, DirectSite.SiteB, Cancel)).AssertCommitted();
        await b.Site.LoadSeed((await a.Site.ExportSeed(Cancel)).Seed!, new DirectLink(a.Site, DirectSite.SiteB), Cancel);
        AssertSetup((await b.Site.CompleteRestore(Cancel)).Phase == RestorePhase.Open, "B to open");

        var outOfReach = new BeforeAnswerLink(new Unanswered(), () => Task.CompletedTask);
        await before.Site.RestoreBackup(new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: true, StopBeforeReplay: false) { Peer = DirectSite.SiteB }, outOfReach, Cancel);
        var opened = await before.Site.CompleteRestore(outOfReach, Cancel);
        AssertSetup(opened.Mode == ServiceMode.OpenDegraded, $"the restore to open degraded ({opened.Phase}, {opened.Mode})");
        AssertSetup((await before.Read(r => r.State(default)))!.PeerToRegister == DirectSite.SiteB, "the restore to wait to register B");
        AssertSetup((await before.Read(r => r.Peers(default))).Count == 0, "the restore to hold no row for B");
        return (a, b, before, bootstrap.Administrator);
    }

    private static ChangeEnvelope Next(ChangeEnvelope like, long sequence) =>
        WireChange.Of(like) is var wire
            ? (wire with
            {
                Id = new ChangeId(Guid.Parse($"01900000-0000-7000-8000-{sequence:x12}")),
                Coordinates = like.Coordinates with { Sequence = new Sequence(sequence) },
            }).ToEnvelope()
            : like;

    /// <summary>Which instance of the peer a message says it comes from.</summary>
    public enum Sender
    {
        /// <summary>The peer's current incarnation.</summary>
        Current,

        /// <summary>An incarnation of the peer this site does not know as current, as an older instance's.</summary>
        Older,

        /// <summary>None, as from a build before messages named it.</summary>
        None,
    }

    private static async Task<IncarnationId?> SenderOf(DirectSite peer, Sender sender) => sender switch
    {
        Sender.Current => (await peer.Read(r => r.Counter(default)))!.Incarnation,
        Sender.Older => new IncarnationId(Guid.Parse("01900000-0000-7000-8000-0000000f00b0")),
        _ => null,
    };

    /// <summary>The alert of a parted stream at <paramref name="site"/>: one, naming the peer and the position given, or none.</summary>
    private static async Task AssertParted(DirectSite site, Coordinates? position)
    {
        var alerts = (await site.Site.ObserveReport(Cancel)).Alerts.Where(x => x.Kind == SiteAlertKind.StreamParted).ToList();
        if (position is null)
        {
            Assert.Empty(alerts);
            return;
        }

        var alert = Assert.Single(alerts);
        Assert.Equal(position, alert.Position);
        Assert.NotEqual(site.Site.Environment.Site, alert.Origin);
    }

    private static async Task<bool> GoneBack(DirectSite site) => (await site.Read(r => r.State(default)))?.GoneBack ?? false;

    private static async Task Settle(DirectSite a, DirectSite b)
    {
        for (var round = 0; round < 3; round++)
        {
            await a.PullFrom(b);
            await b.PullFrom(a);
        }
    }

    private static void Advance(TimeSpan duration, params DirectSite[] sites)
    {
        foreach (var site in sites)
        {
            site.Clock.Advance(duration);
        }
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");

    /// <summary>Notes changes of a stream as admitted, reading how far the stream counts as received before, after the first and after the second; keeps nothing.</summary>
    private sealed class Admitting(OriginStream stream, ChangeEnvelope following, ChangeEnvelope afterGap) : ISiteTransaction<(Sequence, Sequence, Sequence)>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<(Sequence, Sequence, Sequence)>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            var context = new ApplyContext(writer, counter!, cancellationToken) { Fetched = stream };
            var before = await context.Received(stream);
            await context.Admitted(following);
            var after = await context.Received(stream);
            await context.Admitted(afterGap);
            return TransactionEnd<(Sequence, Sequence, Sequence)>.RolledBack((before, after, await context.Received(stream)));
        }
    }

    /// <summary>Retires the stream's incarnation at its origin's site row with the fence given, and commits.</summary>
    private sealed class Retiring(OriginStream stream, Sequence fence) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            var row = (await writer.Sites(cancellationToken)).Single(s => s.Id == stream.Site);
            writer.Replace(row with
            {
                RetiredIncarnations = new ValueMap<IncarnationId, Sequence>(row.RetiredIncarnations.Append(KeyValuePair.Create(stream.Incarnation, fence))),
            });
            return TransactionEnd<bool>.Committed(true, null);
        }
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

    /// <summary>A link whose answers of changes have each change rewritten as the test says.</summary>
    private sealed class RewritingLink(IPeerLink inner, Func<WireChange, WireChange> rewrite) : IPeerLink
    {
        public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken)
        {
            var answer = await inner.Send(request, cancellationToken);
            return answer is not null && ReplicationMessage.FromBytes(answer) is ChangesAnswer changes
                ? (changes with { Changes = [.. changes.Changes.Select(rewrite)] }).ToBytes()
                : answer;
        }
    }

    /// <summary>A link that answers every request for changes with the word that the responder holds another change there, from the sender given; it keeps the last request.</summary>
    private sealed class HoldsAnotherLink(IncarnationId? sender) : IPeerLink
    {
        public byte[]? Asked { get; private set; }

        public Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken)
        {
            Asked = request;
            var asked = (ChangesRequest)ReplicationMessage.FromBytes(request);
            return Task.FromResult<byte[]?>(new ChangesAnswer(asked.WallClock, asked.Stream, []) { HoldsAnother = true, Reporter = sender }.ToBytes());
        }
    }

    /// <summary>A link whose answers to the incarnation call are rewritten as the test says.</summary>
    private sealed class RewritingIncarnationsLink(IPeerLink inner, Func<IncarnationsAnswer, IncarnationsAnswer> rewrite) : IPeerLink
    {
        public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken)
        {
            var answer = await inner.Send(request, cancellationToken);
            return answer is not null && ReplicationMessage.FromBytes(answer) is IncarnationsAnswer incarnations ? rewrite(incarnations).ToBytes() : answer;
        }
    }

    /// <summary>A link through which nothing is ever answered: the peer is out of reach.</summary>
    private sealed class Unanswered : IPeerLink
    {
        public Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);
    }

    /// <summary>A link that runs an action before each request reaches the peer, and counts the requests.</summary>
    private sealed class BeforeAnswerLink(IPeerLink inner, Func<Task> before) : IPeerLink
    {
        public int Asked { get; private set; }

        public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken)
        {
            Asked++;
            await before();
            return await inner.Send(request, cancellationToken);
        }
    }
}
