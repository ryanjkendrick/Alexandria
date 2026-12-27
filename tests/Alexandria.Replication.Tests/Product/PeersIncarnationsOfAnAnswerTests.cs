using Alexandria.Core;
using Alexandria.Core.Clocks;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// I-5 (decision 145): of the answer to the read-only incarnation call, "what it says of another site's incarnations is merged
// as from an exchange, or kept where the site holds no row of that site: by an adoption made on it, by a completion that it
// does not stop, though its fresh adoption be refused (I-6), and by an enabling that is not refused", and "what it says of the
// site's own incarnations is taken in only by an adoption made on it". The rows are read here, which the contract shows only by
// what comes of them.
public sealed class PeersIncarnationsOfAnAnswerTests
{
    private static readonly SiteId SiteC = new(Guid.Parse("0c000000-0000-0000-0000-0000000000ea"));
    private static readonly IncarnationId OfC = new(Guid.Parse("01900000-0000-7000-8000-0000000f1c01"));
    private static readonly IncarnationId NewerOfB = new(Guid.Parse("01900000-0000-7000-8000-0000000f1c02"));
    private static readonly IncarnationId LaterOfA = new(Guid.Parse("01900000-0000-7000-8000-0000000f1c03"));
    private static readonly IncarnationId RetiredOfA = new(Guid.Parse("01900000-0000-7000-8000-0000000f1c04"));

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Which attempt takes the answer.</summary>
    public enum Attempt
    {
        /// <summary>A completion of a restore that rejoins, whose mark is pending.</summary>
        Completion,

        /// <summary>The same, where the answer names a later incarnation of the site and the clock refuses the fresh adoption.</summary>
        CompletionRefusedAfresh,

        /// <summary>A completion of an isolated restore, which a start adopts while the call is on its way.</summary>
        CompletionOfOneAdoptedMeanwhile,

        /// <summary>An enabling after an isolated restore.</summary>
        Enabling,
    }

    /// <summary>What becomes of an attempt that merges nothing.</summary>
    public enum End
    {
        GoneBack,
        PrunedHistory,
        RefusedAfresh,
    }

    // Catches: the mark and the report of a newer incarnation of the peer taken from an answer, and the incarnation itself left
    // unknown, so that an older instance passes for the current one at the next pull; the site's own incarnations taken in with
    // the others, by which a completion refused for a wrong clock would be shut for good (I-8).
    [Theory]
    [InlineData(Attempt.Completion)]
    [InlineData(Attempt.CompletionRefusedAfresh)]
    [InlineData(Attempt.CompletionOfOneAdoptedMeanwhile)]
    [InlineData(Attempt.Enabling)]
    public async Task What_the_answer_says_of_other_sites_is_merged_or_kept_and_what_it_says_of_this_site_is_not(Attempt attempt)
    {
        var (a, b, _) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        await a.PullFrom(b);
        await using var restored = await a.Backup();
        var meanwhile = attempt == Attempt.CompletionOfOneAdoptedMeanwhile;
        await Load(restored, rejoin: attempt is Attempt.Completion or Attempt.CompletionRefusedAfresh, adopts: !meanwhile);
        var known = await RowOf(restored, DirectSite.SiteB);
        SiteRow? own = null;
        var refused = attempt == Attempt.CompletionRefusedAfresh;
        var link = new Meanwhile<IncarnationsRequest>(new DirectLink(b.Site, DirectSite.SiteA), async answer =>
        {
            if (meanwhile)
            {
                await restored.Site.Start(null, Cancel);
            }

            if (refused)
            {
                PutClockAhead(restored);
            }

            own = await RowOf(restored, DirectSite.SiteA);
            return Rewritten(answer, x => x with { Incarnations = [.. WithAnotherOfSiteA(WithNewerPeer(x.Incarnations, known!), b, later: refused), OfSiteC(b)] });
        });

        var progress = attempt == Attempt.Enabling ? await restored.Site.EnableReplication(link, Cancel) : await restored.Site.CompleteRestore(link, Cancel);

        Assert.Equal((1, refused ? ReadOnlyCause.ClockJumped : null), (link.Met, progress.Refusal?.ReadOnly));
        var peer = (await RowOf(restored, DirectSite.SiteB))!;
        Assert.Equal((NewerOfB, true), (peer.CurrentIncarnation, peer.RetiredIncarnations.ContainsKey(known!.CurrentIncarnation)));
        Assert.Equal(own, await RowOf(restored, DirectSite.SiteA));
        var kept = Assert.Single(await restored.Read(r => r.PendingIncarnations(Cancel)));
        Assert.Equal((SiteC, OfC), (kept.Site, Assert.Single(kept.Incarnations).Incarnation));
    }

