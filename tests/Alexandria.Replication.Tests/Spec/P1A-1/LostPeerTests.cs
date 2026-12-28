using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// Decision 149 (2) (I-6): the peer's only instance gives the mark, hands over part of what it asks for, and is lost for good.
// Nothing lets the site out but the operator, who makes the restore again with the acknowledgement: from a backup of the site
// as it stands, or what the first one had received is lost with that instance.
public sealed class LostPeerTests
{
    // B stops, which is out of reach as a lost one is. The restore adopted with the acknowledgement given.
    // Catches: a mark that nobody can meet any more taken for a peer that is out of reach at this restore; a copy that takes
    // the mark of the first for its own and waits as well; what the first had received left behind.
    [SubjectTheory(Subjects.LostPeerHeld, "I-6", "I-10", "149")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_restore_whose_peer_is_lost_after_it_gave_the_mark_waits_and_opens_degraded_once_it_is_made_again(bool holdsItsRow, bool asItStands)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = holdsItsRow });
        var ofB = (await w.Replication(w.B)).Site;
        if (holdsItsRow)
        {
            await w.Settle();
        }

        var backup = await w.TakeBackup(w.A);
        var (received, lost) = await TwoProjectsOfB(w);
        var a2 = await RestoredWithTheAcknowledgement(w, backup, RestoreStep.Adopted, stop: true);
        var adopted = await w.Replication(a2);
        AssertSetup(adopted.Incarnations.Any(i => i.Site == ofB) == holdsItsRow, "the restore to hold B's row as asked");
        Assert.Equal(lost.Coordinates.Sequence, adopted.HighWaterMark[lost.Coordinates.Stream]);
        await w.Cut(a2, w.B);
        await AssertWaits(w, a2, adopted.HighWaterMark);
        await w.Heal(a2, w.B);
        await ReceivesThenLosesItsPeer(w, a2, received, lost);
        await AssertWaits(w, a2, adopted.HighWaterMark);

        var again = await RestoredWithTheAcknowledgement(w, asItStands ? await w.TakeBackup(a2) : backup, RestoreStep.OpenDegraded);

        await AssertOpenHolding(w, again, SiteMode.OpenDegraded, asItStands ? received : null, lost);
    }

    // The same with a seed whose exporter is lost. The same seed, loaded again, opens, since its call reaches nobody; and so
    // does a backup of the seeded site, on the acknowledgement, with what the replay had brought.
    // Catches: a seed let out of its replay because nobody answers; one loaded again that waits for an exporter it never heard.
    [SubjectTheory(Subjects.LostPeerHeld, "I-6", "I-7", "149")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_seed_whose_exporter_is_lost_after_it_gave_the_mark_waits_and_opens_once_it_is_loaded_or_restored_again(bool asItStands)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var seed = await w.ExportSeed(w.B);
        var (received, lost) = await TwoProjectsOfB(w);
        var seeded = await w.SeedFrom(seed, w.A, stop: true);
        AssertSetup(seeded.Step == RestoreStep.Adopted, $"the seed to stop before its replay ({seeded.Step})");
        var a2 = seeded.Instance;
        var mark = (await w.Replication(a2)).HighWaterMark;
        Assert.Equal(lost.Coordinates.Sequence, mark[lost.Coordinates.Stream]);
        await ReceivesThenLosesItsPeer(w, a2, received, lost);
        await AssertWaits(w, a2, mark);

        if (asItStands)
        {
            var restored = await RestoredWithTheAcknowledgement(w, await w.TakeBackup(a2), RestoreStep.OpenDegraded);
            await AssertOpenHolding(w, restored, SiteMode.OpenDegraded, received, lost);
            return;
        }

        var again = await w.SeedFrom(seed, w.A);

        Assert.Equal((RestoreStep.Open, null), (again.Step, again.Refusal));
        await AssertOpenHolding(w, again.Instance, SiteMode.Open, null, lost);
    }

    private static async Task<(ChangeRef Received, ChangeRef Lost)> TwoProjectsOfB(SpecWorld w) => (
        (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "received", "Handed over before the loss"))).Last(),
        (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "lost", "Lost with B"))).Last());

    /// <summary>The site takes B's stream up to the first project, hears of B once more, and B is lost.</summary>
    private static async Task ReceivesThenLosesItsPeer(SpecWorld w, SiteRef instance, ChangeRef received, ChangeRef lost)
    {
        (await w.Pull(instance, w.B, new PullSelection.Through(received))).AssertExchange(ExchangeResult.Completed);
        (await w.Handshake(instance, w.B)).AssertExchange(ExchangeResult.Completed);
        AssertSetup(await w.StoredChange(instance, received) is not null, "the site to hold the first project");
        AssertSetup(await w.StoredChange(instance, lost) is null, "the site to lack the second");
        await w.StopInstance(w.B);
    }

    private static async Task<SiteRef> RestoredWithTheAcknowledgement(SpecWorld w, BackupRef backup, RestoreStep step, bool stop = false)
    {
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = stop, OpenDegradedIfUnreachable = true });
        Assert.Equal((step, null), (restored.Step, restored.Refusal));
        return restored.Instance;
    }

    private static async Task AssertWaits(SpecWorld w, SiteRef instance, ValueMap<OriginStream, Sequence> mark)
    {
        var report = await w.Act(new CompleteRestore(instance));

        Assert.Equal((RestoreStep.Replaying, null), (report.Step, report.Refusal));
        var after = await w.Replication(instance);
        Assert.Equal((SiteMode.Maintenance, mark), (after.Mode, after.HighWaterMark));
    }

    /// <summary>The site is open and takes writes. It holds the first project, or lacks it where none is given, and lacks the second.</summary>
    private static async Task AssertOpenHolding(SpecWorld w, SiteRef instance, SiteMode mode, ChangeRef? received, ChangeRef lost)
    {
        var state = await w.Replication(instance);
        Assert.Equal((mode, null), (state.Mode, state.ReadOnly));
        Assert.Null(await w.StoredChange(instance, lost));
        if (received is { } held)
        {
            Assert.NotNull(await w.StoredChange(instance, held));
        }
        else
        {
            Assert.True(state.CursorOf(lost.Coordinates.Stream) is not { } cursor || cursor.Received.Value < lost.Coordinates.Sequence.Value - 1);
        }

        await w.ActAssertCommitted(new CreateProject(instance, w.Admin, "again", "Again"));
    }
}
