using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P1A_0;

// Rule K-1 as decision 102 completes it: one thing that an older instance of the peer says is kept
// beside the report of the peer's current incarnation, on either side of an exchange: from where it
// serves the stream it writes under itself, where that is above what this site then needs of the
// stream (I-7). The site raises the alert of pruned history, which names the peer and stands for as
// long as the site needs any of those changes; it acknowledges nothing, holds no retention, and stops
// nothing that I-7 does not stop. With K-4 (a restore asks nothing of a peer its loaded rows hold
// deregistered, and registering such a peer again is the step before a seed) and I-8 (the instance
// learns in the exchange that it is retired, and fences itself).
// Case: C-142.
//
// The history: B is backed up while it holds A registered, and again once it has deregistered A. B#2
// is restored, rejoining, from the second backup beside the running B: its loaded rows hold A
// deregistered, so it asks nothing of A and opens as a site with no peer. A minute later B#3 is
// restored, rejoining, from the first backup, beside both, and B is stopped: A knows B#3 as B's
// current incarnation (a later adoption, I-4), and knows nothing of B#2. B#2 writes two projects, 91 days pass on both clocks, and B#2 prunes what it wrote: no
// registered peer holds it. It writes a third, registers A again, acknowledging how many of the changes
// it pruned A never acknowledged (C-165), and exchanges with A, which tells it that it is retired. A received nothing B#2 wrote. The tests write projects; a project's key names
// what it stands for.
public sealed class RetiredPrunedHistoryTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // ---- C-142 -----------------------------------------------------------------------------------

    // The whole history, once with A pulling from B#2 and once with B#2 pulling from A: the report
    // counts on either side of an exchange. A raises the alert of pruned history, naming B's site; B#2
    // learns that it is retired. Nothing B#2 wrote reaches A, the third project included, which is past
    // the gap: a stream is never served across one. The alert stands after more exchanges both ways, and
    // stops nothing at A: A writes, and its exchanges complete. Where B#2 pulls, it pulls twice: A
    // learns of B#2 from its first request and retires it with the fence of what A has received of it,
    // none (I-5), so A needs nothing of that stream until B#2's next request reports the raised fence
    // (I-7: "the need begins when that fence rises").
    [CaseTheory("C-142", "K-1", "I-7", "I-8", "K-4", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C142_a_peer_that_needs_what_a_retired_instance_pruned_of_its_own_stream_raises_the_alert_of_pruned_history(bool aPulls)
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await RetiredInstancePrunedWhatItWrote(w);

        await TellRetired(w, h.Older, aPulls);

        await AssertPruned(w, h.SiteB);
        Assert.Equal(ReadOnlyReason.IncarnationRetired, (await w.Replication(h.Older)).ReadOnly);
        AssertHoldsNone(await w.Registers(w.A), h.Written, "K-1, I-7: A is served nothing the retired instance wrote, what it wrote after the gap included.");

        (await w.Pull(w.A, h.Older)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(h.Older, w.A)).AssertExchange(ExchangeResult.Completed);
        await AssertPruned(w, h.SiteB);
        AssertHoldsNone(await w.Registers(w.A), h.Written, "K-1, I-7: A is served nothing the retired instance wrote, what it wrote after the gap included.");
        Assert.Equal(SiteMode.Open, (await w.Replication(w.A)).Mode);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "atA", "At A"));
    }

    // The fact is kept beside the report of the peer's current incarnation, which may never show it: A
    // exchanges with B#3 both ways, and the alert still stands. B#3 never held what B#2 wrote.
    [CaseTheory("C-142", "K-1", "I-7", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C142_the_alert_stands_after_an_exchange_with_the_peers_current_incarnation(bool aPulls)
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await RetiredInstancePrunedWhatItWrote(w);
        await TellRetired(w, h.Older, aPulls);
        AssertSetup((await w.Report(w.A)).Alerts.Any(a => a.Kind == AlertKind.PrunedHistory && a.IsActive), "A to raise the alert of pruned history");

        (await w.Pull(w.A, h.Current)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(h.Current, w.A)).AssertExchange(ExchangeResult.Completed);

        await AssertPruned(w, h.SiteB);
        AssertHoldsNone(await w.Registers(w.A), h.Written, "K-1: the peer's current incarnation holds none of what the retired instance wrote.");
    }

    // The alert ends once A needs those changes no longer: B#4 is restored from a backup of B#2 taken
    // before it pruned, which holds the two projects, and is registered A again. Whichever instance
    // serves them, once A has received them it needs them no longer (I-7). The third project, written
    // after that backup, is still past a gap at B#2, but A no longer needs anything below it.
    [CaseFact("C-142", "K-1", "I-7", "K-4", Phase = "1A")]
    public async Task C142_the_alert_ends_once_another_holder_has_served_what_the_retired_instance_pruned()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await RetiredInstancePrunedWhatItWrote(w);
        (await w.Pull(w.A, h.Older)).AssertExchange(ExchangeResult.Completed);
        await AssertPruned(w, h.SiteB);

        var holder = await w.Restore(new RestoreBackup(h.BeforePruning) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(holder.Step == RestoreStep.Open, "B#4 to open");
        var b4 = holder.Instance;
        await RegisterAAt(w, b4, prunedChanges: null); // K-4: that backup is from before anything was pruned, so nothing is asked.
        (await w.Pull(w.A, b4)).AssertExchange(ExchangeResult.Completed);

        var projects = (await w.Registers(w.A)).Projects;
        Assert.All(h.Written.Take(2), p => Assert.True(projects.ContainsKey(p.Id), "I-7: another holder serves what the retired instance pruned."));
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PrunedHistory);
    }

    // The alert stops no restore of A that I-7 does not stop: A is backed up while it stands and
    // restored, rejoining, while only B#3 is in reach, which has pruned nothing A needs. The restore
    // opens and writes.
    [CaseFact("C-142", "K-1", "I-7", Phase = "1A")]
    public async Task C142_the_alert_stops_no_restore_of_the_site_that_raised_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await RetiredInstancePrunedWhatItWrote(w);
        (await w.Pull(w.A, h.Older)).AssertExchange(ExchangeResult.Completed);
        await AssertPruned(w, h.SiteB);
        await w.Cut(w.A, h.Older);
        var backup = await w.TakeBackup(w.A);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });

        Assert.Equal(RestoreStep.Open, restored.Step);
        await w.ActAssertCommitted(new CreateProject(restored.Instance, w.Admin, "restored", "Restored"));
    }

    // A control: a writer that has pruned only what A has received raises nothing. B#2 is restored
    // from a backup that holds A registered, replacing B; it writes a project that A receives, and a
    // second one that A does not, after B#2 is backed up; B#3 is restored beside it from that backup,
    // and A hears B#3.
    // 91 days pass, and B#2 prunes the first, which A has acknowledged, and keeps the second. Told by
    // B#2 that it serves its stream from the second, A raises nothing, and takes the second from it.
    [CaseTheory("C-142", "K-1", "I-7", "I-8", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C142_a_retired_instance_that_pruned_only_what_the_site_has_received_raises_nothing(bool aPulls)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var b2 = (await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true })).Instance;
        await w.Settle();
        var received = (await w.ActAssertCommitted(new CreateProject(b2, w.Admin, "received", "Received"))).Last();
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed); // K-1: A's request reports what it has applied.
        var registered = await w.TakeBackup(b2);
        var notReceived = (await w.ActAssertCommitted(new CreateProject(b2, w.Admin, "notReceived", "Not received"))).Value;
        var b3 = await RestoreBeside(w, registered);
        (await w.Pull(w.A, b3)).AssertExchange(ExchangeResult.Completed);
        await w.Elapse(PastTheAge);
        var pruned = (await w.RunJob(b2, SiteJob.ChangeLogPruning)).ChangesPruned;
        AssertSetup(pruned.Any(c => c.Id == received.Id), "B#2 to prune the project A received");

        var first = aPulls ? await w.Pull(w.A, b2) : await w.Pull(b2, w.A);

        first.AssertExchange(ExchangeResult.Completed);
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        Assert.True((await w.Registers(w.A)).Projects.ContainsKey(notReceived.Id), "I-7, I-8: the peer still pulls what the retired instance wrote from where it serves it.");
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PrunedHistory);
    }

    // A control: an older instance of the peer that has pruned a stream it does not write under itself
    // raises nothing new, since the peer's current incarnation may serve it. B writes a project that A
    // does not receive; B#2 is restored, rejoining, from a backup that holds it, replacing B, and A takes
    // B#2's own stream alone. B#3 is restored beside B#2 from a backup of it, and A hears B#3. 91 days
    // pass; B#2 deregisters A and, with no registered peer, prunes B's stream, the project included, and
    // the start of its own, which A has received: its deregistration is too young to prune. B#2
    // registers A again and the two exchange: A raises nothing, and takes the project from B#3.
    [CaseTheory("C-142", "K-1", "I-7", "K-4", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C142_an_older_instance_that_pruned_a_stream_it_does_not_write_under_raises_nothing(bool aPulls)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var ofBWritten = await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ofB", "Of B"));
        var ofB = ofBWritten.Value;
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, "B#2 to open");
        var b2 = restored.Instance;
        var streamB2 = await w.CurrentStream(b2);
        (await w.PullBatch(w.A, b2, streamB2, 100)).AssertExchange(ExchangeResult.Completed);
        AssertSetup(!(await w.Registers(w.A)).Projects.ContainsKey(ofB.Id), "A not to hold B's project");
        var b3 = await RestoreBeside(w, await w.TakeBackup(b2));
        (await w.Handshake(w.A, b3)).AssertExchange(ExchangeResult.Completed);
        await w.Elapse(PastTheAge);
        await w.ActAssertCommitted(new ConfigurePeer(b2, w.Admin, w.A, PeerAction.Deregister));
        var pruned = (await w.RunJob(b2, SiteJob.ChangeLogPruning)).ChangesPruned;
        AssertSetup(pruned.Any(c => c.Id == ofBWritten.Last().Id), "B#2 to prune B's project");
        AssertSetup(pruned.Any(c => c.Coordinates.Stream == streamB2), "B#2 to prune the start of its own stream");

        // K-4: B's project, which A did not receive, and the two changes B#2 wrote when it adopted. A has received those, but
        // has asked B#2 for nothing since, and so has not acknowledged them.
        await RegisterAAt(w, b2, prunedChanges: 3);

        var first = aPulls ? await w.Pull(w.A, b2) : await w.Pull(b2, w.A);

        first.AssertExchange(ExchangeResult.Completed);
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        (await w.Pull(w.A, b3)).AssertExchange(ExchangeResult.Completed);
        Assert.True((await w.Registers(w.A)).Projects.ContainsKey(ofB.Id), "I-7: the peer's current incarnation serves what the older instance pruned.");
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PrunedHistory);
    }

    // ---- Setups and assertions -------------------------------------------------------------------

    /// <summary>What <see cref="RetiredInstancePrunedWhatItWrote"/> leaves: the instances of B, B's site, what B#2 wrote, and a backup of B#2 from before it pruned.</summary>
    internal sealed record History(SiteRef Older, SiteRef Current, SiteId SiteB, IReadOnlyList<EntityRef> Written, BackupRef BeforePruning);

    /// <summary>C-142's history, up to the exchange between A and B#2 (see the head of the file).</summary>
    internal static async Task<History> RetiredInstancePrunedWhatItWrote(SpecWorld w)
    {
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var registered = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        var deregistered = await w.TakeBackup(w.B);

        var older = await w.Restore(new RestoreBackup(deregistered) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(older.Step == RestoreStep.Open, "B#2 to open as a site with no peer");
        var b2 = older.Instance;
        await w.Elapse(TimeSpan.FromMinutes(1)); // I-4: B#3, which knows nothing of B#2, adopts the later incarnation.
        var current = await w.Restore(new RestoreBackup(registered) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(current.Step == RestoreStep.Open, "B#3 to open");
        var b3 = current.Instance;
        await w.StopInstance(w.B);
        (await w.Pull(w.A, b3)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Replication(w.A)).IncarnationOf((await w.Replication(b3)).CurrentIncarnation)?.IsCurrent == true, "A to know B#3 as B's current incarnation");

        var written = new List<EntityRef>();
        written.Add((await w.ActAssertCommitted(new CreateProject(b2, w.Admin, "pruned1", "Pruned 1"))).Value);
        written.Add((await w.ActAssertCommitted(new CreateProject(b2, w.Admin, "pruned2", "Pruned 2"))).Value);
        var beforePruning = await w.TakeBackup(b2);
        await w.Elapse(PastTheAge);
        var streamB2 = await w.CurrentStream(b2);
        var pruned = (await w.RunJob(b2, SiteJob.ChangeLogPruning)).ChangesPruned;
        AssertSetup(pruned.Count(c => c.Coordinates.Stream == streamB2) >= 2, "B#2 to prune what it wrote");
        written.Add((await w.ActAssertCommitted(new CreateProject(b2, w.Admin, "past", "Past the gap"))).Value);

        // K-4: of B's stream the event of A's deregistration; of its own the two changes B#2 wrote when it adopted, and the two
        // projects. A acknowledged none of the five.
        await RegisterAAt(w, b2, prunedChanges: 5);
        return new History(b2, b3, siteB, written, beforePruning);
    }

    /// <summary>
    /// The exchange between A and B#2 in which B#2 learns that it is retired (I-8). Where A pulls, B#2 fences itself before it answers and reports the raised fence in
    /// that answer. Where B#2 pulls, A learns of B#2 from its request and retires it with the fence of what A has received of it, none (I-5), so that A needs nothing
    /// of that stream yet (I-7: "the need begins when that fence rises"); B#2 learns from the answer, fences itself, and its next request reports the raised fence.
    /// </summary>
    internal static async Task TellRetired(SpecWorld w, SiteRef older, bool aPulls)
    {
        if (aPulls)
        {
            (await w.Pull(w.A, older)).AssertExchange(ExchangeResult.Completed);
            return;
        }

        (await w.Pull(older, w.A)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(older, w.A)).AssertExchange(ExchangeResult.Completed);
    }

    /// <summary>
    /// K-4: registers A again at an instance of B whose rows hold it deregistered, acknowledging the number of changes of B's
    /// streams that the instance has pruned and A never acknowledged; null where there are none. Retention has purged nothing
    /// in any of these histories.
    /// </summary>
    private static Task RegisterAAt(SpecWorld w, SiteRef instance, long? prunedChanges) =>
        w.ActAssertCommitted(new ConfigurePeer(instance, w.Admin, w.A, PeerAction.Register) { AcknowledgedPrunedChanges = prunedChanges });

    private static async Task<SiteRef> RestoreBeside(SpecWorld w, BackupRef backup)
    {
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(restored.Step == RestoreStep.Open, "the instance restored beside to open");
        return restored.Instance;
    }

    /// <summary>The alert of pruned history at A: active, one, naming B's site.</summary>
    private static async Task AssertPruned(SpecWorld w, SiteId siteB)
    {
        var alert = Assert.Single((await w.Report(w.A)).AssertAlertActive(AlertKind.PrunedHistory));
        Assert.Equal(siteB, alert.Origin);
    }

    private static void AssertHoldsNone(RegisterState registers, IEnumerable<EntityRef> projects, string why) =>
        Assert.All(projects, p => Assert.False(registers.Projects.ContainsKey(p.Id), why));

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}.");
}