    // "One that the answer stops, an enabling that is refused and a load that adopts nothing merge neither."
    // Catches: an instance changed by an answer that it did not go on with, as by the word of a peer it is to be seeded from.
    // The refused enabling is caught only where it commits: it rolls back all that it did, so nothing it leaves can show a merge
    // made before the refusal, and none that is undone breaks the rule.
    [Theory]
    [InlineData(End.GoneBack, true)]
    [InlineData(End.GoneBack, false)]
    [InlineData(End.PrunedHistory, true)]
    [InlineData(End.PrunedHistory, false)]
    [InlineData(End.RefusedAfresh, true)]
    public async Task An_attempt_that_the_answer_stops_and_a_refused_enabling_merge_nothing_of_it(End end, bool enabling)
    {
        var (a, b, _) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        await a.PullFrom(b);
        await using var restored = await a.Backup();
        await Load(restored, rejoin: !enabling, adopts: true);
        var known = (await RowOf(restored, DirectSite.SiteB))!;
        var own = (await RowOf(restored, DirectSite.SiteA))!;
        var link = new Meanwhile<IncarnationsRequest>(new DirectLink(b.Site, DirectSite.SiteA), answer =>
        {
            if (end == End.RefusedAfresh)
            {
                PutClockAhead(restored);
            }

            return Task.FromResult<byte[]?>(Rewritten(answer, x => x with
            {
                Incarnations =
                [
                    .. (end == End.RefusedAfresh ? WithAnotherOfSiteA(WithNewerPeer(x.Incarnations, known), b, later: true) : WithNewerPeer(x.Incarnations, known))
                        .Select(i => end == End.PrunedHistory && i.Incarnation == NewerOfB ? i with { Lowest = i.Head } : i),
                    .. end == End.GoneBack
                        ? [new ReportedIncarnation(DirectSite.SiteA, own.CurrentIncarnation, true, new Sequence(1_000), own.CurrentIncarnationHlc, null)]
                        : Array.Empty<ReportedIncarnation>(),
                    OfSiteC(b),
                ],
            }));
        });

        var progress = enabling ? await restored.Site.EnableReplication(link, Cancel) : await restored.Site.CompleteRestore(link, Cancel);

        Assert.Equal(
            (1, end == End.GoneBack, end == End.PrunedHistory, end switch { End.GoneBack => ReadOnlyCause.GoneBack, End.RefusedAfresh => ReadOnlyCause.ClockJumped, _ => null }),
            (link.Met, progress.GoneBack, progress.PrunedHistory, progress.Refusal?.ReadOnly));
        Assert.Equal(known, await RowOf(restored, DirectSite.SiteB));
        Assert.Equal(own, await RowOf(restored, DirectSite.SiteA));
        Assert.Empty(await restored.Read(r => r.PendingIncarnations(Cancel)));
    }

    // The load whose adoption the clock refuses, answered by its peer.
    [Fact]
    public async Task A_load_that_adopts_nothing_merges_nothing_of_the_answer()
    {
        var (a, b, _) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        await a.PullFrom(b);
        await using var restored = await a.Backup();
        var known = (await RowOf(restored, DirectSite.SiteB))!;
        var own = await RowOf(restored, DirectSite.SiteA);
        PutClockAhead(restored);
        var link = new Meanwhile<IncarnationsRequest>(
            new DirectLink(b.Site, DirectSite.SiteA),
            answer => Task.FromResult<byte[]?>(Rewritten(answer, x => x with { Incarnations = [.. WithAnotherOfSiteA(WithNewerPeer(x.Incarnations, known), b, later: true), OfSiteC(b)] })));

        var loaded = await restored.Site.RestoreBackup(new RestoreOptions(true, false, false), link, Cancel);

        Assert.Equal((1, RestorePhase.Loaded, ReadOnlyCause.ClockUncorroborated), (link.Met, loaded.Phase, loaded.Refusal?.ReadOnly));
        Assert.Equal(known, await RowOf(restored, DirectSite.SiteB));
        Assert.Equal(own, await RowOf(restored, DirectSite.SiteA));
        Assert.Empty(await restored.Read(r => r.PendingIncarnations(Cancel)));
    }

