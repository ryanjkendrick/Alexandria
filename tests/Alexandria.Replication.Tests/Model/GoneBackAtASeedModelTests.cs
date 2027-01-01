using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// I-10: "An instance compares what it is told of every stream of its own site with its own log", the answer to the incarnation call too, and "a load that has adopted nothing yet writes under none ...
// only another change at one sequence shows that they have gone back". A seed brings no log; it writes the log start of each starting cursor (K-1), which holds the change there. The load of a seed
// therefore compares as a restore does, before its adoption, wherever the adoption is attempted. These tests run on the model alone, whichever implementation the run selects.
public sealed class GoneBackAtASeedModelTests
{
    // Both sites are backed up. B writes a project that A receives, and A exports a seed. Both databases are put back. B gives the project's sequence to another, and A receives that one: the seed names
    // one change where A holds another. Loaded for B, it stops "before its adoption where the answer to the incarnation call shows it, so that it adopts nothing and refuses writes as not adopted".
    // A learns of nothing: it hears of no new incarnation, and the one it knows is not retired.
    [RuleTheory("I-10", "K-1", "I-9")]
    [InlineData(Attempt.Load)]
    [InlineData(Attempt.Start)]
    [InlineData(Attempt.Completion)]
    public async Task I10_the_load_of_a_seed_that_names_another_change_than_its_peer_received_stops_before_its_adoption(Attempt attempt)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts, attempt);
        var seed = await SeedOfB(w, AtA.Another);
        var atA = await w.Replication(w.A);

        var (b2, report) = await Attempted(w, hosts, seed, attempt);

        if (report is not null)
        {
            Assert.Equal((RestoreStep.GoneBack, null, RefusalKind.NotAdopted), (report.Step, report.Incarnation, report.Refusal?.Kind));
        }

        var state = await w.Replication(b2);
        Assert.Equal((SiteMode.GoneBack, default(IncarnationId)), (state.Mode, state.CurrentIncarnation));
        Assert.Contains((await w.Report(b2)).AssertAlertActive(AlertKind.GoneBack), a => a.Origin == atA.Site);
        (await w.Act(new CreateProject(b2, w.Admin, "refused", "Refused"))).AssertRefused(RefusalKind.NotAdopted);
        Assert.Equal(RestoreStep.GoneBack, (await w.Act(new CompleteRestore(b2))).Step);
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Unreachable);
        Assert.Equal(atA.Incarnations, (await w.Replication(w.A)).Incarnations);
    }

    // "So the comparison is made by every attempt whose call is answered, whatever the clock" (decision 165): B's clock is an hour ahead at the load, its operating system does not vouch for it, and A's
    // does not agree with it. Where nothing differs, that is what the adoption is refused for.
    [RuleTheory("I-10", "T-5")]
    [InlineData(AtA.Another)]
    [InlineData(AtA.TheSame)]
    public async Task I10_the_load_of_a_seed_asks_whether_it_has_gone_back_before_it_judges_the_clock(AtA held)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts, Attempt.Completion);
        var seed = await SeedOfB(w, held);

        var loaded = await w.Act(new SeedSite(seed, w.B) { StopBeforeReplay = true, WallClockOffset = TimeSpan.FromHours(1) });

        Assert.Equal(
            held == AtA.Another ? (RestoreStep.GoneBack, RefusalKind.NotAdopted, default(ReadOnlyReason?)) : (RestoreStep.Replaying, RefusalKind.ReadOnly, ReadOnlyReason.ClockUncorroborated),
            (loaded.Step, loaded.Refusal!.Kind, loaded.Refusal.ReadOnlyReason));
        Assert.Null(loaded.Incarnation);
    }

    // The same load where nothing differs: A holds the change that the seed names, or, put back, has received less than the seed holds, which is no evidence. It adopts, and A learns the new
    // incarnation and retires the old one with the next exchange.
    [RuleTheory("I-10", "K-1", "I-9")]
    [InlineData(Attempt.Load, AtA.TheSame)]
    [InlineData(Attempt.Load, AtA.Less)]
    [InlineData(Attempt.Start, AtA.TheSame)]
    [InlineData(Attempt.Start, AtA.Less)]
    [InlineData(Attempt.Completion, AtA.TheSame)]
    [InlineData(Attempt.Completion, AtA.Less)]
    public async Task I10_the_load_of_a_seed_adopts_where_its_peer_holds_the_change_it_names_or_has_received_less(Attempt attempt, AtA held)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts, attempt);
        var seed = await SeedOfB(w, held);
        var old = (await w.CurrentStream(w.B)).Incarnation;
        AssertSetup((await w.Replication(w.A)).IncarnationOf(old) is { IsCurrent: true }, "A to know B's incarnation as current");

        var (b2, _) = await Attempted(w, hosts, seed, attempt);

        var state = await w.Replication(b2);
        Assert.Equal(attempt == Attempt.Completion ? SiteMode.Open : SiteMode.Maintenance, state.Mode); // only a completion goes on after its adoption.
        Assert.NotEqual(default, state.CurrentIncarnation);
        Assert.NotEqual(old, state.CurrentIncarnation);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(b2))).Step);
        await w.Pull(w.A, b2);
        var atA = await w.Replication(w.A);
        Assert.Equal((true, false), (atA.IncarnationOf(state.CurrentIncarnation)?.IsCurrent, atA.IncarnationOf(old)?.IsCurrent));
    }

    // ---- Helpers ------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>What adopts, or finds that it may not: the load itself, or the start or the completion after the load's own adoption was refused for its clock while A was out of reach.</summary>
    public enum Attempt
    {
        Load,
        Start,
        Completion,
    }

    /// <summary>What A holds at the sequence of the change that the seed names.</summary>
    public enum AtA
    {
        TheSame,
        Less,
        Another,
    }

    private static async Task<SeedRef> SeedOfB(SpecWorld w, AtA held)
    {
        await w.Settle();
        var (ofA, ofB) = (await w.TakeBackup(w.A), await w.TakeBackup(w.B));
        var named = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "named", "Named by the seed"))).Last();
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        var seed = await w.ExportSeed(w.A);
        if (held != AtA.TheSame)
        {
            await w.PutBack(ofA);
            await w.PutBack(ofB);
        }

        if (held == AtA.Another)
        {
            var other = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "other", "In its place"))).Last();
            AssertSetup(other.Coordinates == named.Coordinates && other.Id != named.Id, "B to give the sequence to another change");
            (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        }

        var received = (await w.Replication(w.A)).CursorOf(named.Coordinates.Stream)?.Received;
        AssertSetup(held == AtA.Less ? received < named.Coordinates.Sequence : received == named.Coordinates.Sequence, $"A to have received {held} ({received})");
        return seed;
    }

    /// <summary>The seed is loaded, and the adoption attempted as <paramref name="attempt"/> says. A start reports nothing.</summary>
    private static async Task<(SiteRef Instance, RestoreReport? Report)> Attempted(SpecWorld w, JudgingInPartsModelTests.WatchedHosts hosts, SeedRef seed, Attempt attempt)
    {
        if (attempt == Attempt.Load)
        {
            var loaded = await w.SeedFrom(seed, w.B, stop: true);
            return (loaded.Instance, loaded);
        }

        await w.Cut(w.A, w.B);
        var refused = await w.Act(new SeedSite(seed, w.B) { StopBeforeReplay = true, WallClockOffset = TimeSpan.FromHours(1) });
        var b2 = refused.Instance;
        AssertSetup(refused is { Incarnation: null, Refusal: not null } && refused.Step != RestoreStep.GoneBack, $"the adoption to be refused at the load ({refused})");
        await w.Heal(w.A, b2);
        await w.Clock(b2, new ClockStep.JumpWallClock(-TimeSpan.FromHours(1)));
        if (attempt == Attempt.Completion)
        {
            return (b2, await w.Act(new CompleteRestore(b2)));
        }

        await hosts.HostOf(b2).Stop();
        await hosts.HostOf(b2).Start();
        return (b2, null);
    }

    private static async Task<SpecWorld> World(JudgingInPartsModelTests.WatchedHosts hosts, Attempt attempt)
    {
        var spec = WorldSpec.TwoSites;
        return SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider()).CreateAsync(
            attempt == Attempt.Load
                ? spec
                : spec with { Sites = new ValueList<SiteSpec>(spec.Sites.Select(s => s.Name == "B" ? s with { OperatingSystemSynchronised = false } : s)) },
            TestContext.Current.CancellationToken));
    }
}
