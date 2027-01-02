using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Apply;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;
using static Alexandria.Replication.Tests.Product.ApartSites;

namespace Alexandria.Replication.Tests.Product;

// K-1, K-4, I-6 (decisions 146 (5), 148 (1), 150 (2) and 162 (2), (4) and (5)): a site that does not hold its peer's `Site` row, where
// something happens between the handshake of a pull and the batch that brings the row, or where two completions ask side by side.
// Neither can be driven through the contract.
public sealed class PeersRowArrivesDirectTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // "The answer of the exchange that brings the row counts as of its handshake, and lifts, ends and replaces nothing that was recorded
    // since." "The same refusal met a second time is recorded since as well."
    // Catches: the fence lifted, or the alert ended, by an answer given before the refusal, where the site judges by what its rows show
    // when the row comes; an answer that lifts nothing at all there; one that ends at the handshake what waits for the row.
    [Theory]
    [InlineData(null, false)]
    [InlineData(null, true)]
    [InlineData(RefusalReason.Deregistered, false)]
    [InlineData(RefusalReason.Deregistered, true)]
    [InlineData(RefusalReason.NotRegistered, true)]
    [InlineData(RefusalReason.RuleVersion, true)]
    public async Task A_refusal_recorded_since_the_handshake_stands_when_the_row_comes(RefusalReason? since, bool fencedBefore)
    {
        await using var s = await ApartSites.Create(registered: true, holdsTheRow: false);
        if (fencedBefore)
        {
            await s.Handshake(s.A, s.Refuses(RefusalReason.Deregistered));
        }

        var handshake = await s.Handshake(s.A, s.ToB);
        Assert.Equal(ExchangeOutcome.Completed, handshake.Outcome);
        Assert.Equal((fencedBefore, null), await FenceAndError(s.A));
        if (since is { } reason)
        {
            await s.Handshake(s.A, s.Refuses(reason));
        }

        await s.BringsTheRow(s.A, handshake.Answer);

        Assert.Equal(
            (since == RefusalReason.Deregistered, since switch
            {
                RefusalReason.Deregistered => PeerError.Deregistered,
                RefusalReason.NotRegistered => PeerError.NotRegistered,
                RefusalReason.RuleVersion => PeerError.RuleVersion,
                _ => (PeerError?)null,
            }),
            await FenceAndError(s.A));

        await s.Handshake(s.A, s.ToB);
        Assert.Equal((false, null), await FenceAndError(s.A));
    }

    // "The alert of a refusal as not registered" ends, at a site without the row, with the row of the exchange that the current instance
    // answered, and a batch that belongs to no pull decides nothing.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_alert_of_a_refusal_as_not_registered_waits_for_the_row_of_the_pull_that_was_answered(bool ofThePull)
    {
        await using var s = await ApartSites.Create(registered: true, holdsTheRow: false);
        await s.Handshake(s.A, s.Refuses(RefusalReason.NotRegistered));
        var handshake = await s.Handshake(s.A, s.ToB);
        Assert.Equal((false, PeerError.NotRegistered), await FenceAndError(s.A));

        await s.BringsTheRow(s.A, ofThePull ? handshake.Answer : null);

        Assert.Equal((false, ofThePull ? null : PeerError.NotRegistered), await FenceAndError(s.A));
    }

    /// <summary>What comes between the handshake and the batch that brings the row.</summary>
    public enum Since
    {
        Nothing,
        AnotherAnswer,

        /// <summary>An answer that the site itself refuses for its rule version: "the peer has spoken later".</summary>
        AnAnswerRefusedHere,
    }

    // "The transaction that applies the row lifts the fence, then registers the peer, then records its report"; "where another exchange has
    // been answered since, whoever answered it, the transaction writes nothing of its own answer", "what it lifts, ends and registers it
    // does all the same", and "it moves the answer kept last, and the new row names no pull".
    // Catches: the earlier pull written over the later answer, which hides heads that the later one reported; nothing written at all.
    [Theory]
    [InlineData(Since.Nothing)]
    [InlineData(Since.AnotherAnswer)]
    [InlineData(Since.AnAnswerRefusedHere)]
    public async Task The_row_registers_the_peer_under_the_fence_it_lifts_and_records_the_pull_unless_another_was_answered_since(Since since)
    {
        await using var s = await ApartSites.Create(registered: false, holdsTheRow: false);
        await using var restored = await s.A.Backup();
        await restored.Site.RestoreBackup(new RestoreOptions(true, false, false) { Peer = DirectSite.SiteB }, null, Cancel);
        await s.Handshake(restored, s.Refuses(RefusalReason.Deregistered));
        var at = restored.Clock.GetUtcNow();
        var handshake = await s.Handshake(restored, s.ToB);
        Assert.Equal(ExchangeOutcome.Completed, handshake.Outcome);
        Assert.Empty(await restored.Read(r => r.Peers(Cancel)));
        Assert.Equal((true, false), await FencedAndAlertedOnTheState(restored));
        restored.Clock.Advance(TimeSpan.FromMinutes(1));
        if (since == Since.AnotherAnswer)
        {
            await s.Handshake(restored, s.Answers(s.Older, s.OlderAsCurrent(1000, 1)));
        }
        else if (since == Since.AnAnswerRefusedHere)
        {
            restored.Site.SetBuild(new BuildProfile(new RuleVersions(new RuleVersion(2), new RuleVersion(2))));
            Assert.Equal(ExchangeOutcome.RefusedRuleVersion, (await s.Handshake(restored, s.ToB)).Outcome);
            restored.Site.SetBuild(BuildProfile.Current);
        }

        await s.BringsTheRow(restored, handshake.Answer);

        Assert.Equal((false, false), await FencedAndAlertedOnTheState(restored));
        Assert.Null((await restored.Read(r => r.State(Cancel)))!.PeerToRegister);
        var row = Assert.Single(await restored.Read(r => r.Peers(Cancel)));
        Assert.Equal((true, false, null), (row.IsPeer, row.FencedAsDeregistered, row.LastError));
        Assert.Equal(
            since == Since.Nothing ? (at, s.Older, (await restored.Read(r => r.Counter(Cancel)))!.Incarnation, 1) : ((DateTimeOffset?)null, (IncarnationId?)null, (IncarnationId?)null, (int?)null),
            (row.LastSuccessAt, row.LastSuccessAnsweredBy, row.LastSuccessIncarnation, row.LastReportedRuleVersion));
        Assert.Equal(since == Since.Nothing, row.LastReportedHeads.Count != 0);
        Assert.Equal(s.Older, row.LastReportedIncarnations.GivenBy);
        Assert.Equal(since == Since.AnotherAnswer, row.LastReportedIncarnations.OfItsOwnStream(DirectSite.SiteB)!.Head == new Sequence(1000));
    }

    // "While that fence stands the transaction registers no peer, since the registration is a write [...]; the exchange that lifts the fence
    // does."
    [Fact]
    public async Task No_peer_is_registered_under_a_fence_recorded_since()
    {
        await using var s = await ApartSites.Create(registered: false, holdsTheRow: false);
        await using var restored = await s.A.Backup();
        await restored.Site.RestoreBackup(new RestoreOptions(true, false, false) { Peer = DirectSite.SiteB }, null, Cancel);
        await s.Handshake(restored, s.Refuses(RefusalReason.Deregistered));
        var handshake = await s.Handshake(restored, s.ToB);
        await s.Handshake(restored, s.Refuses(RefusalReason.Deregistered));

        await s.BringsTheRow(restored, handshake.Answer);

        Assert.Equal((true, true), await FencedAndAlertedOnTheState(restored));
        Assert.Empty(await restored.Read(r => r.Peers(Cancel)));

        await s.Handshake(restored, s.ToB);
        Assert.Equal((false, false), await FencedAndAlertedOnTheState(restored));
        Assert.Equal((true, false), Assert.Single(await restored.Read(r => r.Peers(Cancel))) is var row ? (row.IsPeer, row.FencedAsDeregistered) : default);
    }

    // Decision 162 (5), item by item: the acknowledgement with who reported and who recorded it, and the pull with its time on both clocks,
    // both incarnations and the heads go; the rule versions and a refusal stay; of the word on pruning what the older instance said of
    // the stream it writes under, and no more.
    // Catches: an item left, or one that goes with the rest.
    [Fact]
    public async Task What_an_older_instance_gave_goes_item_by_item_when_the_row_shows_it_to_be_one()
    {
        await using var s = await ApartSites.Create(registered: true, holdsTheRow: false);
        await s.Handshake(s.A, s.Answers(Current, s.TheCurrent(), s.OlderAsRetired(0, 1)));
        // The second request acknowledges what the first brought.
        await s.B.PullFrom(s.A);
        await s.B.PullFrom(s.A);
        await s.Handshake(s.A, s.Answers(s.Older, s.OlderAsCurrent(120, 100), s.TheCurrent(9, 9)));
        await s.Handshake(s.A, s.Refuses(RefusalReason.NotRegistered));
        var before = Assert.Single(await s.A.Read(r => r.Peers(Cancel)));
        Assert.Equal((s.Older, s.Older, s.Older), (before.WatermarksReportedBy, before.LastSuccessAnsweredBy, before.LastReportedIncarnations.GivenBy));
        Assert.NotNull(before.WatermarksRecordedUnder);
        Assert.NotEmpty(before.LastReportedWatermarks);

        await s.BringsTheRow(s.A, null);

        Assert.Equal(
            before with
            {
                LastReportedWatermarks = ValueMap<OriginStream, Sequence>.Empty,
                WatermarksReportedBy = null,
                WatermarksRecordedUnder = null,
                LastSuccessAt = null,
                LastSuccessRunTime = null,
                LastSuccessIncarnation = null,
                LastSuccessAnsweredBy = null,
                LastReportedHeads = ValueMap<OriginStream, Sequence>.Empty,
                LastReportedIncarnations = PeerReport.None,
                OlderInstancesServeFrom = new ValueMap<IncarnationId, Sequence>([KeyValuePair.Create(s.Older, new Sequence(100))]),
            },
            Assert.Single(await s.A.Read(r => r.Peers(Cancel))));
        Assert.Equal((PeerError.NotRegistered, 1), (before.LastError, before.LastReportedRuleVersion));
    }

    // "Where the acknowledgement kept is an older instance's, the last pull counts no more for X-3, whoever answered it", and "where no
    // acknowledgement is kept, as at the first contact, [...] a pull that the current instance answered goes on counting". The current
    // instance runs another rule version than the site and the older one; its answer, then the older one's request, then the row.
    // Catches: the pull left to count beside the older one's versions, which are the site's own; the whole pull taken away, which T-7, K-4
    // and G-7 read; the pull at a first contact taken away too.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_current_instances_pull_counts_no_more_beside_versions_that_came_with_an_older_ones_acknowledgement(bool olderAsked)
    {
        await using var s = await ApartSites.Create(registered: true, holdsTheRow: false);
        await s.Handshake(s.A, s.Answers(Current, 2, s.TheCurrent(3), s.OlderAsRetired(0, 1)));
        if (olderAsked)
        {
            await s.B.PullFrom(s.A);
        }

        var before = Assert.Single(await s.A.Read(r => r.Peers(Cancel)));
        Assert.Equal((Current, olderAsked ? 1 : 2), (before.LastSuccessAnsweredBy, before.LastReportedRuleVersion));
        Assert.NotNull(before.LastSuccessIncarnation);

        await s.BringsTheRow(s.A, null);

        var after = Assert.Single(await s.A.Read(r => r.Peers(Cancel)));
        Assert.Equal(olderAsked ? null : before.LastSuccessIncarnation, after.LastSuccessIncarnation);
        Assert.Equal(
            (before.LastSuccessAt, before.LastSuccessRunTime, before.LastSuccessAnsweredBy, before.LastReportedHeads, before.LastReportedRuleVersion),
            (after.LastSuccessAt, after.LastSuccessRunTime, after.LastSuccessAnsweredBy, after.LastReportedHeads, after.LastReportedRuleVersion));
        Assert.Null(after.WatermarksReportedBy);
    }

    /// <summary>How a restore without the row knows the instance that answers the second of two completions.</summary>
    public enum KnownAs
    {
        /// <summary>By the report of the current instance, which took the mark and was kept.</summary>
        OlderByAKeptReport,

        /// <summary>By the answer alone, which says that its sender is retired; the same instance, before it was, gave the mark.</summary>
        OlderByItsAnswer,

        /// <summary>Nothing says that it is an older one.</summary>
        NotKnownAsOlder,
    }

    // Decision 150 (2), with 148 (1): "a restore without the row knows an older instance, for the pruned-history check [...], by the kept
    // reports and that instance's answer". Two completions ask; the first answer takes the mark, and then the older instance, which
    // has pruned its own stream below that mark, answers the other.
    // Catches: the restore stopped for good on what an instance has pruned that the peer's current one may serve; the kept reports or the
    // answer alone asked; and no stop at all on an instance that is not known to be older.
    [Theory]
    [InlineData(KnownAs.OlderByAKeptReport)]
    [InlineData(KnownAs.OlderByItsAnswer)]
    [InlineData(KnownAs.NotKnownAsOlder)]
    public async Task What_an_older_instance_has_pruned_below_a_standing_mark_stops_no_restore_without_the_row(KnownAs known)
    {
        await using var s = await ApartSites.Create(registered: true, holdsTheRow: false);
        await using var restored = await s.A.Backup();
        await restored.Site.RestoreBackup(new RestoreOptions(true, false, false), null, Cancel);
        var first = known == KnownAs.OlderByAKeptReport
            ? s.AnswersTheCall(Current, s.TheCurrent(), s.OlderAsRetired(5, 1, fence: 5))
            : s.AnswersTheCall(s.Older, s.OlderAsCurrent(5, 1));
        var second = known == KnownAs.OlderByItsAnswer
            ? s.AnswersTheCall(s.Older, s.TheCurrent(), s.OlderAsRetired(5, 4, fence: 5))
            : s.AnswersTheCall(s.Older, s.OlderAsCurrent(5, 4));
        var link = new Meanwhile<IncarnationsRequest>(second, async answer =>
        {
            Assert.Equal(RestorePhase.Replaying, (await restored.Site.CompleteRestore(first, Cancel)).Phase);
            return answer;
        });

        var progress = await restored.Site.CompleteRestore(link, Cancel);

        Assert.Equal(1, link.Met);
        var state = (await restored.Read(r => r.State(Cancel)))!;
        Assert.Equal((new Sequence(5), false), (state.HighWaterMark[s.OlderStream], state.MarkPending));
        Assert.Equal(known == KnownAs.NotKnownAsOlder, progress.PrunedHistory);
        Assert.Equal(known == KnownAs.NotKnownAsOlder, state.PrunedHistory);
    }

    // Decision 162 (4): "an answer to a completion's call that finds a mark standing never puts the peer out of reach. [...] One from an
    // instance not known as older is [the last answer], and the peer is in reach from then on".
    // Catches: the restore opened degraded, where the operator acknowledged that, on an older instance's answer though the current one
    // has answered; a peer left out of reach though another instance than the older one has answered since.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task An_answer_that_finds_a_mark_standing_puts_the_peer_in_reach_and_never_out_of_it(bool outOfReach, bool byTheOlder)
    {
        await using var s = await ApartSites.Create(registered: true, holdsTheRow: false);
        await using var restored = await s.A.Backup();
        await restored.Site.RestoreBackup(new RestoreOptions(true, false, false), null, Cancel);
        var older = s.AnswersTheCall(s.Older, s.OlderAsCurrent(5, 1));
        var current = s.AnswersTheCall(Current, s.TheCurrent(), s.OlderAsRetired(5, 1, fence: 5));
        var link = new Meanwhile<IncarnationsRequest>(byTheOlder ? older : current, async answer =>
        {
            await restored.Site.CompleteRestore(current, Cancel);
            if (outOfReach)
            {
                await s.Handshake(restored, s.Answers(s.Older, s.OlderAsCurrent(5, 1)));
            }

            Assert.Equal((false, outOfReach), await Standing());
            return answer;
        });

        await restored.Site.CompleteRestore(link, Cancel);

        Assert.Equal(1, link.Met);
        Assert.Equal((false, outOfReach && byTheOlder), await Standing());

        async Task<(bool Pending, bool OutOfReach)> Standing()
        {
            var state = (await restored.Read(r => r.State(Cancel)))!;
            return (state.MarkPending, state.OlderPeerAnswered);
        }
    }

    private static async Task<(bool Fenced, PeerError? Error)> FenceAndError(DirectSite site)
    {
        var row = Assert.Single(await site.Read(r => r.Peers(Cancel)));
        return (row.FencedAsDeregistered, row.LastError);
    }

    private static async Task<(bool Fenced, bool Alerted)> FencedAndAlertedOnTheState(DirectSite site)
    {
        var state = (await site.Read(r => r.State(Cancel)))!;
        return (state.FencedAsDeregisteredWithoutPeerRow, state.LastAnsweredDeregisteredWithoutPeerRow);
    }
}