    // C-192 with the instances themselves, and what the site records of them.
    // Catches: the older instance's answer to the next pull taken as the current one's: its report in place of the newer one's,
    // the mark lowered to what it holds, and the restore opened whole without what the newer one has written.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_restore_whose_mark_a_newer_instance_of_its_peer_gave_keeps_it_when_the_older_one_answers_next(bool enabling)
    {
        var (a, b, administrator) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        await a.PullFrom(b);
        await using var restored = await a.Backup();
        await using var newer = await b.Backup();
        a.Clock.Advance(TimeSpan.FromMinutes(1));
        b.Clock.Advance(TimeSpan.FromMinutes(1));
        var toA = new DirectLink(a.Site, DirectSite.SiteB);
        await newer.Site.RestoreBackup(new RestoreOptions(true, false, false), toA, Cancel);
        await newer.PullFrom(a);
        Assert.Equal(ServiceMode.Open, (await newer.Site.CompleteRestore(toA, Cancel)).Mode);
        var written = (await newer.Site.CreateProject(administrator, "later", "Later", Cancel)).AssertCommitted();
        var counter = (await newer.Read(r => r.Counter(Cancel)))!;
        await Load(restored, rejoin: !enabling, adopts: true);
        var toNewer = new DirectLink(newer.Site, DirectSite.SiteA);
        var toOlder = new DirectLink(b.Site, DirectSite.SiteA);

        var answered = enabling ? await restored.Site.EnableReplication(toNewer, Cancel) : await restored.Site.CompleteRestore(toNewer, Cancel);

        Assert.NotEqual(ServiceMode.Open, answered.Mode);
        Assert.Equal(ExchangeOutcome.Completed, (await restored.PullFrom(b)).Outcome);
        var state = (await restored.Read(r => r.State(Cancel)))!;
        Assert.Equal((counter.Incarnation, true, counter.Head), (state.PeerReportedBy, state.OlderPeerAnswered, state.HighWaterMark[counter.Stream!.Value]));
        Assert.Equal(RestorePhase.Replaying, (await restored.Site.CompleteRestore(toOlder, Cancel)).Phase);

        await restored.PullFrom(newer);

        Assert.Equal(ServiceMode.Open, (await restored.Site.CompleteRestore(toNewer, Cancel)).Mode);
        Assert.NotNull(await restored.Read(r => r.Find<ProjectRow>(written.Id, Cancel)));
    }

    // ---- An answer that comes after another attempt has left no mark to capture --------------------

    /// <summary>What another attempt did while the call of a completion was with the peer.</summary>
    public enum Before
    {
        /// <summary>A start that reached nobody adopted an isolated restore.</summary>
        Adopted,

        /// <summary>The same, and a completion that reached nobody opened it isolated.</summary>
        OpenedIsolated,

        /// <summary>A start adopted a restore that rejoins on the answer of an older instance of the peer, which gave the mark.</summary>
        AdoptedOnAnOlderInstancesAnswer,

        /// <summary>A completion that reached nobody opened a restore that rejoins degraded, on the operator's acknowledgement.</summary>
        OpenedDegraded,
    }

