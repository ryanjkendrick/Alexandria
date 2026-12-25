using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the fuzzer's long-run seeds of round eighteen showed and decision 75 settles (items M57 to M59). One test or a small group for each
// item, written from the rule's sentence. These run on the model alone, whichever implementation the run selects.
public sealed class DecisionSeventyFiveModelTests
{
    private const string Reason = "removed";

    // ---- M57: D-7, R-1, the contract on DeliveredChange --------------------------------------------------------------------------------------

    // "Replayed when it is an update whose HLC a field it writes already holds, the same write arriving again (R-1, D-7)" (the contract on DeliveredChange). A writes a row
    // and B holds the write; B is then given a copy of it at other coordinates with the same HLC, which alters nothing. It is recorded as replayed. The model knew the HLCs
    // of some kinds of row and not of these: a project's model policy entry, a profile's access entry and a global setting, and recorded the copy as superseded.
    [RuleTheory("D-7", "R-1")]
    [InlineData("ProjectModelPolicyEntry")]
    [InlineData("ModelProfileAccessEntry")]
    [InlineData("Setting created")]
    [InlineData("Setting updated")]
    public async Task M57_a_copy_of_a_write_whose_hlc_the_row_holds_is_replayed(string kind)
    {
        await using var w = await ModelWorld();
        var write = await WriteAtA(w, kind);
        await w.Settle();
        AssertSetup((await w.Disposition(w.B, write)) is { Kind: DispositionKind.Applied }, "the write applied at B");

        var copy = Assert.Single((await w.DeliverForged(w.B, write, new Forgery.OtherCoordinates())).Delivered);

        Assert.Equal(DispositionKind.Replayed, copy.Disposition?.Kind);
    }

    // The same, for kinds of row the model already read rightly; kept beside the others so that the list of kinds is whole. These pass before the change too.
    [RuleTheory("D-7", "R-1")]
    [InlineData("ProjectMembership")]
    [InlineData("ProjectModelPolicy")]
    [InlineData("ModelProfileAccess")]
    [InlineData("Principal")]
    [InlineData("Page")]
    public async Task M57_a_copy_of_a_write_whose_hlc_the_row_holds_is_replayed_for_the_kinds_already_read(string kind)
    {
        await using var w = await ModelWorld();
        var write = await WriteAtA(w, kind);
        await w.Settle();
        AssertSetup((await w.Disposition(w.B, write)) is { Kind: DispositionKind.Applied }, "the write applied at B");

        var copy = Assert.Single((await w.DeliverForged(w.B, write, new Forgery.OtherCoordinates())).Delivered);

        Assert.Equal(DispositionKind.Replayed, copy.Disposition?.Kind);
    }

    // ---- M58: D-5 (decision 75) -------------------------------------------------------------------------------------------------------------------

