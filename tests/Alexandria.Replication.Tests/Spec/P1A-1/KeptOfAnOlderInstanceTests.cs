using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.WithoutThePeersRowTests;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// What a site that lacks its peer's `Site` row has kept of the peer's instances, once the row arrives and shows one of them to be
// an older instance (K-1, X-3; decision 162, point 5). A lacks the row of B's site and has B registered, unless the test says
// otherwise. B#1 is the older instance, and B#2, restored beside it, the current one; in the last two tests the older one is a seed, or restored from one.
public sealed class KeptOfAnOlderInstanceTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // ---- The pull of the current instance --------------------------------------------------------------

    /// <summary>Who asked A before the row was applied, so that its acknowledgement is the one kept.</summary>
    public enum Asked
    {
        Nobody,
        TheCurrentInstance,
        TheOlderInstance,

        /// <summary>The older instance asked before the current one answered, and the versions heard last are the current one's.</summary>
        TheOlderInstanceBeforeThePull,
    }

    // B was initialised with its clock five minutes ahead, so the row waits at A for clock skew. B#2 answers A's pull and runs version
    // 2; then B#1, which runs version 1, asks A, or B#2 does, or nobody, or B#1 asked before. The operator's acceptance applies the row, in no exchange.
    // K-1: "where the acknowledgement kept is an older instance's, the last pull counts no more for X-3, whoever answered it ... When
    // a pull of the current one was, and the heads it reported, stay. Where no acknowledgement is kept, such a pull goes on counting."
    // The rule versions stay, whoever gave them. That it costs an exchange where the older one asked first, decision 162 says.
    // Catches: the acknowledgement counted on, or the pull beside it; its time, its heads or the versions heard last cleared with
    // what goes.
    [SubjectTheory(Subjects.KeptOfAnOlderInstance, "K-1", "X-3", "162")]
    [InlineData(Asked.TheOlderInstance)]
    [InlineData(Asked.TheOlderInstanceBeforeThePull)]
    public Task The_current_instances_pull_counts_no_more_when_the_row_arrives_beside_an_acknowledgement_of_the_older_one(Asked asked) =>
        AssertWhatTheRowLeavesOfThePull(asked);

    // The control of the test above.
    // Catches: the pull taken back at every arrival of a row, which would cost an exchange at each first contact.
    [SubjectTheory(Subjects.KeptOfAnOlderInstanceHeld, "K-1", "X-3", "162")]
    [InlineData(Asked.Nobody)]
    [InlineData(Asked.TheCurrentInstance)]
    public Task The_current_instances_pull_counts_on_when_the_row_arrives_where_no_older_one_has_acknowledged_anything(Asked asked) =>
        AssertWhatTheRowLeavesOfThePull(asked);

    private static async Task AssertWhatTheRowLeavesOfThePull(Asked asked)
    {
        await using var w = await RowWaitsForSkew();
        var h = await CurrentInstanceBesideUnheard(w);
        await w.SetBuild(h.Current, Builds.Rules(2, 1));
        if (asked == Asked.TheOlderInstanceBeforeThePull)
        {
            (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        }

        (await w.Pull(w.A, h.Current)).AssertExchange(ExchangeResult.Completed);
        if (asked is Asked.TheCurrentInstance or Asked.TheOlderInstance)
        {
            (await w.Pull(asked == Asked.TheCurrentInstance ? h.Current : w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        }

        AssertSetup(!await HoldsTheRow(w, w.A, h.SiteB), "the row of B's site to wait for clock skew");
        var before = (await w.Replication(w.A)).PeerOf(h.SiteB)!;
        var version = new RuleVersion(asked == Asked.TheOlderInstance ? 1 : 2);
        AssertSetup(before.LastSuccessAt is not null && before.ReportedHeads.Count != 0, "A to have recorded the current instance's answer");
        AssertSetup(before.ReportedRules?.Current == version, $"A to have heard version {version} last ({before.ReportedRules})");

        await w.ActAssertCommitted(new AcceptSkew(w.A, w.Admin, w.B));

        var at = await w.Replication(w.A);
        Assert.True(at.IncarnationOf(h.Incarnation)?.IsCurrent, "I-5: what A kept is merged with the row.");
        at.AssertBufferEmpty();
        var after = at.PeerOf(h.SiteB)!;
        Assert.Equal((before.LastSuccessAt, before.ReportedHeads, before.ReportedRules), (after.LastSuccessAt, after.ReportedHeads, after.ReportedRules));
        Assert.Equal(asked == Asked.TheCurrentInstance, after.AcknowledgedWatermarks.Count != 0);
        Assert.Equal(asked is Asked.Nobody or Asked.TheCurrentInstance, after.IsCurrent);

        (await w.Handshake(w.A, h.Current)).AssertExchange(ExchangeResult.Completed);

        after = (await w.Replication(w.A)).PeerOf(h.SiteB)!;
        Assert.True(after.IsCurrent);
        Assert.Equal(new RuleVersion(2), after.ReportedRules?.Current);
    }

    // A accepts nothing below version 2. B#2, which runs it, has answered; B#1 asks under version 1, is refused, and its version is
    // recorded (P-9). K-1: "so do the rule versions last heard, whoever gave them, until a message that records others".
    // Catches: the versions cleared because an instance now known as older gave them, which would end the alert of a peer below the
    // minimum on no message at all.
    [SubjectFact(Subjects.KeptOfAnOlderInstanceHeld, "K-1", "P-9", "162")]
    public async Task The_rule_versions_of_an_older_instances_refused_request_stay_when_the_row_arrives()
    {
        await using var w = await RowWaitsForSkew();
        var h = await CurrentInstanceBesideUnheard(w);
        await w.SetBuild(w.A, Builds.Rules(2, 2));
        await w.SetBuild(h.Current, Builds.Rules(2, 1));
        (await w.Pull(w.A, h.Current)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedRuleVersion);
        (await w.Report(w.A)).AssertAlertActive(AlertKind.PeerBelowMinimumRuleVersion);

        await w.ActAssertCommitted(new AcceptSkew(w.A, w.Admin, w.B));

        Assert.True((await w.Replication(w.A)).IncarnationOf(h.Incarnation)?.IsCurrent, "I-5: what A kept is merged with the row.");
        Assert.Equal(RuleVersion.One, (await w.Replication(w.A)).PeerOf(h.SiteB)!.ReportedRules?.Current);
        (await w.Report(w.A)).AssertAlertActive(AlertKind.PeerBelowMinimumRuleVersion);

        (await w.Handshake(w.A, h.Current)).AssertExchange(ExchangeResult.Completed);

        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PeerBelowMinimumRuleVersion);
    }

    // ---- The pull of the older instance ----------------------------------------------------------------

    // B#2 has asked A, and then B#1, which runs version 2, asks and answers last. A takes the row's change alone from it, so that its heads
    // name changes that A has not received. K-1: what goes is "what it acknowledged, the heads it reported, the pull it answered"; by
    // decision 162 a deregistration "then counts nothing as not received, as at a site that has had no answer".
    // Catches: any of the three shown on as the word of a peer whose current instance never said it; the rule versions gone with them.
    [SubjectFact(Subjects.KeptOfAnOlderInstance, "K-1", "X-3", "K-4", "162")]
    public async Task What_the_older_instance_acknowledged_and_answered_goes_when_the_row_arrives_and_its_rule_versions_stay()
    {
        await using var w = await SpecWorld.TwoSites();
        var h = await CurrentInstanceBesideUnheard(w);
        await w.SetBuild(w.B, Builds.Rules(2, 1));
        (await w.Pull(h.Current, w.A)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        var before = (await w.Replication(w.A)).PeerOf(h.SiteB)!;
        AssertSetup(before.LastSuccessAt is not null && before.ReportedHeads.Count != 0, "A to have recorded the older instance's answer");
        AssertSetup(!await HoldsTheRow(w, w.A, h.SiteB), "A to hold no row of B's site");
        var creation = (await w.Log(w.B)).Changes.Single(c => c.Envelope.Type == new ChangeType(EntityKind.Site, OperationKind.Create) && c.Ref.Coordinates.Stream.Site == h.SiteB).Ref;

        (await w.PullThrough(w.A, w.B, creation)).AssertExchange(ExchangeResult.Completed);

        Assert.True((await w.Replication(w.A)).IncarnationOf(h.Incarnation)?.IsCurrent, "I-5: what A kept is merged with the row.");
        AssertSetup((await w.Replication(w.A)).CursorOf(creation.Coordinates.Stream)!.Received < before.ReportedHeads[creation.Coordinates.Stream], "A to lack changes that the older instance reported");
        var after = (await w.Replication(w.A)).PeerOf(h.SiteB)!;
        Assert.Null(after.LastSuccessAt);
        Assert.Empty(after.ReportedHeads);
        Assert.Empty(after.AcknowledgedWatermarks);
        Assert.False(after.IsCurrent);
        Assert.Equal(new RuleVersion(2), after.ReportedRules?.Current);
        Assert.Equal(PeerStatus.Enabled, after.Status);
        Assert.Equal(0, (await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister))).Value.UnreceivedChanges);
    }

    // ---- From where the older instance serves ----------------------------------------------------------

    // The older instance is a seed of B, B#2, which has pruned the first changes of the stream it writes under and serves the row still; B#3 is
    // the current one and has pruned nothing. K-1: what goes is its word "of from where it serves any stream but the one it writes
    // under". By decision 162 that word is kept at a site that has not registered the peer too: "the next answer does not replace it,
    // and the registration moves it".
    // Catches: the word on its own stream dropped with the rest, or replaced by the current instance's answer, so that the alert of
    // pruned history ends though A needs those changes still; lost at the registration; or standing once A has them.
    [SubjectTheory(Subjects.KeptOfAnOlderInstance, "K-1", "I-7", "162")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task From_where_the_older_instance_serves_its_own_stream_stays_until_the_site_has_what_it_pruned(bool registered)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = registered });
        var (ofB, older, current, stream, start) = await OlderInstanceHasPruned(w, registered, itsOwnStream: true);

        (await w.Pull(w.A, older)).AssertExchange(ExchangeResult.Completed);

        Assert.True(await HoldsTheRow(w, w.A, ofB));
        await AssertPrunedHistoryOf(w, w.A, ofB);
        (await w.Handshake(w.A, current)).AssertExchange(ExchangeResult.Completed);
        await AssertPrunedHistoryOf(w, w.A, ofB);
        if (!registered)
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, current, PeerAction.Register));
            await AssertPrunedHistoryOf(w, w.A, ofB);
        }

        (await w.Pull(w.A, current)).AssertExchange(ExchangeResult.Completed);

        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        Assert.True((await w.Replication(w.A)).CursorOf(stream)?.Received >= start, "I-7: the peer's current incarnation serves what the older instance has pruned.");
    }

    // The control: the older instance, restored from that seed, writes under an incarnation of its own and has pruned the first
    // changes of the seed's stream, which the current instance serves. Of that its word goes when the row arrives.
    // Catches: every word of an older instance on pruning kept, so that the alert asks for a seed that nobody needs.
    [SubjectFact(Subjects.KeptOfAnOlderInstance, "K-1", "I-7", "162")]
    public async Task From_where_the_older_instance_serves_another_stream_goes_when_the_row_arrives()
    {
        await using var w = await SpecWorld.TwoSites();
        var (ofB, older, current, stream, start) = await OlderInstanceHasPruned(w, registered: true, itsOwnStream: false);

        (await w.Pull(w.A, older)).AssertExchange(ExchangeResult.Completed);

        Assert.True(await HoldsTheRow(w, w.A, ofB));
        AssertSetup(!((await w.Replication(w.A)).CursorOf(stream)?.Received >= start), "A to lack what the older instance has pruned");
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PrunedHistory);

        (await w.Pull(w.A, current)).AssertExchange(ExchangeResult.Completed);

        Assert.True((await w.Replication(w.A)).CursorOf(stream)?.Received >= start, "I-7: the peer's current incarnation serves what the older instance has pruned.");
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PrunedHistory);
    }

    private static async Task AssertPrunedHistoryOf(SpecWorld w, SiteRef site, SiteId peer) =>
        Assert.Equal(peer, Assert.Single((await w.Report(site)).AssertAlertActive(AlertKind.PrunedHistory)).Origin);

    // ---- The setup -------------------------------------------------------------------------------------

    /// <summary>
    /// A holds no row of B's site, and has B registered or not, as asked. B was seeded from A, and three months later received B#1's
    /// stream, with the row, which it therefore still serves. An older instance has pruned the first changes of the seed's stream: the
    /// seed itself, whose own stream that is, or an instance restored from it. The current instance, restored from it last, has pruned
    /// nothing, and has answered A.
    /// </summary>
    private static async Task<(SiteId SiteB, SiteRef Older, SiteRef Current, OriginStream Stream, Sequence Start)> OlderInstanceHasPruned(SpecWorld w, bool registered, bool itsOwnStream)
    {
        var ofB = (await w.Replication(w.B)).Site;
        var first = await w.CurrentStream(w.B);
        var seed = await w.ExportSeed(w.A);
        var withoutTheRow = await w.TakeBackup(w.A);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await w.Elapse(TimeSpan.FromMinutes(1)); // I-4: a load that A refuses does not hear of B#1, and adopts a later incarnation so.
        var seeded = await w.SeedFrom(seed, w.B, stop: registered); // K-4: a peer that refuses the load as not registered leaves it nothing to replay.
        AssertSetup(seeded.Step == (registered ? RestoreStep.Adopted : RestoreStep.Open), $"the seed to have adopted ({seeded.Step})");
        var older = seeded.Instance;
        var stream = await w.CurrentStream(older);
        await w.Elapse(PastTheAge);
        if (!registered)
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register)); // Until the backup is put back.
        }

        (await w.PullBatch(older, w.A, first, 100)).AssertExchange(ExchangeResult.Completed); // Nothing of A's own stream, which is put back.
        await w.PutBack(withoutTheRow);
        if (registered)
        {
            await w.CompleteAssertOpen(older, w.A);
        }

        if (!itsOwnStream)
        {
            var second = await w.Restore(new RestoreBackup(await w.TakeBackup(older)) { Rejoin = true, ReplaceInstance = false });
            AssertSetup(second.Step == RestoreStep.Open, $"the older instance to open ({second.Step})");
            older = second.Instance;
            await w.Elapse(TimeSpan.FromMinutes(1));
        }

        var beside = await w.Restore(new RestoreBackup(await w.TakeBackup(older)) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = !registered });
        AssertSetup(beside.Step == (registered ? RestoreStep.Open : RestoreStep.OpenDegraded), $"B's current instance to open ({beside.Step})");
        var current = beside.Instance;
        await w.ActAssertCommitted(new ConfigurePeer(older, w.Admin, w.A, PeerAction.Deregister));
        await w.RunJob(older, SiteJob.ChangeLogPruning);
        var start = (await LogStartTests.LogStartOf(w, older, stream))?.Sequence;
        AssertSetup(start is not null && start > Sequence.Zero, "the older instance to prune the start of the stream");
        await w.ActAssertCommitted(new ConfigurePeer(older, w.Admin, w.A, PeerAction.Register) { AcknowledgedPrunedChanges = start!.Value.Value });
        (await w.Handshake(w.A, current)).AssertExchange(ExchangeResult.Completed);
        AssertSetup(!await HoldsTheRow(w, w.A, ofB) && (await w.Replication(w.A)).PeerOf(ofB) is not null == registered, "A to hold no row of B's site, and to have registered B as asked");
        return (ofB, older, current, stream, start.Value);
    }

    private sealed record Beside(SiteId SiteB, SiteRef Current, IncarnationId Incarnation);

    /// <summary>
    /// Two sites initialised apart, B with its clock five minutes ahead, so that what it writes waits at A for clock skew. Each registers
    /// the other, and neither has heard the other.
    /// </summary>
    internal static async Task<SpecWorld> RowWaitsForSkew()
    {
        var w = await SpecWorld.TwoSitesApart(spec => spec with
        {
            Sites = new ValueList<SiteSpec>([spec.Sites[0], spec.Sites[1] with { WallClockOffset = TimeSpan.FromMinutes(5) }]),
        });
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.AdminOf(w.B), w.A, PeerAction.Register));
        return w;
    }

    /// <summary>B#2 is restored beside B#1 with A out of reach, opens degraded, and is B's current instance; A has heard nothing of it.</summary>
    private static async Task<Beside> CurrentInstanceBesideUnheard(SpecWorld w)
    {
        var ofB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.B);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"B#2 to open degraded ({restored.Step})");
        await w.Heal(w.A, w.B);
        await w.Heal(w.A, restored.Instance);
        AssertSetup(!await HoldsTheRow(w, w.A, ofB), "A to hold no row of B's site");
        return new Beside(ofB, restored.Instance, (await w.Replication(restored.Instance)).CurrentIncarnation);
    }
}
