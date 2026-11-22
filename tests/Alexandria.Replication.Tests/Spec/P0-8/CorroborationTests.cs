using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_8;

// Rule T-5, case C-119 (placed at P0-9, which first has the exchange): a site whose time awaits
// corroboration after a reboot accepts it when an exchange shows its peer's clock agreeing, whether
// it pulled or answered; a peer whose clock disagrees corroborates nothing. Also here, because it
// reads the audit events among the registers: the audit event of a site with no peer names its
// action.
public sealed class CorroborationTests
{
    private static readonly TimeSpan TwoHours = TimeSpan.FromHours(2);

    [CaseFact("C-119", "T-5")]
    public async Task C119_a_rebooted_time_that_nothing_corroborates_is_accepted_when_the_puller_sees_its_peers_clock_agree()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.Cut(w.A, w.B);

        await w.RebootWhileOtherRuns(w.A, w.B, TwoHours, operatingSystemSynchronised: false);
        var before = await ClockGuardTests.Snapshot(w, w.A);
        var refused = await w.Act(new CreateProject(w.A, w.Admin, "uncorroborated", "Uncorroborated"));
        await ClockGuardTests.AssertRefusedKeepingNothing(w, w.A, refused, ReadOnlyReason.ClockUncorroborated, AlertKind.ClockUncorroborated, before);

        await w.Heal(w.A, w.B);
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);

        await ClockGuardTests.AssertCorroboratedNow(w, w.A);
        (await w.Act(new CreateProject(w.A, w.Admin, "corroborated", "Corroborated"))).AssertCommitted("a write once the peer's clock agreed");
        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    [CaseFact("C-119", "T-5")]
    public async Task C119_a_rebooted_time_that_nothing_corroborates_is_accepted_when_the_responder_sees_the_pullers_clock_agree()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.Cut(w.A, w.B);

        await w.RebootWhileOtherRuns(w.B, w.A, TwoHours, operatingSystemSynchronised: false);
        (await w.Act(new CreateProject(w.B, w.Admin, "uncorroborated", "Uncorroborated")))
            .AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockUncorroborated);

        await w.Heal(w.A, w.B);
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);

        await ClockGuardTests.AssertCorroboratedNow(w, w.B);
        (await w.Act(new CreateProject(w.B, w.Admin, "corroborated", "Corroborated"))).AssertCommitted("a write once the puller's clock agreed");
    }

    [CaseFact("C-119", "T-5")]
    public async Task C119_a_peer_whose_clock_disagrees_by_more_than_the_bound_corroborates_nothing_and_one_exactly_the_bound_behind_does()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.Cut(w.A, w.B);

        // A is down for two hours while B's clock stands still, so B's clock is two hours behind A's.
        await w.Clock(w.A, new ClockStep.Reboot(TwoHours, OperatingSystemSynchronised: false));
        await w.Heal(w.A, w.B);
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Act(new CreateProject(w.A, w.Admin, "disagrees", "Disagrees")))
            .AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockUncorroborated);

        // B's clock is now exactly the bound behind A's: agreement within the bound includes the bound.
        await w.Elapse(w.B, TwoHours - TimeSpan.FromSeconds(60));
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await ClockGuardTests.AssertCorroboratedNow(w, w.A);
        (await w.Act(new CreateProject(w.A, w.Admin, "agrees", "Agrees"))).AssertCommitted("a write once the peer's clock agreed within the bound");
    }

    [CaseFact("C-119", "T-5")]
    public async Task C119_the_audit_event_of_a_site_with_no_peer_that_accepts_a_rebooted_time_names_its_action_and_its_site()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });

        await w.Clock(w.A, new ClockStep.Reboot(TwoHours, OperatingSystemSynchronised: false));
        (await w.Act(new CreateProject(w.A, w.Admin, "after", "After the reboot"))).AssertCommitted();

        var siteA = (await w.Replication(w.A)).Site;
        Assert.Contains(
            (await w.Registers(w.A)).AuditEvents.Values,
            e => e.Action == AuditActions.ClockAcceptedWithoutPeer && e.Site == siteA);
    }
}
