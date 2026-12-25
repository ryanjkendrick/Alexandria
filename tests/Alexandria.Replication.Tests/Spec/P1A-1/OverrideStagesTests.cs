using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P1A_1.Forging;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// Case C-179 (T-6, X-4, T-4; decision 139): the override has two stages. One transaction raises the clock and writes
// the audit event; the changes it accepts are then judged in parts, a purge in a transaction of its own.
public sealed class OverrideStagesTests
{
    /// <summary>What A, an hour ahead, wrote and B holds deferred: a page's creation, another page's purge, and a later creation.</summary>
    private sealed record Deferred(ChangeRef First, ChangeRef Purge, ChangeRef Later, ValueList<ChangeRef> All);

    private static async Task<Deferred> DeferredAtB(SpecWorld w)
    {
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.Skew(w.A, TimeSpan.FromHours(1));
        var first = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "First", "Text"));
        var purge = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed at once"));
        var later = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Later", "Text"));
        await w.Pull(w.B, w.A);
        var all = new ValueList<ChangeRef>(first.Changes.Concat(purge.Changes).Concat(later.Changes));
        var held = await w.Replication(w.B);
        Assert.Equal(all.Count, held.Buffer.Count);
        Assert.All(all, c => held.AssertBufferHolds(c, BufferReason.ClockSkew));
        return new Deferred(
            await ChangeAbout(w, w.A, first.Changes, first.Value.Page), await ChangeAbout(w, w.A, purge.Changes, page),
            await ChangeAbout(w, w.A, later.Changes, later.Value.Page), all);
    }

    private static Interrupted<WriteOutcome<Done>> Overriding(SpecWorld w, Moment at, Interruption does) =>
        new(new AcceptSkew(w.B, w.Admin, w.A), w.B, at, does);

    // Catches: the event written with the last part, or after it, so that a stop leaves a raised clock, or applied
    // changes, with nothing to say why; the event stamped before the clock was raised; changes that are refused, or need
    // a second override, though the clock was raised for them; one transaction for all.
    [CaseFact("C-179", "T-6", "X-4", "T-4", Phase = "1A")]
    public async Task C179_a_stop_after_the_first_transaction_leaves_the_event_and_the_next_exchange_passes_the_changes_without_a_second_override()
    {
        await using var w = await SpecWorld.TwoSites();
        var deferred = await DeferredAtB(w);

        var stopped = await w.Act(Overriding(w, new Moment.OwnChange(), new Interruption.Stop()));

        Assert.Equal(MomentReached.BetweenTransactions, stopped.Moment);
        await w.StartInstance(w.B);
        var held = await w.Replication(w.B);
        Assert.All(deferred.All, c => held.AssertBufferHolds(c, BufferReason.ClockSkew));
        await AssertOneEventAboveAll(w, deferred);
        (await w.Report(w.B)).AssertAlertActive(AlertKind.SkewAccepted);

        // The next exchange, and in it the purge in a transaction of its own.
        var next = await w.Act(new Interrupted<DeliveryReport>(
            new Pull(w.B, w.A, new PullSelection.HandshakeOnly()), w.B, new Moment.Settled(deferred.First), new Interruption.Stop()));
        Assert.Equal(MomentReached.BetweenTransactions, next.Moment);
        await w.StartInstance(w.B);
        await AssertCommittedThroughTheFirst(w, deferred);

        (await w.Handshake(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await AssertAllPassed(w, deferred);
    }

    // Catches: an override that leaves its changes to the next exchange, or says that some are deferred where none is.
    [CaseFact("C-179", "T-6", "X-4", "T-4", Phase = "1A")]
    public async Task C179_without_a_stop_the_override_passes_all_of_them_at_once()
    {
        await using var w = await SpecWorld.TwoSites();
        var deferred = await DeferredAtB(w);

        var accepted = await w.ActAssertCommitted(new AcceptSkew(w.B, w.Admin, w.A));

        Assert.Equal(0L, accepted.StillDeferred);
        await AssertAllPassed(w, deferred);
        (await w.Report(w.B)).AssertAlertActive(AlertKind.SkewAccepted);
    }

    // The purge in the override's own judging.
    // Catches: the changes judged in one transaction after the event's.
    [CaseFact("C-179", "T-6", "X-4", Phase = "1A")]
    public async Task C179_the_override_judges_the_purge_in_a_transaction_of_its_own()
    {
        await using var w = await SpecWorld.TwoSites();
        var deferred = await DeferredAtB(w);

        var stopped = await w.Act(Overriding(w, new Moment.Settled(deferred.First), new Interruption.Stop()));

        Assert.Equal(MomentReached.BetweenTransactions, stopped.Moment);
        await w.StartInstance(w.B);
        await AssertCommittedThroughTheFirst(w, deferred);
        await w.Handshake(w.B, w.A);
        await AssertAllPassed(w, deferred);
    }

    // A part of the judging fails: the first of them, the purge, or one after it.
    // Catches: a failure of a later part that comes out as the override's refusal or as an exception, though the clock
    // was raised and the event stands; an answer that says nothing of what is still deferred, or counts what was
    // passed; the changes of the failed part counted as passed.
    [CaseTheory("C-179", "T-6", "X-4", "T-4", Phase = "1A")]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task C179_where_a_later_part_fails_the_answer_is_that_the_changes_were_accepted_and_how_many_are_still_deferred(int part)
    {
        await using var w = await SpecWorld.TwoSites();
        var deferred = await DeferredAtB(w);
        Moment at = part switch
        {
            0 => new Moment.OwnChange(),
            1 => new Moment.Settled(deferred.First),
            _ => new Moment.Settled(deferred.Purge),
        };

        var failed = await w.Act(Overriding(w, at, new Interruption.Failure()));

        Assert.Equal(MomentReached.BetweenTransactions, failed.Moment);
        Assert.True(failed.Answered, "T-6: the failure of a later part is not the override's own.");
        failed.Answer!.AssertCommitted("the override");
        var held = await w.Replication(w.B);
        Assert.Equal(held.Buffer.Count, failed.Answer!.StillDeferred);
        held.AssertBufferHolds(deferred.Later, BufferReason.ClockSkew);
        Assert.Equal(part < 2, held.BufferEntryOf(deferred.Purge) is not null);
        Assert.Equal(part < 1, held.BufferEntryOf(deferred.First) is not null);
        await AssertOneEventAboveAll(w, deferred);

        (await w.Handshake(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await AssertAllPassed(w, deferred);
    }

    private static async Task AssertCommittedThroughTheFirst(SpecWorld w, Deferred deferred)
    {
        (await w.Disposition(w.B, deferred.First)).AssertDisposition(ChangeDisposition.Applied, "the first creation");
        var held = await w.Replication(w.B);
        held.AssertBufferHolds(deferred.Purge, BufferReason.ClockSkew);
        held.AssertBufferHolds(deferred.Later, BufferReason.ClockSkew);
    }

    /// <summary>All were applied by one override, and its one event is stamped above them.</summary>
    private static async Task AssertAllPassed(SpecWorld w, Deferred deferred)
    {
        foreach (var change in deferred.All)
        {
            (await w.Disposition(w.B, change)).AssertDisposition(ChangeDisposition.Applied, "a change the override accepted");
        }

        (await w.Replication(w.B)).AssertBufferEmpty();
        await AssertOneEventAboveAll(w, deferred);
    }

    private static async Task AssertOneEventAboveAll(SpecWorld w, Deferred deferred)
    {
        var accepted = Assert.Single((await w.Registers(w.B)).AuditEvents, e => e.Value.Action == AuditActions.SkewAccepted);
        var written = Assert.Single((await w.Log(w.B)).Changes, c => c.Envelope.EntityId == accepted.Key);
        Assert.All(deferred.All, c => Assert.True(written.Ref.Hlc.CompareTo(c.Hlc) > 0, $"T-6: the event is stamped above {c}."));
    }
}
