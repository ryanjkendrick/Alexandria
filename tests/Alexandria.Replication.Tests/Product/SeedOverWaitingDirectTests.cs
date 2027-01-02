using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Changes;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// I-7, I-10 and D-10 as decision 106 completes them (cases C-145 to C-148), driven directly on site
// services for what the case tests do not pin down: what each report of how far a side has received
// names as waiting; that what the peer named is kept across a restart, is replaced by the next report,
// one of an older build that names nothing included, and counts only from the exporter's current
// incarnation and from the report the marks were taken from on; that an embedding set waiting for its
// generation is no part of the test; and that the report at once is the seed's own and of one wait.
public sealed class SeedOverWaitingDirectTests
{
    private static readonly SiteId SiteC = new(Guid.Parse("0c000000-0000-0000-0000-0000000000ea"));
    private static readonly IncarnationId OtherInstance = new(Guid.Parse("01900000-0000-7000-8000-000000106c01"));
    private static readonly IncarnationId UnknownIncarnation = new(Guid.Parse("01900000-0000-7000-8000-000000106c02"));
    private static readonly ChangeId Forged = new(Guid.Parse("01900000-0000-7000-8000-000000106c03"));

    /// <summary>What the change of B's first instance waits for, which no instance holds.</summary>
    private static readonly EntityRef Lost = new(EntityKind.Page, new EntityId(Guid.Parse("01900000-0000-7000-8000-000000106c04")));

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // I-10: A's request, its answer and its answer to the incarnation call each name, with the stream it
    // is of, the change A holds for a missing dependency, of a stream whose incarnation A does not know
    // too, and nothing it holds for another reason, an embedding set waiting for its generation included.
    [Fact]
    public async Task Every_report_names_the_changes_waiting_for_a_missing_dependency_and_no_others()
    {
        await using var pair = await WaitingAtTheExporter();
        var (a, b, stream, waiting) = pair;
        var unknown = new OriginStream(SiteC, UnknownIncarnation);
        await a.Store.Transactions.Run(
            new Rewrite(async w => await w.Put(
                new ReplicationCursorRow
                {
                    OriginSite = SiteC,
                    OriginIncarnation = UnknownIncarnation,
                    ReceivedSequence = new Sequence(4),
                    ReceivedChangeId = Forged,
                    AppliedWatermark = Sequence.Zero,
                },
                Cancel)),
            Cancel);
        await Hold(a, new ChangeId(Guid.Parse("01900000-0000-7000-8000-000000106d01")), unknown, new Sequence(1), BufferReason.MissingDependencies);
        await Hold(a, new ChangeId(Guid.Parse("01900000-0000-7000-8000-000000106d02")), unknown, new Sequence(2), BufferReason.AwaitingGeneration);
        await Hold(a, new ChangeId(Guid.Parse("01900000-0000-7000-8000-000000106d03")), unknown, new Sequence(3), BufferReason.ClockSkew);
        await Hold(a, new ChangeId(Guid.Parse("01900000-0000-7000-8000-000000106d04")), unknown, new Sequence(4), BufferReason.UnknownOperation);

        var link = new RewritingLink(new DirectLink(b.Site, DirectSite.SiteA), _ => null);
        await a.Site.OpenPull(DirectSite.SiteB, link, Cancel);
        var request = Assert.IsType<PullRequest>(ReplicationMessage.FromBytes(Assert.Single(link.Requests)));
        var call = Assert.IsType<IncarnationsAnswer>(await Ask(a, new IncarnationsRequest(a.Clock.GetUtcNow())));
        var answer = Assert.IsType<PullAnswer>(await Ask(a, new PullRequest(a.Clock.GetUtcNow(), ReplicationProtocol.Version, RulesStated.Of(BuildProfile.Current.Rules), [], [])));

        foreach (var (known, others) in new[] { (request.Incarnations, request.UnknownStreams), (answer.Incarnations, answer.UnknownStreams), (call.Incarnations, call.UnknownStreams) })
        {
            Assert.Equal([new NamedChange(waiting.Coordinates.Sequence, waiting.Change)], Assert.Single(known, i => i.Stream == stream).Waiting);
            Assert.All(known.Where(i => i.Stream != stream), i => Assert.Empty(i.Waiting));
            Assert.Equal([new NamedChange(new Sequence(1), new ChangeId(Guid.Parse("01900000-0000-7000-8000-000000106d01")))], Assert.Single(others, s => s.Stream == unknown).Waiting);
        }
    }

