using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Protocol;
using Alexandria.Replication.Sites;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// The product's side of the fuzzer's fifteenth round of P0-17, by the numbers of its report and the
// lead's rulings.
public sealed class FuzzerRound15Tests
{
    private static readonly TimeSpan PastTheBound = TimeSpan.FromSeconds(61);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // P3, seed 268 (T-6, K-4; decision 63): the permission to run the override while replaying lifts
    // the refusal of maintenance and no other. A's clock runs two minutes ahead and A writes w; B#2,
    // restored rejoining and stopped, replays w and defers it for skew, so its restore is still
    // replaying. A then deregisters B, and B#2's next replay pull is refused as deregistered: the
    // refusal fences it (K-4) beneath its maintenance. The override at B#2 is refused for that cause,
    // and passes nothing. The instance is not left stuck: once A registers B again and an exchange
    // completes, the fence lifts and the override runs. Written against the contract only.
    [Fact]
    public async Task Finding_P3_s268_the_override_at_a_replaying_instance_whose_replay_pull_was_refused_as_deregistered_is_refused_for_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var (b2, ahead) = await ReplayingWithAChangeDeferredForSkew(w);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        (await w.Pull(b2, w.A)).AssertExchange(ExchangeResult.RefusedDeregistered);
        AssertSetup((await w.Replication(b2)).ReadOnly == ReadOnlyReason.Maintenance, "B#2 to show maintenance, the fence beneath it");

        var accepted = await w.Act(new AcceptSkew(b2, w.Admin, w.A));