    // I-10: "The comparison is made [...] before anything else the exchange brings is merged", and an instance that has gone back
    // "stops for good". The answer shows another change at the head of the loaded stream; without the other attempt the load
    // would have stopped on it before it adopted.
    // Catches: the answer merged and the alert ended, and the restore opened, taking writes on rows that the peer has passed.
    [Theory]
    [InlineData(Before.Adopted)]
    [InlineData(Before.OpenedIsolated)]
    [InlineData(Before.AdoptedOnAnOlderInstancesAnswer)]
    [InlineData(Before.OpenedDegraded)]
    public async Task An_answer_that_shows_the_restore_has_gone_back_stops_it_though_another_attempt_came_first(Before before)
    {
        var (a, b, administrator) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        await a.PullFrom(b);
        await b.PullFrom(a);
        await using var restored = await a.Backup();
        await Load(restored, rejoin: before is Before.AdoptedOnAnOlderInstancesAnswer or Before.OpenedDegraded, adopts: before == Before.OpenedDegraded, acknowledged: true);
        var known = (await RowOf(restored, DirectSite.SiteB))!;
        var mode = ServiceMode.Maintenance;
        var link = new Meanwhile<IncarnationsRequest>(new DirectLink(b.Site, DirectSite.SiteA), async answer =>
        {
            await ComesFirst(restored, before, b);
            mode = (await restored.Read(r => r.State(Cancel)))!.Mode;
            return Rewritten(answer, x => x with
            {
                Incarnations =
                [
                    .. WithNewerPeer(x.Incarnations, known).Select(i => i.Site == DirectSite.SiteA ? i with { HeadChangeId = new ChangeId(Guid.CreateVersion7()) } : i),
                    OfSiteC(b),
                ],
            });
        });

        var progress = await restored.Site.CompleteRestore(link, Cancel);

        Assert.Equal((1, true, ReadOnlyCause.GoneBack), (link.Met, progress.GoneBack, progress.Refusal?.ReadOnly));
        var state = (await restored.Read(r => r.State(Cancel)))!;
        Assert.Equal((true, mode), (state.GoneBack, state.Mode));
        Assert.Equal(known, await RowOf(restored, DirectSite.SiteB));
        Assert.Empty(await restored.Read(r => r.PendingIncarnations(Cancel)));
        Assert.Equal(ReadOnlyCause.GoneBack, (await restored.Site.CreateProject(administrator, "after", "After", Cancel)).Refusal?.ReadOnly);
    }

    // K-4: "One whose call is answered ends the alert, whatever becomes of the restore, and leaves the fence", and I-5. The
    // completion began before the restore opened, and had something to complete when it asked (K-2).
    // Catches: the answer dropped because the restore is open, its alert standing until the next exchange.
    [Fact]
    public async Task An_answer_that_comes_after_the_restore_opened_degraded_ends_the_alert_and_is_merged()
    {
        var (a, b, administrator) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        await a.PullFrom(b);
        (await b.Site.DeregisterPeer(administrator, DirectSite.SiteA, Cancel)).AssertCommitted();
        Assert.Equal(ExchangeOutcome.RefusedDeregistered, (await a.PullFrom(b)).Outcome);
        (await b.Site.RegisterPeer(administrator, DirectSite.SiteA, Cancel)).AssertCommitted();
        await using var restored = await a.Backup();
        await Load(restored, rejoin: true, adopts: true, acknowledged: true);
        var known = (await RowOf(restored, DirectSite.SiteB))!;
        var link = new Meanwhile<IncarnationsRequest>(new DirectLink(b.Site, DirectSite.SiteA), async answer =>
        {
            await ComesFirst(restored, Before.OpenedDegraded, b);
            Assert.Equal(PeerError.Deregistered, Assert.Single(await restored.Read(r => r.Peers(Cancel))).LastError);
            return Rewritten(answer, x => x with { Incarnations = [.. WithNewerPeer(x.Incarnations, known), OfSiteC(b)] });
        });

        var progress = await restored.Site.CompleteRestore(link, Cancel);

        Assert.Equal((1, ServiceMode.OpenDegraded), (link.Met, progress.Mode));
        var peer = Assert.Single(await restored.Read(r => r.Peers(Cancel)));
        Assert.Equal((null, true), (peer.LastError, peer.FencedAsDeregistered));
        Assert.Equal(NewerOfB, (await RowOf(restored, DirectSite.SiteB))!.CurrentIncarnation);
        Assert.Equal(SiteC, Assert.Single(await restored.Read(r => r.PendingIncarnations(Cancel))).Site);
    }