    // I-10, I-7: what the exporter named is kept in the seed's database: started again in its replay, and
    // with its exporter out of reach from then on, the seed opens over the change and reports it.
    [Fact]
    public async Task What_the_exporter_named_is_kept_across_a_restart_of_the_seed_in_its_replay()
    {
        await using var pair = await WaitingAtTheExporter();
        await using var seed = await Replayed(pair);
        var restarted = new SiteService(seed.Site.Environment, seed.Store);
        await restarted.Start(new Unanswered(), Cancel);
        AssertSetup((await seed.Read(r => r.State(default)))!.RestorePhase is RestorePhase.Adopted or RestorePhase.Replaying, "the seed to be in its replay after the restart");

        var opened = await restarted.CompleteRestore(new Unanswered(), Cancel);

        Assert.Equal((RestorePhase.Open, ServiceMode.Open), (opened.Phase, opened.Mode));
        Assert.Equal([pair.Waiting.Change], await ReportedLost(restarted));
    }

    // I-10: a report of an older build names nothing. Where the exporter only ever reported so, the seed
    // stays in replay; where it named the change first and an older build's report followed, that report
    // replaces the first, and the seed stays in replay until the change is named again.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_report_that_names_nothing_keeps_the_seed_in_replay_and_replaces_one_that_named_the_change(bool namedFirst)
    {
        await using var pair = await WaitingAtTheExporter();
        IPeerLink named = new DirectLink(pair.A.Site, DirectSite.SiteB);
        IPeerLink namesNothing = new RewritingLink(named, OfAnOlderBuild);
        await using var seed = await Replayed(pair, namedFirst ? named : namesNothing);
        AssertSetup((await seed.Read(r => r.State(default)))!.PeerReportedWaiting.Count == (namedFirst ? 1 : 0), "the seed to keep what was named");
        Assert.Equal(ExchangeOutcome.Completed, (await seed.Site.Pull(DirectSite.SiteA, namesNothing, Cancel)).Outcome);

        var kept = await seed.Site.CompleteRestore(namesNothing, Cancel);

        Assert.Equal((RestorePhase.Replaying, ServiceMode.Maintenance), (kept.Phase, kept.Mode));
        Assert.Empty(await ReportedLost(seed.Site));

        Assert.Equal(ExchangeOutcome.Completed, (await seed.Site.Pull(DirectSite.SiteA, named, Cancel)).Outcome);
        Assert.Equal(ServiceMode.Open, (await seed.Site.CompleteRestore(named, Cancel)).Mode);
    }

    // I-7: what the exporter named counts by the change's identifier and its place in the stream.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Another_change_named_or_the_change_named_elsewhere_keeps_the_seed_in_replay(bool another)
    {
        await using var pair = await WaitingAtTheExporter();
        await using var seed = await Replayed(pair);
        var at = pair.Waiting.Coordinates;
        await Change(seed, s => s with
        {
            PeerReportedWaiting = new ValueList<WaitingChange>(
            [
                another ? new WaitingChange(at, Forged) : new WaitingChange(at with { Sequence = new Sequence(at.Sequence.Value + 1) }, pair.Waiting.Change),
            ]),
        });

        Assert.Equal(RestorePhase.Replaying, (await seed.Site.CompleteRestore(Cancel)).Phase);
    }

    // I-7, I-10: the report kept is of an incarnation that is not the exporter's current one as the seed
    // knows it now: a newer incarnation of the exporter has to name the change itself.
    [Fact]
    public async Task What_an_incarnation_named_that_is_no_longer_the_exporters_current_one_does_not_open_the_seed()
    {
        await using var pair = await WaitingAtTheExporter();
        await using var seed = await Replayed(pair);
        await Change(seed, s => s with { PeerReportedBy = OtherInstance });

        Assert.Equal(RestorePhase.Replaying, (await seed.Site.CompleteRestore(Cancel)).Phase);

        Assert.Equal(ExchangeOutcome.Completed, (await seed.PullFrom(pair.A)).Outcome);
        Assert.Equal(ServiceMode.Open, (await seed.Site.CompleteRestore(Cancel)).Mode);
    }

