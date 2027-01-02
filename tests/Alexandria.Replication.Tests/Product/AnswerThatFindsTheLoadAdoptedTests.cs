using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// I-7 (decision 149): "A seed is checked at its handshakes alone", and a restore at every handshake "and on the answer to a
// completion's call, also where that finds a mark standing (I-6)". Two attempts at one load run beside each other here, and the
// peer prunes a change that the load lacks before the second of them is answered, which a race of two actions does not reach. The
// adoption was refused for the clock at the load (T-5), and the clock is vouched for since. The last of the tests has the first of the
// two stopped at pruned history before it adopted.
public sealed class AnswerThatFindsTheLoadAdoptedTests
{
    private static readonly ChangeId AnotherChange = new(Guid.Parse("01900000-0000-7000-8000-0000000f0149"));

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Which attempt asks the peer and is answered once the other, which began later, has adopted or taken the mark.</summary>
    public enum Attempts
    {
        /// <summary>A completion, which finds what a start of the service did.</summary>
        CompletionAfterAStart,

        /// <summary>A start of the service, which finds what a completion did.</summary>
        StartAfterACompletion,

        /// <summary>A completion, which finds what another one did.</summary>
        CompletionAfterACompletion,

        /// <summary>The same at a load that had adopted before with nobody in reach, so that both completions ask for its mark.</summary>
        CompletionsThatAskForTheMark,
    }

    // "Nor does the answer to a call that finds the seed adopted meanwhile (I-6) stop it for what the exporter has pruned."
    // Catches: the check of a restore made on that answer, so that one and the same answer stops the seed or not by which of the
    // two attempts was answered first; and a seed that no handshake stops either.
    [Theory]
    [InlineData(Attempts.CompletionAfterAStart, true)]
    [InlineData(Attempts.CompletionAfterAStart, false)]
    [InlineData(Attempts.StartAfterACompletion, true)]
    [InlineData(Attempts.StartAfterACompletion, false)]
    [InlineData(Attempts.CompletionAfterACompletion, true)]
    [InlineData(Attempts.CompletionAfterACompletion, false)]
    public async Task The_answer_that_finds_a_seed_adopted_does_not_stop_it_for_what_its_exporter_has_pruned_and_the_next_handshake_does(
        Attempts attempts, bool prunedBeforeBoth)
    {
        await using var w = await World.Create();
        await using var seeded = await w.Seeded();
        if (prunedBeforeBoth)
        {
            await w.Prune();
        }

        var progress = await Attempt(w, seeded, attempts, prunesBetween: !prunedBeforeBoth);

        Assert.Equal((RestorePhase.Replaying, false, null), (progress.Phase, progress.PrunedHistory, progress.Refusal));
        Assert.Equal((RestorePhase.Replaying, false, null), await StandsAt(seeded));

        Assert.Equal(ExchangeOutcome.Completed, (await seeded.Site.OpenPull(DirectSite.SiteB, w.ToB, Cancel)).Outcome);
        Assert.Equal((RestorePhase.Replaying, true, DirectSite.SiteB), await StandsAt(seeded));
        Assert.True((await seeded.Site.CompleteRestore(w.ToB, Cancel)).PrunedHistory);
    }

    // The neighbour: "The restore stops at the handshake or the answer that shows it", also where the answer finds a mark standing
    // that the other attempt took, and also where the call is a start's, whose answer counts there as one to a completion's (I-6).
    // Catches: the exemption of a seed given to a restore, which would replay for what no one in reach can serve.
    [Theory]
    [InlineData(Attempts.CompletionAfterAStart)]
    [InlineData(Attempts.StartAfterACompletion)]
    [InlineData(Attempts.CompletionAfterACompletion)]
    [InlineData(Attempts.CompletionsThatAskForTheMark)]
    public async Task The_answer_that_finds_a_restores_mark_standing_stops_it_for_what_its_peer_has_pruned_since(Attempts attempts)
    {
        await using var w = await World.Create();
        await using var restored = await w.Restored();

        var progress = await Attempt(w, restored, attempts, prunesBetween: true);

        Assert.True(progress.PrunedHistory);
        var (_, stopped, by) = await StandsAt(restored);
        Assert.Equal((true, DirectSite.SiteB), (stopped, by));
    }

