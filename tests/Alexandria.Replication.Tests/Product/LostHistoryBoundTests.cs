using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// The reports of D-10 at the bound: each is raised one tick of running time past the bound and not
// one tick short of it, measured from when the change began to wait for what it waits for, or from
// when the stub was stored; and a stub whose purge waits in the buffer is reported with that purge.
public sealed class LostHistoryBoundTests
{
    private static readonly TimeSpan Bound = new ReplicationSettings().LostHistoryBound;
    private static readonly TimeSpan Tick = TimeSpan.FromTicks(1);
    private static readonly EntityRef NeverArrives = new(EntityKind.Page, new EntityId(Guid.Parse("0190a000-0000-7000-8000-00000000d10a")));
    private static readonly EntityRef HeadNeverArrives = new(EntityKind.PageRevision, new EntityId(Guid.Parse("0190a000-0000-7000-8000-00000000d10b")));

    // D-10 (pins the bound of lost history, in running time from the buffering, and its subjects):
    // a change waiting for a page that never arrives, after a day of running first.
    [Fact]
    public async Task A_change_waiting_for_a_missing_dependency_is_lost_history_one_tick_past_the_bound_and_not_one_tick_short()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        var x = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "x" })).Last();
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(1));
        var forged = Assert.Single((await w.DeliverForged(w.B, x, new Forgery.ExtraDependency(NeverArrives))).Delivered);
        forged.AssertBuffered(BufferReason.MissingDependencies, "setup: x again, waiting for a page that never arrives");

        await w.Elapse(w.B, Bound - Tick);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.LostHistory);

        await w.Elapse(w.B, Tick + Tick);
        var lost = (await w.Report(w.B)).AssertAlertActive(AlertKind.LostHistory);
        Assert.Equal(new HashSet<EntityRef> { NeverArrives }, lost.SelectMany(a => a.Subjects).ToHashSet());
        Assert.Equal(new HashSet<ChangeId> { forged.Change.Id }, lost.SelectMany(a => a.Changes).Select(c => c.Id).ToHashSet());
    }

    // D-10 for a delete (pins that a delete waiting for a head it observed is reported as any other
    // dependency): A's delete of p again, observing besides a revision that never arrives.
    [Fact]
    public async Task A_delete_waiting_for_a_head_it_observed_is_lost_history_past_the_bound()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        var delete = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, page))).Last();
        await w.Settle();
        var forged = Assert.Single((await w.DeliverForged(w.B, delete, new Forgery.ExtraDependency(HeadNeverArrives))).Delivered);
        forged.AssertBuffered(BufferReason.MissingDependencies, "setup: the delete again, observing a head that never arrives");

        await w.Elapse(w.B, Bound - Tick);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.LostHistory);

        await w.Elapse(w.B, Tick + Tick);
        var lost = (await w.Report(w.B)).AssertAlertActive(AlertKind.LostHistory);
        Assert.Contains(HeadNeverArrives, lost.SelectMany(a => a.Subjects));
        Assert.Contains(lost.SelectMany(a => a.Changes), c => c.Id == forged.Change.Id);
    }

    // D-10 (pins the report of a wait on a purge buffered as unknown, at the bound): the recipe of
    // C-101, r2 waiting for r1, whose purge B's build cannot apply.
    [Fact]
    public async Task A_change_waiting_for_an_entity_whose_purge_is_buffered_as_unknown_is_reported_with_it_one_tick_past_the_bound()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.SetBuild(w.A, Builds.Removal(EntityKind.PageRevision, 2));
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.Cut(w.A, w.B);
        var r1 = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "r1"));
        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(r1.Value), "removed"))).Changes[0];
        var r2 = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r1.Value, "r2"));
        await w.Heal(w.A, w.B);
        var pull = await w.Pull(w.B, w.A);
        pull.Got(r2.Changes[0]).AssertBuffered(BufferReason.MissingDependencies, "setup: r2 at B, waiting for r1");
        pull.Got(purge).AssertBuffered(BufferReason.UnknownOperation, "setup: the purge of removal version 2 at B");

        await w.Elapse(w.B, Bound - Tick);
        var before = await w.Report(w.B);
        before.AssertNoActiveAlert(AlertKind.WaitingForUnknownPurge);
        before.AssertNoActiveAlert(AlertKind.StubWithoutPurge);
        Assert.DoesNotContain(before.AssertAlertActive(AlertKind.BufferedUnknown).SelectMany(a => a.Changes), c => c.Id == r1.Changes[0].Id);

        await w.Elapse(w.B, Tick + Tick);
        var after = await w.Report(w.B);
        var waiting = after.AssertAlertActive(AlertKind.WaitingForUnknownPurge).SelectMany(a => a.Changes).Select(c => c.Id).ToHashSet();
        Assert.Equal(new HashSet<ChangeId> { r2.Changes[0].Id, purge.Id }, waiting);
        Assert.Contains(after.AssertAlertActive(AlertKind.BufferedUnknown).SelectMany(a => a.Changes), c => c.Id == r1.Changes[0].Id);
        after.AssertNoActiveAlert(AlertKind.LostHistory);
        after.AssertNoActiveAlert(AlertKind.StubWithoutPurge);
    }

    // D-10 (pins that a change waiting for an entity named by a purge deferred for skew joins that
    // purge's alert at the bound, and is not lost history; the review's F4): r1 and r2, its child,
    // at A; then A's clock runs two hours ahead and A expunges r1. B takes r2, which waits for r1,
    // whose creation came as a stub, and the purge, deferred for skew.
    [Fact]
    public async Task A_change_waiting_for_an_entity_whose_purge_is_deferred_for_skew_joins_its_alert_one_tick_past_the_bound()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.Cut(w.A, w.B);
        var r1 = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "r1"));
        var r2 = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r1.Value, "r2"));
        await w.Skew(w.A, TimeSpan.FromHours(2));
        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(r1.Value), "removed"))).Changes[0];
        await w.Heal(w.A, w.B);
        var pull = await w.Pull(w.B, w.A);
        pull.Got(r2.Changes[0]).AssertBuffered(BufferReason.MissingDependencies, "setup: r2 at B, waiting for r1");
        pull.Got(purge).AssertBuffered(BufferReason.ClockSkew, "setup: the purge of r1, two hours ahead");

        await w.Elapse(w.B, Bound - Tick);
        var before = await w.Report(w.B);
        before.AssertNoActiveAlert(AlertKind.LostHistory);
        var deferredBefore = before.AssertAlertActive(AlertKind.ClockSkewDeferred).SelectMany(a => a.Changes).Select(c => c.Id).ToHashSet();
        Assert.Contains(purge.Id, deferredBefore);
        Assert.DoesNotContain(r2.Changes[0].Id, deferredBefore);

        await w.Elapse(w.B, Tick + Tick);
        var after = await w.Report(w.B);
        after.AssertNoActiveAlert(AlertKind.LostHistory);
        after.AssertNoActiveAlert(AlertKind.WaitingForUnknownPurge);
        var deferredAfter = after.AssertAlertActive(AlertKind.ClockSkewDeferred).SelectMany(a => a.Changes).Select(c => c.Id).ToHashSet();
        Assert.Contains(purge.Id, deferredAfter);
        Assert.Contains(r2.Changes[0].Id, deferredAfter);
    }

    // D-10 (pins that a message held redacted, which a purge waiting for skew accounts for, joins that
    // purge's alert at the bound; the review's F5): m drew on p, written at A while apart from B; then
    // A's clock runs two hours ahead and A expunges p, which redacts m. B takes m redacted and the
    // purge, deferred for skew. One tick short of the bound the purge's alert does not name m's
    // change; one tick past, it does.
    [Fact]
    public async Task A_redaction_whose_expunge_is_deferred_for_skew_joins_its_alert_one_tick_past_the_bound()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        var m = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, "drew on p")
        {
            PromptSources = new ValueList<PromptSource>([new PromptSource(first, page)]),
        });
        await w.Skew(w.A, TimeSpan.FromHours(2));
        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed"))).Changes[0];
        await w.Heal(w.A, w.B);
        (await w.Pull(w.B, w.A)).Got(purge).AssertBuffered(BufferReason.ClockSkew, "setup: the expunge of p, two hours ahead");
        Assert.True((await w.Registers(w.B)).Messages[m.Value.Id].IsRedacted, "Setup: B holds m redacted.");

        await w.Elapse(w.B, Bound - Tick);
        var before = (await w.Report(w.B)).AssertAlertActive(AlertKind.ClockSkewDeferred).SelectMany(a => a.Changes).Select(c => c.Id).ToHashSet();
        Assert.Contains(purge.Id, before);
        Assert.DoesNotContain(m.Last().Id, before);

        await w.Elapse(w.B, Tick + Tick);
        var after = (await w.Report(w.B)).AssertAlertActive(AlertKind.ClockSkewDeferred).SelectMany(a => a.Changes).Select(c => c.Id).ToHashSet();
        Assert.Contains(purge.Id, after);
        Assert.Contains(m.Last().Id, after);
    }

    // Finding 154 (D-10, decision 57): "The bound runs from when the message was applied (K-2): one
    // that waits in the buffer, for skew or as unknown, is not held". B's build implements removal
    // version 2 for pages, which A's does not, and B's clock runs two hours ahead. B writes m, which
    // drew on page p, and expunges p, which redacts m. A takes m alone, redacted, and defers it for
    // skew. 31 days on, A settles with B: m leaves the buffer and is applied redacted, and B's
    // expunge waits at A as unknown. The alert of what waits as unknown names the expunge, and m's
    // change only once the bound has passed since m was applied: its month waiting for skew counts
    // for nothing.
    [Fact]
    public async Task A_redaction_applied_after_a_wait_for_skew_joins_the_alert_of_its_expunge_waiting_as_unknown_past_the_bound_from_its_application()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.SetBuild(w.B, Builds.Removal(EntityKind.Page, 2));
        var (m, purge) = await RedactedAtB(w, skewed: true);
        (await w.PullThrough(w.A, w.B, m.Last())).Got(m.Last()).AssertBuffered(BufferReason.ClockSkew, "setup: m at A, two hours ahead");

        await w.Elapse(TimeSpan.FromDays(31));
        await w.Settle();
        Assert.True((await w.Registers(w.A)).Messages[m.Value.Id].IsRedacted, "Setup: A holds m redacted.");
        (await w.Replication(w.A)).AssertBufferHolds(purge, BufferReason.UnknownOperation);

        var applied = (await w.Report(w.A)).AssertAlertActive(AlertKind.BufferedUnknown).SelectMany(a => a.Changes).Select(c => c.Id).ToHashSet();
        Assert.Contains(purge.Id, applied);
        Assert.DoesNotContain(m.Last().Id, applied);

        await w.Elapse(w.A, Bound - Tick);
        var before = await w.Report(w.A);
        Assert.DoesNotContain(m.Last().Id, before.AssertAlertActive(AlertKind.BufferedUnknown).SelectMany(a => a.Changes).Select(c => c.Id));
        before.AssertNoActiveAlert(AlertKind.RedactionWithoutExpunge);

        await w.Elapse(w.A, Tick + Tick);
        var after = await w.Report(w.A);
        var unknown = after.AssertAlertActive(AlertKind.BufferedUnknown).SelectMany(a => a.Changes).Select(c => c.Id).ToHashSet();
        Assert.Contains(purge.Id, unknown);
        Assert.Contains(m.Last().Id, unknown);
        after.AssertNoActiveAlert(AlertKind.RedactionWithoutExpunge);
    }

    // Finding 154's neighbour, the alert of a redaction of its own (D-10, decision 57): B writes m,
    // which drew on page p, and expunges p, which redacts m. A takes m alone, redacted, and it waits
    // there for skew, B's clock two hours ahead, or as unknown, A's build not reading a message. 31
    // days on, a handshake judges A's buffer again, A's build reading messages again, and m is applied
    // redacted, with no purge here, and none waiting, to account for it. The redaction is reported
    // one tick past the bound from m's application, and not at once.
    [Theory]
    [InlineData(BufferReason.ClockSkew)]
    [InlineData(BufferReason.UnknownOperation)]
    public async Task A_redaction_applied_after_a_wait_in_the_buffer_is_reported_one_tick_past_the_bound_from_its_application(BufferReason waited)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (m, _) = await RedactedAtB(w, skewed: waited == BufferReason.ClockSkew);
        if (waited == BufferReason.UnknownOperation)
        {
            await w.SetBuild(w.A, Builds.Unknown(EntityKind.Message, OperationKind.Create));
        }

        (await w.PullThrough(w.A, w.B, m.Last())).Got(m.Last()).AssertBuffered(waited, "setup: m at A, waiting");

        await w.Elapse(TimeSpan.FromDays(31));
        await w.SetBuild(w.A, SiteBuild.Current);
        (await w.Handshake(w.A, w.B)).FromBufferOf(m.Last()).AssertDisposition(ChangeDisposition.Applied, "m at A, judged again");
        var registers = await w.Registers(w.A);
        Assert.True(registers.Messages[m.Value.Id].IsRedacted, "Setup: A holds m redacted.");
        Assert.True(registers.PurgeSet.Count == 0 && (await w.Replication(w.A)).Buffer.Count == 0, "Setup: A holds no purge and nothing waits.");
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.RedactionWithoutExpunge);

        await w.Elapse(w.A, Bound - Tick);
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.RedactionWithoutExpunge);

        await w.Elapse(w.A, Tick + Tick);
        var redaction = (await w.Report(w.A)).AssertAlertActive(AlertKind.RedactionWithoutExpunge);
        Assert.Equal(new HashSet<ChangeId> { m.Last().Id }, redaction.SelectMany(a => a.Changes).Select(c => c.Id).ToHashSet());
    }

    // Finding 154's neighbour at a seeded site (D-10: "since it was stored (at a seeded site, since
    // the import, K-2)"): A writes a label, then m, which drew on page p, and expunges p. B, whose
    // build cannot read a label, takes m redacted and not the expunge; its seed of A's stream starts
    // before the label, so A, rebuilt from it, holds m redacted from the import and is sent m's
    // creation again. Ten hours after the import A#2 replays A's stream through m, which stores m's
    // change then and leaves the row as it is. The redaction is reported one tick past the bound from
    // the import, not from the storing of the change replayed.
    [Fact]
    public async Task A_redaction_a_seed_carried_is_measured_from_the_import_though_its_change_is_stored_later()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        await w.Settle();
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Label, OperationKind.Create));
        await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "waiting"));
        var m = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, "drew on p")
        {
            PromptSources = new ValueList<PromptSource>([new PromptSource(revision, page)]),
        });
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed"));
        (await w.PullThrough(w.B, w.A, m.Last())).Got(m.Last()).AssertDisposition(ChangeDisposition.Applied, "setup: m at B, sent redacted");
        Assert.True((await w.Registers(w.B)).Messages[m.Value.Id].IsRedacted, "Setup: B holds m redacted.");
        var seed = await w.ExportSeed(w.B);

        var seeded = await w.SeedFrom(seed, w.A, stop: true);
        Assert.Equal(RestoreStep.Adopted, seeded.Step);
        var a2 = seeded.Instance;
        Assert.True((await w.Registers(a2)).Messages[m.Value.Id].IsRedacted, "Setup: A#2 holds m redacted from the seed.");
        await w.Elapse(TimeSpan.FromHours(10));
        (await w.PullThrough(a2, w.B, m.Last())).Got(m.Last()).AssertDisposition(ChangeDisposition.Replayed, "m's creation at A#2, which holds it redacted");
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(a2, m.Last()))?.Form);

        await w.Elapse(a2, Bound - TimeSpan.FromHours(10) - Tick);
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.RedactionWithoutExpunge);

        await w.Elapse(a2, Tick + Tick);
        var redaction = (await w.Report(a2)).AssertAlertActive(AlertKind.RedactionWithoutExpunge);
        Assert.Equal(new HashSet<ChangeId> { m.Last().Id }, redaction.SelectMany(a => a.Changes).Select(c => c.Id).ToHashSet());
    }

    // D-10 (pins that the bound is exceeded, not reached; the review's D02): a change waiting for a
    // page that never arrives is not lost history at exactly the bound, and is a tick later.
    [Fact]
    public async Task A_change_waiting_for_exactly_the_bound_is_not_yet_lost_history()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        var x = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "x" })).Last();
        await w.Settle();
        var forged = Assert.Single((await w.DeliverForged(w.B, x, new Forgery.ExtraDependency(NeverArrives))).Delivered);
        forged.AssertBuffered(BufferReason.MissingDependencies, "setup: x again, waiting for a page that never arrives");

        await w.Elapse(w.B, Bound);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.LostHistory);
        await w.Elapse(w.B, Tick);
        (await w.Report(w.B)).AssertAlertActive(AlertKind.LostHistory);
    }

    // D-10 (pins that time deferred for skew does not count towards the bound; the review's D03): x
    // again, also waiting for a page that never arrives, is deferred for skew at B for 30 hours; B
    // accepts A's skew and it waits on for the page. The bound runs from then: no lost history for a
    // day, and lost history after.
    [Fact]
    public async Task The_bound_runs_from_when_a_change_began_to_wait_for_a_dependency_not_from_its_deferral_for_skew()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.Skew(w.A, TimeSpan.FromDays(3));
        var x = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "x" })).Last();
        var forged = Assert.Single((await w.DeliverForged(w.B, x, new Forgery.ExtraDependency(NeverArrives))).Delivered);
        forged.AssertBuffered(BufferReason.ClockSkew, "setup: x again, deferred for skew at B");
        await w.Elapse(TimeSpan.FromHours(30));
        Assert.True((await w.Act(new AcceptSkew(w.B, w.Admin, w.A))).IsCommitted, "Setup: B accepts A's skew.");
        Assert.Equal(BufferReason.MissingDependencies, (await w.Replication(w.B)).Buffer.Single(b => b.Change.Id == forged.Change.Id).Reason);

        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.LostHistory);
        await w.Elapse(TimeSpan.FromHours(23));
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.LostHistory);
        await w.Elapse(TimeSpan.FromHours(2));
        (await w.Report(w.B)).AssertAlertActive(AlertKind.LostHistory);
    }

    // D-10 for stubs (pins the bound from the storing of the stubs, in running time): the recipe of
    // C-116, the instance that served the stubs stopped for good.
    [Fact]
    public async Task Stubs_no_purge_accounts_for_are_reported_one_tick_past_the_bound_and_not_one_tick_short()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        var created = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"));
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(created.Value.Page), "removed"));
        await w.PullBatch(w.B, w.A, await w.CurrentStream(w.A), 2);
        await w.StopInstance(w.A);

        await w.Elapse(w.B, Bound - Tick);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.StubWithoutPurge);

        await w.Elapse(w.B, Tick + Tick);
        var stubs = (await w.Report(w.B)).AssertAlertActive(AlertKind.StubWithoutPurge);
        Assert.Equal(created.Changes.Select(c => c.Id).ToHashSet(), stubs.SelectMany(a => a.Changes).Select(c => c.Id).ToHashSet());
        Assert.Equal(new HashSet<EntityRef> { created.Value.Page, created.Value.Revision }, stubs.SelectMany(a => a.Subjects).ToHashSet());
    }

    // D-10 for stubs whose purge waits for skew (pins that they join that purge's alert at the bound,
    // and are never reported as unaccounted for meanwhile).
    [Fact]
    public async Task Stubs_whose_purge_is_deferred_for_skew_join_its_alert_one_tick_past_the_bound()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        await w.Skew(w.A, TimeSpan.FromHours(2));
        var created = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"));
        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(created.Value.Page), "removed"))).Changes[0];
        (await w.Pull(w.B, w.A)).Got(purge).AssertBuffered(BufferReason.ClockSkew, "setup: the purge, two hours ahead");

        var stubs = created.Changes.Select(c => c.Id).ToHashSet();
        await w.Elapse(w.B, Bound - Tick);
        var before = await w.Report(w.B);
        before.AssertNoActiveAlert(AlertKind.StubWithoutPurge);
        var deferredBefore = before.AssertAlertActive(AlertKind.ClockSkewDeferred).SelectMany(a => a.Changes).Select(c => c.Id).ToHashSet();
        Assert.Contains(purge.Id, deferredBefore);
        Assert.False(deferredBefore.Overlaps(stubs), "D-10: no stub is reported before the bound.");

        await w.Elapse(w.B, Tick + Tick);
        var after = await w.Report(w.B);
        after.AssertNoActiveAlert(AlertKind.StubWithoutPurge);
        var deferredAfter = after.AssertAlertActive(AlertKind.ClockSkewDeferred).SelectMany(a => a.Changes).Select(c => c.Id).ToHashSet();
        Assert.Contains(purge.Id, deferredAfter);
        Assert.True(deferredAfter.IsSupersetOf(stubs), "D-10: past the bound the stubs are reported with the purge that waits for skew.");
    }

    /// <summary>
    /// Page p and a conversation written at B and settled; then, B's clock two hours ahead where
    /// <paramref name="skewed"/>, message m at B drawing on p, and B's expunge of p, which redacts it.
    /// </summary>
    private static async Task<(WriteOutcome<EntityRef> Message, ChangeRef Expunge)> RedactedAtB(SpecWorld w, bool skewed)
    {
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.B);
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.B, w.Admin, ConversationKind.Documents))).Value;
        await w.Settle();
        if (skewed)
        {
            await w.Skew(w.B, TimeSpan.FromHours(2));
        }

        var m = await w.ActAssertCommitted(new AddMessage(w.B, w.Admin, conversation, MessageRole.Assistant, "drew on p")
        {
            PromptSources = new ValueList<PromptSource>([new PromptSource(revision, page)]),
        });
        var expunge = (await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page), "removed"))).Changes[0];
        Assert.True((await w.Registers(w.B)).Messages[m.Value.Id].IsRedacted, "Setup: B holds m redacted.");
        return (m, expunge);
    }
}