    // I-7: "in the report the marks were taken from or a later one". A first adoption, refused for the
    // clock, heard the exporter's current incarnation name the change; the adoption that took the marks
    // was answered by an instance that is not the current one. The earlier report does not count.
    [Fact]
    public async Task What_was_named_before_the_marks_were_taken_does_not_open_the_seed()
    {
        await using var pair = await WaitingAtTheExporter();
        var toA = new DirectLink(pair.A.Site, DirectSite.SiteB);
        await using var seed = await pair.B.NewInstance();
        var exported = (await pair.A.Site.ExportSeed(Cancel)).Seed!;
        seed.Clock.IsSynchronised = false;
        seed.Clock.JumpWall(TimeSpan.FromHours(6));
        var refused = await seed.Site.LoadSeed(exported, toA, Cancel);
        AssertSetup(refused.Refusal is not null, "the first adoption to be refused");
        AssertSetup((await seed.Read(r => r.State(default)))!.PeerReportedWaiting.Count == 1, "the refused adoption to keep what the exporter named");
        seed.Clock.JumpWall(TimeSpan.FromHours(-6));

        await seed.Site.CompleteRestore(new RewritingLink(toA, m => m is IncarnationsAnswer x ? x with { Reporter = OtherInstance } : m), Cancel);
        AssertSetup((await seed.Read(r => r.State(default)))!.HighWaterMark.GetValueOrDefault(pair.Stream) >= pair.Waiting.Coordinates.Sequence, "the second adoption to take the mark");
        await seed.Site.PullChanges(DirectSite.SiteA, toA, pair.Stream, new Sequence(long.MaxValue), null, null, null, Cancel);
        await AssertKeptShort(seed, pair);

        Assert.Equal(RestorePhase.Replaying, (await seed.Site.CompleteRestore(Cancel)).Phase);

        Assert.Equal(ExchangeOutcome.Completed, (await seed.PullFrom(pair.A)).Outcome);
        Assert.Equal(ServiceMode.Open, (await seed.Site.CompleteRestore(Cancel)).Mode);
    }

    // I-7, D-4, D-5: beside the change the seed opens over, another at or below the mark waits. An
    // embedding set waiting for its generation is no part of the test, though the exporter did not name
    // it; a change waiting for anything else keeps the seed in replay, named or not. The buffer's entry
    // is written by the test after the replay, and is judged again by nothing before the open check.
    [Theory]
    [InlineData(BufferReason.AwaitingGeneration, false, true)]
    [InlineData(BufferReason.MissingDependencies, false, false)]
    [InlineData(BufferReason.MissingDependencies, true, true)]
    [InlineData(BufferReason.ClockSkew, true, false)]
    [InlineData(BufferReason.UnknownOperation, true, false)]
    public async Task Beside_the_change_only_an_embedding_set_waiting_for_its_generation_may_wait_for_something_else(BufferReason reason, bool named, bool opens)
    {
        await using var pair = await WaitingAtTheExporter();
        await using var seed = await Replayed(pair);
        var last = pair.Waiting.Coordinates with { Sequence = new Sequence(pair.Waiting.Coordinates.Sequence.Value + 1) };
        var beside = (await seed.Read(r => r.ChangeAt(last, default)))!;
        AssertSetup((await seed.Read(r => r.State(default)))!.HighWaterMark[pair.Stream] >= last.Sequence, "the change beside to lie at or below the mark");
        await Hold(seed, beside.Id, pair.Stream, last.Sequence, reason);
        if (named)
        {
            await Change(seed, s => s with { PeerReportedWaiting = new ValueList<WaitingChange>(s.PeerReportedWaiting.Append(new WaitingChange(last, beside.Id))) });
        }

        var completed = await seed.Site.CompleteRestore(Cancel);

        Assert.Equal(opens ? RestorePhase.Open : RestorePhase.Replaying, completed.Phase);
        ChangeId[] reported = !opens ? [] : reason == BufferReason.MissingDependencies ? [pair.Waiting.Change, beside.Id] : [pair.Waiting.Change];
        Assert.Equal(reported, await ReportedLost(seed.Site));
    }

