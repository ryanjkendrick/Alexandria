using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.RefusedCompletionTests;
using static Alexandria.Replication.Tests.Spec.P1A_1.StoppedRestoreTests;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// K-2: "Whether the instance is open isolated is asked before the call: an enabling at one that is not is refused there, as invalid
// or for where its restore has stopped: it asks the peer nothing, so that it meets no refusal, and records and stores nothing"
// (decision 164, point 2). The peer's answer is made one that an enabling would act on, had it asked. Nothing that the contract
// shows tells a call whose answer is dropped from no call at all: what is held here is that nothing came of one.
public sealed class EnablingElsewhereTests
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    /// <summary>What the instance of A is, which is not open isolated.</summary>
    public enum Is
    {
        Open,
        OpenDegraded,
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