    // K-4: a restore that rejoins registers the peer it was pointed at "at the peer's first answer at which the site may write",
    // that of a completion's call among them, and "one that names an incarnation of the site adopted above the restore's own
    // registers the peer only in the fresh adoption made on it".
    // Catches: a site that is open and holds no peer though its peer has answered it; one that registers under an incarnation
    // that a later one has replaced.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_answer_that_comes_after_the_restore_opened_degraded_registers_the_peer_where_the_site_may_write(bool replaced)
    {
        await using var a = await DirectSite.Create();
        await using var b = await DirectSite.Create(DirectSite.SiteB, "B", machine: 2);
        var bootstrap = await a.Site.Initialise(Cancel);
        await using var restored = await a.Backup();
        (await a.Site.RegisterPeer(bootstrap.Administrator, DirectSite.SiteB, Cancel)).AssertCommitted();
        await b.Site.LoadSeed((await a.Site.ExportSeed(Cancel)).Seed!, new DirectLink(a.Site, DirectSite.SiteB), Cancel);
        Assert.Equal(RestorePhase.Open, (await b.Site.CompleteRestore(Cancel)).Phase);
        await restored.Site.RestoreBackup(new RestoreOptions(true, true, false) { Peer = DirectSite.SiteB }, null, Cancel);
        var link = new Meanwhile<IncarnationsRequest>(new DirectLink(b.Site, DirectSite.SiteA), async answer =>
        {
            await ComesFirst(restored, Before.OpenedDegraded, b);
            Assert.Empty(await restored.Read(r => r.Peers(Cancel)));
            return replaced
                ? (Assert.IsType<IncarnationsAnswer>(ReplicationMessage.FromBytes(answer!)) is var x ? x with { Incarnations = [.. WithAnotherOfSiteA(x.Incarnations, b, later: true)] } : x).ToBytes()
                : answer;
        });

        var progress = await restored.Site.CompleteRestore(link, Cancel);

        Assert.Equal((1, ServiceMode.OpenDegraded), (link.Met, progress.Mode));
        Assert.Equal(replaced ? [] : [DirectSite.SiteB], (await restored.Read(r => r.Peers(Cancel))).Where(p => p.IsPeer).Select(p => p.Site));
    }

    // I-5, I-6 (decision 146 (2)): of two completions under way, the older instance of the peer, which passes for the current one,
    // answers the one that commits first and gives the mark, and the newer instance answers the other. That answer, judged as if
    // merged, shows whose the mark is: it is pending, and is taken from the answer with its report.
    // Catches: the older one's mark left standing because it is asked for before the answer is judged, and the restore opened
    // whole on it, without what the newer one has written.
    [Fact]
    public async Task A_restore_does_not_open_on_an_older_instances_word_where_the_newer_one_answered_the_completion_that_came_second()
    {
        var (a, b, administrator) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        await a.PullFrom(b);
        await using var restored = await a.Backup();
        (await b.Site.CreateProject(administrator, "of-both", "Of both", Cancel)).AssertCommitted();
        await using var newer = await b.Backup();
        a.Clock.Advance(TimeSpan.FromMinutes(1));
        b.Clock.Advance(TimeSpan.FromMinutes(1));
        var toA = new DirectLink(a.Site, DirectSite.SiteB);
        await newer.Site.RestoreBackup(new RestoreOptions(true, false, false), toA, Cancel);
        await newer.PullFrom(a);
        Assert.Equal(ServiceMode.Open, (await newer.Site.CompleteRestore(toA, Cancel)).Mode);
        var written = (await newer.Site.CreateProject(administrator, "later", "Later", Cancel)).AssertCommitted();
        await Load(restored, rejoin: true, adopts: true);
        var toOlder = new DirectLink(b.Site, DirectSite.SiteA);
        var link = new Meanwhile<IncarnationsRequest>(new DirectLink(newer.Site, DirectSite.SiteA), async answer =>
        {
            Assert.Equal(RestorePhase.Replaying, (await restored.Site.CompleteRestore(toOlder, Cancel)).Phase);
            Assert.False((await restored.Read(r => r.State(Cancel)))!.MarkPending);
            return answer;
        });

        Assert.Equal((RestorePhase.Replaying, 1), ((await restored.Site.CompleteRestore(link, Cancel)).Phase, link.Met));

        Assert.Equal(ExchangeOutcome.Completed, (await restored.PullFrom(b)).Outcome);
        var state = (await restored.Read(r => r.State(Cancel)))!;
        var counter = (await newer.Read(r => r.Counter(Cancel)))!;
        Assert.Equal((counter.Incarnation, counter.Incarnation, false), (state.MarkGivenBy, state.PeerReportedBy, state.MarkPending));
        Assert.Equal(counter.Head, state.HighWaterMark[counter.Stream!.Value]);
        Assert.Equal(RestorePhase.Replaying, (await restored.Site.CompleteRestore(toOlder, Cancel)).Phase);

        await restored.PullFrom(newer);

        Assert.Equal(ServiceMode.Open, (await restored.Site.CompleteRestore(link, Cancel)).Mode);
        Assert.NotNull(await restored.Read(r => r.Find<ProjectRow>(written.Id, Cancel)));
    }

