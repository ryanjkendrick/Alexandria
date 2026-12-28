using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P1A_1;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// I-6 (decision 148 (6)): "The acknowledgement is given with a load that rejoins. Given with one that does not, it counts for nothing, also once replication is enabled there." B#1 is the
// older instance of B and B#2 the current one (see OlderInstanceGivesNoMarkModelTests). These tests run on the model alone, whichever side the run selects.
public sealed class AcknowledgementOfALoadModelTests
{
    // The two places at which a completion opens degraded. In the first the mark is pending: B#1 gave it, and B#2 has answered a handshake since. In the second it stands: A's rows hold no row
    // of B's site, B#2 gave the mark, B#1 has brought the row and has answered once more, and no report of B#2 counts yet. The same with a load whose adoption is refused for the clock and made
    // by a completion. The control rejoins with its load, and opens degraded. A site that was enabled replays until B#2 answers.
    [RuleTheory("I-6", "I-10")]
    [InlineData("pending", false, false)]
    [InlineData("pending", false, true)]
    [InlineData("pending", true, false)]
    [InlineData("standing", false, false)]
    [InlineData("standing", false, true)]
    [InlineData("standing", true, false)]
    public async Task I6_the_acknowledgement_of_an_isolated_load_opens_nothing_once_the_site_is_enabled(string mark, bool rejoins, bool adoptsLater)
    {
        var spec = WorldSpec.TwoSites with { RegisterPeers = mark == "pending" };
        if (adoptsLater)
        {
            spec = spec with { Sites = new ValueList<SiteSpec>(spec.Sites.Select(s => s.Name == "A" ? s with { OperatingSystemSynchronised = false } : s)) };
        }

        await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider())
            .CreateAsync(spec, TestContext.Current.CancellationToken));
        if (mark == "pending")
        {
            await w.Settle();
        }

        var h = await OlderInstanceGivesNoMarkModelTests.TwoInstancesOfB(w, knownToA: false);
        var (gives, other) = mark == "pending" ? (w.B, h.Newer) : (h.Newer, w.B);
        if (rejoins)
        {
            await w.Heal(w.A, gives);
        }

        var restored = await w.Restore(new RestoreBackup(h.OfA)
        {
            Rejoin = rejoins,
            StopBeforeReplay = rejoins,
            OpenDegradedIfUnreachable = true,
            WallClockOffset = adoptsLater ? TimeSpan.FromHours(1) : TimeSpan.Zero,
        });
        var a2 = restored.Instance;
        if (adoptsLater)
        {
            AssertSetup(restored is { Refusal: not null, Incarnation: null }, $"the adoption to be refused for the clock ({restored.Step})");
            await w.Clock(a2, new ClockStep.JumpWallClock(-TimeSpan.FromHours(1)));
            restored = await w.Act(new CompleteRestore(a2));
        }

        AssertSetup(restored.Step == (rejoins ? RestoreStep.Adopted : RestoreStep.OpenIsolated), $"the load to rejoin or to open isolated ({restored.Step})");
        if (!rejoins)
        {
            await w.Heal(a2, gives);
            var enabled = await w.Act(new EnableReplication(a2) { StopBeforeReplay = true });
            AssertSetup(enabled is { Step: RestoreStep.Adopted, Refusal: null }, $"the enabling to go ahead ({enabled.Step})");
        }

        AssertSetup((await w.Replication(a2)).HighWaterMark.Count != 0, "the mark to be given");
        await w.Cut(a2, gives);
        await w.Heal(a2, other);
        if (mark == "standing")
        {
            (await w.Pull(a2, other)).AssertExchange(ExchangeResult.Completed);
        }

        (await w.Handshake(a2, other)).AssertExchange(ExchangeResult.Completed);
        await w.Cut(a2, other);
        AssertSetup((await w.Replication(a2)).HighWaterMark.Count != 0 == (mark == "standing"), "the mark to stand or to be pending");

        var completed = await w.Act(new CompleteRestore(a2));

        Assert.Equal((rejoins ? RestoreStep.OpenDegraded : RestoreStep.Replaying, null), (completed.Step, completed.Refusal));
        if (!rejoins)
        {
            await OlderInstanceGivesNoMarkModelTests.AssertOpensOnceTheNewerAnswers(w, a2, h);
        }
    }
}