    // I-10 is asked of that answer first, at a seed as at a restore, and all else that is done with it stays: what it says of the
    // peer's incarnations is merged (I-5).
    // Catches: the answer dropped whole at a seed, for the check that is not made there.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_answer_that_finds_a_seed_adopted_still_shows_that_it_has_gone_back_and_is_merged_otherwise(bool goneBack)
    {
        await using var w = await World.Create();
        await using var seeded = await w.Seeded();
        await w.Prune();
        var retired = new IncarnationId(Guid.Parse("01900000-0000-7000-8000-0000000f0150"));
        var link = new Meanwhile<IncarnationsRequest>(w.ToB, async answer =>
        {
            Assert.Equal(RestorePhase.Replaying, (await seeded.Site.CompleteRestore(w.ToB, Cancel)).Phase);
            var own = (await seeded.Read(r => r.Counter(Cancel)))!;
            var said = Assert.IsType<IncarnationsAnswer>(ReplicationMessage.FromBytes(answer!));
            var added = goneBack
                ? new ReportedIncarnation(DirectSite.SiteA, own.Incarnation!.Value, IsCurrent: true, own.Head, null, null) { HeadChangeId = AnotherChange }
                : new ReportedIncarnation(DirectSite.SiteB, retired, IsCurrent: false, new Sequence(3), null, new Sequence(3));
            return (said with { Incarnations = [.. said.Incarnations, added] }).ToBytes();
        });

        var progress = await seeded.Site.CompleteRestore(link, Cancel);

        Assert.Equal((1, goneBack, false), (link.Met, progress.GoneBack, progress.PrunedHistory));
        var state = (await seeded.Read(r => r.State(Cancel)))!;
        Assert.Equal((goneBack, false), (state.GoneBack, state.PrunedHistory));
        var ofB = (await seeded.Read(r => r.Sites(Cancel))).Single(s => s.Id == DirectSite.SiteB);
        Assert.Equal(!goneBack, ofB.RetiredIncarnations.ContainsKey(retired));
    }

    /// <summary>What the peer tells the attempt that finds the load stopped.</summary>
    public enum Told
    {
        /// <summary>Its incarnations as they were, before it pruned: an answer on which the load would have adopted.</summary>
        NothingAgainstTheLoad,

        /// <summary>The same, after a third attempt was refused as deregistered since the stop.</summary>
        AnAnswerAfterARefusal,

        /// <summary>That it has deregistered this site.</summary>
        ThatItIsDeregistered,

        /// <summary>Another change where the load holds its site's own.</summary>
        ThatItHasGoneBack,
    }