    // I-7: a restore "stops only for what its replay still needs". The mark is the older instance's, and the answer that comes
    // second is of a newer one that has pruned what lies below it.
    // Catches: a replay that goes on, and takes in what the peer says that it is to be seeded from.
    [Fact]
    public async Task An_answer_that_shows_that_the_peer_pruned_what_the_replay_needs_stops_it_though_the_mark_was_taken_before()
    {
        var (a, b, administrator) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        await a.PullFrom(b);
        await using var restored = await a.Backup();
        (await b.Site.CreateProject(administrator, "one", "One", Cancel)).AssertCommitted();
        (await b.Site.CreateProject(administrator, "two", "Two", Cancel)).AssertCommitted();
        await Load(restored, rejoin: true, adopts: true);
        var known = (await RowOf(restored, DirectSite.SiteB))!;
        var link = new Meanwhile<IncarnationsRequest>(new DirectLink(b.Site, DirectSite.SiteA), async answer =>
        {
            Assert.Equal(RestorePhase.Replaying, (await restored.Site.CompleteRestore(new DirectLink(b.Site, DirectSite.SiteA), Cancel)).Phase);
            return Rewritten(answer, x => x with
            {
                Incarnations = [.. WithNewerPeer(x.Incarnations, known).Select(i => i.Incarnation == known.CurrentIncarnation ? i with { Lowest = i.Head } : i)],
            });
        });

        var progress = await restored.Site.CompleteRestore(link, Cancel);

        Assert.Equal((1, true), (link.Met, progress.PrunedHistory));
        Assert.Equal(known, await RowOf(restored, DirectSite.SiteB));
    }

    // K-4, "whatever becomes of the restore": of three completions under way the first to commit is stopped at pruned history, the
    // second is refused as deregistered, and the third is answered.
    // Catches: the alert of the refusal left standing at a restore that asks its peer nothing any more; anything else of the
    // answer taken in there.
    [Fact]
    public async Task An_answer_that_comes_after_the_restore_stopped_at_pruned_history_ends_the_alert_alone()
    {
        var (a, b, administrator) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        await a.PullFrom(b);
        await using var restored = await a.Backup();
        (await b.Site.CreateProject(administrator, "one", "One", Cancel)).AssertCommitted();
        (await b.Site.CreateProject(administrator, "two", "Two", Cancel)).AssertCommitted();
        await Load(restored, rejoin: true, adopts: true);
        var known = (await RowOf(restored, DirectSite.SiteB))!;
        var toB = new DirectLink(b.Site, DirectSite.SiteA);
        var pruned = new Meanwhile<IncarnationsRequest>(toB, answer => Task.FromResult<byte[]?>(Rewritten(answer, x => x with
        {
            Incarnations = [.. WithNewerPeer(x.Incarnations, known).Select(i => i.Incarnation == known.CurrentIncarnation ? i with { Lowest = i.Head } : i)],
        })));
        var refused = new Meanwhile<IncarnationsRequest>(toB, async _ =>
        {
            Assert.True((await restored.Site.CompleteRestore(pruned, Cancel)).PrunedHistory);
            return new RefusedAnswer(b.Clock.GetUtcNow(), RefusalReason.Deregistered).ToBytes();
        });
        var link = new Meanwhile<IncarnationsRequest>(toB, async answer =>
        {
            Assert.True((await restored.Site.CompleteRestore(refused, Cancel)).PrunedHistory);
            Assert.Equal(PeerError.Deregistered, Assert.Single(await restored.Read(r => r.Peers(Cancel))).LastError);
            return Rewritten(answer, x => x with { Incarnations = [.. WithNewerPeer(x.Incarnations, known), OfSiteC(b)] });
        });

        var progress = await restored.Site.CompleteRestore(link, Cancel);

        Assert.Equal((1, true), (link.Met, progress.PrunedHistory));
        var peer = Assert.Single(await restored.Read(r => r.Peers(Cancel)));
        Assert.Equal((null, true), (peer.LastError, peer.FencedAsDeregistered));
        Assert.Equal(known, await RowOf(restored, DirectSite.SiteB));
        Assert.Empty(await restored.Read(r => r.PendingIncarnations(Cancel)));
    }

