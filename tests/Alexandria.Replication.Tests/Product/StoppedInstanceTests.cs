using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Seeds;
using Alexandria.Replication.Sites;

namespace Alexandria.Replication.Tests.Product;

// I-9 (decisions 146 and 147): "Of an exchange that was under way when it stopped, such a restore or seed load applies and
// records nothing more, but for a refusal that its peer gives it", and "Where the instance has stopped by the time a pull ends
// whose handshake was completed, the pull answers by that". The instance is stopped here by something else while its pull is
// under way, which the simulation, where one step ends before the next begins, cannot show.
public sealed class StoppedInstanceTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>What stopped the instance while its pull was under way.</summary>
    public enum Stop
    {
        Nothing,
        GoneBack,
        AtPrunedHistory,
    }

    /// <summary>The later request of the pull during which it stopped.</summary>
    public enum During
    {
        Changes,
        ChunkSets,
    }

    public enum Answer
    {
        Given,
        None,
        Refused,
    }

    public static TheoryData<Stop, During, Answer> Pulls { get; } =
        new(from stop in Enum.GetValues<Stop>() from during in Enum.GetValues<During>() from answer in Enum.GetValues<Answer>() select (stop, during, answer));

    // Catches: a peer that has answered told of as out of reach; a restore that takes in, after it has stopped, what is lost with
    // it; a refusal not recorded, or hidden behind the stop; and a pull said to be completed at an instance that goes on, though
    // its peer had gone out of reach.
    [Theory]
    [MemberData(nameof(Pulls))]
    public async Task A_pull_answers_by_how_its_instance_stands_when_it_ends_and_takes_nothing_of_an_answer_under_way(Stop stop, During during, Answer answer)
    {
        var (a, b, administrator) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        await using var seeded = await SeededWithoutItsChunks(a, b, administrator);
        if (during == During.Changes)
        {
            (await a.Site.CreateProject(administrator, "later", "Later", Cancel)).AssertCommitted();
        }

        object[]? before = null;
        async Task<byte[]?> Meanwhile(byte[]? given)
        {
            StopIt(seeded, stop);
            seeded.Clock.Advance(TimeSpan.FromMinutes(1));
            before ??= await Held(seeded);
            return answer switch
            {
                Answer.Given => given,
                Answer.None => null,
                _ => new RefusedAnswer(a.Clock.GetUtcNow(), RefusalReason.Deregistered).ToBytes(),
            };
        }

        var chunks = new Meanwhile<ChunkSetsRequest>(new DirectLink(a.Site, DirectSite.SiteB), during == During.ChunkSets ? Meanwhile : Task.FromResult);
        var link = new Meanwhile<ChangesRequest>(chunks, during == During.Changes ? Meanwhile : Task.FromResult);

        var pull = await seeded.Site.Pull(DirectSite.SiteA, link, Cancel);

        Assert.NotNull(before);
        Assert.Equal(
            (stop, answer) switch
            {
                (Stop.GoneBack, _) => ExchangeOutcome.Unreachable,
                (_, Answer.Refused) => ExchangeOutcome.RefusedDeregistered,
                (Stop.Nothing, Answer.None) => ExchangeOutcome.Unreachable,
                _ => ExchangeOutcome.Completed,
            },
            pull.Outcome);
        if (stop == Stop.Nothing)
        {
            Assert.Equal(answer == Answer.Given, (pull.Delivered.Count + pull.ChunkSetsObtained.Count) != 0);
            return;
        }

        Assert.Empty(pull.Delivered);
        Assert.Empty(pull.ChunkSetsObtained);
        if (stop == Stop.AtPrunedHistory && answer == Answer.Refused)
        {
            var peer = Assert.Single(await seeded.Read(r => r.Peers(Cancel)));
            Assert.Equal((PeerError.Deregistered, true), (peer.LastError, peer.FencedAsDeregistered));
        }
        else
        {
            Assert.Equal(before, await Held(seeded));
        }

        // The instance takes part in nothing from now on, and asks nothing.
        var (asked, askedChunks) = (link.Met, chunks.Met);
        Assert.Equal(ExchangeOutcome.Unreachable, (await seeded.Site.Pull(DirectSite.SiteA, link, Cancel)).Outcome);
        Assert.Equal((asked, askedChunks), (link.Met, chunks.Met));
    }

    // "Whether the instance has gone back is asked first [...]: any other finds the peer out of reach, whatever was completed
    // before". Nothing was left to ask for, so that no step of the pull meets the stop.
    // Catches: the pull completed at an instance that has gone back, because the step that asks nothing says so.
    [Theory]
    [InlineData(Stop.GoneBack, ExchangeOutcome.Unreachable)]
    [InlineData(Stop.AtPrunedHistory, ExchangeOutcome.Completed)]
    public async Task A_pull_that_had_nothing_left_to_ask_for_answers_by_how_its_instance_stands(Stop stop, ExchangeOutcome expected)
    {
        var (a, b, _) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        await b.PullFrom(a);
        await b.PullFrom(a);

        // The transactions: the handshake's, and the consistent read of the chunk sets that are wanted, of which there are none.
        b.Transactions.At(2, () => StopIt(b, stop));
        var pull = await b.PullFrom(a);

        var state = (await b.Read(r => r.State(Cancel)))!;
        Assert.True(state.GoneBack || state.PrunedHistory, "Setup: B is to have stopped before its pull ended.");
        Assert.Equal(expected, pull.Outcome);
    }

    // "A pull whose handshake is answered after either stop finds the peer out of reach", and "An answer that it would itself have
    // refused for the rule version (P-9) is dropped as any other is".
    // Catches: the answer merged, its report or its versions recorded, or the counter stored.
    [Theory]
    [InlineData(Stop.GoneBack, false)]
    [InlineData(Stop.GoneBack, true)]
    [InlineData(Stop.AtPrunedHistory, false)]
    [InlineData(Stop.AtPrunedHistory, true)]
    public async Task A_handshake_that_is_answered_after_the_stop_is_dropped_whole(Stop stop, bool ofARefusedVersion)
    {
        var (a, b, administrator) = await DirectSite.CreatePair();
        await using var first = a;
        await using var second = b;
        await b.PullFrom(a);
        (await a.Site.CreateProject(administrator, "later", "Later", Cancel)).AssertCommitted();
        object[]? before = null;
        var link = new Meanwhile<PullRequest>(new DirectLink(a.Site, DirectSite.SiteB), async answer =>
        {
            StopIt(b, stop);
            b.Clock.Advance(TimeSpan.FromMinutes(1));
            before = await Held(b);
            var given = Assert.IsType<PullAnswer>(ReplicationMessage.FromBytes(answer!));
            return ofARefusedVersion ? (given with { Rules = new RulesStated(0, 0) }).ToBytes() : answer;
        });

        var pull = await b.Site.Pull(DirectSite.SiteA, link, Cancel);

        Assert.Equal((ExchangeOutcome.Unreachable, 1), (pull.Outcome, link.Met));
        Assert.Equal(before, await Held(b));
    }

    private static void StopIt(DirectSite site, Stop stop)
    {
        switch (stop)
        {
            case Stop.GoneBack:
                site.HasGoneBack();
                break;
            case Stop.AtPrunedHistory:
                site.HasStoppedAtPrunedHistory();
                break;
        }
    }

    /// <summary>What an exchange could have changed of the instance: what it holds and what it has recorded.</summary>
    private static async Task<object[]> Held(DirectSite site) =>
    [
        await site.Read(r => r.State(Cancel)) ?? throw new InvalidOperationException("The site has a state."),
        await site.Read(r => r.Counter(Cancel)) ?? throw new InvalidOperationException("The site has a counter."),
        await site.Read(r => r.Peers(Cancel)),
        await site.Read(r => r.Cursors(Cancel)),
        await site.Read(r => r.Sites(Cancel)),
        await site.Read(r => r.Buffer(Cancel)),
        await site.Read(r => r.PendingIncarnations(Cancel)),
    ];

    /// <summary>B seeded anew from A by a seed whose one chunk set is at fault, and open: it wants the chunk set of its peer (G-8).</summary>
    private static async Task<DirectSite> SeededWithoutItsChunks(DirectSite a, DirectSite b, EntityRef administrator)
    {
        var project = (await a.Site.CreateProject(administrator, "project", "Project", Cancel)).AssertCommitted();
        var (page, revision) = (await a.Site.CreatePage(administrator, project.Id, "Page", "Text", null, null, Cancel)).AssertCommitted();
        var configuration = (await a.Site.CreateChunkingConfiguration(administrator, new ChunkingSettingsRequest("words", 100, 120, 10), Cancel)).AssertCommitted();
        (await a.Site.PublishGeneration(administrator, revision, page, 1, 1, configuration.Id, ["one"], Cancel)).AssertCommitted();
        var seed = SeedDocument.FromBytes((await a.Site.ExportSeed(Cancel)).Seed!);
        var seeded = await b.NewInstance();
        await seeded.Site.LoadSeed(
            (seed with { Rows = seed.Rows with { Chunks = [.. seed.Rows.Chunks.Select(c => c with { Text = "another" })] } }).ToBytes(),
            new DirectLink(a.Site, DirectSite.SiteB), Cancel);
        Assert.Equal(RestorePhase.Open, (await seeded.Site.CompleteRestore(Cancel)).Phase);
        (await seeded.Site.PublishGeneration(administrator, revision, page, 1, 1, configuration.Id, ["other"], Cancel)).AssertCommitted();
        return seeded;
    }
}