    // I-7, I-9 (decision 140): "once found, it stands" and nothing is adopted. K-4 (decision 147 (1)), I-10: what the peer told the
    // attempt is recorded all the same: its refusal with the fence and the alert, "whatever became of the attempt"; an answer that shows
    // that the site has gone back stops it as that; and any other answer to a call ends the alert of an earlier refusal as deregistered,
    // and not its fence.
    // Catches: the attempt that returns at the stop before it looks at what it was told; and one that adopts over the stop.
    [Theory]
    [InlineData(Attempts.CompletionAfterAStart, Told.NothingAgainstTheLoad)]
    [InlineData(Attempts.CompletionAfterAStart, Told.AnAnswerAfterARefusal)]
    [InlineData(Attempts.CompletionAfterAStart, Told.ThatItIsDeregistered)]
    [InlineData(Attempts.CompletionAfterAStart, Told.ThatItHasGoneBack)]
    [InlineData(Attempts.StartAfterACompletion, Told.NothingAgainstTheLoad)]
    [InlineData(Attempts.StartAfterACompletion, Told.AnAnswerAfterARefusal)]
    [InlineData(Attempts.StartAfterACompletion, Told.ThatItIsDeregistered)]
    [InlineData(Attempts.StartAfterACompletion, Told.ThatItHasGoneBack)]
    [InlineData(Attempts.CompletionAfterACompletion, Told.NothingAgainstTheLoad)]
    [InlineData(Attempts.CompletionAfterACompletion, Told.AnAnswerAfterARefusal)]
    [InlineData(Attempts.CompletionAfterACompletion, Told.ThatItIsDeregistered)]
    [InlineData(Attempts.CompletionAfterACompletion, Told.ThatItHasGoneBack)]
    public async Task The_attempt_that_finds_a_restore_stopped_at_pruned_history_records_what_it_was_told_and_adopts_nothing(Attempts attempts, Told told)
    {
        await using var w = await World.Create();
        await using var restored = await w.Restored();
        restored.Clock.IsSynchronised = true;
        var own = await w.StreamOfA();
        var link = new Meanwhile<IncarnationsRequest>(w.ToB, async answer =>
        {
            await w.Prune();
            if (told == Told.AnAnswerAfterARefusal)
            {
                await restored.Site.CompleteRestore(
                    new Meanwhile<IncarnationsRequest>(w.ToB, async _ =>
                    {
                        await TheOtherStops();
                        return Deregistered();
                    }),
                    Cancel);
                Assert.Equal((true, PeerError.Deregistered), await FenceAndError());
            }
            else
            {
                await TheOtherStops();
                Assert.Equal((false, null), await FenceAndError());
            }

            var said = Assert.IsType<IncarnationsAnswer>(ReplicationMessage.FromBytes(answer!));
            return told switch
            {
                Told.ThatItIsDeregistered => Deregistered(),
                Told.ThatItHasGoneBack => (said with
                {
                    Incarnations = [.. said.Incarnations.Select(i => i.Stream == own.Stream ? i with { Head = own.Head, HeadChangeId = AnotherChange } : i)],
                }).ToBytes(),
                _ => answer,
            };
        });

        RestoreProgress progress;
        if (attempts == Attempts.StartAfterACompletion)
        {
            await restored.Site.Stop(Cancel);
            await restored.Site.Start(link, Cancel);
            progress = await restored.Site.CompleteRestore(null, Cancel);
        }
        else
        {
            progress = await restored.Site.CompleteRestore(link, Cancel);
        }

        Assert.Equal(1, link.Met);
        var goneBack = told == Told.ThatItHasGoneBack;
        Assert.Equal((RestorePhase.Loaded, goneBack), (progress.Phase, progress.GoneBack));
        Assert.True(goneBack || progress.PrunedHistory);
        var state = (await restored.Read(r => r.State(Cancel)))!;
        Assert.Equal((RestorePhase.Loaded, true, DirectSite.SiteB), (state.RestorePhase, state.PrunedHistory, state.PrunedHistoryPeer));
        Assert.Equal((goneBack, goneBack ? DirectSite.SiteB : (SiteId?)null), (state.GoneBack, state.GoneBackPeer));
        Assert.Null((await restored.Read(r => r.Counter(Cancel)))!.Incarnation);
        Assert.Equal(
            told switch
            {
                Told.ThatItIsDeregistered => (true, PeerError.Deregistered),
                Told.AnAnswerAfterARefusal => (true, null),
                _ => (false, (PeerError?)null),
            },
            await FenceAndError());

        async Task TheOtherStops()
        {
            if (attempts == Attempts.CompletionAfterAStart)
            {
                await restored.Site.Stop(Cancel);
                await restored.Site.Start(w.ToB, Cancel);
            }
            else
            {
                Assert.True((await restored.Site.CompleteRestore(w.ToB, Cancel)).PrunedHistory);
            }

            Assert.Equal((RestorePhase.Loaded, true, DirectSite.SiteB), await StandsAt(restored));
        }

        byte[] Deregistered() => new RefusedAnswer(restored.Clock.GetUtcNow(), RefusalReason.Deregistered).ToBytes();

        async Task<(bool Fenced, PeerError? Error)> FenceAndError()
        {
            var row = Assert.Single(await restored.Read(r => r.Peers(Cancel)));
            return (row.FencedAsDeregistered, row.LastError);
        }
    }

    /// <summary>
    /// The two attempts: the first asks, and before it is answered the other is made from its call to its end, and the peer prunes if asked.
    /// Returns how the load stands by the first's own answer, or by the next completion's where the first is a start, which answers nothing.
    /// </summary>
    private static async Task<RestoreProgress> Attempt(World w, DirectSite load, Attempts attempts, bool prunesBetween)
    {
        load.Clock.IsSynchronised = true;
        if (attempts == Attempts.CompletionsThatAskForTheMark)
        {
            await load.Site.CompleteRestore(null, Cancel);
            Assert.True((await load.Read(r => r.State(Cancel)))!.MarkPending);
        }

        var asked = 0;
        var link = new Beforehand<IncarnationsRequest>(w.ToB, async () =>
        {
            asked++;
            if (attempts == Attempts.CompletionAfterAStart)
            {
                await load.Site.Stop(Cancel);
                await load.Site.Start(w.ToB, Cancel);
            }
            else
            {
                await load.Site.CompleteRestore(w.ToB, Cancel);
            }

            var state = (await load.Read(r => r.State(Cancel)))!;
            Assert.Equal((false, false), (state.MarkPending, state.PrunedHistory));
            Assert.True(state.RestorePhase is RestorePhase.Adopted or RestorePhase.Replaying, $"Setup: expected the other attempt to adopt ({state.RestorePhase}).");
            Assert.True(state.HighWaterMark[w.Lacking.Stream] >= w.Lacking.Sequence, "Setup: expected a mark that asks for the change the load lacks.");
            if (prunesBetween)
            {
                await w.Prune();
            }
        });

        RestoreProgress progress;
        if (attempts == Attempts.StartAfterACompletion)
        {
            await load.Site.Stop(Cancel);
            await load.Site.Start(link, Cancel);
            progress = await load.Site.CompleteRestore(null, Cancel);
        }
        else
        {
            progress = await load.Site.CompleteRestore(link, Cancel);
        }

        Assert.Equal(1, asked);
        return progress;
    }