    private static async Task ComesFirst(DirectSite restored, Before before, DirectSite older)
    {
        if (before != Before.OpenedDegraded)
        {
            await restored.Site.Start(before == Before.AdoptedOnAnOlderInstancesAnswer ? new DirectLink(older.Site, DirectSite.SiteA) : null, Cancel);
        }

        if (before is Before.OpenedIsolated or Before.OpenedDegraded)
        {
            await restored.Site.CompleteRestore(null, Cancel);
        }

        var state = (await restored.Read(r => r.State(Cancel)))!;
        Assert.Equal(
            before switch
            {
                Before.Adopted => (RestorePhase.Adopted, ServiceMode.Maintenance, false),
                Before.OpenedIsolated => (RestorePhase.Open, ServiceMode.OpenIsolated, false),
                Before.OpenedDegraded => (RestorePhase.Open, ServiceMode.OpenDegraded, true),
                _ => (RestorePhase.Adopted, ServiceMode.Maintenance, false),
            },
            (state.RestorePhase, state.Mode, state.MarkPending));
    }

    /// <summary>Loads the backup with its peer out of reach; where it is not to adopt yet, the clock refuses it and is right again after.</summary>
    private static async Task Load(DirectSite restored, bool rejoin, bool adopts, bool acknowledged = false)
    {
        if (!adopts)
        {
            PutClockAhead(restored);
        }

        var loaded = await restored.Site.RestoreBackup(new RestoreOptions(rejoin, acknowledged, false), null, Cancel);
        Assert.Equal(!adopts ? RestorePhase.Loaded : rejoin ? RestorePhase.Adopted : RestorePhase.Open, loaded.Phase);
        restored.Clock.IsSynchronised = true;
    }

    private static void PutClockAhead(DirectSite site)
    {
        site.Clock.IsSynchronised = false;
        site.Clock.JumpWall(TimeSpan.FromHours(1));
    }

    private static Task<SiteRow?> RowOf(DirectSite site, SiteId of) => site.Read(r => r.Find<SiteRow>(new EntityId(of.Value), Cancel));

    private static byte[] Rewritten(byte[]? answer, Func<IncarnationsAnswer, IncarnationsAnswer> rewrite) =>
        rewrite(Assert.IsType<IncarnationsAnswer>(ReplicationMessage.FromBytes(answer!)) with { Reporter = NewerOfB }).ToBytes();

    /// <summary>The report with a newer incarnation of B's site current in it, two changes written, and the one that <paramref name="known"/> gives retired.</summary>
    private static IEnumerable<ReportedIncarnation> WithNewerPeer(IReadOnlyList<ReportedIncarnation> reported, SiteRow known)
    {
        var old = reported.Single(i => i.Site == DirectSite.SiteB && i.Incarnation == known.CurrentIncarnation);
        return reported.Where(i => i != old).Concat(
        [
            old with { IsCurrent = false, AdoptionHlc = null, Fence = old.Head },
            new ReportedIncarnation(
                DirectSite.SiteB, NewerOfB, true, new Sequence(2), new Hlc(known.CurrentIncarnationHlc.PhysicalMilliseconds + 1, 0, DirectSite.SiteB, NewerOfB), null) { Lowest = new Sequence(1) },
        ]);
    }

    /// <summary>
    /// The report with an incarnation of A's site in it that A does not know: one adopted later than any here, current in place
    /// of the one the peer knew, or a retired one.
    /// </summary>
    private static IEnumerable<ReportedIncarnation> WithAnotherOfSiteA(IEnumerable<ReportedIncarnation> reported, DirectSite peer, bool later) => later
        ? reported.Select(i => i.Site == DirectSite.SiteA && i.IsCurrent ? i with { IsCurrent = false, AdoptionHlc = null, Fence = i.Head } : i)
            .Append(new ReportedIncarnation(DirectSite.SiteA, LaterOfA, true, new Sequence(1), Later(peer, DirectSite.SiteA, LaterOfA), null) { Lowest = new Sequence(1) })
        : reported.Append(new ReportedIncarnation(DirectSite.SiteA, RetiredOfA, false, new Sequence(1), null, new Sequence(1)) { Lowest = new Sequence(1) });

    private static ReportedIncarnation OfSiteC(DirectSite peer) =>
        new(SiteC, OfC, true, new Sequence(1), Later(peer, SiteC, OfC), null) { Lowest = new Sequence(1) };

    private static Hlc Later(DirectSite peer, SiteId site, IncarnationId incarnation) =>
        new(HlcClock.PhysicalOf(peer.Clock.GetUtcNow() + TimeSpan.FromMinutes(1)), 0, site, incarnation);
}