    // D-10: a restore from a backup of a seed that opened over the change is no seed: opened isolated, it
    // reports the change once the bound has passed since the change was buffered, and not at once.
    [Fact]
    public async Task A_restore_of_a_seed_that_opened_over_the_change_reports_it_at_the_bound()
    {
        await using var pair = await WaitingAtTheExporter();
        await using var seed = await Replayed(pair);
        AssertSetup((await seed.Site.CompleteRestore(Cancel)).Mode == ServiceMode.Open, "the seed to open");
        AssertSetup((await ReportedLost(seed.Site)).Count == 1, "the seed to report the change at once");
        await using var restored = await seed.Backup();
        await restored.Site.RestoreBackup(new RestoreOptions(Rejoin: false, OpenDegradedIfUnreachable: false, StopBeforeReplay: false), new Unanswered(), Cancel);
        AssertSetup((await restored.Site.CompleteRestore(Cancel)).Mode == ServiceMode.OpenIsolated, "the restore to open isolated");

        Assert.Empty(await ReportedLost(restored.Site));

        restored.Clock.Advance(TimeSpan.FromHours(25));
        Assert.Equal([pair.Waiting.Change], await ReportedLost(restored.Site));
    }

    // D-10: the seed runs an older build for a while, which does not know the change's type; the change
    // waits as unknown, and then for its missing dependency again. That is a new wait, which begins with
    // no time passed since the first: it is reported at the bound and not at once.
    [Fact]
    public async Task A_change_that_stops_waiting_and_starts_again_is_reported_at_the_bound()
    {
        await using var pair = await WaitingAtTheExporter();
        await using var seed = await Replayed(pair);
        AssertSetup((await seed.Site.CompleteRestore(Cancel)).Mode == ServiceMode.Open, "the seed to open");
        AssertSetup((await ReportedLost(seed.Site)).Count == 1, "the seed to report the change at once");

        seed.Site.SetBuild(BuildProfile.Current with { UnknownChangeTypes = new ValueSet<ChangeType>([new ChangeType(EntityKind.Project, OperationKind.Create)]) });
        await seed.PullFrom(pair.A);
        AssertSetup((await Entry(seed, pair))!.Reason == BufferReason.UnknownOperation, "the change to wait as unknown");
        Assert.Empty(await ReportedLost(seed.Site));

        seed.Site.SetBuild(BuildProfile.Current);
        await seed.PullFrom(pair.A);
        AssertSetup((await Entry(seed, pair))!.Reason == BufferReason.MissingDependencies, "the change to wait for its dependency again");
        Assert.Empty(await ReportedLost(seed.Site));

        seed.Clock.Advance(TimeSpan.FromHours(25));
        Assert.Equal([pair.Waiting.Change], await ReportedLost(seed.Site));
    }

    // D-10: opened over the change, the seed reports it as lost history at once while no buffered purge
    // names what it waits for. Once a purge that does is itself buffered, as unknown or for skew, the
    // change is no lost history: nothing is owed of it, the purge having its own alert, until the bound
    // has passed since the change began to wait, and then it is reported with that purge.
    [Theory]
    [InlineData(BufferReason.UnknownOperation, SiteAlertKind.BufferedUnknown, SiteAlertKind.WaitingForUnknownPurge)]
    [InlineData(BufferReason.ClockSkew, SiteAlertKind.ClockSkewDeferred, SiteAlertKind.ClockSkewDeferred)]
    public async Task A_buffered_purge_that_names_what_the_change_waits_for_takes_it_from_the_lost_history_to_its_own_report_at_the_bound(
        BufferReason reason, SiteAlertKind ofThePurge, SiteAlertKind withThePurge)
    {
        await using var pair = await WaitingAtTheExporter();
        await using var seed = await Replayed(pair);
        AssertSetup((await seed.Site.CompleteRestore(Cancel)).Mode == ServiceMode.Open, "the seed to open");
        var began = (await Entry(seed, pair))!.BufferedRunTime;
        seed.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal([pair.Waiting.Change], await ReportedLost(seed.Site));

        var purge = await PurgeOfLost(pair.A, reason);
        var received = Assert.Single((await seed.Site.ReceiveOutOfStream(purge, Cancel)).Received);
        AssertSetup(received.Buffered == reason, $"the purge to be buffered as {reason}");

        async Task AssertNothingOwed()
        {
            var alerts = (await seed.Site.ObserveReport(Cancel)).Alerts;
            Assert.Contains(alerts, x => x.Kind == ofThePurge && x.Changes.Any(c => c.Id == purge.Id));
            Assert.DoesNotContain(alerts, x => x.Changes.Any(c => c.Id == pair.Waiting.Change));
        }

        await AssertNothingOwed();
        seed.Clock.Advance(TimeSpan.FromHours(23));
        AssertSetup((await Entry(seed, pair))!.BufferedRunTime == began, "the change to have waited since the replay");
        await AssertNothingOwed();

        seed.Clock.Advance(TimeSpan.FromTicks(1));
        var atTheBound = (await seed.Site.ObserveReport(Cancel)).Alerts.Where(x => x.Changes.Any(c => c.Id == pair.Waiting.Change)).ToList();
        var alert = Assert.Single(atTheBound);
        Assert.Equal(withThePurge, alert.Kind);
        Assert.Contains(alert.Changes, c => c.Id == purge.Id);
        Assert.Empty(await ReportedLost(seed.Site));
    }

