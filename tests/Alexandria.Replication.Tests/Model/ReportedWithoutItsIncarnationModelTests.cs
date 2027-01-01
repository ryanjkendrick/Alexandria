using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.WithoutThePeersRowTests;

namespace Alexandria.Replication.Tests.Model;

// I-10, I-7 (decision 154): what a site makes of a report that names one of its streams without knowing the stream's incarnation, at the places that cases C-197 to C-199 do not drive, and once
// more in a short history at those that they do. B is the site, and holds the row of A's site; A has received changes of a later incarnation of B alone, and so holds no row of B's site. These tests run
// on the model alone, whichever implementation the run selects.
public sealed class ReportedWithoutItsIncarnationModelTests
{
    /// <summary>Where the restore compares what its peer reports with what it holds.</summary>
    public enum Compares
    {
        AtTheLoad,
        AtACompletion,
        AtAnEnabling,
        AtAnExchangeItAsksFor,
        AtAnExchangeItAnswers,
    }

    // I-10: "the entries whose incarnation the reporter does not know are compared as any other", wherever a report is compared. B#2 was put back to before x, which A holds, and has given its sequence to
    // y. The instance that stops holds y: it is a restore of B#2's backup, or B#2 itself.
    [RuleTheory("I-10")]
    [InlineData(Compares.AtTheLoad)]
    [InlineData(Compares.AtACompletion)]
    [InlineData(Compares.AtAnEnabling)]
    [InlineData(Compares.AtAnExchangeItAsksFor)]
    [InlineData(Compares.AtAnExchangeItAnswers)]
    public async Task I10_a_site_that_holds_another_change_than_a_peer_that_does_not_know_the_streams_incarnation_stops(Compares compares)
    {
        await using var w = await World();
        var (b2, sound, x) = await PeerHoldsTheStreamAlone(w);
        await w.PutBack(sound);
        var y = (await w.ActAssertCommitted(new CreateProject(b2, w.Admin, "y", "Y"))).Last();
        AssertSetup(y.Coordinates == x.Coordinates, "B#2 to give the sequence of x to y");
        var instance = b2;
        switch (compares)
        {
            case Compares.AtAnExchangeItAsksFor:
                (await w.Handshake(b2, w.A)).AssertExchange(ExchangeResult.GoneBack);
                break;
            case Compares.AtAnExchangeItAnswers:
                await w.Handshake(w.A, b2);
                break;
            default:
                var backup = await w.TakeBackup(b2);
                if (compares == Compares.AtACompletion)
                {
                    await w.Cut(w.A, b2);
                }

                var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = compares != Compares.AtAnEnabling, StopBeforeReplay = compares == Compares.AtACompletion });
                instance = restored.Instance;
                await w.Heal(instance, w.A);
                var step = compares switch
                {
                    Compares.AtACompletion => (await w.Act(new CompleteRestore(instance))).Step,
                    Compares.AtAnEnabling => (await w.Act(new EnableReplication(instance))).Step,
                    _ => restored.Step,
                };
                Assert.Equal(RestoreStep.GoneBack, step);
                break;
        }

        Assert.Equal(SiteMode.GoneBack, (await w.Replication(instance)).Mode);
        Assert.Equal((await w.Replication(w.A)).Site, Assert.Single((await w.Report(instance)).AssertAlertActive(AlertKind.GoneBack)).Origin);
    }

    // I-10: "once it is open, it says so in an alert for each stream", which "names the peer, the stream and the first sequence that the instance lacks". A holds x of B#2's stream and z of B#3's, and B#4 is
    // restored from a backup from before both. The alerts rest on the last report of A's current incarnation, and while A is deregistered nothing that it reported is read (K-4).
    [RuleFact("I-10", "K-4")]
    public async Task I10_an_open_site_shows_one_alert_for_each_stream_of_its_own_that_it_lacks_and_none_while_the_peer_is_deregistered()
    {
        await using var w = await World();
        var (b2, sound, x) = await PeerHoldsTheStreamAlone(w);
        var b3 = (await w.Restore(new RestoreBackup(await w.TakeBackup(b2)) { Rejoin = true })).Instance;
        var z = (await w.ActAssertCommitted(new CreateProject(b3, w.Admin, "z", "Z"))).Last();
        (await w.PullThrough(w.A, b3, z)).AssertExchange(ExchangeResult.Completed);
        var (siteA, siteB) = ((await w.Replication(w.A)).Site, (await w.Replication(b3)).Site);
        AssertSetup(!await HoldsTheRow(w, w.A, siteB) && z.Coordinates.Stream != x.Coordinates.Stream, "A to hold both streams and no row of B's site");

        var b4 = (await w.Restore(new RestoreBackup(sound) { Rejoin = true, StopBeforeReplay = true })).Instance;
        Assert.Equal(SiteMode.Maintenance, (await w.Replication(b4)).Mode);
        (await w.Report(b4)).AssertNoActiveAlert(AlertKind.OwnChangesLacked);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(b4))).Step);

        HashSet<(SiteId?, OriginStream?, Sequence?)> expected = [(siteA, x.Coordinates.Stream, x.Coordinates.Sequence), (siteA, z.Coordinates.Stream, new Sequence(1))];
        Assert.Equal(expected, await Lacked(w, b4));
        Assert.Equal(2, (await w.Report(b4)).AssertAlertActive(AlertKind.OwnChangesLacked).Count());

        await w.ActAssertCommitted(new ConfigurePeer(b4, w.Admin, w.A, PeerAction.Deregister));
        (await w.Report(b4)).AssertNoActiveAlert(AlertKind.OwnChangesLacked);
        await w.ActAssertCommitted(new ConfigurePeer(b4, w.Admin, w.A, PeerAction.Register));
        (await w.Report(b4)).AssertNoActiveAlert(AlertKind.OwnChangesLacked);
        (await w.Handshake(b4, w.A)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(expected, await Lacked(w, b4));
    }

    // I-10: the alert "stands for as long as that is the peer's last report and the instance has received less", and the stop as gone back is no end of it: a stopped instance records no report and
    // receives nothing. B#3 lacks x, has opened, and is put back to before it wrote p, which A holds.
    [RuleFact("I-10")]
    public async Task I10_the_alert_stands_at_an_open_instance_that_has_gone_back()
    {
        await using var w = await World();
        var (_, sound, _) = await PeerHoldsTheStreamAlone(w);
        var b3 = (await w.Restore(new RestoreBackup(sound) { Rejoin = true })).Instance;
        var lacked = await Lacked(w, b3);
        Assert.Single(lacked);
        var before = await w.TakeBackup(b3);
        var p = (await w.ActAssertCommitted(new CreateProject(b3, w.Admin, "p", "P"))).Last();
        (await w.PullThrough(w.A, b3, p)).AssertExchange(ExchangeResult.Completed);
        await w.PutBack(before);

        (await w.Handshake(b3, w.A)).AssertExchange(ExchangeResult.GoneBack);

        Assert.Equal(SiteMode.GoneBack, (await w.Replication(b3)).Mode);
        Assert.Equal(lacked, await Lacked(w, b3));
    }

    // I-10: "If the peer has yet to receive the row of the instance's site, it will know the incarnation then and report its fence; the alert ends, and the changes are pulled."
    [RuleFact("I-10")]
    public async Task I10_the_alert_ends_once_the_peer_knows_the_incarnation_and_the_changes_are_pulled()
    {
        await using var w = await World();
        var (_, sound, x) = await PeerHoldsTheStreamAlone(w);
        var b3 = (await w.Restore(new RestoreBackup(sound) { Rejoin = true })).Instance;
        Assert.Equal((x.Coordinates.Stream, x.Coordinates.Sequence), (Assert.Single(await Lacked(w, b3)).Stream, Assert.Single(await Lacked(w, b3)).First));
        (await w.Pull(b3, w.A)).AssertExchange(ExchangeResult.Completed);
        Assert.Null(await w.StoredChange(b3, x));

        await w.Settle();

        Assert.NotNull(await w.StoredChange(b3, x));
        (await w.Report(b3)).AssertNoActiveAlert(AlertKind.OwnChangesLacked);
    }

    // I-10: what may be asked of an older instance is bounded by the last report of the peer's current incarnation, and such a stream is one that it has received. A#2, A's current instance, holds x of B#2's
    // stream and no row of B's site; A#1 knows B#2 and holds y at the sequence of x. B#3 holds neither, and asks A#1 for nothing of that stream.
    [RuleFact("I-10", "I-7")]
    public async Task I10_what_the_current_instance_reports_without_the_incarnation_bounds_what_an_older_one_is_asked_for()
    {
        await using var w = await World();
        var ofA = await w.TakeBackup(w.A);
        var b2 = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true })).Instance;
        var sound = await w.TakeBackup(b2);
        await w.Cut(w.A, b2);
        var a2 = (await w.Restore(new RestoreBackup(ofA) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true })).Instance;
        await w.Heal(a2, b2);
        var x = (await w.ActAssertCommitted(new CreateProject(b2, w.Admin, "x", "X"))).Last();
        (await w.PullThrough(a2, b2, x)).AssertExchange(ExchangeResult.Completed);
        await w.Cut(a2, b2);
        await w.PutBack(sound);
        var y = (await w.ActAssertCommitted(new CreateProject(b2, w.Admin, "y", "Y"))).Last();
        AssertSetup(y.Coordinates == x.Coordinates, "B#2 to give the sequence of x to y");
        await w.Heal(w.A, b2);
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        var siteB = (await w.Replication(b2)).Site;
        AssertSetup(await HoldsTheRow(w, w.A, siteB) && !await HoldsTheRow(w, a2, siteB), "A#1 to hold the row of B's site, and A#2 not");
        await w.Cut(w.A, b2);
        await w.Heal(a2, b2);
        var b3 = (await w.Restore(new RestoreBackup(sound) { Rejoin = true })).Instance;
        await w.Heal(b3, w.A);

        (await w.Pull(b3, w.A)).AssertExchange(ExchangeResult.Completed);

        Assert.Null(await w.StoredChange(b3, y));
        Assert.Equal((x.Coordinates.Stream, x.Coordinates.Sequence), (Assert.Single(await Lacked(w, b3)).Stream, Assert.Single(await Lacked(w, b3)).First));
        (await w.Handshake(b3, a2)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(SiteMode.Open, (await w.Replication(b3)).Mode);
    }

    // I-7: "a stream of whatever site" that the peer's current incarnation reports less of, or not at all; and one of the site's "whose incarnation the peer does not know, or no longer knows, counts here as
    // not reported". A gave the mark of B#1's stream, and is put back to before it held anything of B.
    [RuleTheory("I-7", "I-10")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task I7_the_mark_of_the_sites_own_retired_stream_falls_where_the_peer_put_back_does_not_report_it_or_not_its_incarnation(bool reportsTheStream)
    {
        await using var w = await World();
        var b = w.B;
        var before = await w.TakeBackup(w.A);
        if (reportsTheStream)
        {
            b = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true })).Instance;
        }

        var backup = await w.TakeBackup(b);
        var x = (await w.ActAssertCommitted(new CreateProject(b, w.Admin, "x", "X"))).Last();
        if (reportsTheStream)
        {
            (await w.PullThrough(w.A, b, x)).AssertExchange(ExchangeResult.Completed);
            before = await w.TakeBackup(w.A);
        }

        (await w.Pull(w.A, b)).AssertExchange(ExchangeResult.Completed);
        var restored = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true })).Instance;
        AssertSetup((await w.Replication(restored)).HighWaterMark[x.Coordinates.Stream] == x.Coordinates.Sequence, "A to give the mark");
        await w.PutBack(before);
        var siteB = (await w.Replication(restored)).Site;
        AssertSetup(!await HoldsTheRow(w, w.A, siteB), "A to hold no row of B's site");
        AssertSetup(((await w.Replication(w.A)).CursorOf(x.Coordinates.Stream)?.Received == x.Coordinates.Sequence) == reportsTheStream, "A to hold the stream, or nothing of it");

        (await w.Handshake(restored, w.A)).AssertExchange(ExchangeResult.Completed);

        Assert.Equal(x.Coordinates.Sequence.Value - 1, (await w.Replication(restored)).HighWaterMark[x.Coordinates.Stream].Value);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(restored))).Step);
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------------------------------------

    // K-2, I-10 (decision 168): "An enabling at a site open isolated that the pruned-history check refuses on the answer to its call reports the step of pruned history, the incarnation that the site goes on
    // writing under, and no refusal", and "a refused enabling keeps nothing of the report that the peer's answer brought". A holds x of B#2's stream, whose incarnation it does not know, and has pruned a
    // project that B lacks. B#3, opened isolated from a backup from before x while A is out of reach, shows no alert for x until an enabling goes ahead, once A is put back to before it pruned.
    [RuleFact("I-10", "K-2", "I-7")]
    public async Task I10_an_enabling_that_the_pruned_history_check_refuses_reports_no_refusal_and_keeps_nothing_of_the_peers_report()
    {
        await using var w = await World();
        var (b2, sound, x) = await PeerHoldsTheStreamAlone(w);
        var beforePruning = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, b2, PeerAction.Deregister));
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "lacked", "Lacked by B"));
        await w.Elapse(TimeSpan.FromDays(91));
        await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        var asked = (await w.Act(new ConfigurePeer(w.A, w.Admin, b2, PeerAction.Register))).AssertRefused(RefusalKind.Unacknowledged).PrunedChanges;
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, b2, PeerAction.Register) { AcknowledgedPrunedChanges = asked });
        await w.Cut(w.A, b2);
        var isolated = await w.Restore(new RestoreBackup(sound)); // in reach of A its load would hear the same report, and keep it (I-10).
        AssertSetup(isolated is { Step: RestoreStep.OpenIsolated, Incarnation: not null }, $"B#3 to open isolated ({isolated.Step})");
        await w.Heal(isolated.Instance, w.A);

        var refused = await w.Act(new EnableReplication(isolated.Instance));

        Assert.Equal((RestoreStep.PrunedHistory, isolated.Incarnation, null), (refused.Step, refused.Incarnation, refused.Refusal));
        Assert.Equal((SiteMode.OpenIsolated, isolated.Incarnation), ((await w.Replication(isolated.Instance)).Mode, (await w.CurrentStream(isolated.Instance)).Incarnation));
        var report = await w.Report(isolated.Instance);
        report.AssertAlertActive(AlertKind.PrunedHistory);
        report.AssertNoActiveAlert(AlertKind.OwnChangesLacked);

        await w.PutBack(beforePruning);
        Assert.Equal(RestoreStep.Open, (await w.Act(new EnableReplication(isolated.Instance))).Step);
        Assert.Equal(x.Coordinates.Stream, Assert.Single(await Lacked(w, isolated.Instance)).Item2);
    }

    private static async Task<SpecWorld> World() =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));

    /// <summary>B#2 is backed up and writes x, and A receives B#2's stream alone: the change that created the row of B's site is in the stream before it.</summary>
    private static async Task<(SiteRef Site, BackupRef Sound, ChangeRef X)> PeerHoldsTheStreamAlone(SpecWorld w)
    {
        var b2 = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true })).Instance;
        var sound = await w.TakeBackup(b2);
        var x = (await w.ActAssertCommitted(new CreateProject(b2, w.Admin, "x", "X"))).Last();
        (await w.PullThrough(w.A, b2, x)).AssertExchange(ExchangeResult.Completed);
        var siteB = (await w.Replication(b2)).Site;
        AssertSetup(
            !await HoldsTheRow(w, w.A, siteB) && (await w.Replication(w.A)).CursorOf(x.Coordinates.Stream)?.Received == x.Coordinates.Sequence,
            "A to hold the stream up to x, and no row of B's site");
        return (b2, sound, x);
    }

    private static async Task<HashSet<(SiteId? Peer, OriginStream? Stream, Sequence? First)>> Lacked(SpecWorld w, SiteRef site) =>
        [.. (await w.Report(site)).AssertAlertActive(AlertKind.OwnChangesLacked).Select(a => (a.Origin, a.Position?.Stream, a.Position?.Sequence))];
}
