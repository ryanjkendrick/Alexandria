using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Seeds;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// K-1 and I-10 (decision 122): where each stream's log starts, at a site driven directly. Each place that compares what the peer
// names with what the site holds, one by one; each place that gives a change's identifier where its row is pruned; and that the log
// start is written with what is pruned, or neither.
public sealed class LogStartDirectTests
{
    private const int BoundedPart = 2;

    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);
    private static readonly ChangeId AnotherChange = new(Guid.Parse("01900000-0000-7000-8000-0000000f0122"));

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>What the peer names of A's stream, which A has pruned to its head.</summary>
    public enum Word
    {
        /// <summary>Another change, at the sequence of A's log start: A has gone back.</summary>
        AnotherAtTheLogStart,

        /// <summary>The change A pruned there.</summary>
        TheOneAtTheLogStart,

        /// <summary>The sequence and no change, as a cursor that kept none: no evidence.</summary>
        NoneAtTheLogStart,

        /// <summary>Another change, one below: A holds nothing there to compare it with.</summary>
        AnotherBelowTheLogStart,
    }

    public static TheoryData<Word> Words { get; } = [.. Enum.GetValues<Word>()];

    // ---- Each place that compares ----------------------------------------------------------------------

    // Every test of this section catches: the rows alone asked at its place; the log start one off, either way; an identifier that is
    // absent taken for another; the change beside the last one pruned kept.

    [Theory]
    [MemberData(nameof(Words))]
    public async Task The_puller_compares_the_answer_to_its_handshake_with_its_log_start(Word word)
    {
        await using var w = await World.Create(word);

        var pulled = await w.A.Site.OpenPull(DirectSite.SiteB, w.ToB, Cancel);

        Assert.Equal(word == Word.AnotherAtTheLogStart ? ExchangeOutcome.GoneBack : ExchangeOutcome.Completed, pulled.Outcome);
        await AssertGoneBackBy(w.A, word);
    }

    [Theory]
    [MemberData(nameof(Words))]
    public async Task The_responder_compares_a_handshake_with_its_log_start(Word word)
    {
        await using var w = await World.Create(word);

        var pulled = await w.B.Site.OpenPull(DirectSite.SiteA, w.ToA, Cancel);

        Assert.Equal(word == Word.AnotherAtTheLogStart ? ExchangeOutcome.Unreachable : ExchangeOutcome.Completed, pulled.Outcome);
        await AssertGoneBackBy(w.A, word);
    }

    [Theory]
    [MemberData(nameof(Words))]
    public async Task The_responder_compares_a_request_for_changes_with_its_log_start(Word word)
    {
        await using var w = await World.Create(word);

        await w.B.Site.PullChanges(DirectSite.SiteA, w.ToA, w.Stream, new Sequence(long.MaxValue), null, null, null, Cancel);

        await AssertGoneBackBy(w.A, word);
    }

    // I-10 (decision 104): asked for a stream of its own site that it does not write under, by an instance that is not the peer's current
    // one as it knows it, the responder concludes nothing of itself; it "serves nothing of the stream and says that it holds another
    // change there". One it knows to be an older instance has shown that the stream has parted, and the alert names it (decision 98).
    // Catches: that second comparison made on the rows alone: the puller is answered with nothing and never told why.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_responder_says_that_it_holds_another_change_at_its_log_start_to_an_instance_that_is_not_the_peers_current_one(bool named)
    {
        await using var w = await World.Create(Word.TheOneAtTheLogStart);
        await using var restored = await w.A.Backup();
        await restored.Site.RestoreBackup(Options(rejoin: true), w.ToB, Cancel);
        await restored.PullFrom(w.B);
        AssertSetup((await restored.Site.CompleteRestore(w.ToB, Cancel)).Phase == RestorePhase.Open, "the restore to open");
        var start = (await restored.Read(r => r.LogStart(w.Stream, Cancel)))!;
        AssertSetup((await restored.Read(r => r.Cursor(w.Stream, Cancel)))!.ReceivedSequence == start.Sequence, "the retired stream to be pruned to its head");
        var request = new ChangesRequest(w.B.Clock.GetUtcNow(), w.Stream, start.Sequence, new Sequence(long.MaxValue), 100)
        {
            AfterChangeId = AnotherChange,
            Reporter = named ? new IncarnationId(Guid.Parse("01900000-0000-7000-8000-0000000f0002")) : null,
        };

        var answer = Assert.IsType<ChangesAnswer>(ReplicationMessage.FromBytes((await restored.Site.Respond(DirectSite.SiteB, request.ToBytes(), Cancel))!));

        Assert.Equal((0, true, (await restored.Read(r => r.Counter(Cancel)))!.Incarnation), (answer.Changes.Count, answer.HoldsAnother, answer.Reporter));
        Assert.False((await StateOf(restored)).GoneBack);
        Assert.Equal(named, (await restored.Site.ObserveReport(Cancel)).Alerts.Any(x => x.Kind == SiteAlertKind.StreamParted));
        var same = Assert.IsType<ChangesAnswer>(
            ReplicationMessage.FromBytes((await restored.Site.Respond(DirectSite.SiteB, (request with { AfterChangeId = start.ChangeId }).ToBytes(), Cancel))!));
        Assert.False(same.HoldsAnother);
    }

    [Theory]
    [MemberData(nameof(Words))]
    public async Task A_load_compares_the_answer_to_its_call_with_its_log_start(Word word)
    {
        await using var w = await World.Create(word);
        await using var restored = await w.A.Backup();

        var loaded = await restored.Site.RestoreBackup(Options(rejoin: true), w.ToB, Cancel);

        Assert.Equal(word == Word.AnotherAtTheLogStart, loaded.GoneBack);
        await AssertGoneBackBy(restored, word);
    }

    // The adoption was refused for the clock at the load (T-5); the clock is vouched for by the start.
    [Theory]
    [MemberData(nameof(Words))]
    public async Task A_start_that_adopts_compares_the_answer_to_its_call_with_its_log_start(Word word)
    {
        await using var w = await World.Create(word);
        await using var restored = await w.A.Backup();
        restored.Clock.IsSynchronised = false;
        var loaded = await restored.Site.RestoreBackup(Options(rejoin: true), new OutOfReach(), Cancel);
        AssertSetup(loaded.Phase == RestorePhase.Loaded && loaded.Refusal?.ReadOnly == ReadOnlyCause.ClockUncorroborated, "the adoption to be refused for the clock");
        restored.Clock.IsSynchronised = true;

        await restored.Site.Stop(Cancel);
        await restored.Site.Start(w.ToB, Cancel);

        await AssertGoneBackBy(restored, word);
        Assert.Equal(word == Word.AnotherAtTheLogStart, (await StateOf(restored)).RestorePhase == RestorePhase.Loaded);
    }

    [Theory]
    [MemberData(nameof(Words))]
    public async Task A_completion_compares_the_answer_to_its_call_with_its_log_start(Word word)
    {
        await using var w = await World.Create(word);
        await using var restored = await w.A.Backup();
        await restored.Site.RestoreBackup(Options(rejoin: true), new OutOfReach(), Cancel);
        AssertSetup((await StateOf(restored)).MarkPending, "the restore's mark to be pending");

        var completed = await restored.Site.CompleteRestore(w.ToB, Cancel);

        Assert.Equal(word == Word.AnotherAtTheLogStart, completed.GoneBack);
        await AssertGoneBackBy(restored, word);
    }

    [Theory]
    [MemberData(nameof(Words))]
    public async Task An_enabling_compares_the_answer_to_its_call_with_its_log_start(Word word)
    {
        await using var w = await World.Create(word);
        await using var restored = await w.A.Backup();
        var isolated = await restored.Site.RestoreBackup(Options(rejoin: false), new OutOfReach(), Cancel);
        AssertSetup(isolated.Mode == ServiceMode.OpenIsolated, $"the restore to open isolated ({isolated.Phase}, {isolated.Mode})");

        var enabled = await restored.Site.EnableReplication(w.ToB, Cancel);

        Assert.Equal(word == Word.AnotherAtTheLogStart, enabled.GoneBack);
        await AssertGoneBackBy(restored, word);
    }

    // The other side of an absent identifier: the site's own log start names no change, as after a seed that names none. B, seeded
    // anew, holds none of its earlier stream but its log start, and A names the change it received there.
    // Catches: two identifiers compared where one is absent.
    [Fact]
    public async Task A_log_start_that_names_no_change_is_no_evidence()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        (await b.Site.CreateProject(admin, "ofb", "Of B", Cancel)).AssertCommitted();
        await Settle(a, b);
        var ofB = (await b.Read(r => r.Counter(Cancel)))!;
        var seed = SeedDocument.FromBytes((await a.Site.ExportSeed(Cancel)).Seed!);
        var given = Assert.Single(seed.StartingCursors, c => c.Stream == ofB.Stream);
        AssertSetup(given.Sequence == ofB.Head && given.ChangeId is not null, "the seed to name the change at B's head");
        await using var seeded = await b.NewInstance();

        await seeded.Site.LoadSeed(
            (seed with { StartingCursors = [.. seed.StartingCursors.Select(c => c with { ChangeId = null })] }).ToBytes(), new DirectLink(a.Site, DirectSite.SiteB), Cancel);

        var start = (await seeded.Read(r => r.LogStart(ofB.Stream!.Value, Cancel)))!;
        Assert.Equal((ofB.Head, null), (start.Sequence, start.ChangeId));
        Assert.Equal(ExchangeOutcome.Completed, (await seeded.PullFrom(a)).Outcome);
        Assert.Equal(RestorePhase.Open, (await seeded.Site.CompleteRestore(Cancel)).Phase);
        Assert.Equal(ExchangeOutcome.Completed, (await a.PullFrom(seeded)).Outcome);
        Assert.False((await StateOf(seeded)).GoneBack);
    }

    // I-10: "above what it has received: neither is evidence". A holds a row of its retired stream beyond what it has received of it, as
    // only a forged delivery leaves one, and B's current incarnation names another change there.
    // Catches: any row at the sequence taken for one the site holds.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_row_above_what_the_site_has_received_of_a_stream_is_no_evidence(bool received)
    {
        await using var w = await World.Create(Word.TheOneAtTheLogStart);
        await using var restored = await w.A.Backup();
        await restored.Site.RestoreBackup(Options(rejoin: true), w.ToB, Cancel);
        await restored.PullFrom(w.B);
        AssertSetup((await restored.Site.CompleteRestore(w.ToB, Cancel)).Phase == RestorePhase.Open, "the restore to open");
        var like = (await restored.Read(r => r.Changes(Cancel)))[0];
        var at = new Sequence((await restored.Read(r => r.Cursor(w.Stream, Cancel)))!.ReceivedSequence.Value + 2);
        await restored.Store.Transactions.Run(
            new Rewrite(async writer =>
            {
                writer.AddChange(like with
                {
                    Id = new ChangeId(Guid.Parse("01900000-0000-7000-8000-0000000f0123")),
                    OriginSite = w.Stream.Site,
                    OriginIncarnation = w.Stream.Incarnation,
                    Sequence = at,
                });
                await FencedAt(writer, w.Stream, at);
                if (received)
                {
                    await writer.Put((await writer.Cursor(w.Stream, Cancel))! with { ReceivedSequence = at }, Cancel);
                }
            }),
            Cancel);
        await w.B.Store.Transactions.Run(
            new Rewrite(async writer =>
            {
                await FencedAt(writer, w.Stream, at);
                await writer.Put((await writer.Cursor(w.Stream, Cancel))! with { ReceivedSequence = at, ReceivedChangeId = AnotherChange }, Cancel);
            }),
            Cancel);

        await restored.Site.OpenPull(DirectSite.SiteB, w.ToB, Cancel);

        Assert.Equal(received, (await StateOf(restored)).GoneBack);
    }

    // The admission of a received change asks the rows alone (D-7): a change that comes again after its row was pruned is no conflict
    // and no evidence, whatever the log start says.
    [Fact]
    public async Task A_change_received_again_at_the_log_start_is_judged_as_before()
    {
        await using var w = await World.Create(Word.TheOneAtTheLogStart);
        var held = (await w.B.Read(r => r.Cursor(w.Stream, Cancel)))!;
        await w.B.PullFrom(w.A);
        await w.B.Site.PruneChangeLog(Cancel);
        var start = await w.B.Read(r => r.LogStart(w.Stream, Cancel));
        AssertSetup(start?.Sequence == held.ReceivedSequence, "B to have pruned its copy of A's stream to its head");

        Assert.Equal(ExchangeOutcome.Completed, (await w.B.PullFrom(w.A)).Outcome);
        Assert.DoesNotContain((await w.B.Site.ObserveReport(Cancel)).Alerts, x => x.Kind is SiteAlertKind.GoneBack or SiteAlertKind.StreamParted);
        Assert.Equal(start, await w.B.Read(r => r.LogStart(w.Stream, Cancel)));
    }

    // K-1: the log start "never falls while the database runs on". D-7: "a change at or below the received cursor of its stream, whose log
    // row the site no longer holds (it was seeded, or the row was pruned), cannot be told from a replay and is skipped", the one that was
    // received there and another alike. So every change of A's stream is brought to B late, by no exchange, once B's log starts above it.
    // Catches: a late change that lowers the log start to itself; one stored again, beside the last one pruned or below it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_change_that_arrives_late_at_or_below_the_log_start_is_skipped_and_leaves_no_row_and_the_log_start_as_it_was(bool pruned)
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        if (pruned)
        {
            (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
            await Settle(a, b);
            Advance(PastTheAge, a, b);
            await Settle(a, b);
            await b.Site.PruneChangeLog(Cancel);
        }

        var stream = (await a.Read(r => r.Counter(Cancel)))!.Stream!.Value;
        var start = (await b.Read(r => r.LogStart(stream, Cancel)))!;
        var late = (await a.Read(r => r.Changes(Cancel))).Where(c => c.Coordinates.Stream == stream && c.Sequence <= start.Sequence).ToList();
        AssertSetup(late.Count > 2 && late.Any(c => c.Id == start.ChangeId), "A to hold what lies at B's log start and more below it");
        AssertSetup((await b.Read(r => r.Cursor(stream, Cancel)))!.ReceivedSequence >= start.Sequence, "B to have received the stream to its log start");
        var held = (await b.Read(r => r.Changes(Cancel))).Select(c => c.Id).ToList();
        AssertSetup(late.All(c => !held.Contains(c.Id)), "B to hold no row of them");

        foreach (var change in late.SelectMany(c => new[] { c, c with { Id = AnotherChange } }))
        {
            var received = Assert.Single((await b.Site.ReceiveOutOfStream(change.ToEnvelope(), Cancel)).Received);

            Assert.Equal((change.Id, ChangeDisposition.Replayed, null), (received.Id, received.Disposition, received.Buffered));
            Assert.Null(await b.Read(r => r.Rejection(change.Id, Cancel)));
            Assert.Equal(start, await b.Read(r => r.LogStart(stream, Cancel)));
        }

        Assert.Equal(held, (await b.Read(r => r.Changes(Cancel))).Select(c => c.Id));
        await b.Site.PruneChangeLog(Cancel);
        Assert.Equal(start, await b.Read(r => r.LogStart(stream, Cancel)));
    }

    // K-1: the log start "never falls", whatever is pruned after it was written: a row below it, as no correct site holds one, goes with
    // the next pass and moves nothing.
    // Catches: the log start set to the last row that a pass removes, though that lies below it.
    [Fact]
    public async Task A_row_below_the_log_start_that_a_later_pass_prunes_does_not_move_it_back()
    {
        await using var w = await World.Create(Word.TheOneAtTheLogStart);
        var start = (await w.A.Read(r => r.LogStart(w.Stream, Cancel)))!;
        var like = (await w.B.Read(r => r.Changes(Cancel)))[0];
        await w.A.Store.Transactions.Run(
            new Rewrite(writer =>
            {
                writer.AddChange(like with
                {
                    Id = AnotherChange,
                    OriginSite = w.Stream.Site,
                    OriginIncarnation = w.Stream.Incarnation,
                    Sequence = new Sequence(start.Sequence.Value - 1),
                });
                return Task.CompletedTask;
            }),
            Cancel);
        w.Elapse(PastTheAge);
        await Settle(w.A, w.B);

        var pruned = (await w.A.Site.PruneChangeLog(Cancel)).Pruned;

        AssertSetup(pruned.Any(c => c.Id == AnotherChange), "the row below the log start to be pruned");
        Assert.Equal(start, await w.A.Read(r => r.LogStart(w.Stream, Cancel)));
    }

    // ---- Each place that gives an identifier -----------------------------------------------------------

    // Of its own stream, of a retired stream of its own site, and of the peer's, all pruned to where the seed starts them.
    // Catches: a seed that names a change from its row alone; one that the seeded site's log does not start at.
    [Fact]
    public async Task A_seed_names_the_change_at_each_starting_cursor_whose_row_is_pruned_and_the_seeded_sites_log_starts_there()
    {
        await using var w = await World.Create(Word.TheOneAtTheLogStart);
        await using var restored = await w.A.Backup();
        await restored.Site.RestoreBackup(Options(rejoin: true), w.ToB, Cancel);
        await restored.PullFrom(w.B);
        AssertSetup((await restored.Site.CompleteRestore(w.ToB, Cancel)).Phase == RestorePhase.Open, "the restore to open");
        for (var round = 0; round < 2; round++)
        {
            await Settle(restored, w.B);
            w.Elapse(PastTheAge);
        }

        await Settle(restored, w.B);
        await restored.Site.PruneChangeLog(Cancel);
        var starts = await restored.Read(r => r.LogStarts(Cancel));
        var own = (await restored.Read(r => r.Counter(Cancel)))!;
        AssertSetup(starts.Any(s => s.Stream == own.Stream && s.Sequence == own.Head), "the restore to have pruned its own stream to its head");
        AssertSetup(starts.Any(s => s.Stream == w.Stream), "the restore to keep the log start of the stream it retired");
        AssertSetup(starts.Any(s => s.OriginSite == DirectSite.SiteB), "the restore to have pruned B's stream");

        // The cursors' own word is taken away, so that nothing but the log start can name the change.
        await restored.Store.Transactions.Run(
            new Rewrite(async writer =>
            {
                foreach (var cursor in await writer.Cursors(Cancel))
                {
                    await writer.Put(cursor with { ReceivedChangeId = null }, Cancel);
                }
            }),
            Cancel);

        var seed = SeedDocument.FromBytes((await restored.Site.ExportSeed(Cancel)).Seed!);

        foreach (var start in starts)
        {
            var cursor = Assert.Single(seed.StartingCursors, c => c.Stream == start.Stream);
            Assert.Equal((start.Sequence, start.ChangeId), (cursor.Sequence, cursor.ChangeId));
        }

        await using var seeded = await w.B.NewInstance();
        await seeded.Site.LoadSeed(seed.ToBytes(), new DirectLink(restored.Site, DirectSite.SiteB), Cancel);
        Assert.Equal(
            seed.StartingCursors.Where(c => c.Sequence > Sequence.Zero).Select(c => (c.Stream, c.Sequence, c.ChangeId)).OrderBy(c => c.Stream),
            (await seeded.Read(r => r.LogStarts(Cancel))).Select(s => (s.Stream, s.Sequence, s.ChangeId)));
    }

    // "The cursor names what was received there" (D-5): "a change rejected because its coordinates are held under another identifier is
    // recorded as rejected, and the cursor may pass it". A faulty peer has brought A another change at B's next sequence, so that B's
    // own is turned away, and A's row there, or its log start once that row is pruned, is not the change A has received of B.
    // Catches: a seed that names the row or the log start at a cursor which names another change itself: B, which wrote that one, is told
    // that its log has parted from A's, and no seed of A's ever opens.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_seed_names_the_change_its_exporter_received_where_a_forged_one_holds_the_row(bool pruned)
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await Settle(a, b);
        (await b.Site.CreateProject(admin, "genuine", "Genuine", Cancel)).AssertCommitted();
        var counter = (await b.Read(r => r.Counter(Cancel)))!;
        var stream = counter.Stream!.Value;
        var at = new Coordinates(stream.Site, stream.Incarnation, counter.Head);
        var genuine = (await b.Read(r => r.ChangeAt(at, Cancel)))!;
        var next = (await a.Read(r => r.Cursor(stream, Cancel)))!.ReceivedSequence.Value + 1;
        AssertSetup(next == counter.Head.Value, "B to have written one change that A lacks");
        await a.Store.Transactions.Run(
            new Rewrite(writer =>
            {
                writer.AddChange(genuine with { Id = AnotherChange });
                return Task.CompletedTask;
            }),
            Cancel);
        await Settle(a, b);
        AssertSetup((await a.Read(r => r.Rejection(genuine.Id, Cancel)))?.Reason == RejectionReason.CoordinatesReused, "A to turn B's own change away");
        if (pruned)
        {
            Advance(PastTheAge, a, b);
            await Settle(a, b);
            await a.Site.PruneChangeLog(Cancel);
            AssertSetup((await a.Read(r => r.LogStart(stream, Cancel))) is { } start && (start.Sequence, start.ChangeId) == (counter.Head, AnotherChange), "A's log to start at the forged change");
        }

        AssertSetup((await a.Read(r => r.ChangeAt(at, Cancel)))?.Id == (pruned ? null : AnotherChange), "the forged change to hold the row, or none once it is pruned");

        var export = (await a.Site.ExportSeed(Cancel)).Seed!;

        var cursor = Assert.Single(SeedDocument.FromBytes(export).StartingCursors, c => c.Stream == stream);
        Assert.Equal((counter.Head, (ChangeId?)genuine.Id), (cursor.Sequence, cursor.ChangeId));
        await using var seeded = await b.NewInstance();
        var loaded = await seeded.Site.LoadSeed(export, new DirectLink(a.Site, DirectSite.SiteB), Cancel);
        Assert.Equal((false, null), (loaded.GoneBack, loaded.Refusal));
        Assert.Equal(RestorePhase.Open, (await seeded.Site.CompleteRestore(Cancel)).Phase);
    }

    // The restore keeps a cursor for the stream it retires, which names the change to the peer where the restore asks for more of it.
    // Catches: that cursor named from the row alone; the log start lost by a restore.
    [Fact]
    public async Task The_cursor_a_restore_keeps_of_the_stream_it_retires_names_the_change_whose_row_is_pruned()
    {
        await using var w = await World.Create(Word.TheOneAtTheLogStart);
        var start = (await w.A.Read(r => r.LogStart(w.Stream, Cancel)))!;
        await using var restored = await w.A.Backup();

        await restored.Site.RestoreBackup(Options(rejoin: true), new OutOfReach(), Cancel);

        var cursor = (await restored.Read(r => r.Cursor(w.Stream, Cancel)))!;
        Assert.Equal((start.Sequence, start.ChangeId), (cursor.ReceivedSequence, cursor.ReceivedChangeId));
        Assert.Equal(start, await restored.Read(r => r.LogStart(w.Stream, Cancel)));
    }

    // An enabling that adopts afresh, since the peer knows a later incarnation of the site, retires the one it wrote under while
    // isolated and keeps a cursor of that too. Its rows can be pruned by then: the site had deregistered the peer.
    [Fact]
    public async Task The_cursor_a_fresh_adoption_keeps_of_the_isolated_stream_names_the_change_whose_row_is_pruned()
    {
        await using var w = await World.Create(Word.TheOneAtTheLogStart);
        await using var isolated = await w.A.Backup();
        await using var later = await isolated.Backup(); // of the same rows; its incarnation is drawn from another source than the first's
        var opened = await isolated.Site.RestoreBackup(Options(rejoin: false), new OutOfReach(), Cancel);
        AssertSetup(opened.Mode == ServiceMode.OpenIsolated, "the first restore to open isolated");
        (await isolated.Site.DeregisterPeer(w.Administrator, DirectSite.SiteB, Cancel)).AssertCommitted();
        (await isolated.Site.CreateProject(w.Administrator, "isolated", "Isolated", Cancel)).AssertCommitted();
        var stream = (await isolated.Read(r => r.Counter(Cancel)))!.Stream!.Value;
        w.Elapse(PastTheAge);
        await isolated.Site.PruneChangeLog(Cancel);
        var start = (await isolated.Read(r => r.LogStart(stream, Cancel)))!;
        var asked = (await isolated.Site.RegisterPeer(w.Administrator, DirectSite.SiteB, Cancel)).Refusal;
        (await isolated.Site.RegisterPeer(w.Administrator, DirectSite.SiteB, asked?.PurgedEntities, asked?.PrunedChanges, Cancel)).AssertCommitted();
        await later.Site.RestoreBackup(Options(rejoin: true), w.ToB, Cancel);
        Assert.Equal(ExchangeOutcome.Completed, (await later.PullFrom(w.B)).Outcome);
        AssertSetup((await isolated.Read(r => r.Changes(Cancel))).Where(c => c.Coordinates.Stream == stream).All(c => c.Sequence > start.Sequence), "the first change to be pruned");

        // The registration is the one row left: it goes too, so that the stream's last change is a pruned one.
        var head = (await isolated.Read(r => r.Counter(Cancel)))!.Head;
        var last = (await isolated.Read(r => r.ChangeAt(new Coordinates(stream.Site, stream.Incarnation, head), Cancel)))!;
        await isolated.Store.Transactions.Run(
            new Rewrite(writer => writer.PruneChanges(stream, head, new ChangeLogStartRow { OriginSite = stream.Site, OriginIncarnation = stream.Incarnation, Sequence = head, ChangeId = last.Id }, Cancel)),
            Cancel);

        var enabled = await isolated.Site.EnableReplication(w.ToB, Cancel);

        AssertSetup(enabled.Refusal is null && enabled.Incarnation is { } fresh && fresh != stream.Incarnation, $"the enabling to adopt afresh ({enabled})");
        var cursor = (await isolated.Read(r => r.Cursor(stream, Cancel)))!;
        Assert.Equal((head, last.Id), (cursor.ReceivedSequence, cursor.ReceivedChangeId));
    }

    // ---- What writes it --------------------------------------------------------------------------------

    // K-1: "It is written in the transaction that prunes". B's pass takes two rows a transaction, and is stopped as each of its
    // transactions begins, in turn: whatever was committed by then, the log of every stream starts at the last change that is gone.
    // Catches: the log start written before the rows go or after, in a transaction of its own; written once for the whole pass; or
    // for the site's own stream alone.
    [Fact]
    public async Task A_pass_of_pruning_stopped_at_any_of_its_transactions_leaves_each_log_start_at_the_last_change_that_is_gone()
    {
        var (a, b, admin) = await DirectSite.CreatePair(e => e with { PruneTransactionRows = BoundedPart });
        await using var siteA = a;
        await using var siteB = b;
        for (var i = 0; i < 2; i++)
        {
            (await a.Site.CreateProject(admin, $"a{i}", "Of A", Cancel)).AssertCommitted();
            (await b.Site.CreateProject(admin, $"b{i}", "Of B", Cancel)).AssertCommitted();
        }

        await Settle(a, b);
        Advance(PastTheAge, a, b);
        await Settle(a, b);
        var written = await b.Read(r => r.Changes(Cancel));

        // Each pass goes one transaction further than the one before, until one comes to its end.
        var left = new List<int>();
        for (var nth = 1; ; nth++)
        {
            Assert.True(nth < 100, "Setup: expected the pass to come to an end.");
            var pruning = true;
            b.Transactions.At(nth, () =>
            {
                if (pruning)
                {
                    throw new StoppedByTheTest();
                }
            });
            var stopped = await Record.ExceptionAsync(() => b.Site.PruneChangeLog(Cancel));
            pruning = false;

            await AssertStartsAreTheLastGone(b, written);
            left.Add((await b.Read(r => r.Changes(Cancel))).Count);
            if (stopped is null)
            {
                break;
            }

            Assert.True(stopped is StoppedByTheTest || stopped.InnerException is StoppedByTheTest, stopped.ToString());
        }

        AssertSetup(left.Distinct().Count() > 3, $"the pass to be stopped between several of its parts ({string.Join(", ", left)})");
        var streams = (await b.Read(r => r.LogStarts(Cancel))).Select(s => s.OriginSite).ToList();
        Assert.Contains(DirectSite.SiteA, streams);
        Assert.Contains(DirectSite.SiteB, streams);
    }

    // K-1: "untouched by deregistering or registering a peer", and by a pass that finds nothing to prune.
    [Fact]
    public async Task A_deregistration_a_registration_and_a_pass_that_prunes_nothing_leave_every_log_start()
    {
        await using var w = await World.Create(Word.TheOneAtTheLogStart);
        var starts = await w.A.Read(r => r.LogStarts(Cancel));
        AssertSetup(starts.Count != 0, "A to hold a log start");

        (await w.A.Site.DeregisterPeer(w.Administrator, DirectSite.SiteB, Cancel)).AssertCommitted();
        Assert.Equal(starts, await w.A.Read(r => r.LogStarts(Cancel)));
        (await w.A.Site.RegisterPeer(w.Administrator, DirectSite.SiteB, Cancel)).AssertCommitted();
        Assert.Equal(starts, await w.A.Read(r => r.LogStarts(Cancel)));
        Assert.Empty((await w.A.Site.PruneChangeLog(Cancel)).Pruned);
        Assert.Equal(starts, await w.A.Read(r => r.LogStarts(Cancel)));
    }

    // A row beyond the head of its stream, which no correct site has written, is pruned with the rest and is no part of the stream: the
    // log starts at the last change of the stream itself. Otherwise A's next changes would lie below its log start.
    // Catches: the log start at the last row pruned, whatever it is.
    [Fact]
    public async Task A_row_beyond_the_head_that_is_pruned_with_the_rest_does_not_move_the_log_start()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        await Settle(a, b);
        var counter = (await a.Read(r => r.Counter(Cancel)))!;
        var stream = counter.Stream!.Value;
        var last = (await a.Read(r => r.ChangeAt(new Coordinates(stream.Site, stream.Incarnation, counter.Head), Cancel)))!;
        (await a.Site.DeregisterPeer(admin, DirectSite.SiteB, Cancel)).AssertCommitted();
        var head = (await a.Read(r => r.Counter(Cancel)))!.Head;
        var atHead = (await a.Read(r => r.ChangeAt(new Coordinates(stream.Site, stream.Incarnation, head), Cancel)))!;
        await a.Store.Transactions.Run(
            new Rewrite(writer =>
            {
                writer.AddChange(last with { Id = AnotherChange, Sequence = new Sequence(head.Value + 1_000) });
                return Task.CompletedTask;
            }),
            Cancel);
        Advance(PastTheAge, a, b);

        var pruned = (await a.Site.PruneChangeLog(Cancel)).Pruned;

        AssertSetup(pruned.Any(c => c.Id == AnotherChange), "the row beyond the head to be pruned with the rest");
        var start = (await a.Read(r => r.LogStart(stream, Cancel)))!;
        Assert.Equal((head, atHead.Id), (start.Sequence, start.ChangeId));
    }

    private static async Task AssertStartsAreTheLastGone(DirectSite site, IReadOnlyList<ChangeRow> written)
    {
        var left = (await site.Read(r => r.Changes(Cancel))).Select(c => c.Id).ToHashSet();
        var gone = written.Where(c => !left.Contains(c.Id)).GroupBy(c => c.Coordinates.Stream)
            .Select(s => s.MaxBy(c => c.Sequence)!)
            .OrderBy(c => c.Coordinates.Stream)
            .Select(c => (c.Coordinates.Stream, c.Sequence, (ChangeId?)c.Id));

        // B was seeded from A: of A's stream its log starts at the seed's cursor before it has pruned any row of it.
        var starts = (await site.Read(r => r.LogStarts(Cancel))).Where(s => written.Any(c => c.Id == s.ChangeId));
        Assert.Equal(gone, starts.Select(s => (s.Stream, s.Sequence, s.ChangeId)));
    }

    /// <summary>The stream's incarnation is retired with that fence, so that a site may have received it so far (I-3).</summary>
    private static async Task FencedAt(ISiteWriter writer, OriginStream stream, Sequence fence)
    {
        var row = (await writer.Sites(Cancel)).Single(s => s.Id == stream.Site);
        writer.Replace(row with
        {
            RetiredIncarnations = new ValueMap<IncarnationId, Sequence>(
                row.RetiredIncarnations.Where(r => r.Key != stream.Incarnation).Append(KeyValuePair.Create(stream.Incarnation, fence))),
        });
    }

    private static async Task AssertGoneBackBy(DirectSite site, Word word)
    {
        Assert.Equal(word == Word.AnotherAtTheLogStart, (await StateOf(site)).GoneBack);
        Assert.Equal(word == Word.AnotherAtTheLogStart, (await site.Site.ObserveReport(Cancel)).Alerts.Any(a => a.Kind == SiteAlertKind.GoneBack && a.Origin == DirectSite.SiteB));
    }

    private static RestoreOptions Options(bool rejoin) =>
        new(Rejoin: rejoin, OpenDegradedIfUnreachable: false, StopBeforeReplay: rejoin) { Peer = DirectSite.SiteB };

    private static async Task<SiteStateRow> StateOf(DirectSite site) => (await site.Read(r => r.State(Cancel)))!;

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

    /// <summary>A, whose own stream is pruned to its head, all of it acknowledged by B; and B, whose cursor of it says what the word is.</summary>
    private sealed class World : IAsyncDisposable
    {
        private World(DirectSite a, DirectSite b, EntityRef administrator, OriginStream stream) =>
            (A, B, Administrator, Stream) = (a, b, administrator, stream);

        public DirectSite A { get; }

        public DirectSite B { get; }

        public EntityRef Administrator { get; }

        /// <summary>The stream A writes under.</summary>
        public OriginStream Stream { get; }

        public DirectLink ToA => new(A.Site, DirectSite.SiteB);

        public DirectLink ToB => new(B.Site, DirectSite.SiteA);

        public static async Task<World> Create(Word word)
        {
            var (a, b, admin) = await DirectSite.CreatePair();
            (await a.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
            await Settle(a, b);
            Advance(PastTheAge, a, b);
            await Settle(a, b);
            var counter = (await a.Read(r => r.Counter(Cancel)))!;
            var stream = counter.Stream!.Value;
            var last = (await a.Read(r => r.ChangeAt(new Coordinates(stream.Site, stream.Incarnation, counter.Head), Cancel)))!;
            await a.Site.PruneChangeLog(Cancel);
            AssertSetup((await a.Read(r => r.Changes(Cancel))).All(c => c.Coordinates.Stream != stream), "A to have pruned its stream to its head");
            var start = (await a.Read(r => r.LogStart(stream, Cancel)))!;
            Assert.Equal((counter.Head, last.Id), (start.Sequence, start.ChangeId));

            await b.Store.Transactions.Run(
                new Rewrite(async writer =>
                {
                    var cursor = (await writer.Cursor(stream, Cancel))!;
                    Assert.Equal((counter.Head, last.Id), (cursor.ReceivedSequence, cursor.ReceivedChangeId));
                    var below = new Sequence(counter.Head.Value - 1);
                    await writer.Put(
                        word switch
                        {
                            Word.AnotherAtTheLogStart => cursor with { ReceivedChangeId = AnotherChange },
                            Word.NoneAtTheLogStart => cursor with { ReceivedChangeId = null },
                            Word.AnotherBelowTheLogStart => cursor with { ReceivedSequence = below, AppliedWatermark = below, ReceivedChangeId = AnotherChange },
                            _ => cursor,
                        },
                        Cancel);
                }),
                Cancel);
            return new World(a, b, admin, stream);
        }

        public void Elapse(TimeSpan time) => Advance(time, A, B);

        public async ValueTask DisposeAsync()
        {
            await B.DisposeAsync();
            await A.DisposeAsync();
        }
    }

    private sealed class StoppedByTheTest : Exception;

    private sealed class OutOfReach : IPeerLink
    {
        public Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);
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
}
