using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.RefusedCompletionTests;
using static Alexandria.Replication.Tests.Spec.P1A_1.StoppedRestoreTests;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// K-2: "Whether the instance is open isolated is asked before the call: an enabling at one that is not asks the peer nothing, so that
// it meets no refusal by the peer, and records and stores nothing. Where the instance has gone back it answers that (I-10). Where its
// restore or seed load has stopped at pruned history it reports that step, with the incarnation where one was adopted, and no
// refusal, as a completion there does [...]. Anywhere else it is refused as invalid" (decision 164, point 2; decision 165, point 1).
// The peer's answer is made one that an enabling would act on, had it asked. Nothing that the contract shows tells a call whose
// answer is dropped from no call at all: what is held here is that nothing came of one.
public sealed class EnablingElsewhereTests
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    /// <summary>What the instance of A is, which is not open isolated.</summary>
    public enum Is
    {
        Open,
        OpenDegraded,

        /// <summary>It has adopted and stopped before its replay, with B in reach.</summary>
        Adopted,
        Replaying,
        StoppedAtItsLoad,
        StoppedAfterItAdopted,
    }

    // B has deregistered A, which has not heard of it. An hour passes, which the counter would show if anything were stored.
    // Catches: the call made before the site is found not to be open isolated, and the refusal that it met recorded, so that a
    // command that is refused fences a site that works; the counter stored for a command that did nothing.
    [SubjectTheory(Subjects.EnablingElsewhereHeld, "K-2", "K-4", "164")]
    [InlineData(Is.Open)]
    [InlineData(Is.OpenDegraded)]
    [InlineData(Is.Adopted)]
    [InlineData(Is.Replaying)]
    [InlineData(Is.StoppedAtItsLoad)]
    [InlineData(Is.StoppedAfterItAdopted)]
    public async Task An_enabling_at_a_site_that_is_not_open_isolated_records_no_refusal_of_its_peer_and_stores_nothing(Is it)
    {
        await using var w = await SpecWorld.TwoSites();
        var a = await Arranged(w, it);
        var stopped = it is Is.StoppedAtItsLoad or Is.StoppedAfterItAdopted;
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        var stored = await Stored(w, a);
        await w.Elapse(Hour);
        var reading = await Reading(w, a);
        AssertSetup(reading == stored + Hour, $"nothing to have been stored for the hour ({stored}, {reading})");
        var (before, alerts) = (await w.Replication(a), (await w.Report(a)).Alerts);
        AssertSetup(before.Mode != SiteMode.OpenIsolated, "A not to be open isolated");

        var refused = await w.Act(new EnableReplication(a));

        if (stopped)
        {
            Assert.Equal(RestoreStep.PrunedHistory, refused.Step);
        }
        else
        {
            Assert.Equal(RefusalKind.Invalid, refused.Refusal?.Kind);
        }

        Assert.Null(refused.PeerCall);
        Assert.Equal(before, await w.Replication(a));
        Assert.Equal(alerts, (await w.Report(a)).Alerts);
        Assert.Equal(stored, await Stored(w, a));
        if (stopped)
        {
            return;
        }

        Assert.Equal((false, false), await HeldOfTheLastAnswer(w, a, w.B));

        // B would have refused the call: it refuses the next one.
        if (it == Is.Replaying)
        {
            Assert.Equal(RestoreStep.Replaying, (await w.Act(new CompleteRestore(a))).Step);
        }
        else
        {
            (await w.Handshake(a, w.B)).AssertExchange(ExchangeResult.RefusedDeregistered);
        }

        Assert.Equal((true, true), await HeldOfTheLastAnswer(w, a, w.B));
    }

    // K-2: "Only one that called from an instance open isolated can find, when the answer comes, that another enabling has taken it out of
    // that. [...] Otherwise it answers as one that begins there would", and that is refused as invalid. So of two side by side, or one
    // after the other, one enables the site and the other is refused, and the race asks for no order. Each is a fresh world.
    // Catches: both enabled, the second adopting or taking a mark over the first; both refused; a second one that waits for the first
    // and then reports the step without the refusal.
    [SubjectFact(Subjects.EnablingElsewhereHeld, "K-2", "164", "165")]
    public async Task Of_two_enablings_side_by_side_one_enables_the_site_and_the_other_is_refused_as_invalid()
    {
        for (ulong seed = 1; seed <= 12; seed++)
        {
            await using var w = await SpecWorld.TwoSites();
            await w.Settle();
            var backup = await w.TakeBackup(w.A);
            await w.Cut(w.A, w.B);
            var a = await IsolatedAssertOpen(w, backup);
            await w.Heal(a, w.B);
            var incarnation = (await w.Replication(a)).CurrentIncarnation;

            var run = Assert.Single((await w.Race(
                "two enablings side by side",
                (_, _) => Task.FromResult(new RacePair<RestoreReport, RestoreReport>(
                    new EnableReplication(a) { StopBeforeReplay = true }, new EnableReplication(a) { StopBeforeReplay = true })),
                repetitions: 1,
                seed: seed)).Runs);

            var reports = new[] { run.First, run.Second };
            var enabled = Assert.Single(reports, r => r.Refusal is null);
            Assert.Equal((RestoreStep.Adopted, incarnation), (enabled.Step, enabled.Incarnation));
            Assert.Equal(RefusalKind.Invalid, Assert.Single(reports, r => r.Refusal is not null).Refusal?.Kind);
            var state = await w.Replication(a);
            Assert.Equal((RestoreStep.Adopted, incarnation), (state.RestoreStep, state.CurrentIncarnation));
            (await w.Pull(a, w.B)).AssertExchange(ExchangeResult.Completed);
            Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a))).Step);
        }
    }

    /// <summary>What has stopped at pruned history, and when.</summary>
    public enum Stopped
    {
        ARestoreAtItsLoad,
        ARestoreAfterItAdopted,
        ASeedLoadAfterItAdopted,
    }

    // Catches: a refusal as invalid beside the step, which sends an operator to look for a fault in the command; the incarnation left
    // out of the one report and not of the other.
    [SubjectTheory(Subjects.EnablingWhereStopped, "K-2", "I-7", "165")]
    [InlineData(Stopped.ARestoreAtItsLoad)]
    [InlineData(Stopped.ARestoreAfterItAdopted)]
    [InlineData(Stopped.ASeedLoadAfterItAdopted)]
    public async Task An_enabling_where_a_load_has_stopped_at_pruned_history_reports_what_a_completion_there_does_and_no_refusal(Stopped stopped)
    {
        await using var w = await SpecWorld.TwoSites();
        var a = stopped == Stopped.ASeedLoadAfterItAdopted
            ? await SeedStoppedAtItsFirstExchange(w)
            : await StoppedAssertPrunedHistory(w, (await PrunedAtB(w)).Backup, adopted: stopped == Stopped.ARestoreAfterItAdopted);
        IncarnationId? adopted = stopped == Stopped.ARestoreAtItsLoad ? null : (await w.Replication(a)).CurrentIncarnation;

        for (var i = 0; i < 2; i++)
        {
            var enabled = await w.Act(new EnableReplication(a));

            Assert.Equal((RestoreStep.PrunedHistory, adopted, null), (enabled.Step, enabled.Incarnation, enabled.Refusal));
            Assert.Equal(await w.Act(new CompleteRestore(a)), enabled);
        }
    }

    /// <summary>
    /// A seed of A, exported before B wrote a project, has adopted and not begun its replay when B, which has deregistered A, prunes the
    /// project and registers A again. Its first exchange stops it.
    /// </summary>
    private static async Task<SiteRef> SeedStoppedAtItsFirstExchange(SpecWorld w)
    {
        await w.Settle();
        var seed = await w.ExportSeed(w.B);
        var needed = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "needed", "Needed"))).Last();
        var seeded = await w.SeedFrom(seed, w.A, stop: true);
        AssertSetup(seeded.Step == RestoreStep.Adopted, $"the seed to stop before its replay ({seeded.Step})");
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.Elapse(TimeSpan.FromDays(91));
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == needed.Id), "B to prune the project");
        await WithoutThePeersRowTests.RegistersAgain(w, w.B);
        await w.Handshake(seeded.Instance, w.B);
        AssertSetup((await w.Replication(seeded.Instance)).RestoreStep == RestoreStep.PrunedHistory, "the seed to stop at its first exchange");
        return seeded.Instance;
    }

    /// <summary>What shows first that an instance of A has gone back.</summary>
    public enum Shown
    {
        ByTheLoad,
        ByACompletion,
        ByAnEnabling,
        ByAnExchangeOfAnOpenSite,
    }

    // I-10: "A report that a load, a completion, an enabling or a start gives of it carries the refusal that its writes meet: as not
    // adopted, and no incarnation, where it stopped before it adopted, and as read-only for that otherwise." B holds "lost" where the
    // backup holds "since". The report "names no incarnation where the instance had adopted none, and otherwise the one that the instance
    // wrote under when it stopped, also at a site that was never restored" (decision 168, point 4).
    // Catches: the refusal dropped with the one beside the step of pruned history; one and the same refusal at both; the incarnation
    // given as one that a restore adopted, and so none at the site that was never restored.
    [SubjectTheory(Subjects.RefusalOfOneGoneBackHeld, "I-10", "I-9", "165", "168")]
    [InlineData(Shown.ByTheLoad)]
    [InlineData(Shown.ByACompletion)]
    [InlineData(Shown.ByAnEnabling)]
    [InlineData(Shown.ByAnExchangeOfAnOpenSite)]
    public async Task A_report_of_an_instance_that_has_gone_back_carries_the_refusal_that_its_writes_meet(Shown shown)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var earlier = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "lost", "Lost"));
        await w.Settle();
        await w.PutBack(earlier);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "since", "Since"));

        var reports = new List<RestoreReport>();
        var a = w.A;
        if (shown == Shown.ByAnExchangeOfAnOpenSite)
        {
            (await w.Handshake(a, w.B)).AssertExchange(ExchangeResult.GoneBack);
        }
        else
        {
            var backup = await w.TakeBackup(w.A);
            if (shown != Shown.ByTheLoad)
            {
                await w.Cut(w.A, w.B);
            }

            var loaded = await w.Restore(new RestoreBackup(backup) { Rejoin = shown != Shown.ByAnEnabling });
            a = loaded.Instance;
            if (shown == Shown.ByTheLoad)
            {
                reports.Add(loaded);
            }
            else
            {
                AssertSetup(
                    loaded.Step == (shown == Shown.ByAnEnabling ? RestoreStep.OpenIsolated : RestoreStep.Replaying) && loaded.Incarnation is not null,
                    $"the restore to have adopted and wait ({loaded.Step})");
                await w.Heal(a, w.B);
            }
        }

        for (var i = 0; i < 2; i++)
        {
            if (shown != Shown.ByAnEnabling || i > 0)
            {
                reports.Add(await w.Act(new CompleteRestore(a)));
            }

            reports.Add(await w.Act(new EnableReplication(a)));
        }

        var write = (await w.Act(new CreateProject(a, w.Admin, "refused", "Refused"))).Refusal;
        Assert.Equal(
            shown == Shown.ByTheLoad ? (RefusalKind.NotAdopted, null) : (RefusalKind.ReadOnly, ReadOnlyReason.GoneBack),
            (write?.Kind, write?.ReadOnlyReason));
        IncarnationId? wroteUnder = shown == Shown.ByTheLoad ? null : (await w.CurrentStream(a)).Incarnation;
        foreach (var report in reports)
        {
            Assert.Equal(RestoreStep.GoneBack, report.Step);
            Assert.Equal((write?.Kind, write?.ReadOnlyReason), (report.Refusal?.Kind, report.Refusal?.ReadOnlyReason));
            Assert.Equal(wroteUnder, report.Incarnation);
        }
    }

    // A has given the sequence of "lost" to "since", and A#2 is A's current instance. B, put back to before "lost", tells A that it is
    // retired and holds nothing that contradicts it. B is then put back to where it held "lost", and contradicts it.
    // Catches: the site's current incarnation named, which wrote nothing of what has to be carried over by hand.
    [SubjectFact(Subjects.RefusalOfOneGoneBackHeld, "I-10", "I-8", "168")]
    public async Task A_report_of_an_instance_that_was_retired_before_it_was_found_gone_back_names_its_own_incarnation()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (earlier, withoutIt) = (await w.TakeBackup(w.A), await w.TakeBackup(w.B));
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "lost", "Lost"));
        await w.Settle();
        var withIt = await w.TakeBackup(w.B);
        await w.PutBack(earlier);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "since", "Since"));
        var own = (await w.CurrentStream(w.A)).Incarnation;
        await w.PutBack(withoutIt);
        var beside = await w.Restore(new RestoreBackup(earlier) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(beside.Step == RestoreStep.Open, $"A#2 to open ({beside.Step})");
        (await w.Handshake(w.B, beside.Instance)).AssertExchange(ExchangeResult.Completed);
        await w.Handshake(w.A, w.B);
        var state = await w.Replication(w.A);
        AssertSetup((state.Mode, state.ReadOnly) == (SiteMode.Open, ReadOnlyReason.IncarnationRetired), $"A to know that it is retired, and nothing more ({state.Mode}, {state.ReadOnly})");
        await w.PutBack(withIt);
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.GoneBack);

        foreach (var report in new[] { await w.Act(new CompleteRestore(w.A)), await w.Act(new EnableReplication(w.A)) })
        {
            Assert.Equal((RestoreStep.GoneBack, own), (report.Step, report.Incarnation));
            Assert.Equal(ReadOnlyReason.GoneBack, report.Refusal?.ReadOnlyReason);
        }
    }

    // A was put back to before a project that B has, and gave its sequence to another one. Nobody has told it.
    // Catches: the site stopped for good by the answer to the call of an enabling that had nothing to enable.
    [SubjectFact(Subjects.EnablingElsewhereHeld, "K-2", "I-10", "164")]
    public async Task An_enabling_at_an_open_site_does_not_find_that_the_site_has_gone_back()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var earlier = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "lost", "Lost"));
        await w.Settle();
        await w.PutBack(earlier);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "since", "Since"));

        Assert.Equal(RefusalKind.Invalid, (await w.Act(new EnableReplication(w.A))).Refusal?.Kind);

        Assert.Equal(SiteMode.Open, (await w.Replication(w.A)).Mode);
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.GoneBack);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "on", "On"));
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.GoneBack);
    }

    /// <summary>The instance of A, with B in reach.</summary>
    private static async Task<SiteRef> Arranged(SpecWorld w, Is it)
    {
        if (it is Is.StoppedAtItsLoad or Is.StoppedAfterItAdopted)
        {
            return await StoppedAssertPrunedHistory(w, (await PrunedAtB(w)).Backup, adopted: it == Is.StoppedAfterItAdopted);
        }

        await w.Settle();
        if (it == Is.Open)
        {
            return w.A;
        }

        var backup = await w.TakeBackup(w.A);
        if (it == Is.Adopted)
        {
            var waiting = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
            AssertSetup(waiting.Step == RestoreStep.Adopted, $"A to have adopted and wait ({waiting.Step})");
            return waiting.Instance;
        }

        if (it == Is.Replaying)
        {
            var pending = await PendingAssertReplaying(w, backup);
            await w.Heal(pending, w.B);
            return pending;
        }

        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"A to open degraded ({restored.Step})");
        await w.Heal(restored.Instance, w.B);
        return restored.Instance;
    }
}