    /// <summary>
    /// A and B exchange; B's first instance writes three projects, the second of which reaches A naming
    /// <see cref="Lost"/> among what it depends on, so that A holds it in the buffer, serves it so to
    /// whoever asks, and has received the stream beyond it.
    /// </summary>
    private static async Task<Scene> WaitingAtTheExporter()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        for (var round = 0; round < 2; round++)
        {
            await a.PullFrom(b);
            await b.PullFrom(a);
        }

        (await b.Site.CreateProject(admin, "p1", "P", Cancel)).AssertCommitted();
        var second = (await b.Site.CreateProject(admin, "p2", "Q", Cancel)).AssertCommitted();
        (await b.Site.CreateProject(admin, "p3", "R", Cancel)).AssertCommitted();
        var link = new RewritingLink(new DirectLink(b.Site, DirectSite.SiteA), m => m is ChangesAnswer x
            ? x with { Changes = [.. x.Changes.Select(c => c.EntityId == second.Id && c.EntityType == EntityKind.Project ? c with { Dependencies = c.Dependencies.Add(Lost) } : c)] }
            : m);
        await a.Site.Pull(DirectSite.SiteB, link, Cancel);

        var stream = (await b.Read(r => r.Counter(default)))!.Stream!.Value;
        var entry = Assert.Single(await a.Read(r => r.Buffer(default)));
        AssertSetup(entry.Reason == BufferReason.MissingDependencies && entry.Stream == stream, "A to hold the change of B's stream for a missing dependency");
        AssertSetup((await a.Read(r => r.Cursor(stream, default)))!.ReceivedSequence > entry.Sequence, "A to have received the stream beyond the change");
        return new Scene(a, b, stream, new WaitingChange(entry.Coordinates, entry.ChangeId));
    }

    /// <summary>A new instance of B seeded from A, which has replayed everything A holds and waits short of its mark, not yet judged for opening.</summary>
    private static async Task<DirectSite> Replayed(Scene pair, IPeerLink? link = null)
    {
        link ??= new DirectLink(pair.A.Site, DirectSite.SiteB);
        var seed = await pair.B.NewInstance();
        await seed.Site.LoadSeed((await pair.A.Site.ExportSeed(Cancel)).Seed!, link, Cancel);
        Assert.Equal(ExchangeOutcome.Completed, (await seed.Site.Pull(DirectSite.SiteA, link, Cancel)).Outcome);
        await AssertKeptShort(seed, pair);
        return seed;
    }

    private static async Task AssertKeptShort(DirectSite seed, Scene pair)
    {
        var state = (await seed.Read(r => r.State(default)))!;
        var cursor = (await seed.Read(r => r.Cursor(pair.Stream, default)))!;
        AssertSetup(cursor.ReceivedSequence >= state.HighWaterMark[pair.Stream] && cursor.AppliedWatermark < state.HighWaterMark[pair.Stream], "the seed to have received the stream to its mark and to be kept short of it");
        AssertSetup((await Entry(seed, pair))?.Reason == BufferReason.MissingDependencies, "the seed to hold the change for a missing dependency");
    }

    private static async Task<BufferedChangeRow?> Entry(DirectSite site, Scene pair) =>
        (await site.Read(r => r.Buffer(default))).SingleOrDefault(b => b.ChangeId == pair.Waiting.Change);

    /// <summary>The changes the site reports as lost history, in the order of the alert.</summary>
    private static async Task<IReadOnlyList<ChangeId>> ReportedLost(SiteService site) =>
        [.. (await site.ObserveReport(Cancel)).Alerts.Where(x => x.Kind == SiteAlertKind.LostHistory).SelectMany(x => x.Changes).Select(c => c.Id)];

    private static async Task<ReplicationMessage> Ask(DirectSite site, ReplicationMessage request) =>
        ReplicationMessage.FromBytes(await site.Site.Respond(DirectSite.SiteB, request.ToBytes(), Cancel));

    /// <summary>The message as a build that names no waiting changes sends it.</summary>
    private static ReplicationMessage OfAnOlderBuild(ReplicationMessage message)
    {
        static IReadOnlyList<ReportedIncarnation> Without(IReadOnlyList<ReportedIncarnation> reported) => [.. reported.Select(i => i with { Waiting = [] })];
        return message switch
        {
            PullAnswer pull => pull with { Incarnations = Without(pull.Incarnations) },
            IncarnationsAnswer call => call with { Incarnations = Without(call.Incarnations) },
            _ => message,
        };
    }

    /// <summary>
    /// A purge of <see cref="Lost"/> on A's stream, beyond any sequence A reaches, that the seed holds in
    /// the buffer: of a removal version its build does not know, or two days ahead of its clock.
    /// </summary>
    private static async Task<ChangeEnvelope> PurgeOfLost(DirectSite a, BufferReason reason)
    {
        var stream = (await a.Read(r => r.Counter(default)))!.Stream!.Value;
        var at = a.Clock.GetUtcNow() + (reason == BufferReason.ClockSkew ? TimeSpan.FromDays(2) : TimeSpan.Zero);
        return new ChangeEnvelope(
            new ChangeId(Guid.Parse("01900000-0000-7000-8000-000000106e01")),
            new Coordinates(stream.Site, stream.Incarnation, new Sequence((1L << 62) + 1)),
            new Hlc(at.ToUnixTimeMilliseconds(), 0, stream.Site, stream.Incarnation),
            at,
            Lost.Kind,
            Lost.Id,
            PurgeScope.Empty,
            OperationKind.Purge,
            CoreJson.Serialize(new PurgePayload(PurgeReason.Retention, null)),
            ValueSet<EntityRef>.Empty,
            null,
            ValueSet<ContentHash>.Empty,
            isStub: false,
            removalVersion: new RemovalVersion(reason == BufferReason.UnknownOperation ? 2 : 1),
            purgeRoot: Lost);
    }

    private static Task Hold(DirectSite site, ChangeId change, OriginStream stream, Sequence at, BufferReason reason) =>
        site.Store.Transactions.Run(
            new Rewrite(async w => await w.Put(
                new BufferedChangeRow
                {
                    ChangeId = change,
                    OriginSite = stream.Site,
                    OriginIncarnation = stream.Incarnation,
                    Sequence = at,
                    Reason = reason,
                    MissingDependencies = reason == BufferReason.MissingDependencies ? new ValueSet<EntityRef>([Lost]) : ValueSet<EntityRef>.Empty,
                    ReceivedAt = site.Clock.GetUtcNow(),
                    BufferedRunTime = RunningTime.Zero,
                },
                Cancel)),
            Cancel);

    private static Task Change(DirectSite site, Func<SiteStateRow, SiteStateRow> change) =>
        site.Store.Transactions.Run(new Rewrite(async w => await w.Put(change((await w.State(Cancel))!), Cancel)), Cancel);

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");

    /// <summary>The exporter A, B's first instance, that instance's stream, and its change that waits at A.</summary>
    private sealed record Scene(DirectSite A, DirectSite B, OriginStream Stream, WaitingChange Waiting) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await A.DisposeAsync();
            await B.DisposeAsync();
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

    /// <summary>A link that keeps the requests sent through it and rewrites each answer, or loses it where the rewriting gives none.</summary>
    private sealed class RewritingLink(IPeerLink inner, Func<ReplicationMessage, ReplicationMessage?> rewrite) : IPeerLink
    {
        public List<byte[]> Requests { get; } = [];

        public async Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var answer = await inner.Send(request, cancellationToken);
            return answer is null ? null : rewrite(ReplicationMessage.FromBytes(answer))?.ToBytes();
        }
    }

    /// <summary>A link through which nothing is ever answered: the peer is out of reach.</summary>
    private sealed class Unanswered : IPeerLink
    {
        public Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);
    }
}