    private static async Task<(RestorePhase? Phase, bool PrunedHistory, SiteId? By)> StandsAt(DirectSite site)
    {
        var state = (await site.Read(r => r.State(Cancel)))!;
        return (state.RestorePhase, state.PrunedHistory, state.PrunedHistoryPeer);
    }

    private sealed class OutOfReach : IPeerLink
    {
        public Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);
    }

    /// <summary>
    /// A and B; a seed of B for A and a backup of A, both without a project that B wrote next, which A has acknowledged and which is
    /// old enough for B to prune it.
    /// </summary>
    private sealed class World : IAsyncDisposable
    {
        private readonly DirectSite _a;
        private readonly DirectSite _b;
        private readonly DirectSite _backup;
        private readonly byte[] _seed;

        private World(DirectSite a, DirectSite b, DirectSite backup, byte[] seed, Coordinates lacking)
        {
            (_a, _b, _backup, _seed, Lacking) = (a, b, backup, seed, lacking);
        }

        /// <summary>Where the change stands that both loads lack.</summary>
        public Coordinates Lacking { get; }

        public DirectLink ToB => new(_b.Site, DirectSite.SiteA);

        public static async Task<World> Create()
        {
            var (a, b, administrator) = await DirectSite.CreatePair();
            await a.PullFrom(b);
            await b.PullFrom(a);
            var seed = (await b.Site.ExportSeed(Cancel)).Seed!;
            var backup = await a.Backup();
            var written = await b.Site.CreateProject(administrator, "lacking", "Lacking", Cancel);
            written.AssertCommitted();
            var lacking = written.Changes[^1].Coordinates;
            await a.PullFrom(b);
            a.Clock.Advance(TimeSpan.FromDays(91));
            b.Clock.Advance(TimeSpan.FromDays(91));
            await a.PullFrom(b);
            return new World(a, b, backup, seed, lacking);
        }

        /// <summary>The seed, loaded, its adoption refused for the clock.</summary>
        public async Task<DirectSite> Seeded()
        {
            var seeded = await _a.NewInstance();
            seeded.Clock.IsSynchronised = false;
            AssertRefusedForTheClock(await seeded.Site.LoadSeed(_seed, new OutOfReach(), Cancel));
            return seeded;
        }

        /// <summary>The backup, loaded to rejoin, its adoption refused for the clock.</summary>
        public async Task<DirectSite> Restored()
        {
            _backup.Clock.IsSynchronised = false;
            AssertRefusedForTheClock(await _backup.Site.RestoreBackup(new RestoreOptions(true, false, false), new OutOfReach(), Cancel));
            return _backup;
        }

        /// <summary>The stream that A writes, and its head, which stood there when the backup was taken.</summary>
        public async Task<(OriginStream Stream, Sequence Head)> StreamOfA()
        {
            var counter = (await _a.Read(r => r.Counter(Cancel)))!;
            return (new OriginStream(DirectSite.SiteA, counter.Incarnation!.Value), counter.Head);
        }

        public async Task Prune() =>
            Assert.Contains((await _b.Site.PruneChangeLog(Cancel)).Pruned, c => c.Coordinates == Lacking);

        public async ValueTask DisposeAsync()
        {
            await _backup.DisposeAsync();
            await _b.DisposeAsync();
            await _a.DisposeAsync();
        }

        private static void AssertRefusedForTheClock(RestoreProgress progress) =>
            Assert.Equal((RestorePhase.Loaded, ReadOnlyCause.ClockUncorroborated), (progress.Phase, progress.Refusal?.ReadOnly));
    }
}
