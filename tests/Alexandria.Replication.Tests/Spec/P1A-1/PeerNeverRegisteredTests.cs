using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.KeptWordTests;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// K-1: "A site keeps in the same way the last answer in an exchange of a peer that it has never registered, and judges the alert of pruned
// history from it as from a registered peer's report (I-7)." "One thing that an older instance of the peer says is kept beside that report
// or answer [...]: from where it serves the stream it writes under itself, where this site has not received every change below that."
// "What the instance says later of that stream [...] takes the place of what it said before, wherever that is kept: here, or in the last
// report or answer that the site still keeps of it from when it was the peer's current one" (decisions 167 and 168, point 2).
//
// In every test A has registered nobody, holds the row of B's site, and is registered at B, so that A alone asks.
public sealed class PeerNeverRegisteredTests
{
    // B#2 is B's current instance, A has its answer, and B#1 has not heard of it. B#1 prunes what A lacks of the stream it writes under,
    // and learns from A's next request that it is retired: it tells its fence in the same answer (I-8).
    // Catches: an older instance's word kept beside a registered peer's report alone; lost with the current instance's next answer.
    [SubjectFact(Subjects.PeerNeverRegistered, "K-1", "I-7", "I-8", "167", "168")]
    public async Task What_an_instance_known_as_an_older_one_says_of_its_own_stream_raises_the_alert_and_outlasts_the_newer_ones_answer()
    {
        await using var w = await NobodyRegisteredAtA();
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        var siteB = (await w.Replication(w.B)).Site;
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"B#2 to open, A refusing its call ({restored.Step})");
        var newer = restored.Instance;
        (await w.Pull(w.A, newer)).AssertExchange(ExchangeResult.Completed);
        await PrunesAndRegistersAgain(w, w.B);
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PrunedHistory);

        for (var i = 0; i < 2; i++)
        {
            (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
            await AssertPrunedHistory(w, w.A, siteB);
        }

        (await w.Handshake(w.A, newer)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, w.A, siteB);
        await AssertNobodyRegistered(w);
    }

    // B, the only instance of its site, is put back to before its pruning.
    // Catches: an alert that only a seed ends; the answers gathered and not replaced.
    [SubjectFact(Subjects.PeerNeverRegistered, "K-1", "I-7", "167")]
    public async Task The_alert_ends_with_an_answer_that_shows_no_gap()
    {
        await using var w = await NobodyRegisteredAtA();
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        var siteB = (await w.Replication(w.B)).Site;
        var beforePruning = await PrunesAndRegistersAgain(w, w.B);
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistory(w, w.A, siteB);
        await w.PutBack(beforePruning);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
        await AssertPrunedHistory(w, w.A, siteB); // Nothing that B does at its own site ends it.

        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);

        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        await AssertNobodyRegistered(w);
    }

    // A is put back to where it has the older instance's answer, as the current one's, and has heard of no other. The older one, which has
    // learned that it is retired, says so and its fence; then it is put back to before its pruning, and serves everything. The newer one
    // is not heard in between, so that the first answer is the one still kept.
    // Catches: the later word kept beside the answer that it ought to have changed, so that the alert stands for good; the alert ended when
    // the instance is found to be an older one.
    [SubjectFact(Subjects.PeerNeverRegistered, "K-1", "I-7", "168")]
    public async Task Its_later_word_takes_the_place_of_the_one_in_the_answer_that_is_still_kept()
    {
        await using var w = await NobodyRegisteredAtA();
        var h = await AlertOnAnInstanceSinceReplaced(w, registered: false);
        await ToldOfTheFence(w, h);
        await w.PutBack(h.BackupOfA);
        await AssertPrunedHistory(w, w.A, h.SiteB);

        (await w.Handshake(w.A, h.Older)).AssertExchange(ExchangeResult.Completed);

        await AssertPrunedHistory(w, w.A, h.SiteB);
        AssertSetup(
            (await w.Replication(w.A)).IncarnationOf((await w.Replication(h.Newer)).CurrentIncarnation)?.IsCurrent == true,
            "A to know B's current instance from the older one's answer");
        await ServesEverythingAgain(w, h);

        (await w.Handshake(w.A, h.Older)).AssertExchange(ExchangeResult.Completed);

        await AssertFenceAboveWhatWasReceived(w, h, w.A);
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        await AssertNobodyRegistered(w);
    }

    /// <summary>How B's site is registered at A for the first time.</summary>
    public enum Registered
    {
        ByACommand,
        ByTheAdoptionOfARestore,
    }

    // A is put back, or restored, to where it has the older instance's answer as the current one's. A first registration "starts" no peer
    // "with no report", as one that is made again does (K-4): what is kept stands, and stays that instance's. The newer one knows the
    // fence, and its report is the first after the registration.
    // Catches: the answer dropped with the registration; taken over without the name of who gave it, so that it goes with the newer
    // one's report as an earlier word of the same instance.
    [SubjectTheory(Subjects.PeerNeverRegistered, "K-1", "K-4", "I-7", "168")]
    [InlineData(Registered.ByACommand)]
    [InlineData(Registered.ByTheAdoptionOfARestore)]
    public async Task A_first_registration_keeps_whose_word_it_was(Registered how)
    {
        await using var w = await NobodyRegisteredAtA();
        var h = await AlertOnAnInstanceSinceReplaced(w, registered: false);
        await ToldOfTheFence(w, h);
        (await w.Handshake(w.A, h.Newer)).AssertExchange(ExchangeResult.Completed); // Its request tells the newer one the fence.
        await w.StopInstance(h.Older);
        var a = w.A;
        if (how == Registered.ByACommand)
        {
            await w.PutBack(h.BackupOfA);
            await w.ActAssertCommitted(new ConfigurePeer(a, w.Admin, w.B, PeerAction.Register));
        }
        else
        {
            var restored = await w.Restore(new RestoreBackup(h.BackupOfA) { Rejoin = true, StopBeforeReplay = true });
            AssertSetup(restored.Step == RestoreStep.Adopted, $"A#2 to stop before its replay ({restored.Step})");
            a = restored.Instance;
        }

        AssertSetup((await w.Replication(a)).PeerOf(h.SiteB)?.Status == PeerStatus.Enabled, "B's site to be registered at A");
        await AssertPrunedHistory(w, a, h.SiteB);

        (await w.Handshake(a, h.Newer)).AssertExchange(ExchangeResult.Completed);

        await AssertFenceAboveWhatWasReceived(w, h, a);
        await AssertPrunedHistory(w, a, h.SiteB);
    }

    private static Task<SpecWorld> NobodyRegisteredAtA() => SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });

    private static async Task AssertNobodyRegistered(SpecWorld w) =>
        AssertSetup((await w.Replication(w.A)).PeerOf((await w.Replication(w.B)).Site) is null, "A to have registered nobody");
}