        accepted.AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.DeregisteredByPeer);
        Assert.Contains((await w.Replication(b2)).Buffer, e => e.Change.Id == ahead.Id && e.Reason == BufferReason.ClockSkew);

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        (await w.Pull(b2, w.A)).AssertExchange(ExchangeResult.Completed);
        (await w.Act(new AcceptSkew(b2, w.Admin, w.A))).AssertCommitted("the override once the fence has lifted");
        Assert.Equal(ChangeDisposition.Applied, await w.Disposition(b2, ahead));
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(b2))).Step);
    }

    // P3, the same refusal met by the load's read-only incarnation call (K-4: "fenced by the refusal
    // from the moment it opens"; M17). A's clock runs two minutes ahead and A writes w, which B
    // defers for skew; B is backed up so, and A deregisters B. B#2, restored rejoining from that
    // backup and stopped with the operator's acknowledgement, meets the refusal at its call, adopts
    // with A out of reach, and holds w deferred as its backup did. The override is refused as
    // deregistered. Written against the contract only.
    [Fact]
    public async Task Finding_P3_the_override_at_a_restore_whose_incarnation_call_was_refused_as_deregistered_is_refused_for_it()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.Skew(w.A, TimeSpan.FromMinutes(2));
        var ahead = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "two minutes ahead" })).Last();
        (await w.Pull(w.B, w.A)).Got(ahead).AssertBuffered(BufferReason.ClockSkew, "A's write two minutes ahead, at B");
        var backup = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.Adopted && restored.Refusal is null, $"B#2 to adopt with A out of reach ({restored.Step})");
        var b2 = restored.Instance;
        AssertSetup((await w.Replication(b2)).Buffer.Any(e => e.Change.Id == ahead.Id && e.Reason == BufferReason.ClockSkew), "B#2 to hold w deferred for skew");

        var accepted = await w.Act(new AcceptSkew(b2, w.Admin, w.A));

        accepted.AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.DeregisteredByPeer);
        Assert.Contains((await w.Replication(b2)).Buffer, e => e.Change.Id == ahead.Id);
    }

    // P3, a cause the override did not pass over before the change, kept (I-8): a replaying
    // instance that learned in its replay that its incarnation is retired is fenced, and the
    // override is refused for it. B#2 is restored from B's backup, replays w and defers it; B#3 is
    // restored from the same backup beside it, adopts above B#2 and makes itself known to A; B#2's
    // next pull learns its incarnation retired. Written against the contract only.
    [Fact]
    public async Task Finding_P3_the_override_at_a_replaying_instance_whose_incarnation_is_retired_is_refused_for_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var (b2, _, backup) = await ReplayingWithBackup(w);
        var b3 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false })).Instance;
        await w.Pull(b3, w.A);
        await w.Pull(b2, w.A);
        AssertSetup(
            (await w.Act(new CompleteRestore(b2))).Refusal?.ReadOnlyReason == ReadOnlyReason.IncarnationRetired,
            "B#2 to have learned in its replay that its incarnation is retired");

        var accepted = await w.Act(new AcceptSkew(b2, w.Admin, w.A));

        accepted.AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.IncarnationRetired);
    }

    // P3, the guard of T-5, kept: it was judged after the permission before the change, and is now.
    // B#2 replays w and defers it; its wall clock then jumps five minutes ahead. Written against the
    // contract only.
    [Fact]
    public async Task Finding_P3_the_override_at_a_replaying_instance_whose_clock_jumped_is_refused_for_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var (b2, _) = await ReplayingWithAChangeDeferredForSkew(w);
        await w.Clock(b2, new ClockStep.JumpWallClock(TimeSpan.FromMinutes(5)));

        var accepted = await w.Act(new AcceptSkew(b2, w.Admin, w.A));

        accepted.AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockJumped);
    }

    // P3, an exhausted logical counter, kept: judged after the permission before the change, and
    // now. A's next stamp is made to take the largest logical counter at B's wall-clock millisecond;
    // A's clock then moves past the bound and A writes x. B's backup, restored rejoining and stopped,
    // adopts, replays: it applies the first, so that it cannot stamp in that millisecond, and defers
    // x for skew. The override is refused as the logical counter is exhausted, and passes nothing.
    [Fact]
    public async Task Finding_P3_the_override_at_a_replaying_instance_whose_logical_counter_is_exhausted_is_refused_for_it()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await b.PullFrom(a);
        await using var restored = await b.Backup();
        var incarnationA = (await a.Read(r => r.Counter(default)))!.Incarnation!.Value;
        var millisecond = Math.Max(a.Clock.GetUtcNow().ToUnixTimeMilliseconds(), b.Clock.GetUtcNow().ToUnixTimeMilliseconds());
        await a.Store.Transactions.Run(new SetClock(new Hlc(millisecond, uint.MaxValue - 1, DirectSite.SiteA, incarnationA)), Cancel);
        (await a.Site.CreateProject(admin, "p2", "ops", Cancel)).AssertCommitted();
        a.Clock.Advance(PastTheBound);
        (await a.Site.CreateProject(admin, "p3", "web", Cancel)).AssertCommitted();
        var progress = await restored.Site.RestoreBackup(new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: false, StopBeforeReplay: true), new DirectLink(a.Site, DirectSite.SiteB), Cancel);
        AssertSetup(progress is { Phase: RestorePhase.Adopted, Refusal: null }, $"the restore to adopt ({progress.Phase}, {progress.Refusal})");
        var replayed = await restored.PullFrom(a);
        AssertSetup(replayed.Delivered.Any(d => d.Buffered == BufferReason.ClockSkew), "x to be deferred for skew at the restored instance");
        AssertSetup((await restored.Read(r => r.Counter(default)))!.LastHlc?.Logical == uint.MaxValue, "the restored instance's logical counter to be exhausted");
        var buffered = (await restored.Read(r => r.Buffer(default))).Count;

        var accepted = await restored.Site.AcceptSkew(admin, DirectSite.SiteA, Cancel);

        Assert.Equal(WriteRefusal.ReadOnlyBecause(ReadOnlyCause.LogicalCounterExhausted), accepted.Refusal);
        Assert.Equal(buffered, (await restored.Read(r => r.Buffer(default))).Count);
    }

    // P4 (I-9; M18): an instance whose adoption was refused takes part in no exchange. B's operating
    // system does not report its clock synchronised; A writes x after B's backup; two hours pass and
    // A's clock is set an hour ahead. B#2, restored rejoining and stopped, is answered by A at its
    // call with a clock that does not agree: the adoption is refused as uncorroborated. B#2's pull
    // from A, A's pull from B#2 and a forged delivery to B#2 each find it out of reach, and B#2's log
    // is as loaded. Written against the contract only.
    [Fact]
    public async Task Finding_P4_an_instance_whose_adoption_was_refused_as_uncorroborated_takes_part_in_no_exchange()
    {
        var spec = WorldSpec.TwoSites with { Sites = new ValueList<SiteSpec>([new SiteSpec("A"), new SiteSpec("B") { OperatingSystemSynchronised = false }]) };
        await using var w = await SpecWorld.TwoSites(_ => spec);
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var x = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"))).Last();
        await w.Elapse(TimeSpan.FromHours(2));
        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromHours(1)));
        var loaded = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup(loaded.Refusal?.ReadOnlyReason == ReadOnlyReason.ClockUncorroborated, "the adoption to be refused as uncorroborated");
        var b2 = loaded.Instance;
        var log = (await w.Log(b2)).Changes;

        (await w.Pull(b2, w.A)).AssertExchange(ExchangeResult.Unreachable);
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Unreachable);
        (await w.DeliverForged(b2, x, new Forgery.OtherCoordinates())).AssertExchange(ExchangeResult.Unreachable);

        Assert.Equal(log, (await w.Log(b2)).Changes);
        Assert.Null(await w.StoredChange(b2, x));
    }

    // P4 for an adoption refused because the logical counter is exhausted (I-9, T-5; M18), driven
    // directly with A in reach: B applied a change at the largest logical counter of its wall-clock
    // millisecond, so the restore of its backup cannot stamp its adoption. A's clock then moves on
    // and A writes x. The restored instance's pull from A finds it out of reach before anything is
    // asked; A's pull from it is refused as by a site serving no one, which A takes as a peer out of
    // reach; and x delivered to it out of any stream is not received. Its log is as loaded.
    [Fact]
    public async Task Finding_P4_an_instance_whose_adoption_was_refused_for_an_exhausted_counter_takes_part_in_no_exchange()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        var incarnationA = (await a.Read(r => r.Counter(default)))!.Incarnation!.Value;
        await a.Store.Transactions.Run(new SetClock(new Hlc(DirectSite.Start.ToUnixTimeMilliseconds(), uint.MaxValue - 1, DirectSite.SiteA, incarnationA)), Cancel);
        (await a.Site.CreateProject(admin, "p2", "ops", Cancel)).AssertCommitted();
        await b.PullFrom(a);
        await using var restored = await b.Backup();
        var link = new DirectLink(a.Site, DirectSite.SiteB);
        var progress = await restored.Site.RestoreBackup(new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: true, StopBeforeReplay: true), link, Cancel);
        AssertSetup(progress.Refusal == WriteRefusal.ReadOnlyBecause(ReadOnlyCause.LogicalCounterExhausted), "the adoption to be refused, its counter exhausted");
        a.Clock.Advance(TimeSpan.FromMilliseconds(1));
        var x = await a.Site.CreateProject(admin, "p3", "web", Cancel);
        x.AssertCommitted();
        var log = await restored.Read(r => r.Changes(default));

        Assert.Equal(ExchangeOutcome.Unreachable, (await restored.PullFrom(a)).Outcome);
        Assert.Equal(ExchangeOutcome.Unreachable, (await a.PullFrom(restored)).Outcome);
        Assert.Equal(ExchangeOutcome.Unreachable, (await restored.Site.ReceiveOutOfStream(x.Changes[0], Cancel)).Outcome);

        Assert.Equal(log, await restored.Read(r => r.Changes(default)));
        Assert.Equal(RestorePhase.Loaded, (await restored.Read(r => r.State(default)))!.RestorePhase);
    }

    // P5 (M19's setup; a question, no change): B's backup is restored twice, B#2 isolated and B#3
    // rejoining beside it; B#3 makes itself known to A; two hours pass; A's clock is set an hour
    // ahead; B's machine does not report its clock synchronised. EnableReplication at B#2 finds at A
    // an incarnation of B adopted above its own, and adopts afresh (I-6). B#2 has run without a reboot
    // since its first adoption accepted its time, so the product judges the fresh adoption as any
    // write of that running instance (T-5: "Once a time is accepted, the flag is not read again until
    // the next reboot"): its clock is within the bound of the reference it holds, and the adoption is
    // made, whatever A's clock says. Written against the contract only.
    [Fact]
    public async Task Finding_P5_an_enable_that_adopts_afresh_at_an_instance_that_has_not_rebooted_is_judged_as_a_running_sites_write()
    {
        await using var w = await SpecWorld.TwoSites(_ => WithBUnsynchronised());
        var (b2, isolated) = await IsolatedBesideARejoinedRestore(w);
        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromHours(1)));

        var enabled = await w.Act(new EnableReplication(b2));

        Assert.Null(enabled.Refusal);
        Assert.NotNull(enabled.Incarnation);
        Assert.NotEqual(isolated, enabled.Incarnation!.Value);
        Assert.Equal(enabled.Incarnation.Value, (await w.Replication(b2)).CurrentIncarnation);
    }

    // P5, what an enable whose fresh adoption is refused leaves behind (no change): the same setup,
    // and B#2's wall clock jumps five minutes ahead before the enable, so that the guard refuses the
    // fresh adoption as it would any write there. The enable is refused for that cause; it changes
    // nothing: B#2 stays opened isolated under the incarnation it had, and a later completion
    // reports it opened isolated with no refusal.
    [Fact]
    public async Task Finding_P5_an_enable_whose_fresh_adoption_is_refused_changes_nothing()
    {
        await using var w = await SpecWorld.TwoSites(_ => WithBUnsynchronised());
        var (b2, isolated) = await IsolatedBesideARejoinedRestore(w);
        await w.Clock(b2, new ClockStep.JumpWallClock(TimeSpan.FromMinutes(5)));

        var enabled = await w.Act(new EnableReplication(b2));

        Assert.Equal(ReadOnlyReason.ClockJumped, enabled.Refusal?.ReadOnlyReason);
        Assert.Equal(RestoreStep.OpenIsolated, enabled.Step);
        Assert.Equal(isolated, enabled.Incarnation);
        var after = await w.Replication(b2);
        Assert.Equal((SiteMode.OpenIsolated, isolated), (after.Mode, after.CurrentIncarnation));
        var completed = await w.Act(new CompleteRestore(b2));
        Assert.Equal(RestoreStep.OpenIsolated, completed.Step);
        Assert.Null(completed.Refusal);
    }

    // P6 (I-9, I-7; the lead's addenda): a restore stopped by the pruned-history check after its
    // adoption takes part in no exchange. A writes x after its backup; both sites prune it past the
    // minimum age. A#2, restored rejoining and stopped, adopts while B still holds x; B then prunes
    // x, and A#2's replay pull meets the gap: the restore stops there. B writes y. A#2's pull from
    // B, B's pull from A#2 and y forged and delivered to A#2 each find it out of reach, and A#2's
    // log is as it was. A write there is refused as read-only, maintenance: the instance has
    // adopted, so the refusal of I-9 as not adopted is not the one it meets. Written against the
    // contract only.
    [Theory]
    [InlineData("pull")]
    [InlineData("pulled from")]
    [InlineData("forged delivery")]
    public async Task Finding_P6_a_restore_stopped_by_the_pruned_history_check_after_its_adoption_takes_part_in_no_exchange(string direction)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var x = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"))).Last();
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(91));
        await w.Settle();
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup(restored.Step == RestoreStep.Adopted && restored.Incarnation is not null, $"A#2 to adopt ({restored.Step})");
        var a2 = restored.Instance;
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == x.Id), "B to prune x");
        await w.Pull(a2, w.B);
        AssertSetup((await w.Act(new CompleteRestore(a2))).Step == RestoreStep.PrunedHistory, "A#2 to stop at the pruned-history check");
        var y = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "y", "Y"))).Last();
        var log = (await w.Log(a2)).Changes;

        var exchange = direction switch
        {
            "pull" => await w.Pull(a2, w.B),
            "pulled from" => await w.Pull(w.B, a2),
            _ => await w.DeliverForged(a2, y, new Forgery.OtherCoordinates()),
        };

        exchange.AssertExchange(ExchangeResult.Unreachable);
        Assert.Equal(log, (await w.Log(a2)).Changes);
        (await w.Act(new CreateProject(a2, w.Admin, "z", "Z"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.Maintenance);
    }

    // P7 (R-7, I-9, K-4; the contract: "Where the site may not write at that moment (its clock is
    // uncorroborated, it is fenced), it writes nothing then"): a restore that opens degraded while
    // fenced as deregistered does not write its own row again, stale as it is. B's backup is
    // restored rejoining, stopped, with the operator's acknowledgement; A refuses its call as
    // deregistered, so it adopts with A out of reach and is fenced from the moment it opens. Its
    // own row is then made stale as a replay could make it (a space served that this instance does
    // not serve), and the restore is completed with A out of reach: it opens degraded, writes
    // nothing, and its row stays as it was. Driven directly, since the contract cannot make the
    // row stale without a replay, which the refusal prevents.
    [Fact]
    public async Task Finding_P7_a_restore_that_opens_degraded_fenced_as_deregistered_does_not_write_its_own_row_again()
    {
        var (a, b, admin) = await DirectSite.CreatePair();
        await using var siteA = a;
        await using var siteB = b;
        await b.PullFrom(a);
        await using var restored = await b.Backup();
        var progress = await restored.Site.RestoreBackup(
            new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: true, StopBeforeReplay: true), new Refusing(b.Clock, RefusalReason.Deregistered), Cancel);
        AssertSetup(progress is { Phase: RestorePhase.Adopted, Refusal: null }, $"the restore to adopt ({progress.Phase}, {progress.Refusal})");
        var stale = new EntityId(Guid.Parse("5ace0000-0000-7000-8000-0000000000ea"));
        await restored.Store.Transactions.Run(new MakeOwnRowStale(DirectSite.SiteB, stale), Cancel);
        var log = await restored.Read(r => r.Changes(default));

        var completed = await restored.Site.CompleteRestore(new NoAnswer(), Cancel);

        AssertSetup(completed is { Phase: RestorePhase.Open, Mode: ServiceMode.OpenDegraded }, $"the restore to open degraded ({completed.Phase}, {completed.Mode})");
        Assert.Equal(WriteRefusal.ReadOnlyBecause(ReadOnlyCause.DeregisteredByPeer), (await restored.Site.CreateProject(admin, "p2", "ops", Cancel)).Refusal);
        Assert.Equal(log, await restored.Read(r => r.Changes(default)));
        Assert.Contains(stale, (await restored.Read(r => r.Find<SiteRow>(new EntityId(DirectSite.SiteB.Value), default)))!.ServedEmbeddingSpaces);
    }

    // B#2 restored isolated from B's backup, B#3 restored from it rejoining beside it, which has made
    // itself known to A; then two hours pass. Returns B#2 and the incarnation it adopted.
    private static async Task<(SiteRef B2, IncarnationId Isolated)> IsolatedBesideARejoinedRestore(SpecWorld w)
    {
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var b2 = await w.Restore(new RestoreBackup(backup) { Rejoin = false });
        AssertSetup(b2.Step == RestoreStep.OpenIsolated && b2.Incarnation is not null, $"B#2 to open isolated ({b2.Step})");
        await w.Elapse(TimeSpan.FromSeconds(1));
        var b3 = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(b3.Refusal is null && b3.Incarnation is not null, $"B#3 to adopt ({b3.Step})");
        await w.Pull(b3.Instance, w.A);
        AssertSetup(
            (await w.Replication(w.A)).Incarnations.Any(i => i.Incarnation == b3.Incarnation && i.IsCurrent),
            "A to know B#3's incarnation as B's current one");
        await w.Elapse(TimeSpan.FromHours(2));
        return (b2.Instance, b2.Incarnation!.Value);
    }

    private static WorldSpec WithBUnsynchronised() =>
        WorldSpec.TwoSites with { Sites = new ValueList<SiteSpec>([new SiteSpec("A"), new SiteSpec("B") { OperatingSystemSynchronised = false }]) };

    // A's clock runs two minutes ahead and A writes w; B#2, restored from B's backup rejoining and
    // stopped, replays w, defers it for skew, and is still replaying when completed.
    private static async Task<(SiteRef B2, ChangeRef Ahead)> ReplayingWithAChangeDeferredForSkew(SpecWorld w)
    {
        var (b2, ahead, _) = await ReplayingWithBackup(w);
        return (b2, ahead);
    }

    private static async Task<(SiteRef B2, ChangeRef Ahead, BackupRef Backup)> ReplayingWithBackup(SpecWorld w)
    {
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        await w.Skew(w.A, TimeSpan.FromMinutes(2));
        var ahead = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "two minutes ahead" })).Last();
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup(restored.Step == RestoreStep.Adopted, $"B#2 to adopt ({restored.Step})");
        var b2 = restored.Instance;
        (await w.Pull(b2, w.A)).Got(ahead).AssertBuffered(BufferReason.ClockSkew, "A's write two minutes ahead, replayed at B#2");
        AssertSetup((await w.Act(new CompleteRestore(b2))).Step == RestoreStep.Replaying, "B#2 to be still replaying");
        return (b2, ahead, backup);
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");

    private sealed class SetClock(Hlc hlc) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken) =>
            Task.FromResult(TransactionEnd<bool>.Committed(true, counter! with { LastHlc = hlc }));
    }

    // The site's own row made to say it serves a space this instance does not serve, as a write of an
    // earlier incarnation replayed into it would.
    private sealed class MakeOwnRowStale(SiteId site, EntityId space) : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            var own = (await writer.Find<SiteRow>(new EntityId(site.Value), cancellationToken))!;
            writer.Replace(own with { ServedEmbeddingSpaces = new ValueSet<EntityId>([.. own.ServedEmbeddingSpaces, space]) });
            return TransactionEnd<bool>.Committed(true, null);
        }
    }

    private sealed class NoAnswer : IPeerLink
    {
        public Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);
    }

    private sealed class Refusing(TimeProvider clock, RefusalReason reason) : IPeerLink
    {
        public Task<byte[]?> Send(byte[] request, CancellationToken cancellationToken) =>
            Task.FromResult<byte[]?>(new RefusedAnswer(clock.GetUtcNow(), reason).ToBytes());
    }
}
