using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.WithoutThePeersRowTests;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// A peer that holds changes of a site's stream and does not know the stream's incarnation, since it holds no `Site` row of the
// site, and what the site makes of its report (I-10, I-7; decision 154). Cases: C-197, C-198 and C-199.
//
// The site is B here, and its peer is A, which a world builds without the row of B's site. B has held the row of A's site since
// its seed, in every test: the alert that B raises for what it lacks rests on the report of the instance that it knows as A's
// current one, and so does the fall of a mark (K-1).
public sealed class ReportedWithoutItsIncarnationTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // ---- C-197 -----------------------------------------------------------------------------------------

    // A has received x of B#2's stream, which ends there, and holds no row of B's site. B#2 is put back to before x, and gives
    // x's sequence to y, or writes nothing.
    // Catches: the comparison made for the incarnations alone that the peer knows, so that two histories of one stream go on
    // beside each other, and the peer names another change in every exchange.
    [CaseTheory("C-197", "I-10", Phase = "1A")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task C197_a_site_put_back_stops_at_the_next_exchange_though_its_peer_does_not_know_the_incarnation_of_its_stream(bool siteAsks, bool hasWritten)
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await PeerHoldsTheStreamAndNoRow(w);
        await w.PutBack(h.Sound);
        if (hasWritten)
        {
            var y = (await w.ActAssertCommitted(new CreateProject(h.Site, w.Admin, "y", "Y"))).Last();
            AssertSetup(y.Coordinates == h.X.Coordinates, "B#2 to give the sequence of x to y");
        }

        (siteAsks ? await w.Pull(h.Site, w.A) : await w.Pull(w.A, h.Site)).AssertExchange(siteAsks ? ExchangeResult.GoneBack : ExchangeResult.Unreachable);

        Assert.Equal(SiteMode.GoneBack, (await w.Replication(h.Site)).Mode);
        Assert.Equal(h.SiteA, Assert.Single((await w.Report(h.Site)).AssertAlertActive(AlertKind.GoneBack)).Origin);
        Assert.Equal(h.X.Coordinates.Sequence, (await w.Replication(w.A)).CursorOf(h.X.Coordinates.Stream)?.Received);
    }

    // B#2 was put back and has given the sequence of x to y. It is backed up before any exchange, and the backup is restored.
    // Catches: the answer to the call compared for the known incarnations alone, so that the restore adopts, opens, and writes on
    // over a history that its peer has contradicted.
    [CaseFact("C-197", "I-10", Phase = "1A")]
    public async Task C197_a_backup_of_the_site_put_back_stops_before_its_adoption_at_the_answer_to_the_call()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await PeerHoldsTheStreamAndNoRow(w);
        var y = await PutBackAndWritten(w, h);
        AssertSetup(y.Coordinates == h.X.Coordinates, "B#2 to give the sequence of x to y");

        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(h.Site)) { Rejoin = true });

        Assert.Equal((RestoreStep.GoneBack, null), (restored.Step, restored.Incarnation));
        Assert.Equal(SiteMode.GoneBack, (await w.Replication(restored.Instance)).Mode);
        Assert.Equal(h.SiteA, Assert.Single((await w.Report(restored.Instance)).AssertAlertActive(AlertKind.GoneBack)).Origin);
        (await w.Act(new CreateProject(restored.Instance, w.Admin, "refused", "Refused"))).AssertRefused(RefusalKind.NotAdopted);
    }

    // A has received one change more of the stream than the backup holds: x2 where the backup of the site put back ends at y, or x
    // where the backup is the sound one and the site was never put back. At that sequence the restore holds nothing, and nothing is
    // concluded; where the two histories part below it nothing shows that either.
    // Catches: a mark or a request for a stream whose incarnation the peer does not know, which keeps the restore waiting for good;
    // a stop on more changes than the restore has of a stream it does not write under; no alert, so that the peer is seeded and the
    // last copy of the site's own changes is gone; an alert that names the last sequence, or that is dropped by the next exchange.
    [CaseTheory("C-197", "I-10", "I-7", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C197_a_restore_that_lacks_what_the_peer_holds_of_its_sites_stream_opens_without_it_and_says_so_until_the_peer_is_seeded(bool putBack)
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await PeerHoldsTheStreamAndNoRow(w);
        var (backup, lacked) = (h.Sound, h.X);
        if (putBack)
        {
            lacked = (await w.ActAssertCommitted(new CreateProject(h.Site, w.Admin, "x2", "X 2"))).Last();
            (await w.Pull(w.A, h.Site)).AssertExchange(ExchangeResult.Completed);
            await PutBackAndWritten(w, h);
            backup = await w.TakeBackup(h.Site);
        }

        AssertSetup((await w.Replication(w.A)).CursorOf(lacked.Coordinates.Stream)?.Received == lacked.Coordinates.Sequence, "A to have received the last of B#2's changes");

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });

        Assert.Equal((RestoreStep.Open, null), (restored.Step, restored.Refusal));
        var b3 = restored.Instance;
        await AssertLacks(w, b3, h.SiteA, lacked.Coordinates);
        (await w.Pull(b3, w.A)).AssertExchange(ExchangeResult.Completed);
        await AssertLacks(w, b3, h.SiteA, lacked.Coordinates);
        (await w.Pull(w.A, b3)).AssertExchange(ExchangeResult.Completed);
        await AssertLacks(w, b3, h.SiteA, lacked.Coordinates);
        Assert.Equal(SiteMode.Open, (await w.Replication(b3)).Mode);
        await w.ActAssertCommitted(new CreateProject(b3, w.Admin, "on", "Goes on"));

        var seeded = await w.SeedFrom(b3, w.A);
        Assert.Equal(RestoreStep.Open, seeded.Step);
        await w.Settle();

        var report = await w.Report(b3);
        report.AssertNoActiveAlert(AlertKind.OwnChangesLacked);
        report.AssertNoActiveAlert(AlertKind.GoneBack);
        (await w.Report(seeded.Instance)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        await w.AssertFreshOk(seeded.Instance, b3);
    }

    /// <summary>Which call, after one of the load that reached nobody, A answers.</summary>
    public enum Call
    {
        OfACompletion,
        OfAnEnabling,

        /// <summary>The adoption was refused at the load, for the clock, and a start of the service attempts it again (T-5).</summary>
        OfAStart,
    }

    // Decision 154 (1): the comparison "holds for every report: either side of an exchange, and the answer to the incarnation call at a
    // load, a completion, an enabling and a start". B#2 was put back and has given the sequence of x to y.
    // The enabling stops before its replay, so that no handshake of that replay makes the comparison in its place.
    // Catches: the answer compared for the incarnations alone that the peer knows at any of the three, so that the instance replays,
    // or opens, over a history that its peer has contradicted.
    [CaseTheory("C-197", "I-10", Phase = "1A")]
    [InlineData(Call.OfACompletion)]
    [InlineData(Call.OfAnEnabling)]
    [InlineData(Call.OfAStart)]
    public async Task C197_a_backup_of_the_site_put_back_stops_at_the_first_call_that_the_peer_answers(Call call)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with
        {
            Sites = new ValueList<SiteSpec>(spec.Sites.Select(s => s.Name == "B" ? s with { OperatingSystemSynchronised = call != Call.OfAStart } : s)),
        });
        var h = await PeerHoldsTheStreamAndNoRow(w);
        var y = await PutBackAndWritten(w, h);
        AssertSetup(y.Coordinates == h.X.Coordinates, "B#2 to give the sequence of x to y");
        var backup = await w.TakeBackup(h.Site);
        await w.Elapse(TimeSpan.FromHours(2));
        await w.Cut(w.A, h.Site);
        var restored = await w.Restore(new RestoreBackup(backup)
        {
            Rejoin = call != Call.OfAnEnabling,
            StopBeforeReplay = call == Call.OfACompletion,
            WallClockOffset = call == Call.OfAStart ? TimeSpan.FromMinutes(5) : null,
        });
        var b3 = restored.Instance;
        AssertSetup(
            (restored.Step, restored.Incarnation is null) == call switch
            {
                Call.OfACompletion => (RestoreStep.Adopted, false),
                Call.OfAnEnabling => (RestoreStep.OpenIsolated, false),
                _ => (RestoreStep.Replaying, true),
            },
            $"the load to reach nobody and stand where it was asked to ({restored.Step}, {restored.Refusal})");
        await w.Heal(b3, w.A);

        if (call == Call.OfAStart)
        {
            await w.Clock(b3, new ClockStep.JumpWallClock(TimeSpan.FromMinutes(-5))); // A's answer corroborates it, so that the clock refuses nothing here.
            await w.StopInstance(b3);
            await w.StartInstance(b3);
            (await w.Act(new CreateProject(b3, w.Admin, "refused", "Refused"))).AssertRefused(RefusalKind.NotAdopted); // I-9: it stopped before it adopted.
        }
        else
        {
            Assert.Equal(RestoreStep.GoneBack, (call == Call.OfACompletion ? await w.Act(new CompleteRestore(b3)) : await w.Act(new EnableReplication(b3) { StopBeforeReplay = true })).Step);
        }

        Assert.Equal(SiteMode.GoneBack, (await w.Replication(b3)).Mode);
        Assert.Equal(h.SiteA, Assert.Single((await w.Report(b3)).AssertAlertActive(AlertKind.GoneBack)).Origin);
    }

    // B#3, which lacks x of B#2's stream, writes z, and B#4 is restored from before that: A holds a change that it lacks of each of two
    // streams of its site, and knows the incarnation of neither. I-10: the alert "names the peer, the stream and the first sequence it
    // lacks, and stands for as long as that is the peer's last report". K-4: "While a site is deregistered nothing it reported is read",
    // and "registering a peer again starts it with no report ... Whatever reads that report waits for the first exchange, whichever side asks".
    // Catches: one alert for the peer, which names the one stream and hides the other; an alert that rests on the word of a peer that
    // the site has given up; one that returns with the registration, on a report from before it.
    [CaseTheory("C-197", "I-10", Phase = "1A")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C197_an_open_site_shows_one_alert_for_each_stream_that_it_lacks_changes_of_and_none_without_a_report_of_a_registered_peer(bool siteAsks)
    {
        await using var w = await SpecWorld.TwoSites();
        var (h, b3) = await OpenAndLacking(w);
        var before = await w.TakeBackup(b3);
        var z = (await w.ActAssertCommitted(new CreateProject(b3, w.Admin, "z", "Z"))).Last();
        (await w.Pull(w.A, b3)).AssertExchange(ExchangeResult.Completed);
        var restored = await w.Restore(new RestoreBackup(before) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, $"B#4 to open ({restored.Step})");
        var b4 = restored.Instance;
        await AssertLacksOfBoth();

        await w.ActAssertCommitted(new ConfigurePeer(b4, w.Admin, w.A, PeerAction.Deregister));
        (await w.Report(b4)).AssertNoActiveAlert(AlertKind.OwnChangesLacked);
        await RegistersAgain(w, b4);
        (await w.Report(b4)).AssertNoActiveAlert(AlertKind.OwnChangesLacked);

        (siteAsks ? await w.Handshake(b4, w.A) : await w.Handshake(w.A, b4)).AssertExchange(ExchangeResult.Completed);

        await AssertLacksOfBoth();

        async Task AssertLacksOfBoth()
        {
            var alerts = (await w.Report(b4)).AssertAlertActive(AlertKind.OwnChangesLacked).ToList();
            Assert.All(alerts, a => Assert.Equal(h.SiteA, a.Origin));
            Assert.Equal(2, alerts.Count);
            Assert.Equal(new HashSet<Coordinates?> { h.X.Coordinates, z.Coordinates }, alerts.Select(a => a.Position).ToHashSet());
        }
    }

    // ---- A seed ----------------------------------------------------------------------------------------

    // I-10: "Of a stream of the instance's own site whose incarnation the reporter does not know, neither a restore nor a seed takes a
    // mark from such a report". A has received x and x2 of B#2's stream. Its first change updates the row, which A lacks, so it waits there
    // and the seed's cursor of the stream is below it, though the seed holds the project of x.
    // Catches: a mark at x2, for which the seed does not ask A, so that it replays for good.
    [SubjectFact(Subjects.ReportedWithoutItsIncarnationHeld, "I-10", "I-7", "154")]
    public async Task A_seed_takes_no_mark_from_a_stream_of_its_site_whose_incarnation_its_exporter_does_not_know()
    {
        await using var w = await SpecWorld.TwoSites();

        await SeededOverAStreamWithoutItsIncarnation(w);
    }

    // I-10: "Where the peer's current incarnation so shows that it has received more of a retired stream than the instance has ... Once
    // it is open it raises an alert".
    // Catches: the alert kept for restores.
    [CaseFact("C-197", "I-10", Phase = "1A")]
    public async Task C197_a_seed_that_lacks_what_its_exporter_has_received_since_says_so_as_a_restore_does()
    {
        await using var w = await SpecWorld.TwoSites();

        var (b3, firstLacked) = await SeededOverAStreamWithoutItsIncarnation(w);

        await AssertLacks(w, b3, (await w.Replication(w.A)).Site, firstLacked);
    }

    /// <summary>B#3, seeded from A, has opened. Gives it and the first change that it lacks of B#2's stream.</summary>
    private static async Task<(SiteRef Seeded, Coordinates FirstLacked)> SeededOverAStreamWithoutItsIncarnation(SpecWorld w)
    {
        var ofB = (await w.Replication(w.B)).Site;
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, $"B#2 to open ({restored.Step})");
        var b2 = restored.Instance;
        var x = await ReceivedByAWithoutTheRow("x");
        var seed = await w.ExportSeed(w.A);
        var x2 = await ReceivedByAWithoutTheRow("x2");

        var seeded = await w.SeedFrom(seed, b2, stop: true);

        Assert.Equal((RestoreStep.Adopted, null), (seeded.Step, seeded.Refusal));
        var b3 = seeded.Instance;
        var stream = x.Coordinates.Stream;
        var adopted = await w.Replication(b3);
        var held = adopted.CursorOf(stream)!.Received;
        AssertSetup(held < x2.Coordinates.Sequence && (await w.Registers(b3)).Projects.Count != 0, "the seed to hold the project of x and less of B#2's stream than A");
        Assert.Equal(held, adopted.HighWaterMark[stream]);
        (await w.Pull(b3, w.A)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal((RestoreStep.Open, null), await Completed(w, b3));
        Assert.Equal(held, (await w.Replication(b3)).CursorOf(stream)?.Received);
        return (b3, x.Coordinates with { Sequence = new Sequence(held.Value + 1) });

        // B#2's stream alone is pulled: the row is of the one before.
        async Task<ChangeRef> ReceivedByAWithoutTheRow(string key)
        {
            var project = (await w.ActAssertCommitted(new CreateProject(b2, w.Admin, key, key))).Last();
            (await w.PullThrough(w.A, b2, project)).AssertExchange(ExchangeResult.Completed);
            AssertSetup(
                !await HoldsTheRow(w, w.A, ofB) && (await w.Replication(w.A)).CursorOf(project.Coordinates.Stream)?.Received == project.Coordinates.Sequence,
                "A to hold the stream and no row");
            return project;
        }
    }

    // ---- The alert where the instance stops (decision 162, point 3) ------------------------------------

    // The restore is open and lacks x. It writes z, which A receives, is put back to before z, and gives z's sequence to another
    // change or writes nothing. I-10: the alert of what it lacks "goes on standing where the instance had raised it: the peer still
    // holds those changes, and the instance takes in no report that could end it".
    // Catches: every alert that an exchange can end taken away at the stop, as the two of a refusal are (K-4).
    [SubjectTheory(Subjects.LackedAtAStop, "I-10", "162")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task The_alert_of_what_a_site_lacks_stands_on_where_the_site_stops_as_gone_back(bool siteAsks, bool hasWritten)
    {
        await using var w = await SpecWorld.TwoSites();
        var (h, b3) = await OpenAndLacking(w);
        var before = await w.TakeBackup(b3);
        await w.ActAssertCommitted(new CreateProject(b3, w.Admin, "z", "Z"));
        (await w.Pull(w.A, b3)).AssertExchange(ExchangeResult.Completed);
        await w.PutBack(before);
        if (hasWritten)
        {
            await w.ActAssertCommitted(new CreateProject(b3, w.Admin, "other", "Other"));
        }

        await AssertLacks(w, b3, h.SiteA, h.X.Coordinates);

        (siteAsks ? await w.Pull(b3, w.A) : await w.Pull(w.A, b3)).AssertExchange(siteAsks ? ExchangeResult.GoneBack : ExchangeResult.Unreachable);

        Assert.Equal(SiteMode.GoneBack, (await w.Replication(b3)).Mode);
        (await w.Report(b3)).AssertAlertActive(AlertKind.GoneBack);
        await AssertLacks(w, b3, h.SiteA, h.X.Coordinates);
    }

    /// <summary>Where an instance that has not opened stops as gone back.</summary>
    public enum StoppedAt
    {
        TheCallOfALoad,
        TheReplayOfARestore,
        TheReplayOfAnEnabling,
    }

    // A backup of the open site that lacks x holds another change where A receives z. Its rows hold all that the alert rested on.
    // I-10: an instance "that stops before it has opened, in the replay of an enabling included, shows none".
    // Catches: the alert shown by what the rows hold, whether or not the instance has opened.
    [SubjectTheory(Subjects.LackedAtAStop, "I-10", "162")]
    [InlineData(StoppedAt.TheCallOfALoad)]
    [InlineData(StoppedAt.TheReplayOfARestore)]
    [InlineData(StoppedAt.TheReplayOfAnEnabling)]
    public async Task An_instance_that_stops_as_gone_back_before_it_has_opened_shows_no_alert_of_what_it_lacks(StoppedAt at)
    {
        await using var w = await SpecWorld.TwoSites();
        var (h, b3) = await OpenAndLacking(w);
        var before = await w.TakeBackup(b3);
        var other = (await w.ActAssertCommitted(new CreateProject(b3, w.Admin, "other", "Other"))).Last();
        var contradicted = await w.TakeBackup(b3);
        await w.PutBack(before);
        var z = (await w.ActAssertCommitted(new CreateProject(b3, w.Admin, "z", "Z"))).Last();
        AssertSetup(z.Coordinates == other.Coordinates, "B#3 to give one sequence to two changes");
        if (at == StoppedAt.TheCallOfALoad)
        {
            (await w.Pull(w.A, b3)).AssertExchange(ExchangeResult.Completed);
        }

        var restored = await w.Restore(new RestoreBackup(contradicted)
        {
            Rejoin = at != StoppedAt.TheReplayOfAnEnabling,
            StopBeforeReplay = at == StoppedAt.TheReplayOfARestore,
            ReplaceInstance = false,
        });
        var b4 = restored.Instance;
        if (at != StoppedAt.TheCallOfALoad)
        {
            if (at == StoppedAt.TheReplayOfAnEnabling)
            {
                AssertSetup(restored.Step == RestoreStep.OpenIsolated, $"B#4 to open isolated ({restored.Step})");
                Assert.Null((await w.Act(new EnableReplication(b4) { StopBeforeReplay = true })).Refusal);
            }

            AssertSetup((await w.Replication(b4)).Mode == SiteMode.Maintenance, "B#4 to be in its replay");
            (await w.Report(b4)).AssertNoActiveAlert(AlertKind.OwnChangesLacked);
            (await w.Pull(w.A, b3)).AssertExchange(ExchangeResult.Completed);
            (await w.Pull(b4, w.A)).AssertExchange(ExchangeResult.GoneBack);
        }

        var after = await w.Replication(b4);
        Assert.Equal(SiteMode.GoneBack, after.Mode);
        AssertSetup(after.CursorOf(h.X.Coordinates.Stream)?.Received < h.X.Coordinates.Sequence, "B#4 to lack x");
        (await w.Report(b4)).AssertAlertActive(AlertKind.GoneBack);
        (await w.Report(b4)).AssertNoActiveAlert(AlertKind.OwnChangesLacked);
    }

    /// <summary>B#3 is restored from the sound backup of B#2, is open, and lacks x, which A holds without the row of B's site.</summary>
    private static async Task<(StreamWithoutRow History, SiteRef Site)> OpenAndLacking(SpecWorld w)
    {
        var h = await PeerHoldsTheStreamAndNoRow(w);
        var restored = await w.Restore(new RestoreBackup(h.Sound) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, $"B#3 to open ({restored.Step})");
        await AssertLacks(w, restored.Instance, h.SiteA, h.X.Coordinates);
        return (h, restored.Instance);
    }

    internal sealed record StreamWithoutRow(SiteRef Site, SiteId SiteA, BackupRef Sound, ChangeRef X);

    /// <summary>
    /// B deregisters A before A has received anything, prunes its stream by age, the creation of its row with it, is restored, and
    /// registers A again. A pulls the new stream from B#2, which holds nothing that would give A the row, and shows the alert of pruned
    /// history. B#2 is backed up, writes x, and A receives x.
    /// </summary>
    internal static async Task<StreamWithoutRow> PeerHoldsTheStreamAndNoRow(SpecWorld w)
    {
        var (ofA, ofB) = ((await w.Replication(w.A)).Site, (await w.Replication(w.B)).Site);
        var first = await w.CurrentStream(w.B);
        var deregistered = (await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister))).Last().Coordinates;
        await w.Elapse(PastTheAge);
        await w.RunJob(w.B, SiteJob.ChangeLogPruning);
        AssertSetup((await LogStartTests.LogStartOf(w, w.B, first))?.Sequence == deregistered.Sequence, "B to prune its stream to its head");
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, $"B#2 to open ({restored.Step})");
        var b2 = restored.Instance;
        var last = (await w.ActAssertCommitted(new ConfigurePeer(b2, w.Admin, w.A, PeerAction.Register) { AcknowledgedPrunedChanges = deregistered.Sequence.Value })).Last();
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Replication(w.A)).CursorOf(last.Coordinates.Stream)?.Received == last.Coordinates.Sequence, "A to hold B#2's stream");
        AssertSetup(!await HoldsTheRow(w, w.A, ofB) && await HoldsTheRow(w, b2, ofA), "A to hold no row of B's site, and B#2 that of A's");
        (await w.Report(w.A)).AssertAlertActive(AlertKind.PrunedHistory);
        var sound = await w.TakeBackup(b2);
        var x = (await w.ActAssertCommitted(new CreateProject(b2, w.Admin, "x", "X"))).Last();
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Replication(w.A)).CursorOf(x.Coordinates.Stream)?.Received == x.Coordinates.Sequence, "A to receive x");
        return new StreamWithoutRow(b2, ofA, sound, x);
    }

    /// <summary>B#2 is put back to before x and writes y.</summary>
    private static async Task<ChangeRef> PutBackAndWritten(SpecWorld w, StreamWithoutRow h)
    {
        await w.PutBack(h.Sound);
        return (await w.ActAssertCommitted(new CreateProject(h.Site, w.Admin, "y", "Y"))).Last();
    }

    // ---- C-198 -----------------------------------------------------------------------------------------

    /// <summary>When the sound backup of B#2 is taken.</summary>
    public enum Backup
    {
        /// <summary>Before A#2, A's current instance, has reported to B#2, so that it holds A#1 as the current one.</summary>
        BeforeTheCurrentInstanceReported,

        /// <summary>After that.</summary>
        AfterTheCurrentInstanceReported,
    }

    // A#2, A's current instance, has x of B#2's stream and can never have the row of B's site; A#1, the older one, has that row and
    // holds y at x's sequence. B#3 is restored from a backup that ends below both.
    // Catches: the current instance's report taken for one of nothing received, since it does not know the incarnation, so that the
    // restore asks the older one and takes y, and the current one stops it for good at the next exchange; the alert resting on what
    // the peer last said of incarnations, which the answer to a call does not leave in the store.
    [CaseTheory("C-198", "I-10", "I-7", Phase = "1A")]
    [InlineData(Backup.BeforeTheCurrentInstanceReported, true)]
    [InlineData(Backup.BeforeTheCurrentInstanceReported, false)]
    [InlineData(Backup.AfterTheCurrentInstanceReported, true)]
    [InlineData(Backup.AfterTheCurrentInstanceReported, false)]
    public async Task C198_a_restore_from_a_sound_backup_takes_nothing_from_the_older_instance_that_the_current_one_contradicts(Backup taken, bool siteAsks)
    {
        await using var w = await SpecWorld.TwoSites();
        var siteA = (await w.Replication(w.A)).Site;
        var siteB = (await w.Replication(w.B)).Site;
        var beforeA1Received = await w.TakeBackup(w.A);
        for (var i = 0; i < 2; i++)
        {
            (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed); // K-1: the second says what A#1 has applied.
        }

        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        var first = await w.CurrentStream(w.B);
        await w.Elapse(PastTheAge);
        await w.RunJob(w.B, SiteJob.ChangeLogPruning);
        AssertSetup((await w.Log(w.B)).Changes.All(c => c.Ref.Coordinates.Stream != first), "B to prune its stream, the creation of its row with it");
        var restoredB = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true });
        AssertSetup(restoredB.Step == RestoreStep.Open, $"B#2 to open ({restoredB.Step})");
        var b2 = restoredB.Instance;
        var stream = await w.CurrentStream(b2);
        await w.Cut(w.A, b2);
        var restoredA = await w.Restore(new RestoreBackup(beforeA1Received) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(restoredA.Step == RestoreStep.OpenDegraded, $"A#2 to open degraded ({restoredA.Step})");
        var a2 = restoredA.Instance;
        var sound = await w.TakeBackup(b2);
        await w.Heal(a2, b2);
        (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(b2, a2)).AssertExchange(ExchangeResult.Completed);
        AssertSetup(!await HoldsTheRow(w, a2, siteB), "A#2 to hold no row of B's site");
        if (taken == Backup.AfterTheCurrentInstanceReported)
        {
            sound = await w.TakeBackup(b2);
        }

        var x = (await w.ActAssertCommitted(new CreateProject(b2, w.Admin, "x", "X"))).Last();
        (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Replication(a2)).CursorOf(stream)?.Received == x.Coordinates.Sequence, "A#2 to receive x");
        await w.Cut(a2, b2);
        await w.PutBack(sound);
        var written = await w.ActAssertCommitted(new CreateProject(b2, w.Admin, "y", "Y"));
        AssertSetup(written.Last().Coordinates == x.Coordinates, "B#2 to give the sequence of x to y");
        await w.Heal(w.A, b2);
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Replication(w.A)).CursorOf(stream)?.Received == x.Coordinates.Sequence, "A#1 to receive y");
        await w.Cut(w.A, b2);
        await w.Heal(a2, b2);

        var restored = await w.Restore(new RestoreBackup(sound) { Rejoin = true });

        Assert.Equal((RestoreStep.Open, null), (restored.Step, restored.Refusal));
        var b3 = restored.Instance;
        AssertSetup((await w.Replication(b3)).IncarnationOf((await w.Replication(a2)).CurrentIncarnation)?.IsCurrent == true, "B#3 to know A#2 as A's current instance");
        await AssertGoesOnWithoutIt();
        await w.Heal(w.A, b3);
        foreach (var peer in new[] { w.A, a2, w.A, a2 })
        {
            (siteAsks ? await w.Pull(b3, peer) : await w.Pull(peer, b3)).AssertExchange(ExchangeResult.Completed);
            await AssertGoesOnWithoutIt();
        }

        var on = (await w.ActAssertCommitted(new CreateProject(b3, w.Admin, "on", "Goes on"))).Last();
        (await w.Pull(a2, b3)).AssertExchange(ExchangeResult.Completed);
        Assert.NotNull(await w.StoredChange(a2, on));

        async Task AssertGoesOnWithoutIt()
        {
            Assert.Equal(SiteMode.Open, (await w.Replication(b3)).Mode);
            Assert.False((await w.Registers(b3)).Projects.ContainsKey(written.Value.Id), "I-10: nothing of that stream is taken from the older instance.");
            await AssertLacks(w, b3, siteA, x.Coordinates);
        }
    }

    // ---- C-199 -----------------------------------------------------------------------------------------

    /// <summary>What A, put back, holds of B's stream that the mark asks for. It holds no row of B's site in either.</summary>
    public enum PutBackTo
    {
        /// <summary>Nothing: it reports no such stream.</summary>
        NothingOfTheStream,

        /// <summary>All of it, received before the row was: it reports the stream without knowing its incarnation.</summary>
        TheStreamWithoutTheRow,
    }

    // A had received x of the stream that B#2 wrote under when B#3, restored from a backup from before x, took its mark. A is put
    // back then to a state in which it has B registered and holds no row of B's site.
    // Catches: a mark that falls for the streams of the peer's own site alone, so that the restore replays without end and without a
    // word; one that stands because the peer still names the stream, which it cannot offer.
    [CaseTheory("C-199", "I-7", "I-10", Phase = "1A")]
    [InlineData(PutBackTo.NothingOfTheStream, true)]
    [InlineData(PutBackTo.NothingOfTheStream, false)]
    [InlineData(PutBackTo.TheStreamWithoutTheRow, true)]
    [InlineData(PutBackTo.TheStreamWithoutTheRow, false)]
    public async Task C199_the_mark_of_the_sites_own_retired_stream_falls_with_the_report_of_a_peer_put_back_to_before_it_held_the_row(PutBackTo state, bool handshakeAlone)
    {
        await using var w = await SpecWorld.TwoSites();
        var (ofA, ofB) = ((await w.Replication(w.A)).Site, (await w.Replication(w.B)).Site);
        var before = await w.TakeBackup(w.A);
        var restoredB = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)) { Rejoin = true });
        AssertSetup(restoredB.Step == RestoreStep.Open, $"B#2 to open ({restoredB.Step})");
        var b2 = restoredB.Instance;
        var backup = await w.TakeBackup(b2);
        var x = (await w.ActAssertCommitted(new CreateProject(b2, w.Admin, "x", "X"))).Last();
        if (state == PutBackTo.TheStreamWithoutTheRow)
        {
            (await w.PullThrough(w.A, b2, x)).AssertExchange(ExchangeResult.Completed); // B#2's stream alone: the row is of the one before.
            AssertSetup(
                !await HoldsTheRow(w, w.A, ofB) && (await w.Replication(w.A)).CursorOf(x.Coordinates.Stream)?.Received == x.Coordinates.Sequence,
                "A to hold the stream and no row");
            before = await w.TakeBackup(w.A);
        }

        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        AssertSetup(await HoldsTheRow(w, w.A, ofB), "A to hold the row of B's site");
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup(restored.Step == RestoreStep.Adopted, $"B#3 to stop before its replay ({restored.Step})");
        var b3 = restored.Instance;
        Assert.Equal(x.Coordinates.Sequence, (await w.Replication(b3)).HighWaterMark[x.Coordinates.Stream]);
        var held = (await w.Replication(b3)).CursorOf(x.Coordinates.Stream)!.Received;
        AssertSetup(held < x.Coordinates.Sequence, "B#3 to lack x");
        await w.PutBack(before);
        AssertSetup(!await HoldsTheRow(w, w.A, ofB) && (await w.Replication(w.A)).PeerOf(ofB)?.Status == PeerStatus.Enabled, "A to have B registered and hold no row of its site");

        (handshakeAlone ? await w.Handshake(b3, w.A) : await w.Pull(b3, w.A)).AssertExchange(ExchangeResult.Completed);

        Assert.Equal(held, (await w.Replication(b3)).HighWaterMark[x.Coordinates.Stream]);
        Assert.Equal((RestoreStep.Open, null), await Completed(w, b3));
        (await w.Report(b3)).AssertNoActiveAlert(AlertKind.GoneBack);
        if (state == PutBackTo.NothingOfTheStream)
        {
            (await w.Report(b3)).AssertNoActiveAlert(AlertKind.OwnChangesLacked);
        }
        else
        {
            await AssertLacks(w, b3, ofA, x.Coordinates);
        }

        // I-10: "If the peer has yet to receive the row of the instance's site, it will know the incarnation then and report its
        // fence; the alert ends, and the changes are pulled."
        await w.Settle();
        (await w.Report(b3)).AssertNoActiveAlert(AlertKind.OwnChangesLacked);
        Assert.Equal(state == PutBackTo.TheStreamWithoutTheRow, await w.StoredChange(b3, x) is not null);
        await w.AssertFreshOk(w.A, b3);
    }

    // ---- What the tests share --------------------------------------------------------------------------

    /// <summary>The site shows one alert of changes that it lacks, which names the peer, the stream and the sequence given, and holds nothing there.</summary>
    private static async Task AssertLacks(SpecWorld w, SiteRef instance, SiteId peer, Coordinates first)
    {
        var alert = Assert.Single((await w.Report(instance)).AssertAlertActive(AlertKind.OwnChangesLacked));
        Assert.Equal((peer, first.Stream, first.Sequence), (alert.Origin, alert.Position?.Stream, alert.Position?.Sequence));
        Assert.Equal(first.Sequence.Value - 1, (await w.Replication(instance)).CursorOf(first.Stream)?.Received.Value);
    }

    private static async Task<(RestoreStep Step, Refusal? Refusal)> Completed(SpecWorld w, SiteRef instance)
    {
        var report = await w.Act(new CompleteRestore(instance));
        return (report.Step, report.Refusal);
    }
}
