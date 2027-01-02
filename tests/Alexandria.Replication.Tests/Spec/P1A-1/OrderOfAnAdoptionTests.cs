using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// I-10: "The comparison comes before the pruned-history check (I-7) [...]. Both come before the clock and the counter are judged for an
// adoption (T-5), where the answer to a call is what the adoption rests on: at a load, a completion, an enabling and a start alike"
// (decision 165, point 3). The clock is out in every row, or the
// counter exhausted, and would refuse the adoption: the rows with neither finding show that it does.
public sealed class OrderOfAnAdoptionTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    /// <summary>The attempt to adopt whose call B answers.</summary>
    public enum Attempt
    {
        ByTheLoad,
        ByACompletionAfterARefusedLoad,
        ByAStartAfterARefusedLoad,

        /// <summary>The restore has adopted, and B's answer names a later incarnation of A, so that it has to adopt afresh (I-6).</summary>
        AfreshByACompletion,

        /// <summary>As the one before, of an isolated restore.</summary>
        AfreshByAnEnabling,
    }

    public static TheoryData<Attempt, Finding> Rows => RowsOf(Enum.GetValues<Attempt>());

    /// <summary>The attempts of an instance that has adopted nothing.</summary>
    public static TheoryData<Attempt, Finding> RowsOfAFirstAdoption =>
        RowsOf(Attempt.ByTheLoad, Attempt.ByACompletionAfterARefusedLoad, Attempt.ByAStartAfterARefusedLoad);

    private static TheoryData<Attempt, Finding> RowsOf(params Attempt[] attempts)
    {
        var rows = new TheoryData<Attempt, Finding>();
        foreach (var attempt in attempts)
        {
            foreach (var finding in Enum.GetValues<Finding>())
            {
                rows.Add(attempt, finding);
            }
        }

        return rows;
    }

    /// <summary>What B's answer shows.</summary>
    [Flags]
    public enum Finding
    {
        Neither = 0,
        GoneBack = 1,
        PrunedHistory = 2,
        Both = GoneBack | PrunedHistory,
    }

    // A goes back: it writes "lost", which B receives, is put back, and writes "since" in its place. B prunes: it deregisters A, writes a
    // project that A lacks, prunes it by age, and registers A again. A#2 is restored from after the one and before the other. A#3, from
    // before A went back, is the later incarnation that an adoption afresh is made for.
    // Catches: an operator told to put the clock right at an instance that is of no use whatever the clock says; the comparison left out
    // where the clock refuses the adoption; pruned history judged of rows that the comparison shows to be wrong.
    [SubjectTheory(Subjects.OrderOfAnAdoptionHeld, "I-10", "I-7", "T-5", "165")]
    [MemberData(nameof(Rows))]
    public async Task What_the_answer_shows_stops_an_adoption_before_the_clock_refuses_it(Attempt attempt, Finding finding)
    {
        await using var w = await WithAnUnvouchedClockAtA();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var earlier = await w.TakeBackup(w.A);
        if (finding.HasFlag(Finding.GoneBack))
        {
            await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "lost", "Lost"));
            await w.Settle();
            await w.PutBack(earlier);
            await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "since", "Since"));
        }

        var backup = await w.TakeBackup(w.A);
        var (a, load) = attempt is Attempt.AfreshByACompletion or Attempt.AfreshByAnEnabling
            ? (await AdoptedAndOvertaken(w, backup, earlier, isolated: attempt == Attempt.AfreshByAnEnabling), null)
            : ((SiteRef?)null, new RestoreBackup(backup) { Rejoin = true, WallClockOffset = TimeSpan.FromMinutes(5) });
        if (finding.HasFlag(Finding.PrunedHistory))
        {
            await PrunesWhatTheRestoreLacks(w);
        }

        var (step, refusal, incarnation) = await Attempted(w, attempt, a, load);

        var instance = a ?? new SiteRef(w.A.Name, 2);
        var state = await w.Replication(instance);
        var fresh = a is not null;
        IncarnationId? adopted = fresh ? state.CurrentIncarnation : null;
        switch (finding)
        {
            case Finding.GoneBack or Finding.Both:
                Assert.Equal(SiteMode.GoneBack, state.Mode);
                Assert.Equal((RestoreStep.GoneBack, adopted), (step, incarnation));
                Assert.Equal(
                    fresh ? (RefusalKind.ReadOnly, ReadOnlyReason.GoneBack) : (RefusalKind.NotAdopted, null),
                    (refusal?.Kind, refusal?.ReadOnlyReason));
                Assert.Equal(siteB, Assert.Single((await w.Report(instance)).AssertAlertActive(AlertKind.GoneBack)).Origin);
                (await w.Report(instance)).AssertNoActiveAlert(AlertKind.PrunedHistory);
                break;
            case Finding.PrunedHistory:
                Assert.Equal((RestoreStep.PrunedHistory, adopted), (step, incarnation));
                Assert.Null(refusal); // K-2, also of the enabling, which leaves its site open isolated (decision 168, point 3).
                Assert.Equal(siteB, Assert.Single((await w.Report(instance)).AssertAlertActive(AlertKind.PrunedHistory)).Origin);
                (await w.Report(instance)).AssertNoActiveAlert(AlertKind.GoneBack);
                break;
            default:
                Assert.Equal((attempt == Attempt.AfreshByAnEnabling ? RestoreStep.OpenIsolated : RestoreStep.Replaying, adopted), (step, incarnation));
                Assert.Equal(
                    (RefusalKind.ReadOnly, fresh ? ReadOnlyReason.ClockJumped : ReadOnlyReason.ClockUncorroborated),
                    (refusal?.Kind, refusal?.ReadOnlyReason));
                break;
        }

        if (!fresh)
        {
            (await w.Act(new CreateProject(instance, w.Admin, "refused", "Refused"))).AssertRefused(RefusalKind.NotAdopted); // I-9
        }
    }

    // The same with the logical counter in place of the clock: A has applied a copy of its own delete with the counter at its largest, and
    // no time passes from then on. B prunes before that, and A hears nothing of it.
    // Catches: the two checks set before the clock's refusal and after the counter's.
    [SubjectTheory(Subjects.OrderOfAnAdoptionHeld, "I-10", "I-7", "T-5", "165")]
    [MemberData(nameof(RowsOfAFirstAdoption))]
    public async Task What_the_answer_shows_stops_an_adoption_before_the_counter_refuses_it(Attempt attempt, Finding finding)
    {
        var byTheLoad = attempt == Attempt.ByTheLoad;
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        if (finding.HasFlag(Finding.GoneBack))
        {
            var earlier = await w.TakeBackup(w.A);
            await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "lost", "Lost"));
            await w.Settle();
            await w.PutBack(earlier);
            await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "since", "Since"));
        }

        if (finding.HasFlag(Finding.PrunedHistory))
        {
            await PrunesWhatTheRestoreLacks(w);
        }

        var delete = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, page))).Last();
        await w.DeliverForged(w.A, delete, new Forgery.MaximalCounter());
        AssertSetup((await w.Replication(w.A)).ReadOnly == ReadOnlyReason.LogicalCounterExhausted, "A's counter to be exhausted");
        var backup = await w.TakeBackup(w.A);
        if (!byTheLoad)
        {
            await w.Cut(w.A, w.B);
        }

        var report = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        if (!byTheLoad)
        {
            AssertSetup(
                report is { Step: RestoreStep.Replaying, Incarnation: null, Refusal.ReadOnlyReason: ReadOnlyReason.LogicalCounterExhausted },
                $"the counter to refuse the load's adoption ({report.Step}, {report.Refusal})");
            await w.Heal(report.Instance, w.B);
            report = await AttemptedAgain(w, attempt, report.Instance);
        }

        Assert.Null(report.Incarnation);
        Assert.Equal(
            finding switch
            {
                Finding.Neither => (RestoreStep.Replaying, RefusalKind.ReadOnly, ReadOnlyReason.LogicalCounterExhausted),
                Finding.PrunedHistory => (RestoreStep.PrunedHistory, null, null),
                _ => ((RestoreStep, RefusalKind?, ReadOnlyReason?))(RestoreStep.GoneBack, RefusalKind.NotAdopted, null),
            },
            (report.Step, report.Refusal?.Kind, report.Refusal?.ReadOnlyReason));
    }

    // T-5: "The load of a seed" adopts as a restore does, and a loaded instance that has not adopted "makes every check an adoption makes, in
    // their order: whether the instance has gone back, the pruned-history check at a restore that rejoins (a seed is checked for that at
    // its handshakes alone, I-7), and then the clock and the counter". A is rebuilt from a seed of B, its clock out. Gone back: the seed
    // holds "lost" of A's stream, and B, put back with A to before it, has received "since" in its place. Pruned history: as above.
    // Catches: the comparison made for the load of a backup alone, or after the clock has refused; a seed stopped for what the answer to
    // its call shows to be pruned, or its clock not judged then.
    [SubjectTheory(Subjects.OrderOfAnAdoptionHeld, "I-10", "I-7", "T-5", "165")]
    [MemberData(nameof(RowsOfAFirstAdoption))]
    public async Task What_the_answer_shows_stops_the_adoption_of_a_seed_before_the_clock_refuses_it_and_pruned_history_does_not(Attempt attempt, Finding finding)
    {
        await using var w = await WithAnUnvouchedClockAtA();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        SeedRef seed;
        if (finding.HasFlag(Finding.GoneBack))
        {
            var (earlierA, earlierB) = (await w.TakeBackup(w.A), await w.TakeBackup(w.B));
            var lost = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "lost", "Lost"))).Last();
            await w.Settle();
            seed = await w.ExportSeed(w.B);
            await w.PutBack(earlierB);
            await w.PutBack(earlierA);
            var since = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "since", "Since"))).Last();
            AssertSetup(since.Coordinates == lost.Coordinates, "A to give the sequence of the one to the other");
            await w.Settle();
            (await w.Disposition(w.B, since)).AssertDisposition(ChangeDisposition.Applied, "the change that took its place, at B");
        }
        else
        {
            seed = await w.ExportSeed(w.B);
        }

        if (finding.HasFlag(Finding.PrunedHistory))
        {
            await PrunesWhatTheRestoreLacks(w);
        }

        if (attempt != Attempt.ByTheLoad)
        {
            await w.Cut(w.A, w.B);
        }

        var report = await w.Act(new SeedSite(seed, w.A) { WallClockOffset = TimeSpan.FromMinutes(5) });
        if (attempt != Attempt.ByTheLoad)
        {
            AssertSetup(
                report is { Step: RestoreStep.Replaying, Incarnation: null, Refusal.ReadOnlyReason: ReadOnlyReason.ClockUncorroborated },
                $"the clock to refuse the load's adoption ({report.Step}, {report.Refusal})");
            await w.Heal(report.Instance, w.B);
            report = await AttemptedAgain(w, attempt, report.Instance);
        }

        Assert.Null(report.Incarnation);
        var shown = await w.Report(report.Instance);
        shown.AssertNoActiveAlert(AlertKind.PrunedHistory);
        if (finding.HasFlag(Finding.GoneBack))
        {
            Assert.Equal((RestoreStep.GoneBack, RefusalKind.NotAdopted, null), (report.Step, report.Refusal?.Kind, report.Refusal?.ReadOnlyReason));
            Assert.Equal(SiteMode.GoneBack, (await w.Replication(report.Instance)).Mode);
            Assert.Equal(siteB, Assert.Single(shown.AssertAlertActive(AlertKind.GoneBack)).Origin);
        }
        else
        {
            Assert.Equal((RestoreStep.Replaying, RefusalKind.ReadOnly, ReadOnlyReason.ClockUncorroborated), (report.Step, report.Refusal?.Kind, report.Refusal?.ReadOnlyReason));
            shown.AssertNoActiveAlert(AlertKind.GoneBack);
        }

        (await w.Act(new CreateProject(report.Instance, w.Admin, "refused", "Refused"))).AssertRefused(RefusalKind.NotAdopted); // I-9
    }

    // T-5: "Where it is stopped, the stop is what the instance reports from then on, and no longer why an earlier attempt was refused. One
    // that the pruned-history check has stopped is not attempted again (I-9)". The clock refuses the load's adoption while nobody answers;
    // the next attempt stops. Then everything that stood against the adoption is gone: B is put back to before its pruning and registers
    // A, and the clock is right.
    // Catches: the refused adoption left standing beside the stop, so that a later start, or a completion, takes it up and adopts.
    [SubjectTheory(Subjects.OrderOfAnAdoptionHeld, "I-7", "I-9", "T-5", "165")]
    [InlineData(Attempt.ByACompletionAfterARefusedLoad, Attempt.ByACompletionAfterARefusedLoad)]
    [InlineData(Attempt.ByACompletionAfterARefusedLoad, Attempt.ByAStartAfterARefusedLoad)]
    [InlineData(Attempt.ByAStartAfterARefusedLoad, Attempt.ByACompletionAfterARefusedLoad)]
    [InlineData(Attempt.ByAStartAfterARefusedLoad, Attempt.ByAStartAfterARefusedLoad)]
    public async Task A_stop_at_pruned_history_takes_the_place_of_the_refusal_of_an_earlier_attempt_and_is_for_good(Attempt stopped, Attempt again)
    {
        await using var w = await WithAnUnvouchedClockAtA();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        var needed = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "needed", "Needed"))).Last();
        var beforePruning = await w.TakeBackup(w.B);
        await w.Elapse(PastTheAge);
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == needed.Id), "B to prune the project");
        await WithoutThePeersRowTests.RegistersAgain(w, w.B);
        await w.Cut(w.A, w.B);
        var offset = TimeSpan.FromMinutes(5);
        var refused = await w.Restore(new RestoreBackup(backup) { Rejoin = true, WallClockOffset = offset });
        AssertSetup(
            refused is { Step: RestoreStep.Replaying, Incarnation: null, Refusal.ReadOnlyReason: ReadOnlyReason.ClockUncorroborated },
            $"the clock to refuse the load's adoption ({refused.Step}, {refused.Refusal})");
        var a2 = refused.Instance;
        await w.Heal(a2, w.B);
        AssertStopped(await AttemptedAgain(w, stopped, a2));
        await w.PutBack(beforePruning);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
        await w.Clock(a2, new ClockStep.JumpWallClock(-offset));
        await w.Heal(a2, w.B);

        AssertStopped(await AttemptedAgain(w, again, a2));

        Assert.Equal(siteB, Assert.Single((await w.Report(a2)).AssertAlertActive(AlertKind.PrunedHistory)).Origin);
        (await w.Act(new CreateProject(a2, w.Admin, "refused", "Refused"))).AssertRefused(RefusalKind.NotAdopted);

        // The same backup restored now adopts: nothing but the stop has kept A#2 from it.
        await w.Heal(w.A, w.B);
        var sound = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false });
        AssertSetup(sound is { Step: RestoreStep.Adopted, Incarnation: not null, Refusal: null }, $"another restore of the backup to adopt ({sound.Step}, {sound.Refusal})");

        static void AssertStopped(RestoreReport report) =>
            Assert.Equal((RestoreStep.PrunedHistory, null, null), (report.Step, report.Incarnation, report.Refusal));
    }

    private static Task<SpecWorld> WithAnUnvouchedClockAtA() => SpecWorld.TwoSites(spec => spec with
    {
        Sites = new ValueList<SiteSpec>(spec.Sites.Select(s => s.Name == "A" ? s with { OperatingSystemSynchronised = false } : s)),
    });

    /// <summary>A completion, or a stop and a start, of an instance whose adoption was refused, with B in reach.</summary>
    private static async Task<RestoreReport> AttemptedAgain(SpecWorld w, Attempt attempt, SiteRef instance)
    {
        if (attempt == Attempt.ByAStartAfterARefusedLoad)
        {
            await w.StopInstance(instance);
            await w.StartInstance(instance);
            await w.Cut(instance, w.B); // So that the completion finds nothing that the start did not.
        }

        return await w.Act(new CompleteRestore(instance));
    }

    /// <summary>The attempt's report. A start gives none in the contract: a completion then reports where the start has left the instance.</summary>
    private static async Task<(RestoreStep Step, Refusal? Refusal, IncarnationId? Incarnation)> Attempted(SpecWorld w, Attempt attempt, SiteRef? restored, RestoreBackup? load)
    {
        RestoreReport report;
        switch (attempt)
        {
            case Attempt.ByTheLoad:
                report = await w.Restore(load!);
                break;
            case Attempt.ByACompletionAfterARefusedLoad or Attempt.ByAStartAfterARefusedLoad:
                await w.Cut(w.A, w.B);
                var refused = await w.Restore(load!);
                AssertSetup(
                    refused is { Step: RestoreStep.Replaying, Incarnation: null, Refusal.ReadOnlyReason: ReadOnlyReason.ClockUncorroborated },
                    $"the clock to refuse the load's adoption ({refused.Step}, {refused.Refusal})");
                await w.Heal(refused.Instance, w.B);
                report = await AttemptedAgain(w, attempt, refused.Instance);
                break;
            default:
                await w.Clock(restored!, new ClockStep.JumpWallClock(TimeSpan.FromMinutes(10)));
                await w.Heal(restored!, w.B);
                report = attempt == Attempt.AfreshByACompletion
                    ? await w.Act(new CompleteRestore(restored!))
                    : await w.Act(new EnableReplication(restored!) { StopBeforeReplay = true });
                break;
        }

        return (report.Step, report.Refusal, report.Incarnation);
    }

    /// <summary>A#2 adopts while B is out of reach. A#3, restored a minute later beside it, opens with B, which then knows A#3's incarnation.</summary>
    private static async Task<SiteRef> AdoptedAndOvertaken(SpecWorld w, BackupRef backup, BackupRef earlier, bool isolated)
    {
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = !isolated });
        AssertSetup(
            restored.Step == (isolated ? RestoreStep.OpenIsolated : RestoreStep.Replaying) && restored.Incarnation is not null,
            $"A#2 to adopt and wait ({restored.Step}, {restored.Refusal})");
        await w.Elapse(TimeSpan.FromMinutes(1));
        await w.Cut(restored.Instance, w.B);
        await w.Heal(w.A, w.B);
        var later = await w.Restore(new RestoreBackup(earlier) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(later.Step == RestoreStep.Open, $"A#3 to open ({later.Step}, {later.Refusal})");
        (await w.Pull(w.B, later.Instance)).AssertExchange(ExchangeResult.Completed);
        return restored.Instance;
    }

    /// <summary>B deregisters A's site, writes a project, prunes it by age, and registers the site again.</summary>
    private static async Task PrunesWhatTheRestoreLacks(SpecWorld w)
    {
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        var needed = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "needed", "Needed"))).Last();
        await w.Elapse(PastTheAge);
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == needed.Id), "B to prune the project");
        await WithoutThePeersRowTests.RegistersAgain(w, w.B);
    }
}
