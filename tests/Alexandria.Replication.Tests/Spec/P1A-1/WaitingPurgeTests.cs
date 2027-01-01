using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_0.SeedOverWaitingChangeTests;
using static Alexandria.Replication.Tests.Spec.P1A_1.LeftWithNoPeerTests;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// Decision 157: "A purge that waits for a missing dependency is one that no origin writes (D-5). It accounts for nothing, and is itself
// reported as lost history, and so is what waits for its entity." D-10 and I-7 name the purges that do account for something: the ones
// that wait "as unknown or for clock skew". C-200 has it at the opening of a restore with no peer (LeftWithNoPeerTests); here it is of a
// site that runs on, and of a seed. The bound is 24 hours.
public sealed class WaitingPurgeTests
{
    private static readonly TimeSpan BeforeTheBound = TimeSpan.FromHours(23);
    private static readonly TimeSpan PastTheBound = TimeSpan.FromHours(25);

    // Catches: what waits for the page reported with a purge that no peer's upgrade and no time will let through, or nowhere.
    [SubjectFact(Subjects.WaitingPurgeHeld, "D-10", "D-5", "157")]
    public async Task At_a_site_that_runs_on_both_are_reported_as_lost_history_after_the_bound()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, renamed, purge) = await PurgeThatWaitsForAMissingDependencyAtB(w);
        await w.Elapse(BeforeTheBound);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.LostHistory);

        await w.Elapse(PastTheBound - BeforeTheBound);

        AssertReportsBothAsLost(await w.Report(w.B), page, renamed, purge);
    }

    // The seed of C-145: B#2 holds its site's own update of a page that A#2 lacks, and A#2 names it as waiting there too. B#1, which holds the
    // page, then runs again and A#2 takes it from there, which B#2 is not told; A#2 expunges it, and that purge reaches B#2 alone, forged to
    // depend on a page that never arrives as well. I-7: a seed opens short of its mark where what it holds waits "for no entity named by a
    // purge that waits in the buffer as unknown or for clock skew". When the purge itself is reported is asked after the bound alone: it is not
    // at or below a mark, and the rules say of no other change that a seed reports it when it opens.
    // Catches: any purge in the buffer taken for one that will settle what waits for its entity, which keeps the seed in its replay.
    [SubjectFact(Subjects.WaitingPurgeHeld, "I-7", "D-10", "D-5", "157")]
    public async Task A_seed_opens_over_what_waits_for_the_entity_of_such_a_purge_and_reports_it_at_once()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await PeerWaitsForWhatNoInstanceServes(w);
        var b2 = await SeedAndReplay(w, h);
        await w.StartInstance(w.B);
        (await w.Pull(h.Peer, w.B)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Registers(h.Peer)).Pages.ContainsKey(h.Missing.Id), "A#2 to take the page from B#1");
        var purge = (await w.ActAssertCommitted(new Expunge(h.Peer, w.Admin, ExpungeTarget.Of(h.Missing), "removed"))).Changes[0];
        var forged = Assert.Single((await w.DeliverForged(b2, purge, new Forgery.ExtraDependency(NeverArrives))).Delivered);
        forged.AssertBuffered(BufferReason.MissingDependencies, "the purge, also depending on a page that never arrives");

        var opened = await w.Act(new CompleteRestore(b2));

        Assert.Equal((RestoreStep.Open, null), (opened.Step, opened.Refusal));
        await AssertOpenOverTheChange(w, h, b2);
        var report = await w.Report(b2);
        Assert.Contains(report.AssertAlertActive(AlertKind.LostHistory), a => a.Origin == h.SiteB && a.Changes.Any(c => c.Id == h.Waiting.Id) && a.Subjects.Contains(h.Missing));
        report.AssertNoActiveAlert(AlertKind.WaitingForUnknownPurge);

        await w.Elapse(PastTheBound);

        report = await w.Report(b2);
        Assert.Equal(
            new HashSet<ChangeId> { h.Waiting.Id, forged.Change.Id },
            report.AssertAlertActive(AlertKind.LostHistory).SelectMany(a => a.Changes).Select(c => c.Id).ToHashSet());
        report.AssertNoActiveAlert(AlertKind.WaitingForUnknownPurge);
    }
}
