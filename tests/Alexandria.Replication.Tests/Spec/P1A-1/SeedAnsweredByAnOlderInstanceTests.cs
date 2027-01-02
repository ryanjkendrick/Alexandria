using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// I-7: a seed opens short of a mark where every change that keeps it short "is one that the exporter's current incarnation said, in the
// report the marks were taken from or a later one, that it holds in the buffer for a missing dependency as well". The marks are those of
// the answer that the seed adopted on. Two attempts can be answered by one instance that is the exporter's current one at the first and an
// older one at the second. What C-145 and C-147 say of a seed that adopts at its load is in SeedOverWaitingChangeTests.
public sealed class SeedAnsweredByAnOlderInstanceTests
{
    private static readonly EntityRef Never = new(EntityKind.Page, new EntityId(Guid.Parse("0190a000-0000-7000-8000-0000000016b1")));
    private static readonly TimeSpan Ahead = TimeSpan.FromMinutes(5);

    // A#1's last label, as B's log gives it on, waits at A#2 for a page that nobody holds. B is seeded from A#2 under a clock that is out:
    // A#2 is A's current instance, and its answer names the change, but the adoption is refused. Before the second attempt A#2 learns of
    // A#3, which was restored beside it and holds the change waiting too.
    // Catches: the word of the refused attempt kept, or that of the older instance taken, so that the seed opens over a change that the
    // exporter's current instance may hold; the current instance's own word of it not heard because the marks are another's; a mark that
    // falls to what the seed has applied.
    [SubjectFact(Subjects.SeedAnsweredByAnOlderInstance, "I-7", "I-6", "D-10", "106")]
    public async Task A_seed_opens_over_what_waits_only_once_the_exporters_current_instance_has_named_it_since_the_adoption()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with
        {
            Sites = new ValueList<SiteSpec>(spec.Sites.Select(s => s.Name == "B" ? s with { OperatingSystemSynchronised = false } : s)),
        });
        var (exporter, waiting, backup) = await ExporterHoldsAChangeOfItsOwnSiteWaiting(w);
        var seed = await w.ExportSeed(exporter);
        await w.Elapse(TimeSpan.FromHours(2));
        var refused = await w.Act(new SeedSite(seed, w.B) { WallClockOffset = Ahead });
        AssertSetup(
            refused is { Step: RestoreStep.Replaying, Incarnation: null, Refusal.ReadOnlyReason: ReadOnlyReason.ClockUncorroborated },
            $"the clock to refuse the seed's adoption ({refused.Step}, {refused.Refusal})");
        var b2 = refused.Instance;
        var current = await LearnsThatItIsOlder(w, exporter, backup, b2);

        await w.Clock(b2, new ClockStep.JumpWallClock(-Ahead));
        var adopted = await w.Act(new CompleteRestore(b2));
        Assert.Equal((RestoreStep.Replaying, null), (adopted.Step, adopted.Refusal));
        Assert.NotNull(adopted.Incarnation);
        (await w.Pull(b2, exporter)).AssertExchange(ExchangeResult.Completed);

        var state = await w.Replication(b2);
        AssertSetup(state.IncarnationOf((await w.Replication(current)).CurrentIncarnation)?.IsCurrent == true, "the seed to know A#3 as A's current instance");
        AssertSetup((await w.Replication(exporter)).Buffer.Any(b => b.Change.Id == waiting.Id), "the older instance to hold the change waiting still");
        state.AssertBufferHolds(waiting, BufferReason.MissingDependencies);
        AssertMarks(state);
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(RestoreStep.Replaying, (await w.Act(new CompleteRestore(b2))).Step);
            await w.Handshake(b2, exporter);
        }

        await w.Cut(b2, exporter);
        await w.Heal(b2, current);
        (await w.Handshake(b2, current)).AssertExchange(ExchangeResult.Completed);

        var opened = await w.Act(new CompleteRestore(b2));
        Assert.Equal((RestoreStep.Open, null), (opened.Step, opened.Refusal));
        state = await w.Replication(b2);
        Assert.Equal((SiteMode.Open, null), (state.Mode, state.ReadOnly));
        state.AssertBufferHolds(waiting, BufferReason.MissingDependencies);
        AssertMarks(state);
        (await w.Report(b2)).AssertAlertActive(AlertKind.LostHistory);

        void AssertMarks(ReplicationState at)
        {
            var stream = waiting.Coordinates.Stream;
            Assert.Equal(waiting.Coordinates.Sequence, at.HighWaterMark[stream]);
            Assert.Equal(waiting.Coordinates.Sequence, at.CursorOf(stream)?.Received);
            Assert.Equal(new Sequence(waiting.Coordinates.Sequence.Value - 1), at.CursorOf(stream)?.Applied);
        }
    }

    /// <summary>
    /// A#1 is backed up and creates a label, which B receives, and whose row in B's log is made to wait for a page that nobody holds. A#2,
    /// restored from the backup with B out of reach, opens degraded and then takes it from B into its buffer. A#2 is backed up.
    /// </summary>
    private static async Task<(SiteRef Exporter, ChangeRef Waiting, BackupRef Backup)> ExporterHoldsAChangeOfItsOwnSiteWaiting(SpecWorld w)
    {
        await w.Settle();
        var before = await w.TakeBackup(w.A);
        var waiting = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "waits"))).Last();
        await w.Settle();
        await w.Act(new ForgeInLog(w.B, waiting, waiting, new Forgery.ExtraDependency(Never)));
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(before) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"A#2 to open degraded ({restored.Step})");
        var exporter = restored.Instance;
        await w.Heal(exporter, w.B);
        (await w.Pull(exporter, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Replication(exporter)).AssertBufferHolds(waiting, BufferReason.MissingDependencies);
        (await w.Pull(w.B, exporter)).AssertExchange(ExchangeResult.Completed);
        return (exporter, waiting, await w.TakeBackup(exporter));
    }

    /// <summary>A#3 is restored beside A#2 and opens degraded. B#1, started again, tells A#2 of it, and is stopped. The seed reaches A#2 alone.</summary>
    private static async Task<SiteRef> LearnsThatItIsOlder(SpecWorld w, SiteRef exporter, BackupRef backup, SiteRef seeded)
    {
        await w.Cut(exporter, w.B);
        await w.Cut(exporter, seeded);
        var beside = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(beside.Step == RestoreStep.OpenDegraded, $"A#3 to open degraded ({beside.Step})");
        var current = beside.Instance;
        await w.Cut(current, seeded);
        await w.StartInstance(w.B);
        await w.Heal(current, w.B);
        await w.Heal(exporter, w.B);
        (await w.Handshake(w.B, current)).AssertExchange(ExchangeResult.Completed);
        await w.Handshake(exporter, w.B);
        AssertSetup((await w.Replication(exporter)).ReadOnly == ReadOnlyReason.IncarnationRetired, "A#2 to know that it is retired");
        await w.StopInstance(w.B);
        await w.Heal(exporter, seeded);
        return current;
    }
}
