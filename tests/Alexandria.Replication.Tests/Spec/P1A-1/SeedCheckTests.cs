using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.AnswerToTheCallTests;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// Decision 149 (3) (I-7): "A seed is checked at its handshakes alone." The answer to a call may show that its exporter has pruned
// what it needs; the seed adopts all the same, a completion answers that it replays, and the first handshake stops it.
//
// The same decision has a restore checked on every answer to a completion's call, also on one that finds a mark that another
// completion took meanwhile. Its history needs three things beside each other, two completions and the pruning between their
// answers, where a race has two. So do the three of decision 150, on what a fence the site knows spares such a restore: nothing
// up to its mark. All of that is for each side's own tests.
public sealed class SeedCheckTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // Catches: the check of a restore made at the load of a seed, or on what the load was told when it is completed; a stop
    // that spares a seed whose exporter is the peer's older instance.
    [SubjectTheory(Subjects.CheckedAtItsHandshakesHeld, "I-7", "I-6", "149")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_seed_whose_load_is_told_what_its_exporter_has_pruned_adopts_and_replays_until_a_handshake_shows_it(bool olderInstance)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var seed = await w.ExportSeed(w.B);
        await PrunesWhatTheSeedNeeds(w, olderInstance);

        var seeded = await w.SeedFrom(seed, w.A, stop: true);

        Assert.Equal((RestoreStep.Adopted, null), (seeded.Step, seeded.Refusal));
        Assert.NotNull(seeded.Incarnation);
        for (var i = 0; i < 2; i++)
        {
            await AssertReplays(w, seeded.Instance, await w.Act(new CompleteRestore(seeded.Instance)));
        }

        await AssertStoppedByItsFirstHandshake(w, seeded.Instance);
    }

    // The adoption is refused for the clock at the load (T-5), and the clock is vouched for since. Two completions then attempt
    // it beside each other, as a start and a completion may (I-6): each may ask the exporter, and one finds the seed adopted.
    // Catches: the check of a restore made on the answer that finds the seed adopted meanwhile, which stops it, or not, by
    // which attempt was answered first.
    [SubjectFact(Subjects.CheckedAtItsHandshakes, "I-7", "I-6", "T-5", "149")]
    public async Task Of_two_completions_that_adopt_a_seed_neither_stops_it_for_what_its_exporter_has_pruned()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with
        {
            Sites = new ValueList<SiteSpec>(spec.Sites.Select(s => s.Name == "A" ? s with { OperatingSystemSynchronised = false } : s)),
        });
        await w.Settle();
        var seed = await w.ExportSeed(w.B);
        await PrunesWhatTheSeedNeeds(w, olderInstance: false);
        for (var schedule = 1UL; schedule <= 16; schedule++)
        {
            var loaded = await w.Act(new SeedSite(seed, w.A) { StopBeforeReplay = true, WallClockOffset = TimeSpan.FromMinutes(5) });
            AssertSetup(
                (loaded.Step, loaded.Refusal?.ReadOnlyReason, loaded.Incarnation) == (RestoreStep.Replaying, ReadOnlyReason.ClockUncorroborated, null),
                $"the adoption to be refused for the clock ({loaded.Step}, {loaded.Refusal?.ReadOnlyReason})");
            var a2 = loaded.Instance;
            await w.Clock(a2, new ClockStep.SetOperatingSystemSynchronised(true));

            var run = Assert.Single((await w.Race<RestoreReport, RestoreReport>(
                "two completions of a seed that has not adopted",
                (_, _) => Task.FromResult(new RacePair<RestoreReport, RestoreReport>(new CompleteRestore(a2), new CompleteRestore(a2))),
                repetitions: 1,
                seed: schedule)).Runs);

            Assert.Equal((RestoreStep.Replaying, RestoreStep.Replaying, run.Schedule), (run.First.Step, run.Second.Step, run.Schedule));
            await AssertReplays(w, a2, run.First);
            await AssertReplays(w, a2, run.Second);
            await AssertStoppedByItsFirstHandshake(w, a2);
        }
    }

    /// <summary>B, which exported the seed, writes a project, A acknowledges it, and B prunes it; as the peer's older instance, which it knows, if asked.</summary>
    private static async Task PrunesWhatTheSeedNeeds(SpecWorld w, bool olderInstance)
    {
        var pruned = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "pruned", "Pruned by the exporter"))).Last();
        await w.Settle();
        SiteRef? current = olderInstance ? await RestoredBesideAssertOpen(w, w.B) : null;
        await w.Elapse(PastTheAge);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == pruned.Id), "the exporter to prune the project");
        if (current is not null)
        {
            await w.Heal(w.A, current);
            (await w.Handshake(w.A, current)).AssertExchange(ExchangeResult.Completed);
            await w.Cut(w.A, current);
            await w.Handshake(w.B, w.A);
            AssertSetup((await w.Replication(w.B)).ReadOnly == ReadOnlyReason.IncarnationRetired, "B to know that it is retired");
        }
    }

    private static async Task AssertReplays(SpecWorld w, SiteRef instance, RestoreReport report)
    {
        Assert.Equal((RestoreStep.Replaying, null), (report.Step, report.Refusal));
        Assert.NotEqual(RestoreStep.PrunedHistory, (await w.Replication(instance)).RestoreStep);
        (await w.Report(instance)).AssertNoActiveAlert(AlertKind.PrunedHistory);
    }

    private static async Task AssertStoppedByItsFirstHandshake(SpecWorld w, SiteRef instance)
    {
        (await w.Handshake(instance, w.B)).AssertExchange(ExchangeResult.Completed);

        Assert.Equal(RestoreStep.PrunedHistory, (await w.Replication(instance)).RestoreStep);
        (await w.Report(instance)).AssertAlertActive(AlertKind.PrunedHistory);
        Assert.Equal(RestoreStep.PrunedHistory, (await w.Act(new CompleteRestore(instance))).Step);
    }
}
