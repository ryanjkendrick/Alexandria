using System.Text;
using System.Text.RegularExpressions;
using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// K-1, I-10 (decision 122): "The log start of a stream is the sequence and the identifier of the last change below the site's rows of it: the last one pruned, or the one a seed's starting
// cursor names", and in every comparison of I-10 "an instance holds a change at a sequence where it holds the row there, and at the stream's log start (K-1), whose identifier it keeps though
// the row was pruned". These tests run on the model alone, whichever implementation the run selects.
public sealed partial class LogStartModelTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // ---- What is kept (K-1) --------------------------------------------------------------------------------------------------------------------

    // "A stream that the site has written or received from its first change, and of which it has pruned nothing, has none." The load of a seed "writes it for each starting cursor above zero".
    // The transaction that prunes writes it "for each stream it holds, its own and its copies of its peer's alike", at the last change that it removes, wherever the head is.
    [RuleFact("K-1")]
    public async Task K1_a_pruning_and_the_load_of_a_seed_write_the_log_start_of_every_stream()
    {
        await using var w = await World();
        var ofA = await w.CurrentStream(w.A);
        var seededAt = (await w.Replication(w.B)).LogStarts;
        Assert.Empty((await w.Replication(w.A)).LogStarts);
        Assert.Equal([ofA], seededAt.Keys);
        Assert.Equal(await At(w, w.A, ofA, seededAt[ofA].Sequence), seededAt[ofA]);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "old", "Old"));
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "alike", "Old as well"));
        await w.Settle();
        var ofB = await w.CurrentStream(w.B);
        var expected = new Dictionary<OriginStream, LogStart> { [ofA] = await Last(w, w.A, ofA), [ofB] = await Last(w, w.B, ofB) };
        await w.Elapse(PastTheAge);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "young", "Kept for its age"));
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "youngtoo", "Kept for its age"));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            await w.RunJob(site, SiteJob.ChangeLogPruning);
            Assert.Equal(new ValueMap<OriginStream, LogStart>(expected), (await w.Replication(site)).LogStarts);
        }
    }

    // "It never falls while the database runs on, and neither deregistering a peer nor registering one changes it"; "a backup therefore holds it, and a restore keeps it, for the stream of the
    // incarnation it retires as for any other"; "and a seed carries none of its exporter's, only the starting cursors", each of which names its change.
    [RuleFact("K-1", "I-10")]
    public async Task K1_a_registration_and_a_restore_leave_the_log_starts_and_a_seed_brings_its_starting_cursors_alone()
    {
        await using var w = await World();
        await PrunedAlike(w);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "young", "Kept"));
        await w.Settle();
        var ofA = await w.CurrentStream(w.A);
        var before = (await w.Replication(w.A)).LogStarts;
        AssertSetup(before.Count == 2 && before[ofA].Sequence < (await Last(w, w.A, ofA)).Sequence, "A to have pruned both streams, its own to below its head");

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        Assert.Equal(before, (await w.Replication(w.A)).LogStarts);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        Assert.Equal(before, (await w.Replication(w.A)).LogStarts);

        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, $"A#2 to open ({restored.Step})");
        Assert.Equal(before, (await w.Replication(restored.Instance)).LogStarts);

        var heads = new Dictionary<OriginStream, LogStart>();
        foreach (var stream in before.Keys.Append(await w.CurrentStream(restored.Instance)))
        {
            heads[stream] = stream.Site == ofA.Site ? await Last(w, restored.Instance, stream) : before[stream];
        }

        var seeded = await w.SeedFrom(restored.Instance, w.B, stop: true);
        Assert.Equal(new ValueMap<OriginStream, LogStart>(heads), (await w.Replication(seeded.Instance)).LogStarts);
    }

    // I-10: a seed gives the identifier with each starting cursor "where the exporter holds it: in its row of that change, with its own cursor, or at the stream's log start (K-1) where that row
    // was pruned". B has applied A's stream to a change that it has pruned, and holds the next one in its buffer for skew, so that its cursor names that one: only the log start names the first.
    [RuleFact("I-10", "K-1")]
    public async Task I10_a_seed_names_the_change_of_a_starting_cursor_from_the_exporters_log_start()
    {
        await using var w = await World();
        await w.Settle();
        var ofA = await w.CurrentStream(w.A);
        var applied = await Last(w, w.A, ofA);
        await w.Elapse(PastTheAge);
        await w.Settle();
        await w.Skew(w.A, TimeSpan.FromHours(1));
        var ahead = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ahead", "An hour ahead"))).Last();
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        (await w.Replication(w.B)).AssertBufferHolds(ahead, BufferReason.ClockSkew);
        await w.RunJob(w.B, SiteJob.ChangeLogPruning);
        AssertSetup((await w.Replication(w.B)).LogStarts[ofA] == applied, "B to have pruned A's stream to what it has applied");

        var seeded = await w.SeedFrom(w.B, w.A, stop: true);

        Assert.Equal(applied, (await w.Replication(seeded.Instance)).LogStarts[ofA]);
    }

    // "A forged change is no part of its stream", so that its pruning starts no log: it is the last row of the stream that B prunes, far above what B has received.
    [RuleFact("K-1", "I-7")]
    public async Task K1_a_row_that_is_no_part_of_its_stream_starts_no_log()
    {
        await using var w = await World();
        var written = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "written", "Written"))).Last();
        await w.Settle();
        var forged = await w.DeliverForged(w.B, written, new Forgery.OtherCoordinates());
        AssertSetup(forged.Delivered.Single().Change.Coordinates is var at && at.Stream == written.Coordinates.Stream && at.Sequence > written.Coordinates.Sequence, "the forgery to come above");
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        await w.Elapse(PastTheAge);

        var pruned = (await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned;

        AssertSetup(pruned.Contains(forged.Delivered.Single().Change), "B to prune the forgery");
        Assert.Equal(new LogStart(written.Coordinates.Sequence, written.Id), (await w.Replication(w.B)).LogStarts[written.Coordinates.Stream]);
    }

    // ---- The comparison (I-10) ------------------------------------------------------------------------------------------------------------------

    // A is put back, gives the last sequence that B received to another change, and prunes its log by age. Pruned exactly to that sequence, no row is left to compare, and B needs nothing that was
    // pruned: the identifier at the log start shows it, whichever side asks. Pruned one further, "nothing is concluded where ... the instance holds no change there, below its log start", and B raises
    // the alert of pruned history, "which does not say that the site has gone back".
    [RuleTheory("I-10", "K-1", "K-4", "I-7")]
    [InlineData(0, true)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(1, false)]
    public async Task I10_a_site_put_back_that_has_pruned_to_what_its_peer_received_has_gone_back_and_one_that_has_pruned_past_it_shows_nothing(int past, bool aAsks)
    {
        await using var w = await World();
        var h = await PutBackAndPruned(w, past);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register) { AcknowledgedPrunedChanges = 3 + past });
        var held = (await w.Registers(w.B)).Projects;

        var pulled = aAsks ? await w.Pull(w.A, w.B) : await w.Pull(w.B, w.A);

        if (past == 0)
        {
            pulled.AssertExchange(aAsks ? ExchangeResult.GoneBack : ExchangeResult.Unreachable);
            await AssertGoneBack(w, w.A, h.SiteB);
            (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        }
        else
        {
            pulled.AssertExchange(ExchangeResult.Completed);
            AssertNoneGoneBack(await w.Replication(w.A), await w.Replication(w.B));
            Assert.Contains((await w.Report(w.B)).AssertAlertActive(AlertKind.PrunedHistory), a => a.Origin == h.Seen.Coordinates.Origin);
        }

        Assert.Equal(held, (await w.Registers(w.B)).Projects);
        Assert.Equal(h.Seen.Coordinates.Sequence, (await w.Replication(w.B)).CursorOf(h.Seen.Coordinates.Stream)?.Received);
    }

    // "Or where a responder ... finds so of a stream of its own site": the request for changes is compared by itself. B's handshake came before A was put back and pruned, and B then asks for more of the
    // stream from the last change that it received.
    [RuleFact("I-10", "K-1")]
    public async Task I10_a_request_for_changes_is_compared_with_the_log_start_as_well()
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts: hosts);
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var opened = await hosts.HostOf(w.B).OpenPull(new JudgingInPartsModelTests.Channel(hosts.HostOf(w.A), siteB, w.A));
        AssertSetup(opened.Result == ExchangeResult.Completed, "A to answer the handshake");
        var h = await PutBackAndPruned(w);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register) { AcknowledgedPrunedChanges = 3 });

        await hosts.HostOf(w.B).PullChanges(
            new JudgingInPartsModelTests.Channel(hosts.HostOf(w.A), siteB, w.A), new StreamFetch(h.Seen.Coordinates.Stream, new Sequence(h.Seen.Coordinates.Sequence.Value + 1)));

        await AssertGoneBack(w, w.A, h.SiteB);
    }

    // The same of a peer that A seeded and then registers for the first time, which asks nothing: A had exported the seed before it was put back.
    [RuleTheory("I-10", "K-1", "K-4")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task I10_a_site_put_back_to_before_it_seeded_its_peer_has_gone_back_at_the_log_start(bool aAsks)
    {
        await using var w = await World(registered: false);
        var backup = await w.TakeBackup(w.A);
        var seen = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "seen", "In the seed"))).Last();
        var b2 = (await w.SeedFrom(w.A, w.B)).Instance;
        await w.PutBack(backup);
        var other = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "other", "In its place"))).Last();
        await w.Elapse(PastTheAge);
        await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        AssertSetup(other.Coordinates == seen.Coordinates && (await w.Replication(w.A)).LogStarts[seen.Coordinates.Stream] == new LogStart(seen.Coordinates.Sequence, other.Id), "A to prune to the seed's cursor");
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, b2, PeerAction.Register));

        var pulled = aAsks ? await w.Pull(w.A, b2) : await w.Pull(b2, w.A);
        if (aAsks)
        {
            // A holds no row of B's site yet: of the stream that it writes under any instance shows it.
            pulled.AssertExchange(ExchangeResult.GoneBack);
        }

        await AssertGoneBack(w, w.A, (await w.Replication(b2)).Site);
    }

    // The case against a false stop. Both sites have pruned every row of every stream: exchanges both ways conclude nothing and raise no alert, also after a registration again and with a site
    // that was seeded from the other then; and later changes are taken.
    [RuleTheory("K-1", "I-10", "I-7", "K-4")]
    [InlineData("as they are")]
    [InlineData("registered again")]
    [InlineData("seeded")]
    public async Task I10_two_sites_that_have_pruned_all_they_held_conclude_nothing(string then)
    {
        await using var w = await World();
        await PrunedAlike(w);
        AssertSetup((await w.Log(w.A)).Changes.Count == 0 && (await w.Log(w.B)).Changes.Count == 0, "both logs to be empty");
        Assert.Equal((await w.Replication(w.A)).LogStarts, (await w.Replication(w.B)).LogStarts);
        var b = w.B;
        if (then == "registered again")
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
            await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        }
        else if (then == "seeded")
        {
            var seeded = await w.SeedFrom(w.A, w.B);
            AssertSetup(seeded.Step == RestoreStep.Open, $"B#2 to open ({seeded.Step})");
            b = seeded.Instance;
        }

        for (var round = 0; round < 2; round++)
        {
            (await w.Pull(w.A, b)).AssertExchange(ExchangeResult.Completed);
            (await w.Pull(b, w.A)).AssertExchange(ExchangeResult.Completed);
            Assert.DoesNotContain((await w.Report(w.A)).Alerts, a => a.IsActive);
            Assert.DoesNotContain((await w.Report(b)).Alerts, a => a.IsActive);
            await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, $"a{round}", "Later, at A"));
            await w.ActAssertCommitted(new CreateProject(b, w.Admin, $"b{round}", "Later, at B"));
        }

        await w.Settle();
        await w.AssertRegistersEqual(w.A, b);
        Assert.Equal(6, (await w.Registers(w.A)).Projects.Count);
    }

    // "By whichever side and of whichever site's stream": A went back and wrote, and is restored from a backup of that. B holds the stream further, and its log start of it, a copy that it pruned or
    // the starting cursor of its seed, is exactly at the backup's last sequence. The answer to the call shows more than the backup holds, which is no evidence; asked for the stream from there, B says
    // that it holds another change there, and the restore stops in its replay.
    [RuleTheory("I-10", "K-1")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task I10_a_peer_holds_the_change_at_its_log_start_of_the_other_sites_stream(bool seeded)
    {
        await using var w = await World();
        var (b, backup) = await PeerWithItsLogStartWhereABackupEnds(w, seeded);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });

        Assert.Equal(RestoreStep.GoneBack, restored.Step);
        await AssertGoneBack(w, restored.Instance, (await w.Replication(b)).Site, adopted: true);
    }

    // A request that names no change is no evidence at the responder's log start either: B serves what it holds above it, and does not say that it holds another change there.
    [RuleTheory("I-10", "K-1")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task I10_a_request_that_names_no_change_is_served_from_a_log_start(bool named)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts: hosts);
        var (b, backup) = await PeerWithItsLogStartWhereABackupEnds(w, seeded: false);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        var host = hosts.HostOf(restored.Instance);
        var link = new Nameless(new JudgingInPartsModelTests.Channel(hosts.HostOf(b), (await w.Replication(restored.Instance)).Site, b), named);
        var opened = await host.OpenPull(link);
        var start = (await w.Replication(b)).LogStarts.Single(s => s.Key.Site == opened.Streams[0].Stream.Site);
        AssertSetup(opened.Streams.Any(s => s.Stream == start.Key && s.After == start.Value.Sequence), "the restore to ask for its retired stream from B's log start");

        var batch = await host.PullChanges(link, new StreamFetch(start.Key, new Sequence(start.Value.Sequence.Value + 1)));

        Assert.Equal(named ? ExchangeResult.GoneBack : ExchangeResult.Completed, batch.Result);
        Assert.Equal(named, (await w.Replication(restored.Instance)).Mode == SiteMode.GoneBack);
    }

    /// <summary>
    /// A writes two projects, 91 days apart, and is put back to before them; it gives the first one's sequence to another and is backed up. B has received both, and its log start of A's stream is the
    /// first: it has pruned its copy to there, or was <paramref name="seeded"/> between the two.
    /// </summary>
    private static async Task<(SiteRef Peer, BackupRef Backup)> PeerWithItsLogStartWhereABackupEnds(SpecWorld w, bool seeded)
    {
        await w.Settle();
        var before = await w.TakeBackup(w.A);
        var first = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "first", "First"))).Last();
        var b = w.B;
        if (seeded)
        {
            b = (await w.SeedFrom(w.A, w.B)).Instance;
        }

        (await w.Pull(b, w.A)).AssertExchange(ExchangeResult.Completed);
        await w.Elapse(PastTheAge);
        var second = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "second", "Second"))).Last();
        (await w.Pull(b, w.A)).AssertExchange(ExchangeResult.Completed);
        if (!seeded)
        {
            await w.RunJob(b, SiteJob.ChangeLogPruning);
        }

        AssertSetup((await w.Replication(b)).LogStarts[first.Coordinates.Stream] == new LogStart(first.Coordinates.Sequence, first.Id), "B's log start to be the first project");
        await w.PutBack(before);
        var other = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "other", "In its place"))).Last();
        AssertSetup(other.Coordinates == first.Coordinates && second.Coordinates.Sequence > first.Coordinates.Sequence, "A to write another change at B's log start");
        return (b, await w.TakeBackup(w.A));
    }

    // The answer to the incarnation call, wherever it is heard: "at a load, an enabling, a completion and a start". The backup of a site put back holds its log start, and the row of the peer's site.
    // Before its adoption the restore adopts nothing; an enabling and a completion of a restore that has adopted find it afterwards.
    [RuleTheory("I-10", "K-1", "I-6")]
    [InlineData("a load")]
    [InlineData("a completion that adopts")]
    [InlineData("a start")]
    [InlineData("a completion")]
    [InlineData("an enabling")]
    public async Task I10_a_restored_site_compares_the_answer_to_every_call_at_the_log_start_that_its_backup_holds(string call)
    {
        var later = call is "a start" or "a completion that adopts";
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(unsynchronisedA: later, hosts: hosts);
        var h = await PutBackAndPruned(w);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register) { AcknowledgedPrunedChanges = 3 });
        var backup = await w.TakeBackup(w.A);
        var adopts = call is "a completion" or "an enabling";
        if (call != "a load")
        {
            await w.Cut(w.A, w.B);
        }

        var restored = await w.Restore(new RestoreBackup(backup)
        {
            Rejoin = call != "an enabling",
            WallClockOffset = later ? TimeSpan.FromHours(1) : TimeSpan.Zero,
        });
        var a2 = restored.Instance;
        if (call != "a load")
        {
            AssertSetup(restored.Incarnation is not null == adopts, $"the load to adopt, or its adoption to be refused ({restored})");
            await w.Heal(a2, w.B);
        }

        if (later)
        {
            await w.Clock(a2, new ClockStep.JumpWallClock(-TimeSpan.FromHours(1)));
        }

        switch (call)
        {
            case "a completion that adopts" or "a completion":
                restored = await w.Act(new CompleteRestore(a2));
                break;
            case "an enabling":
                restored = await w.Act(new EnableReplication(a2));
                break;
            case "a start":
                await hosts.HostOf(a2).Stop();
                await hosts.HostOf(a2).Start();
                break;
        }

        if (call != "a start")
        {
            Assert.Equal(RestoreStep.GoneBack, restored.Step);
        }

        await AssertGoneBack(w, a2, h.SiteB, adopts);
    }

    // The site of the first history, backed up while its peer is deregistered. The restore asks nothing of the peer, and opens. The new instance registers it, acknowledging the three changes, and
    // stops at the next exchange, by the log start of the stream that it no longer writes under.
    [RuleTheory("I-10", "K-1", "K-4")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task I10_the_log_start_of_a_retired_stream_of_the_site_shows_it(bool restoredAsks)
    {
        await using var w = await World();
        var h = await PutBackAndPruned(w);
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, $"A#2 to open without a peer ({restored.Step})");
        await w.ActAssertCommitted(new ConfigurePeer(restored.Instance, w.Admin, w.B, PeerAction.Register) { AcknowledgedPrunedChanges = 3 });

        var pulled = restoredAsks ? await w.Pull(restored.Instance, w.B) : await w.Pull(w.B, restored.Instance);

        pulled.AssertExchange(restoredAsks ? ExchangeResult.GoneBack : ExchangeResult.Unreachable);
        await AssertGoneBack(w, restored.Instance, h.SiteB);
    }

    // ---- No identifier (I-10) ---------------------------------------------------------------------------------------------------------------------

    // "Of two changes at one sequence nothing is concluded where either side has no identifier to give". The reporter has none: the history in which A would stop, but for B's request, which names no
    // change. A compares at its log start, as a responder to the handshake and to the request for changes.
    [RuleTheory("I-10", "K-1")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task I10_a_report_that_names_no_change_shows_nothing_at_a_log_start(bool named)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts: hosts);
        var h = await PutBackAndPruned(w);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register) { AcknowledgedPrunedChanges = 3 });
        var link = new Nameless(new JudgingInPartsModelTests.Channel(hosts.HostOf(w.A), h.SiteB, w.A), named);

        var handshake = await hosts.HostOf(w.B).OpenPull(link);
        var batch = named ? null : await hosts.HostOf(w.B).PullChanges(link, new StreamFetch(h.Seen.Coordinates.Stream, new Sequence(h.Seen.Coordinates.Sequence.Value + 1)));

        AssertSetup(link.Sent != 0, "B to have asked");
        Assert.Equal(named ? ExchangeResult.Unreachable : ExchangeResult.Completed, handshake.Result);
        Assert.Equal(named ? null : ExchangeResult.Completed, batch?.Result);
        Assert.Equal(named ? SiteMode.GoneBack : SiteMode.Open, (await w.Replication(w.A)).Mode);
    }

    // The log start has none: "Null of an identifier is a seed that named no change there". B holds a forged change at the coordinates of A's last one, which it therefore turned away, and
    // holds the next one in its buffer for skew. The seed that it exports starts A's stream at the first and can name nothing. A is seeded from it, and B, put back to before the second came, reports the
    // first by name.
    [RuleTheory("I-10", "K-1")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task I10_a_log_start_that_names_no_change_shows_nothing(bool seededAsks)
    {
        await using var w = await World();
        await w.Settle();
        var seen = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "seen", "Seen"))).Last();
        AssertSetup((await w.DeliverForged(w.B, seen, new Forgery.ReusedCoordinates())).Result == ExchangeResult.Completed, "the forgery to reach B first");
        (await w.Pull(w.B, w.A)).Got(seen).AssertDisposition(ChangeDisposition.Rejected(RejectionReason.CoordinatesReused), "A's own change at B");
        var before = await w.TakeBackup(w.B);
        await w.Skew(w.A, TimeSpan.FromHours(1));
        var ahead = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ahead", "An hour ahead"))).Last();
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        (await w.Replication(w.B)).AssertBufferHolds(ahead, BufferReason.ClockSkew);
        var a2 = (await w.SeedFrom(w.B, w.A, stop: true)).Instance;
        Assert.Equal(new LogStart(seen.Coordinates.Sequence, null), (await w.Replication(a2)).LogStarts[seen.Coordinates.Stream]);
        await w.PutBack(before);

        var pulled = seededAsks ? await w.Handshake(a2, w.B) : await w.Handshake(w.B, a2);

        AssertSetup(!seededAsks || pulled.Result == ExchangeResult.Completed, $"B to answer ({pulled.Result})");
        AssertNoneGoneBack(await w.Replication(a2), await w.Replication(w.B));
    }

    // ---- Helpers ------------------------------------------------------------------------------------------------------------------------------------

    /// <param name="Seen">The last change of A's stream that B received, in whose place A has written another.</param>
    private sealed record Parted(ChangeRef Seen, SiteId SiteB);

    /// <summary>
    /// The sites are settled, and A is backed up. It writes three projects that B receives, and is put back. It deregisters B, whose event and two projects take the three sequences, writes
    /// <paramref name="past"/> more, and prunes everything by age, 91 days on. B has acknowledged what the backup holds.
    /// </summary>
    private static async Task<Parted> PutBackAndPruned(SpecWorld w, int past = 0)
    {
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var seen = default(ChangeRef);
        foreach (var key in new[] { "one", "two", "three" })
        {
            seen = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, key, "Lost at A"))).Last();
        }

        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await w.PutBack(backup);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        var last = default(ChangeRef);
        for (var i = 0; i < 2 + past; i++)
        {
            last = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, $"other{i}", "In their place"))).Last();
        }

        await w.Elapse(PastTheAge);
        await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        AssertSetup(last.Coordinates.Sequence.Value == seen.Coordinates.Sequence.Value + past, "A to have given the last sequence that B received to another change");
        AssertSetup((await w.Replication(w.A)).LogStarts[seen.Coordinates.Stream] == new LogStart(last.Coordinates.Sequence, last.Id), "A to have pruned all that it wrote");
        AssertSetup((await w.Replication(w.B)).CursorOf(seen.Coordinates.Stream)?.Received == seen.Coordinates.Sequence, "B to have received the three projects");
        return new Parted(seen, (await w.Replication(w.B)).Site);
    }

    /// <summary>Both sites write, exchange what they wrote, and prune every row of both streams 91 days on.</summary>
    private static async Task PrunedAlike(SpecWorld w)
    {
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ofa", "Of A"));
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ofb", "Of B"));
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        await w.RunJob(w.B, SiteJob.ChangeLogPruning);
    }

    /// <summary>The change that the instance's log holds at the head of the stream, as a log start would name it.</summary>
    private static async Task<LogStart> Last(SpecWorld w, SiteRef instance, OriginStream stream) =>
        await At(w, instance, stream, (await w.Log(instance)).Changes.Select(c => c.Envelope.Coordinates).Where(c => c.Stream == stream).Max(c => c.Sequence));

    private static async Task<LogStart> At(SpecWorld w, SiteRef instance, OriginStream stream, Sequence sequence) =>
        new(sequence, (await w.Log(instance)).Changes.Single(c => c.Envelope.Coordinates.Stream == stream && c.Envelope.Coordinates.Sequence == sequence).Envelope.Id);

    private static async Task AssertGoneBack(SpecWorld w, SiteRef instance, SiteId peer, bool adopted = true)
    {
        var state = await w.Replication(instance);
        Assert.Equal((SiteMode.GoneBack, adopted ? ReadOnlyReason.GoneBack : null, adopted), (state.Mode, adopted ? state.ReadOnly : null, state.CurrentIncarnation != default));
        Assert.Contains((await w.Report(instance)).AssertAlertActive(AlertKind.GoneBack), a => a.Origin == peer);
    }

    private static void AssertNoneGoneBack(params ReplicationState[] states) => Assert.All(states, s => Assert.NotEqual(SiteMode.GoneBack, s.Mode));

    private static async Task<SpecWorld> World(bool registered = true, bool unsynchronisedA = false, ISiteProduct? hosts = null)
    {
        var spec = WorldSpec.TwoSites with { RegisterPeers = registered };
        return SpecWorld.ForSupportTests(await new SimulationEngine(hosts ?? new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(
            unsynchronisedA
                ? spec with { Sites = new ValueList<SiteSpec>(spec.Sites.Select(s => s.Name == "A" ? s with { OperatingSystemSynchronised = false } : s)) }
                : spec,
            TestContext.Current.CancellationToken));
    }

    /// <summary>A link on which no request names the change that its sender holds of a stream, unless <paramref name="named"/>.</summary>
    private sealed partial class Nameless(IPeerChannel link, bool named) : IPeerChannel
    {
        public SiteRef Peer => link.Peer;

        /// <summary>How many identifiers were taken out, or would have been.</summary>
        public int Sent { get; private set; }

        public Task<ExchangeMessage?> Send(ExchangeMessage request)
        {
            var text = Encoding.UTF8.GetString(request.Content.Span);
            Sent += Identifier().Count(text);
            return link.Send(named ? request : new ExchangeMessage(Encoding.UTF8.GetBytes(Identifier().Replace(text, "\"$1\":null"))));
        }

        [GeneratedRegex("\"(Id|AfterId)\":\"[^\"]*\"")]
        private static partial Regex Identifier();
    }
}