    // "A write of the site's own judges nothing in the buffer. Where the site itself creates the row a buffered change waits for, as it can a row with a derived identifier
    // (N-2), the change goes on waiting, and shows as it did, until the next exchange judges the buffer (T-4)" (D-5, decision 75). B writes a membership and then updates it;
    // A is given the update (a copy at other coordinates) before it holds the row, and the update waits for the row. A then writes the same membership itself, creating the
    // row, and then writes something else: the update still waits, shown as waiting for the row. The next exchange, a handshake, judges it: A's own write is the later, so
    // the update is superseded. The model released the update in A's own write's transaction, with no disposition recorded.
    [RuleFact("D-5", "D-1", "N-2")]
    public async Task M58_a_waiting_update_whose_row_the_site_creates_itself_waits_until_the_next_exchange()
    {
        await using var w = await ModelWorld();
        var m = await UpdateWaitingAtA(w);

        await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectMembership(m.Project, m.Principal, ProjectRole.Contributor)));

        AssertSetup((await w.Registers(w.A)).Relations.ContainsKey(m.Row.Id), "A to hold the row it wrote");
        await AssertShownWaitingForRow(w, m);

        await w.ActAssertCommitted(new UpdatePrincipal(w.A, w.Admin, m.Principal) { DisplayName = "renamed" });

        await AssertShownWaitingForRow(w, m);

        await w.Handshake(w.A, w.B);

        Assert.Equal(DispositionKind.Superseded, (await w.Disposition(w.A, m.Update))?.Kind);
        Assert.DoesNotContain((await w.Replication(w.A)).Buffer, e => e.Change.Id == m.Update.Id);
    }

    // The same with A's build lowered, before A's own write, to one that cannot read the update. A's write judges nothing: the update still shows as waiting for the row, and
    // no alert of an unknown change is raised. The next exchange judges it under the build A runs then, which cannot read it: it waits as unknown from then. The model judged
    // it in A's own write's transaction, and showed it as unknown, with the alert, from then.
    [RuleFact("D-5", "D-9", "N-2")]
    public async Task M58_a_waiting_update_whose_row_the_site_creates_itself_under_a_lowered_build_is_judged_at_the_next_exchange()
    {
        await using var w = await ModelWorld();
        var m = await UpdateWaitingAtA(w);
        await w.SetBuild(w.A, Builds.Unknown(EntityKind.ProjectMembership, OperationKind.SetMember));

        await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectMembership(m.Project, m.Principal, ProjectRole.Contributor)));

        AssertSetup((await w.Registers(w.A)).Relations.ContainsKey(m.Row.Id), "A to hold the row it wrote");
        await AssertShownWaitingForRow(w, m);

        await w.Handshake(w.A, w.B);

        Assert.Null(await w.Disposition(w.A, m.Update));
        (await w.Replication(w.A)).AssertBufferHolds(m.Update, BufferReason.UnknownOperation);
        Assert.Contains((await w.Report(w.A)).AssertAlertActive(AlertKind.BufferedUnknown).SelectMany(a => a.Changes), c => c.Id == m.Update.Id);
    }

    // ---- M59: T-4 (decision 75) -----------------------------------------------------------------------------------------------------------------

    // "That is a consequence and not a second check: the skew check reads the change's own physical time and nothing of its stream, so a change that claims a later sequence
    // and an earlier time than one held for skew, which no origin writes, passes it and goes on to the checks that follow" (T-4, decision 75). B expunges a page; its clock
    // is then set an hour ahead and it creates a project. A is given a copy of the creation at other coordinates, which is deferred for skew, and then a copy of the purge at
    // a later sequence of B's stream, with its own earlier HLC and an extra dependency that never arrives. The purge's copy passes the skew check, moves A's clock (T-3), and
    // waits for its missing dependency; the alert of changes deferred for skew does not list it. The model deferred it for skew because an earlier change of its stream was
    // held, did not move the clock, and listed it in the alert.
    [RuleFact("T-4", "T-3", "D-7")]
    public async Task M59_a_change_at_a_later_sequence_than_one_held_for_skew_passes_the_check_on_its_own_time()
    {
        await using var w = await ModelWorld();
        var (_, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var purge = (await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page), Reason))).Changes[0];
        AssertSetup((await w.StoredChange(w.B, purge))?.Envelope.Operation == OperationKind.Purge, "the expunge's first change to be its purge");
        await w.Skew(w.B, TimeSpan.FromHours(1));
        var ahead = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ahead", "ahead"))).Changes[0];
        AssertSetup((await w.Replication(w.A)).LastHlc < purge.Hlc, "A's clock behind the purge");

        var held = Assert.Single((await w.DeliverForged(w.A, ahead, new Forgery.OtherCoordinates())).Delivered);
        held.AssertBuffered(BufferReason.ClockSkew, "the copy of B's write from an hour ahead");
        var never = new EntityRef(EntityKind.Page, new EntityId(Guid.Parse("0193a5c0-0000-7000-8000-000000000075")));
        var copy = Assert.Single((await w.DeliverForged(w.A, purge, new Forgery.ExtraDependency(never))).Delivered);
        AssertSetup(
            copy.Change.Coordinates.Stream == held.Change.Coordinates.Stream && copy.Change.Coordinates.Sequence > held.Change.Coordinates.Sequence && copy.Change.Hlc < held.Change.Hlc,
            "the purge's copy at a later sequence of the stream than the change held for skew, with an earlier time");

        Assert.Equal(BufferReason.MissingDependencies, copy.Buffered);
        Assert.True(copy.MovedClock, "T-3: a change that passed the skew check moves the clock");
        Assert.Equal(purge.Hlc, (await w.Replication(w.A)).LastHlc);
        var entry = (await w.Replication(w.A)).AssertBufferHolds(copy.Change, BufferReason.MissingDependencies);
        Assert.Contains(never, entry.MissingDependencies);
        var deferred = (await w.Report(w.A)).AssertAlertActive(AlertKind.ClockSkewDeferred).SelectMany(a => a.Changes).ToList();
        Assert.Contains(deferred, c => c.Id == held.Change.Id);
        Assert.DoesNotContain(deferred, c => c.Id == copy.Change.Id);
    }

    // ---- M60: D-7, the contract on DeliveredChange (decision 75, second part) ----------------------------------------------------------------

    // "Superseded when it alters nothing and no field of the row holds its HLC" (the contract on DeliveredChange). B creates a project's model policy and then updates it;
    // A is given the update (a copy at other coordinates) before it holds the row, and it waits. A then sets the policy itself, creating the row; the next exchange, a
    // handshake, judges the update, whose HLC comes before that of every field A wrote: it is superseded, whichever site has the lower identifier. Where B had it, the
    // model let the update, joined first in HLC order, set the row's coordinates, which A's creation then lost to it by site, and recorded the update as applied.
    [RuleTheory("D-7", "N-3", "D-5")]
    [InlineData("B")]
    [InlineData("A")]
    public async Task M60_an_update_older_than_the_row_the_site_created_is_superseded_when_judged(string lowerSite)
    {
        await using var w = await ModelWorld(lowerSite);
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        await w.Settle();
        await w.ActAssertCommitted(new SetPolicy(w.B, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = true }));
        await w.ActAssertCommitted(new SetPolicy(w.B, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = false }));
        var update = (await w.Log(w.B)).Changes.Last(c => c.Envelope.EntityType == EntityKind.ProjectModelPolicy && c.Envelope.Operation == OperationKind.Update).Ref;
        var copy = Assert.Single((await w.DeliverForged(w.A, update, new Forgery.OtherCoordinates())).Delivered);
        copy.AssertBuffered(BufferReason.MissingDependencies, "B's update of the policy at A");
        var waiting = copy.Change;
        await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = true }));
        var origin = (await w.Registers(w.A)).ProjectModelPolicies[project.Id].Origin;
        AssertSetup(origin.Origin == IdOf("A", lowerSite), "the row created at A");

        await w.Handshake(w.A, w.B);

        Assert.Equal(DispositionKind.Superseded, (await w.Disposition(w.A, waiting))?.Kind);
        Assert.Equal(origin, (await w.Registers(w.A)).ProjectModelPolicies[project.Id].Origin);
    }

    // ---- M61: D-10 (decision 75, second part) -------------------------------------------------------------------------------------------------

    // "And a stub that a purge in the purge set accounts for is owed no report, so it joins none, though a purge that waits names another entity of its scope" (D-10,
    // decision 75). B#2 adds a revision and expunges it; B#1 takes the revision's change as a stub, and then its purge, which applies. B#1's wall clock is set back an
    // hour, A expunges the page, and B#1 takes A's purges, which wait for skew. Past the bound, A's report of skew at B#1 holds A's deferred purges and not the stub, and
    // no other report holds it. The model put the stub in A's report of skew, its purge of the page naming the stub's scope.
    [RuleFact("D-10", "X-2")]
    public async Task M61_a_stub_the_purge_set_accounts_for_joins_no_report()
    {
        await using var w = await ModelWorld("B");
        var (b2, page, revision, added) = await RevisionAddedAtB2(w);
        await w.ActAssertCommitted(new Expunge(b2, w.Admin, ExpungeTarget.Of(revision), Reason));
        await w.Settle();
        AssertSetup((await w.Disposition(w.B, added)) is { Kind: DispositionKind.NoOpStub }, "B#1 to hold the revision's change as a stub");
        AssertSetup((await w.Registers(w.B)).PurgeSet.ContainsKey(revision.Id), "the revision in B#1's purge set");
        await w.Clock(w.B, new ClockStep.JumpWallClock(TimeSpan.FromHours(-1)));
        await w.Elapse(TimeSpan.FromSeconds(120));
        var byA = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason));
        await w.Settle();
        (await w.Replication(w.B)).AssertBufferHolds(byA.Changes[0], BufferReason.ClockSkew);

        await w.Elapse(TimeSpan.FromSeconds(90000));

        var report = await w.Report(w.B);
        var skew = await AlertChanges(w, w.B, AlertKind.ClockSkewDeferred);
        Assert.Contains(skew[IdOf("A", "B")], c => c.Id == byA.Changes[0].Id);
        Assert.DoesNotContain(report.Alerts.Where(a => a.IsActive).SelectMany(a => a.Changes), c => c.Id == added.Id);
    }

    // ---- M62: D-10 (decision 75, second part) -------------------------------------------------------------------------------------------------

    // "Where more than one such purge waits, the stub is reported with one of them and with no other: the first in the order in which the buffer is taken (D-5), by site,
    // then incarnation, then sequence, whether that purge waits as unknown or for skew. Nothing is reported twice" (D-10, decision 75). B#1 holds the revision B#2 added
    // as a stub; B#2's purge of the revision and A's purge of the page then both wait for skew at B#1. Past the bound, the stub is in the report of skew of the origin
    // with the lower identifier and in no other. The model listed it in both origins' reports.
    [RuleTheory("D-10", "D-5", "X-2")]
    [InlineData("B")]
    [InlineData("A")]
    public async Task M62_a_stub_two_waiting_purges_name_is_reported_with_the_first_of_them_only(string lowerSite)
    {
        await using var w = await ModelWorld(lowerSite);
        var (b2, page, revision, added) = await RevisionAddedAtB2(w);
        await w.Clock(w.B, new ClockStep.JumpWallClock(TimeSpan.FromHours(-1)));
        await w.Elapse(TimeSpan.FromSeconds(120));
        var byB = await w.ActAssertCommitted(new Expunge(b2, w.Admin, ExpungeTarget.Of(revision), Reason));
        var byA = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason));
        await w.Settle();
        AssertSetup((await w.Disposition(w.B, added)) is { Kind: DispositionKind.NoOpStub }, "B#1 to hold the revision's change as a stub");
        (await w.Replication(w.B)).AssertBufferHolds(byB.Changes[0], BufferReason.ClockSkew);
        (await w.Replication(w.B)).AssertBufferHolds(byA.Changes[0], BufferReason.ClockSkew);

        await w.Elapse(TimeSpan.FromSeconds(90000));

        var (first, other) = (SpecWorld.LowSiteId, SpecWorld.HighSiteId);
        var skew = await AlertChanges(w, w.B, AlertKind.ClockSkewDeferred);
        Assert.Contains(skew[first], c => c.Id == added.Id);
        Assert.DoesNotContain(skew[other], c => c.Id == added.Id);
        Assert.Single((await w.Report(w.B)).Alerts, a => a.IsActive && a.Changes.Any(c => c.Id == added.Id));
    }

    // The same rule across the two kinds of waiting purge. A's build cannot read a purge of a revision. B adds a revision and expunges it, and then, its wall clock an
    // hour ahead, expunges the page. A takes the revision's change as a stub, the purge of the revision, which waits as unknown, and the purge of the page, which waits
    // for skew. Past the bound, the stub is reported with the purge of the revision, the first of the two in D-5's order (one stream, by sequence): in the report of
    // buffered unknown changes and not in B's report of skew. The model listed it in both.
    [RuleFact("D-10", "D-5", "X-2", "D-9")]
    public async Task M62_a_stub_named_by_an_unknown_purge_and_a_later_one_deferred_for_skew_is_reported_with_the_first()
    {
        await using var w = await ModelWorld();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var added = await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, first, "rev"));
        var revision = added.Value;
        var change = (await w.Log(w.B)).Changes.Single(c => c.Envelope.EntityType == EntityKind.PageRevision && added.Changes.Any(o => o.Id == c.Envelope.Id)).Ref;
        var ofRevision = (await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(revision), Reason))).Changes[0];
        await w.Skew(w.B, TimeSpan.FromHours(1));
        var ofPage = (await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page), Reason))).Changes[0];
        await w.SetBuild(w.A, Builds.Unknown(EntityKind.PageRevision, OperationKind.Purge));
        await w.Pull(w.A, w.B);
        AssertSetup((await w.Disposition(w.A, change)) is { Kind: DispositionKind.NoOpStub }, "A to hold the revision's change as a stub");
        (await w.Replication(w.A)).AssertBufferHolds(ofRevision, BufferReason.UnknownOperation);
        (await w.Replication(w.A)).AssertBufferHolds(ofPage, BufferReason.ClockSkew);

        await w.Elapse(TimeSpan.FromSeconds(90000));

        var report = await w.Report(w.A);
        Assert.Contains(report.AssertAlertActive(AlertKind.BufferedUnknown).SelectMany(a => a.Changes), c => c.Id == change.Id);
        Assert.DoesNotContain(report.AssertAlertActive(AlertKind.ClockSkewDeferred).SelectMany(a => a.Changes), c => c.Id == change.Id);
    }

    // "[Of a message held redacted] While a purge naming one of those entities waits in this site's buffer, the message is reported with that purge, and where more than
    // one waits, with the first of them, as a stub is" (D-10, decision 75; the lead's case c2). B#2 writes a message drawing on A's page; B#1's wall clock is set back an
    // hour; B#2 and A each expunge the page, and B#1 takes the message redacted and both purges, which wait for skew. Past the bound, the message is in the report of skew
    // of the origin with the lower identifier and in no other. The model listed it in both.
    [RuleTheory("D-10", "D-5", "X-7")]
    [InlineData("A")]
    [InlineData("B")]
    public async Task M62_a_message_held_redacted_that_two_waiting_purges_name_is_reported_with_the_first_of_them_only(string lowerSite)
    {
        await using var w = await ModelWorld(lowerSite);
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var b2 = await B2(w);
        var conversation = (await w.ActAssertCommitted(new CreateConversation(b2, w.Admin, ConversationKind.Documents))).Value;
        var message = await w.ActAssertCommitted(new AddMessage(b2, w.Admin, conversation, MessageRole.Assistant, Marker.Of("m62-message"))
        {
            PromptSources = new ValueList<PromptSource>([new PromptSource(first, page)]),
        });
        var creation = message.Last();
        await w.Clock(w.B, new ClockStep.JumpWallClock(TimeSpan.FromHours(-1)));
        await w.Elapse(TimeSpan.FromSeconds(120));
        var byB = await w.ActAssertCommitted(new Expunge(b2, w.Admin, ExpungeTarget.Of(page), Reason));
        var byA = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason));
        await w.Settle();
        AssertSetup((await w.Registers(w.B)).Messages.TryGetValue(message.Value.Id, out var held) && held.IsRedacted, "B#1 to hold the message redacted");
        (await w.Replication(w.B)).AssertBufferHolds(byB.Changes[0], BufferReason.ClockSkew);
        (await w.Replication(w.B)).AssertBufferHolds(byA.Changes[0], BufferReason.ClockSkew);

        await w.Elapse(TimeSpan.FromSeconds(90000));

        var skew = await AlertChanges(w, w.B, AlertKind.ClockSkewDeferred);
        Assert.Contains(skew[SpecWorld.LowSiteId], c => c.Id == creation.Id);
        Assert.DoesNotContain(skew[SpecWorld.HighSiteId], c => c.Id == creation.Id);
        Assert.Single((await w.Report(w.B)).Alerts, a => a.IsActive && a.Changes.Any(c => c.Id == creation.Id));
    }

    // "[Of a change that waits for a dependency] ... where more than one purge deferred for skew names it, it joins the report of one, the first in the order in which the
    // buffer is taken (D-5)" (D-10, decision 75; the lead's case c3). A writes a page, B#2 adds a revision to it, and B#1 takes that revision alone, which waits for the
    // page and its first revision. B#1's wall clock is set back an hour; B#2 and A each expunge the page, and both purges wait for skew at B#1. Past the bound, the
    // revision is in the report of skew of the origin with the lower identifier and in no other. The model listed it in both.
    [RuleTheory("D-10", "D-5", "D-1")]
    [InlineData("A")]
    [InlineData("B")]
    public async Task M62_a_change_waiting_for_what_two_purges_deferred_for_skew_name_joins_the_report_of_the_first(string lowerSite)
    {
        await using var w = await ModelWorld(lowerSite);
        var (b2, page, waiting) = await RevisionWaitingAtB1(w);
        await w.Clock(w.B, new ClockStep.JumpWallClock(TimeSpan.FromHours(-1)));
        await w.Elapse(TimeSpan.FromSeconds(120));
        var byB = await w.ActAssertCommitted(new Expunge(b2, w.Admin, ExpungeTarget.Of(page), Reason));
        var byA = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason));
        await w.Settle();
        (await w.Replication(w.B)).AssertBufferHolds(waiting, BufferReason.MissingDependencies);
        (await w.Replication(w.B)).AssertBufferHolds(byB.Changes[0], BufferReason.ClockSkew);
        (await w.Replication(w.B)).AssertBufferHolds(byA.Changes[0], BufferReason.ClockSkew);

        await w.Elapse(TimeSpan.FromSeconds(90000));

        var skew = await AlertChanges(w, w.B, AlertKind.ClockSkewDeferred);
        Assert.Contains(skew[SpecWorld.LowSiteId], c => c.Id == waiting.Id);
        Assert.DoesNotContain(skew[SpecWorld.HighSiteId], c => c.Id == waiting.Id);
        Assert.Single((await w.Report(w.B)).Alerts, a => a.IsActive && a.Changes.Any(c => c.Id == waiting.Id));
    }

    // "Where purges of both kinds name what it waits for, the report beside the unknown ones is the one made" (D-10, decision 75; the lead's case c4). As before, but A's
    // build implements a later removal version of a page, so its purge of the page waits at B#1 as unknown; B#2's waits for skew. Past the bound, whichever site has the
    // lower identifier, the revision is in the report beside the unknown purge and in no other: not in the report of buffered unknown changes, not in a report of skew.
    // The model listed it in B's report of skew as well.
    [RuleTheory("D-10", "D-5", "D-9")]
    [InlineData("A")]
    [InlineData("B")]
    public async Task M62_a_change_waiting_for_what_an_unknown_purge_and_one_deferred_for_skew_name_is_reported_beside_the_unknown_one(string lowerSite)
    {
        await using var w = await ModelWorld(lowerSite);
        var (b2, page, waiting) = await RevisionWaitingAtB1(w);
        await w.SetBuild(w.A, Builds.Removal(EntityKind.Page, 2));
        var byA = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason));
        await w.Clock(w.B, new ClockStep.JumpWallClock(TimeSpan.FromHours(-1)));
        await w.Elapse(TimeSpan.FromSeconds(120));
        var byB = await w.ActAssertCommitted(new Expunge(b2, w.Admin, ExpungeTarget.Of(page), Reason));
        await w.Settle();
        (await w.Replication(w.B)).AssertBufferHolds(waiting, BufferReason.MissingDependencies);
        (await w.Replication(w.B)).AssertBufferHolds(byA.Changes[0], BufferReason.UnknownOperation);
        (await w.Replication(w.B)).AssertBufferHolds(byB.Changes[0], BufferReason.ClockSkew);

        await w.Elapse(TimeSpan.FromSeconds(90000));

        var report = await w.Report(w.B);
        var beside = Assert.Single(report.Alerts, a => a.IsActive && a.Changes.Any(c => c.Id == waiting.Id));
        Assert.Equal(AlertKind.WaitingForUnknownPurge, beside.Kind);
        Assert.Contains(beside.Changes, c => c.Id == byA.Changes[0].Id);
    }

    // ---- M63: D-7, the row of decision 75 (decision 75, second part) -----------------------------------------------------------------------------

    // "An update released from the buffer whose HLC comes before that of the row's creation alters nothing and is recorded as superseded (D-7)" (decision 75), whatever the
    // kind of row. B creates a row that a site can create for itself (N-2: a directory principal; a row keyed by what it belongs to: a principal's credential, a profile's
    // access row, a global setting) and then updates it; A is given the update (a copy at other coordinates) before it holds the row, and it waits. A then creates the same
    // row itself; the next exchange, a handshake, judges the update, whose HLC comes before that of every field A's creation wrote: it is superseded, and the row keeps A's
    // values. For a directory principal the model looked the row up when it joined the update, first in HLC order, found none and threw. The other three kinds passed before
    // the change; they are kept here as the rest of the list the sweep of M63 went through.
    [RuleTheory("D-7", "N-2", "N-3", "D-5")]
    [InlineData("Principal", "B")]
    [InlineData("Principal", "A")]
    [InlineData("LocalCredential", "B")]
    [InlineData("LocalCredential", "A")]
    [InlineData("ModelProfileAccess", "B")]
    [InlineData("ModelProfileAccess", "A")]
    [InlineData("Setting", "B")]
    [InlineData("Setting", "A")]
    public async Task M63_an_update_older_than_the_row_the_site_created_is_superseded_whatever_the_kind_of_row(string kind, string lowerSite)
    {
        await using var w = await ModelWorld(lowerSite);
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(w.A, w.Admin, new ModelProfileSpec("Chat", ModelRole.Chat, ModelBackend.Builtin, "chat")))).Value;
        var user = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("user")))).Value;
        var first = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 200, 400, 20)))).Value;
        var second = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 300, 500, 30)))).Value;
        await w.Settle();
        var directory = new PrincipalSpec.DirectoryUser("idp", "realm", "m63", "at B");
        var key = SettingKeys.ActiveChunkingConfigurationId;

        // B creates the row and then updates it.
        var (entityKind, created) = kind switch
        {
            "Principal" => (EntityKind.Principal, (await w.ActAssertCommitted(new CreatePrincipal(w.B, w.Admin, directory))).Changes),
            "LocalCredential" => (EntityKind.LocalCredential, (await w.ActAssertCommitted(new SetCredential(w.B, w.Admin, user) { IsEnabled = true })).Changes),
            "ModelProfileAccess" => (EntityKind.ModelProfileAccess, (await w.ActAssertCommitted(new SetPolicy(w.B, w.Admin, new Policy.ModelProfileAccess(profile, true)))).Changes),
            "Setting" => (EntityKind.Setting, (await w.ActAssertCommitted(new SetGlobalSetting(w.B, w.Admin, key, Text(first)))).Changes),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
        var principal = kind == "Principal" ? (await w.Log(w.B)).Changes.Single(c => c.Envelope.EntityType == EntityKind.Principal && created.Any(o => o.Id == c.Envelope.Id)).Envelope.Entity : user;
        var updated = kind switch
        {
            "Principal" => await w.ActAssertCommitted(new UpdatePrincipal(w.B, w.Admin, principal) { DisplayName = "renamed at B" }),
            "LocalCredential" => await w.ActAssertCommitted(new SetCredential(w.B, w.Admin, user) { IsEnabled = false }),
            "ModelProfileAccess" => await w.ActAssertCommitted(new SetPolicy(w.B, w.Admin, new Policy.ModelProfileAccess(profile, false))),
            _ => await w.ActAssertCommitted(new SetGlobalSetting(w.B, w.Admin, key, Text(second))),
        };
        var update = (await w.Log(w.B)).Changes.Last(c => c.Envelope.EntityType == entityKind && updated.Changes.Any(o => o.Id == c.Envelope.Id));
        AssertSetup(update.Envelope.Operation == OperationKind.Update, "B's second write to be an update");

        // A is given the update before the row, and then creates the row itself.
        var copy = Assert.Single((await w.DeliverForged(w.A, update.Ref, new Forgery.OtherCoordinates())).Delivered);
        copy.AssertBuffered(BufferReason.MissingDependencies, "B's update at A, before the row");
        var createdAtA = kind switch
        {
            "Principal" => (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, directory with { DisplayName = "at A" }))).Changes,
            "LocalCredential" => (await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, user) { IsEnabled = true })).Changes,
            "ModelProfileAccess" => (await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ModelProfileAccess(profile, true)))).Changes,
            _ => (await w.ActAssertCommitted(new SetGlobalSetting(w.A, w.Admin, key, Text(first)))).Changes,
        };
        var creation = (await w.Log(w.A)).Changes.Single(c => c.Envelope.EntityType == entityKind && createdAtA.Any(o => o.Id == c.Envelope.Id)).Envelope;
        AssertSetup(creation.Operation == OperationKind.Create && creation.EntityId == update.Envelope.EntityId && creation.Hlc > copy.Change.Hlc, "A's own creation of the row, after the update");
        var before = await w.Registers(w.A);

        await w.Handshake(w.A, w.B);

        Assert.Equal(DispositionKind.Superseded, (await w.Disposition(w.A, copy.Change))?.Kind);
        var after = await w.Registers(w.A);
        switch (kind)
        {
            case "Principal":
                Assert.Equal(before.Principals[principal.Id], after.Principals[principal.Id]);
                Assert.Equal(creation.Coordinates, after.Principals[principal.Id].Origin);
                Assert.Equal("at A", after.Principals[principal.Id].DisplayName.Value);
                break;
            case "LocalCredential":
                Assert.Equal(before.Credentials[user.Id], after.Credentials[user.Id]);
                Assert.True(after.Credentials[user.Id].IsEnabled.Value);
                break;
            case "ModelProfileAccess":
                Assert.Equal(before.ModelProfileAccess[profile.Id], after.ModelProfileAccess[profile.Id]);
                Assert.True(after.ModelProfileAccess[profile.Id].IsRestricted.Value);
                break;
            default:
                Assert.Equal(before.Settings[key], after.Settings[key]);
                Assert.Equal(Text(first), after.Settings[key].Value);
                break;
        }

        static string Text(EntityRef configuration) => configuration.Id.Value.ToString("D");
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------------------------------------------

    /// <summary>B is backed up and restored beside its first instance, which goes on running degraded: the new instance, B#2.</summary>
    private static async Task<SiteRef> B2(SpecWorld w)
    {
        var backup = await w.TakeBackup(w.B);
        var b2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true })).Instance;
        AssertSetup(b2 != w.B, "B#2 beside B#1");
        return b2;
    }

    /// <summary>
    /// A creates a project, which both sites take, and B#2 is restored beside B#1. A then writes a page, which B#2 takes, and B#2 adds a revision to it; A takes the
    /// revision, and B#1 is given it alone, before the page, by a pull from A: it waits for the page and its first revision.
    /// </summary>
    private static async Task<(SiteRef B2, EntityRef Page, ChangeRef Waiting)> RevisionWaitingAtB1(SpecWorld w)
    {
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        await w.Settle();
        var b2 = await B2(w);
        var created = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "shape5"))).Value;
        await w.Pull(b2, w.A);
        var added = await w.ActAssertCommitted(new AddRevision(b2, w.Admin, created.Page, created.Revision, "rev7"));
        var change = (await w.Log(b2)).Changes.Single(c => c.Envelope.EntityType == EntityKind.PageRevision && added.Changes.Any(o => o.Id == c.Envelope.Id)).Ref;
        await w.Pull(w.A, b2);
        (await w.PullInOrder(w.B, w.A, change)).Got(change).AssertBuffered(BufferReason.MissingDependencies, "B#2's revision at B#1, before the page");
        return (b2, created.Page, change);
    }

    /// <summary>A write at A of one row of the named kind, and the change of that kind it logs.</summary>
    private static async Task<ChangeRef> WriteAtA(SpecWorld w, string kind)
    {
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(w.A, w.Admin, new ModelProfileSpec("Chat", ModelRole.Chat, ModelBackend.Builtin, "chat")))).Value;
        var principal = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("user")))).Value;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 200, 400, 20)))).Value;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "text"))).Value.Page;
        var (entityKind, written) = kind switch
        {
            "ProjectModelPolicyEntry" => (EntityKind.ProjectModelPolicyEntry, (await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectModelPolicyEntry(project, profile, true)))).Changes),
            "ModelProfileAccessEntry" => (EntityKind.ModelProfileAccessEntry, (await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ModelProfileAccessEntry(profile, principal, true)))).Changes),
            "ProjectMembership" => (EntityKind.ProjectMembership, (await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectMembership(project, principal, ProjectRole.Viewer)))).Changes),
            "Setting created" => (EntityKind.Setting, await Setting(configuration)),
            "Setting updated" => (EntityKind.Setting, await SettingTwice(configuration)),
            "ProjectModelPolicy" => (EntityKind.ProjectModelPolicy, (await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = true }))).Changes),
            "ModelProfileAccess" => (EntityKind.ModelProfileAccess, (await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ModelProfileAccess(profile, true)))).Changes),
            "Principal" => (EntityKind.Principal, (await w.ActAssertCommitted(new UpdatePrincipal(w.A, w.Admin, principal) { DisplayName = "renamed" })).Changes),
            "Page" => (EntityKind.Page, (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "renamed" })).Changes),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
        return (await w.Log(w.A)).Changes.Last(c => c.Envelope.EntityType == entityKind && written.Any(o => o.Id == c.Envelope.Id)).Ref;

        async Task<ValueList<ChangeRef>> Setting(EntityRef value) =>
            (await w.ActAssertCommitted(new SetGlobalSetting(w.A, w.Admin, SettingKeys.ActiveChunkingConfigurationId, value.Id.Value.ToString("D")))).Changes;

        async Task<ValueList<ChangeRef>> SettingTwice(EntityRef value)
        {
            var other = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 300, 500, 30)))).Value;
            await Setting(other);
            return await Setting(value);
        }
    }

    /// <summary>
    /// A creates a project and a principal, which B takes. B writes their membership, and then updates it; A is given a copy of the update at other coordinates before it
    /// holds the row, and the copy waits for the row.
    /// </summary>
    private static async Task<WaitingUpdate> UpdateWaitingAtA(SpecWorld w)
    {
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var principal = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("user")))).Value;
        await w.Settle();
        var row = (await w.ActAssertCommitted(new SetMember(w.B, w.Admin, new Relation.ProjectMembership(project, principal, ProjectRole.Viewer)))).Value;
        var updated = await w.ActAssertCommitted(new SetMember(w.B, w.Admin, new Relation.ProjectMembership(project, principal, ProjectRole.Editor)));
        var update = (await w.Log(w.B)).Changes.Last(c => c.Envelope.EntityType == EntityKind.ProjectMembership && updated.Changes.Any(o => o.Id == c.Envelope.Id)).Ref;
        var waiting = Assert.Single((await w.DeliverForged(w.A, update, new Forgery.OtherCoordinates())).Delivered);
        waiting.AssertBuffered(BufferReason.MissingDependencies, "B's update of the membership at A, before the row");
        AssertSetup(!(await w.Registers(w.A)).Relations.ContainsKey(row.Id), "A to hold no row of the membership");
        return new WaitingUpdate(project, principal, row, waiting.Change);
    }

    /// <summary>The update still shows at A as waiting for the row, as it was last judged, and no alert of an unknown change stands for it.</summary>
    private static async Task AssertShownWaitingForRow(SpecWorld w, WaitingUpdate m)
    {
        Assert.Null(await w.Disposition(w.A, m.Update));
        var entry = (await w.Replication(w.A)).AssertBufferHolds(m.Update, BufferReason.MissingDependencies);
        Assert.Equal(m.Row, Assert.Single(entry.MissingDependencies));
        Assert.DoesNotContain((await w.Report(w.A)).Alerts, a => a.Kind == AlertKind.BufferedUnknown && a.IsActive);
    }

    private sealed record WaitingUpdate(EntityRef Project, EntityRef Principal, EntityRef Row, ChangeRef Update);

    /// <summary>
    /// A creates a project with a page, which both sites take. B is backed up and restored beside its first instance, which goes on running; the new instance B#2 adds a
    /// revision to the page.
    /// </summary>
    private static async Task<(SiteRef B2, EntityRef Page, EntityRef Revision, ChangeRef Added)> RevisionAddedAtB2(SpecWorld w)
    {
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        var b2 = restored.Instance;
        AssertSetup(b2 != w.B, "B#2 beside B#1");
        var added = await w.ActAssertCommitted(new AddRevision(b2, w.Admin, page, first, "rev 6"));
        var log = (await w.Log(b2)).Changes;
        var change = log.Single(c => c.Envelope.EntityType == EntityKind.PageRevision && added.Changes.Any(o => o.Id == c.Envelope.Id)).Ref;
        return (b2, page, added.Value, change);
    }

    private static SiteId IdOf(string site, string lowerSite) => site == lowerSite ? SpecWorld.LowSiteId : SpecWorld.HighSiteId;

    /// <summary>The changes of every alert of a kind that <paramref name="site"/> shows, by the origin each names.</summary>
    private static async Task<Dictionary<SiteId, List<ChangeRef>>> AlertChanges(SpecWorld w, SiteRef site, AlertKind kind) =>
        (await w.Report(site)).Alerts.Where(a => a.Kind == kind && a.IsActive && a.Origin is not null)
            .GroupBy(a => a.Origin!.Value).ToDictionary(g => g.Key, g => g.SelectMany(a => a.Changes).ToList());

    /// <summary>Two sites on the model alone; with <paramref name="lowerSite"/>, the one ("A" or "B") with the lower identifier.</summary>
    private static async Task<SpecWorld> ModelWorld(string? lowerSite = null)
    {
        var spec = lowerSite is null ? WorldSpec.TwoSites : WorldSpec.TwoSites with
        {
            Sites = new ValueList<SiteSpec>([
                new SiteSpec("A") { Id = lowerSite == "A" ? SpecWorld.LowSiteId : SpecWorld.HighSiteId },
                new SiteSpec("B") { Id = lowerSite == "B" ? SpecWorld.LowSiteId : SpecWorld.HighSiteId }]),
        };
        return SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(spec, TestContext.Current.CancellationToken));
    }
}
