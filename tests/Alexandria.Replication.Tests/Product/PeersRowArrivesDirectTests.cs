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

    /// <summary>How the registration of the peer stands to the row that the batch brings.</summary>
    public enum Registered
    {
        /// <summary>By an operator after the handshake, at a site that held the row all along.</summary>
        ByAnOperatorWithTheRowHeld,

        /// <summary>By an operator after the handshake, before the batch brings the row.</summary>
        ByAnOperator,

        /// <summary>By the transaction that applies the row, at a restore that the fence of a refusal kept from registering the peer before.</summary>
        WithTheRow,
    }

    // K-1: the answer "is judged as K-4 judges one at a site that held the row when the exchange began". There an operator's registration
    // after the handshake finds no pull to record; the registration by the exchange itself is followed by its pull.
    // Catches: a pull recorded, counting or not, on a row that an operator made since, where the site beside it has none.
    [Theory]
    [InlineData(Registered.ByAnOperatorWithTheRowHeld)]
    [InlineData(Registered.ByAnOperator)]
    [InlineData(Registered.WithTheRow)]
    public async Task The_pull_is_recorded_only_where_the_transaction_that_applies_the_row_registers_the_peer(Registered registered)
    {
        await using var s = await ApartSites.Create(registered: false, holdsTheRow: registered == Registered.ByAnOperatorWithTheRowHeld);
        await using var restored = await s.A.Backup();
        var at = registered == Registered.WithTheRow ? restored : s.A;
        if (registered == Registered.WithTheRow)
        {
            await restored.Site.RestoreBackup(new RestoreOptions(true, false, false) { Peer = DirectSite.SiteB }, null, Cancel);
            await s.Handshake(restored, s.Refuses(RefusalReason.Deregistered));
        }

        var handshake = await s.Handshake(at, s.ToB);
        Assert.Equal(ExchangeOutcome.Completed, handshake.Outcome);
        Assert.Empty(await at.Read(r => r.Peers(Cancel)));
        if (registered != Registered.WithTheRow)
        {
            (await at.Site.RegisterPeer(s.AdministratorOfA, DirectSite.SiteB, Cancel)).AssertCommitted();
        }

        if (registered == Registered.ByAnOperatorWithTheRowHeld)
        {
            var head = (await s.B.Read(r => r.Counter(Cancel)))!.Head;
            Assert.Equal(
                ExchangeOutcome.Completed,
                (await at.Site.PullChanges(DirectSite.SiteB, s.ToB, s.OlderStream, head, null, null, handshake.Answer, Cancel)).Outcome);
        }
        else
        {
            await s.BringsTheRow(at, handshake.Answer);
        }

        var row = Assert.Single(await at.Read(r => r.Peers(Cancel)));
        Assert.True(row.IsPeer);
        Assert.Equal(s.Older, row.LastReportedIncarnations.GivenBy);
        var recorded = registered == Registered.WithTheRow;
        Assert.Equal(
            (recorded, recorded, recorded, recorded, recorded, recorded),
            (row.LastSuccessAt is not null, row.LastSuccessRunTime is not null, row.LastSuccessIncarnation is not null, row.LastSuccessAnsweredBy is not null,
                row.LastReportedRuleVersion is not null, row.LastReportedHeads.Count != 0));
    }

    /// <summary>What left rule versions, and no acknowledgement, on the row of a registered peer before the exchange that brings its <c>Site</c> row.</summary>
    public enum VersionsFrom
    {
        AnEarlierHandshake,

        /// <summary>A request of the peer that this site refused for its rule version.</summary>
        ARefusedRequest,

        /// <summary>An earlier handshake, since which the peer has refused this site as deregistered.</summary>
        AnEarlierHandshakeUnderTheFence,
    }

    // The neighbour, where the peer was registered before the handshake. K-1: "Where no acknowledgement is kept, such a pull goes on
    // counting", so the pull of the exchange that brings the row counts from then on, whatever wrote the versions that stood before it.
    // Catches: the pull left off, or kept from counting, since the row held versions and no acknowledgement before it.
    [Theory]
    [InlineData(VersionsFrom.AnEarlierHandshake)]
    [InlineData(VersionsFrom.ARefusedRequest)]
    [InlineData(VersionsFrom.AnEarlierHandshakeUnderTheFence)]
    public async Task The_pull_that_brings_the_row_of_a_peer_registered_before_counts_over_versions_without_an_acknowledgement(VersionsFrom from)
    {
        await using var s = await ApartSites.Create(registered: true, holdsTheRow: false);
        if (from == VersionsFrom.ARefusedRequest)
        {
            s.A.Site.SetBuild(new BuildProfile(new RuleVersions(new RuleVersion(2), new RuleVersion(2))));
            Assert.Equal(ExchangeOutcome.RefusedRuleVersion, (await s.B.PullFrom(s.A)).Outcome);
            s.A.Site.SetBuild(BuildProfile.Current);
        }
        else
        {
            await s.Handshake(s.A, s.ToB);
        }

        if (from == VersionsFrom.AnEarlierHandshakeUnderTheFence)
        {
            await s.Handshake(s.A, s.Refuses(RefusalReason.Deregistered));
            Assert.Equal((true, PeerError.Deregistered), await FenceAndError(s.A));
        }

        var before = Assert.Single(await s.A.Read(r => r.Peers(Cancel)));
        Assert.Equal((1, null, from != VersionsFrom.ARefusedRequest), (before.LastReportedRuleVersion, before.WatermarksReportedBy, before.LastSuccessAt is not null));
        s.A.Clock.Advance(TimeSpan.FromMinutes(1));
        var at = s.A.Clock.GetUtcNow();
        var handshake = await s.Handshake(s.A, s.ToB);

        await s.BringsTheRow(s.A, handshake.Answer);

        var row = Assert.Single(await s.A.Read(r => r.Peers(Cancel)));
        Assert.Equal(
            (at, s.Older, (await s.A.Read(r => r.Counter(Cancel)))!.Incarnation, 1, null),
            (row.LastSuccessAt, row.LastSuccessAnsweredBy, row.LastSuccessIncarnation, row.LastReportedRuleVersion, row.WatermarksReportedBy));
        Assert.Equal((false, null), await FenceAndError(s.A));
    }

    // K-1: the answer "counts as of its handshake", on both clocks (G-7 reads the running time). The next handshake, which comes forty
    // seconds after the batch and so sixty after the first, gives the running time to measure by.
    // Catches: either time taken as the batch is applied.
    [Fact]
    public async Task The_pull_is_recorded_with_the_times_of_its_handshake()
    {
        await using var s = await ApartSites.Create(registered: false, holdsTheRow: false);
        await using var restored = await s.A.Backup();
        await restored.Site.RestoreBackup(new RestoreOptions(true, false, false) { Peer = DirectSite.SiteB }, null, Cancel);
        await s.Handshake(restored, s.Refuses(RefusalReason.Deregistered));
        var at = restored.Clock.GetUtcNow();
        var handshake = await s.Handshake(restored, s.ToB);
        Assert.Empty(await restored.Read(r => r.Peers(Cancel)));
        restored.Clock.Advance(TimeSpan.FromSeconds(20));

        await s.BringsTheRow(restored, handshake.Answer);

        var first = Assert.Single(await restored.Read(r => r.Peers(Cancel)));
        restored.Clock.Advance(TimeSpan.FromSeconds(40));
        await s.Handshake(restored, s.ToB);
        var second = Assert.Single(await restored.Read(r => r.Peers(Cancel)));
        Assert.Equal((at, at.AddSeconds(60)), (first.LastSuccessAt, second.LastSuccessAt));
        Assert.Equal(TimeSpan.FromSeconds(60), second.LastSuccessRunTime!.Value - first.LastSuccessRunTime!.Value);
    }

    // Decision 162 (2): with a later request of the peer, what that request gave stands. An operator has registered the peer since the
    // handshake, and it asks, on a build of another rule version than the one it answered under. An older instance's acknowledgement goes with
    // the row, and "so do the rule versions last heard, whoever gave them" stay.
    // Catches: the versions of the handshake written over those of the request, which X-3 would then compare.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_a_later_request_of_the_peer_gave_stands_when_the_row_comes(bool byAnOlderInstance)
    {
        await using var s = await ApartSites.Create(registered: false, holdsTheRow: false);
        var handshake = await s.Handshake(s.A, byAnOlderInstance ? s.Answers(Current, s.TheCurrent(3), s.OlderAsRetired(0, 1)) : s.ToB);
        Assert.Equal(ExchangeOutcome.Completed, handshake.Outcome);
        (await s.A.Site.RegisterPeer(s.AdministratorOfA, DirectSite.SiteB, Cancel)).AssertCommitted();
        s.B.Site.SetBuild(new BuildProfile(new RuleVersions(new RuleVersion(2), RuleVersion.One)));
        await s.B.PullFrom(s.A);
        await s.B.PullFrom(s.A);
        var before = Assert.Single(await s.A.Read(r => r.Peers(Cancel)));
        Assert.Equal((2, 1, s.Older), (before.LastReportedRuleVersion, before.LastReportedMinimumRuleVersion, before.WatermarksReportedBy));
        Assert.NotEmpty(before.LastReportedWatermarks);

        await s.BringsTheRow(s.A, handshake.Answer);

        var after = Assert.Single(await s.A.Read(r => r.Peers(Cancel)));
        Assert.Equal((2, 1), (after.LastReportedRuleVersion, after.LastReportedMinimumRuleVersion));
        Assert.Equal(byAnOlderInstance ? null : s.Older, after.WatermarksReportedBy);
        Assert.Equal(byAnOlderInstance ? ValueMap<OriginStream, Sequence>.Empty : before.LastReportedWatermarks, after.LastReportedWatermarks);
        Assert.Equal((null, null), (after.LastSuccessAt, after.LastSuccessIncarnation));
    }

    // "Where another exchange has been answered since, whoever answered it, the transaction writes nothing of its own answer": here an instance
    // that the kept reports show to be an older one.
    // Catches: that instance's answer not counted as one answered since.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_older_instances_answer_since_the_handshake_keeps_the_pull_off_the_new_row(bool answeredSince)
    {
        await using var s = await ApartSites.Create(registered: false, holdsTheRow: false);
        await using var restored = await s.A.Backup();
        await restored.Site.RestoreBackup(new RestoreOptions(true, false, false) { Peer = DirectSite.SiteB }, null, Cancel);
        await s.Handshake(restored, s.Refuses(RefusalReason.Deregistered));
        var handshake = await s.Handshake(restored, s.Answers(Current, s.TheCurrent(3), s.OlderAsRetired(0, 1)));
        if (answeredSince)
        {
            Assert.Equal(ExchangeOutcome.Completed, (await s.Handshake(restored, s.Answers(s.Older, s.OlderAsCurrent(5, 1)))).Outcome);
        }

        Assert.Equal((true, false), await FencedAndAlertedOnTheState(restored));
        Assert.Empty(await restored.Read(r => r.Peers(Cancel)));

        await s.BringsTheRow(restored, handshake.Answer);

        Assert.Equal((false, false), await FencedAndAlertedOnTheState(restored));
        var row = Assert.Single(await restored.Read(r => r.Peers(Cancel)));
        Assert.True(row.IsPeer);
        Assert.Equal(
            answeredSince ? (false, null, null) : (true, Current, 1),
            (row.LastSuccessAt is not null, row.LastSuccessAnsweredBy, row.LastReportedRuleVersion));
    }

    // "A refusal that another exchange or call has met meanwhile stands [...] until a later answer ends it, and while its fence stands the
    // transaction registers no peer." Here a completion's call meets it.
    // Catches: the refusal of a call left out of what the answer is compared with.
    [Fact]
    public async Task A_refusal_that_a_completions_call_met_since_the_handshake_stands_and_no_peer_is_registered()
    {
        await using var s = await ApartSites.Create(registered: false, holdsTheRow: false);
        await using var restored = await s.A.Backup();
        await restored.Site.RestoreBackup(new RestoreOptions(true, false, false) { Peer = DirectSite.SiteB }, null, Cancel);
        await s.Handshake(restored, s.Refuses(RefusalReason.Deregistered));
        var handshake = await s.Handshake(restored, s.ToB);
        Assert.Equal(ExchangeOutcome.Completed, handshake.Outcome);
        Assert.Equal((true, false), await FencedAndAlertedOnTheState(restored));
        await restored.Site.CompleteRestore(s.RefusesTheCall(RefusalReason.Deregistered), Cancel);
        Assert.Equal((true, true), await FencedAndAlertedOnTheState(restored));

        await s.BringsTheRow(restored, handshake.Answer);

        Assert.Equal((true, true), await FencedAndAlertedOnTheState(restored));
        Assert.Empty(await restored.Read(r => r.Peers(Cancel)));
    }

    // K-1, T-4 (decisions 146 (5) and 164 (1)): the row may leave the buffer in the transaction of a handshake, whose answer is judged
    // with it there. The peer's clock was an hour ahead when it wrote its row, which waits for that hour.
    // Catches: the answer of that handshake judged as without the row, so that the refusal stands until yet another exchange.
    [Theory]
    [InlineData(RefusalReason.Deregistered)]
    [InlineData(RefusalReason.NotRegistered)]
    public async Task The_handshake_in_whose_transaction_the_row_leaves_the_buffer_ends_the_refusal(RefusalReason reason)
    {
        await using var s = await ApartSites.Create(registered: true, holdsTheRow: false, ahead: TimeSpan.FromHours(1));
        await s.A.PullFrom(s.B);
        Assert.DoesNotContain(await s.A.Read(r => r.Sites(Cancel)), x => x.Id == DirectSite.SiteB);
        Assert.NotEmpty(await s.A.Read(r => r.Buffer(Cancel)));
        await s.Handshake(s.A, s.Refuses(reason));
        s.A.Clock.Advance(TimeSpan.FromHours(1));
        s.B.Clock.Advance(TimeSpan.FromHours(1));
        Assert.DoesNotContain(await s.A.Read(r => r.Sites(Cancel)), x => x.Id == DirectSite.SiteB);
        Assert.Equal(
            reason == RefusalReason.Deregistered ? (true, PeerError.Deregistered) : (false, PeerError.NotRegistered), await FenceAndError(s.A));

        Assert.Equal(ExchangeOutcome.Completed, (await s.Handshake(s.A, s.ToB)).Outcome);

        Assert.Contains(await s.A.Read(r => r.Sites(Cancel)), x => x.Id == DirectSite.SiteB);
        Assert.Equal((false, null), await FenceAndError(s.A));
    }

    // K-1: until the site holds the row, no answer "ends the alert of a refusal as not registered", and the answer to a call is none the less
    // one. Both calls of a restore are answered: the load's and a completion's.
    // Catches: the answer to a call credited to whoever gives it, where no row says which instance is current.
    [Fact]
    public async Task An_answer_to_a_call_without_the_row_ends_no_alert_of_a_refusal_as_not_registered()
    {
        await using var s = await ApartSites.Create(registered: true, holdsTheRow: false);
        await s.Handshake(s.A, s.Refuses(RefusalReason.NotRegistered));
        await using var restored = await s.A.Backup();
        var asked = 0;
        var link = new Beforehand<IncarnationsRequest>(s.AnswersTheCall(s.Older, s.OlderAsCurrent(5, 1)), () => Task.FromResult(asked++));

        await restored.Site.RestoreBackup(new RestoreOptions(true, false, false), link, Cancel);
        Assert.True(asked > 0);
        Assert.Equal((false, PeerError.NotRegistered), await FenceAndError(restored));

        asked = 0;
        await using var unanswered = await s.A.Backup();
        await unanswered.Site.RestoreBackup(new RestoreOptions(true, false, false), null, Cancel);
        await unanswered.Site.CompleteRestore(link, Cancel);
        Assert.True(asked > 0);
        Assert.Equal((false, PeerError.NotRegistered), await FenceAndError(unanswered));
    }

    // I-7: "an enabling knows none" to be an older one without the row, and where the check refuses it the site stays open isolated. The
    // site has heard from the current instance that the older one is retired, by which a restore would know it.
    // Catches: the enabling let through, as a restore is, on an answer of an instance that has pruned what the site needs.
    [Fact]
    public async Task An_enabling_without_the_row_is_refused_for_what_an_instance_known_to_a_restore_as_older_has_pruned()
    {
        await using var s = await ApartSites.Create(registered: true, holdsTheRow: false);
        await s.Handshake(s.A, s.Answers(Current, s.TheCurrent(), s.OlderAsRetired(5, 1, fence: 5)));
        await using var restored = await s.A.Backup();
        Assert.Equal(ServiceMode.OpenIsolated, (await restored.Site.RestoreBackup(new RestoreOptions(false, false, false), null, Cancel)).Mode);

        var progress = await restored.Site.EnableReplication(s.AnswersTheCall(s.Older, s.OlderAsCurrent(5, 4)), Cancel);

        Assert.Equal((true, null, ServiceMode.OpenIsolated), (progress.PrunedHistory, progress.Refusal, progress.Mode));
        var state = (await restored.Read(r => r.State(Cancel)))!;
        Assert.Equal((ServiceMode.OpenIsolated, RestorePhase.Open, true, DirectSite.SiteB), (state.Mode, state.RestorePhase, state.PrunedHistory, state.PrunedHistoryPeer));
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
