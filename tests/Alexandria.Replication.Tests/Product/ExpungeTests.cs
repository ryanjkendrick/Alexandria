using System.Data.Common;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Sites;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Alexandria.Replication.Tests.Product;

// The expunge of X-7 as it is issued (X-4): a check, a series of transactions, one per purge, then
// its audit event. What a target the check accepted still is when its purge comes, whatever purge
// arrives meanwhile; what an expunge stopped part way keeps, audits and reports; what its check
// refuses; the order of its purges; what its audit event and the removal records name. And what a
// purge releases or re-projects in the transaction that applies it: a change waiting for the
// purged entity (D-2, D-5), the watermark of another stream whose change it took out of the
// buffer, and the liveness of the project whose content it removed (P-6).
public sealed class ExpungeTests
{
    private static readonly SiteId SiteA = new(Guid.Parse("0a000000-0000-0000-0000-0000000000ea"));
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // ---- What a target the check accepted still is --------------------------------------------

    // A holds page p with a second revision r and an attachment att, settled with B; B expunges p.
    // A expunges r and att while it applies B's purge of p. Where the purge of p comes between the
    // expunge's check and the purges of r and att, their rows are gone with p and neither is in the
    // purge set: each is still purged, from what its changes keep, adding it to the set and making
    // no stub row (X-6). In every interleaving the expunge commits both purges and its audit event.
    [Fact]
    public async Task An_expunge_of_a_revision_and_an_attachment_raced_against_their_pages_purge_commits_both_purges_and_its_audit_event()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        var repetitions = new Dictionary<int, (EntityRef Page, EntityRef Revision, EntityRef Attachment)>();
        var schedules = new HashSet<string>();

        var report = await w.Race<WriteOutcome<ExpungeResult>, DeliveryReport>(
            "an expunge of a revision and an attachment at A against A's application of B's purge of their page",
            async (world, repetition) =>
            {
                var created = (await world.ActAssertCommitted(new CreatePage(world.A, world.Admin, project, $"Page {repetition}", "Text"))).Value;
                var r = (await world.ActAssertCommitted(new AddRevision(world.A, world.Admin, created.Page, created.Revision, "second"))).Value;
                var att = (await world.ActAssertCommitted(new AddAttachment(world.A, world.Admin, created.Page, "file.txt", "bytes"))).Value;
                await world.Settle();
                var purge = (await world.ActAssertCommitted(new Expunge(world.B, world.Admin, ExpungeTarget.Of(created.Page), "page"))).Changes[0];
                repetitions[repetition] = (created.Page, r, att);
                return new RacePair<WriteOutcome<ExpungeResult>, DeliveryReport>(
                    new Expunge(world.A, world.Admin, ExpungeTarget.Of(r, att), "revision and attachment"),
                    new Pull(world.A, world.B, new PullSelection.Through(purge)));
            },
            async (world, run) =>
            {
                var (page, r, att) = repetitions[run.Repetition];
                schedules.Add(run.Schedule);
                var expunge = run.First.AssertCommitted($"the expunge (schedule {run.Schedule})");
                Assert.Equal(new[] { r, att }, expunge.Purged);
                var registers = await world.Registers(world.A);
                foreach (var entity in new[] { page, r, att })
                {
                    Assert.True(registers.PurgeSet.ContainsKey(entity.Id), $"X-1: {entity} is purged at A (schedule {run.Schedule}).");
                }

                Assert.False(registers.Pages.ContainsKey(page.Id));
                Assert.DoesNotContain(registers.Revisions.Values, v => v.Owner == page);
                Assert.DoesNotContain(registers.Attachments.Values, a => a.Page == page);
                var audit = Assert.Single(registers.AuditEvents.Values, a => a.Hlc == run.First.Hlc);
                Assert.Equal(AuditActions.Expunge, audit.Action);
                Assert.Null(audit.Target);
                Assert.Equal(3, run.First.Changes.Count);
                Assert.Equal(run.First.Hlc, run.First.Changes[^1].Hlc);
            },
            repetitions: 60);

        Assert.Equal(60, report.Runs.Count);
        Assert.True(schedules.Count > 1, "Setup: the race interleaved the two actions in more than one way.");
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- An expunge stopped part way ----------------------------------------------------------

    // An expunge of two pages stops after its first purge has committed: the clock jumps an hour
    // ahead as its second purge begins, and the guard refuses it (T-5). The first purge is final.
    // The audit event is written if the site accepts it: in one case the clock is put right as the
    // audit event begins, in the other it stays ahead. Either way the outcome carries the refusal
    // with the first purge and the changes committed, the audit event's when written, and no HLC;
    // and once the clock is right the same expunge issued again merges the first purge, purges the
    // second and is audited.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_expunge_stopped_after_a_purge_committed_keeps_and_reports_it_audits_it_when_it_may_and_issued_again_completes(bool auditAllowed)
    {
        await using var a = await Instance.Create();
        var admin = (await a.Site.Initialise(Cancel)).Administrator;
        var project = (await a.Site.CreateProject(admin, "ops", "Ops", Cancel)).AssertCommitted();
        var first = (await a.Site.CreatePage(admin, project.Id, "First", "Text", null, null, Cancel)).AssertCommitted().Page;
        var second = (await a.Site.CreatePage(admin, project.Id, "Second", "Text", null, null, Cancel)).AssertCommitted().Page;
        a.Clock.Advance(TimeSpan.FromSeconds(1));

        // The expunge's transactions: its check, the purge of the first page, the purge of the
        // second, its audit event.
        a.Transactions.At(3, () => a.Clock.JumpWall(TimeSpan.FromHours(1)));
        if (auditAllowed)
        {
            a.Transactions.At(4, () => a.Clock.JumpWall(-TimeSpan.FromHours(1)));
        }

        var stopped = await a.Site.Expunge(admin, [first, second], "removed", Cancel);

        Assert.Equal(WriteRefusal.ReadOnlyBecause(ReadOnlyCause.ClockJumped), stopped.Refusal);
        Assert.Null(stopped.Hlc);
        Assert.Equal(new[] { first }, stopped.Result);
        Assert.Equal((first, OperationKind.Purge), (stopped.Changes[0].Entity, stopped.Changes[0].Operation));
        var audits = await ExpungeAudits(a);
        if (auditAllowed)
        {
            Assert.Equal(2, stopped.Changes.Count);
            var audit = Assert.Single(audits);
            Assert.Equal(new EntityRef(EntityKind.AuditEvent, audit.Id), stopped.Changes[1].Entity);
            var details = CoreJson.Deserialize<AuditedExpunge>(audit.Details);
            Assert.Equal(new[] { first, second }, details.Targets);
            Assert.Equal(new[] { first }, details.Purged);
        }
        else
        {
            Assert.Single(stopped.Changes);
            Assert.Empty(audits);
            a.Clock.JumpWall(-TimeSpan.FromHours(1));
        }

        Assert.Equal(new[] { first }, (await a.Read(r => r.All<PurgedEntityRow>(default))).Select(p => p.Entity));
        Assert.NotNull(await a.Read(r => r.Find<PageRow>(second.Id, default)));

        var again = await a.Site.Expunge(admin, [first, second], "removed", Cancel);

        Assert.Equal(new[] { first, second }, again.AssertCommitted());
        Assert.Equal(
            new HashSet<EntityRef> { first, second },
            (await a.Read(r => r.All<PurgedEntityRow>(default))).Select(p => p.Entity).ToHashSet());
        Assert.Equal(auditAllowed ? 2 : 1, (await ExpungeAudits(a)).Count);
        Assert.Equal(EntityKind.AuditEvent, again.Changes[^1].Entity.Kind);
        var log = await a.Read(r => r.Changes(default));
        Assert.Equal(2, log.Count(c => c.Operation == OperationKind.Purge && c.EntityId == first.Id));
        Assert.Equal(1, log.Count(c => c.Operation == OperationKind.Purge && c.EntityId == second.Id));
    }

    // Through the site host and the engine: an expunge of three pages raced against a jump of its
    // site's clock. Where the jump comes before the check, the expunge is refused and keeps
    // nothing; between two purges, it is refused with the purges it committed, in order, each
    // stored and final, the pages after them untouched and its audit event refused with the rest;
    // after the audit event, it commits. Each repetition puts the clock right and issues the
    // previous expunge again, which completes.
    [Fact]
    public async Task An_expunge_raced_against_a_clock_jump_reports_what_it_committed_when_it_stops()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var targets = new Dictionary<int, EntityRef[]>();
        var partWay = 0;

        await w.Race<WriteOutcome<ExpungeResult>, Done>(
            "an expunge of three pages at A against a jump of A's clock",
            async (world, repetition) =>
            {
                if (repetition > 0)
                {
                    await world.Clock(world.A, new ClockStep.JumpWallClock(-TimeSpan.FromHours(1)));
                    var previous = targets[repetition - 1];
                    var completed = await world.ActAssertCommitted(new Expunge(world.A, world.Admin, ExpungeTarget.Of(previous), "again"));
                    Assert.Equal(previous, completed.Value.Purged);
                }

                var pages = new EntityRef[3];
                for (var i = 0; i < pages.Length; i++)
                {
                    pages[i] = (await world.ActAssertCommitted(new CreatePage(world.A, world.Admin, project, $"Page {repetition}.{i}", "Text"))).Value.Page;
                }

                targets[repetition] = pages;
                return new RacePair<WriteOutcome<ExpungeResult>, Done>(
                    new Expunge(world.A, world.Admin, ExpungeTarget.Of(pages), "raced"),
                    new ChangeClock(world.A, new ClockStep.JumpWallClock(TimeSpan.FromHours(1))));
            },
            async (world, run) =>
            {
                var outcome = run.First;
                var named = targets[run.Repetition];
                if (outcome.IsCommitted)
                {
                    Assert.Equal(named, outcome.Value.Purged);
                    return;
                }

                Assert.Equal(RefusalKind.ReadOnly, outcome.Refusal!.Kind);
                Assert.Equal(ReadOnlyReason.ClockJumped, outcome.Refusal.ReadOnlyReason);
                Assert.Null(outcome.Hlc);
                var registers = await world.Registers(world.A);
                if (outcome.Changes.Count == 0)
                {
                    Assert.Null(outcome.Result);
                    Assert.All(named, p => Assert.False(registers.PurgeSet.ContainsKey(p.Id)));
                    return;
                }

                partWay++;
                var purged = outcome.Result!.Purged;
                Assert.Equal(named.Take(purged.Count), purged);
                Assert.Equal(purged.Count, outcome.Changes.Count);
                Assert.Equal(outcome.Changes.Order(), outcome.Changes);
                var stored = new List<StoredChange>();
                foreach (var change in outcome.Changes)
                {
                    stored.Add(Assert.IsType<StoredChange>(await world.StoredChange(world.A, change)));
                }

                Assert.Equal(purged, stored.Select(s => new EntityRef(s.Envelope.EntityType, s.Envelope.EntityId)));
                Assert.All(stored, s => Assert.Equal(OperationKind.Purge, s.Envelope.Operation));
                Assert.All(purged, p => Assert.True(registers.PurgeSet.ContainsKey(p.Id)));
                Assert.All(named.Skip(purged.Count), p => Assert.True(registers.Pages.ContainsKey(p.Id)));
            },
            repetitions: 30);

        Assert.True(partWay > 0, "Setup: some expunge stopped after a purge had committed.");
        await w.Clock(w.A, new ClockStep.JumpWallClock(-TimeSpan.FromHours(1)));
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(targets[29]), "again"));
        await w.AssertFreshOk(w.A, w.B);
    }

    // X-6 at the origin: a revision, version or attachment whose page or document is purged here
    // already may still be expunged. Its row went with its owner's, so its purge finds what it names
    // in its changes: an attachment's page in their scope, a revision's or version's owner, edges,
    // HLC and coordinates in its stubbed creation. The purge adds it to the set with that stub,
    // removes nothing and makes no stub row, at A and at B, which receives it.
    [Theory]
    [InlineData("revision")]
    [InlineData("version")]
    [InlineData("attachment")]
    public async Task A_revision_version_or_attachment_whose_owner_is_purged_already_may_still_be_expunged(string kind)
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        EntityRef owner;
        EntityRef target;
        if (kind == "version")
        {
            var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Document", "file.txt", "Content"))).Value;
            owner = document.Document;
            target = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, owner, document.Version, "second") { FileName = "file.txt" })).Value;
        }
        else
        {
            var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"))).Value;
            owner = page.Page;
            target = kind == "revision"
                ? (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, owner, page.Revision, "second"))).Value
                : (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, owner, "file.txt", "bytes"))).Value;
        }

        await w.Settle();
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(owner), "owner"));
        await w.Pull(w.A, w.B);
        Assert.False((await w.Registers(w.A)).PurgeSet.ContainsKey(target.Id), "Setup: only the owner is purged at A.");

        var outcome = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(target), "target"));

        Assert.Equal(new[] { target }, outcome.Value.Purged);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            var record = registers.PurgeSet[target.Id];
            Assert.NotNull(record.Expunge);
            Assert.Equal(kind == "attachment" ? null : owner, record.Stub?.Graph.Owner);
            Assert.False(registers.Revisions.ContainsKey(target.Id), $"X-6: no stub row of {target} at {site}.");
            Assert.False(registers.Attachments.ContainsKey(target.Id));
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- The check and the order of the purges -------------------------------------------------

    // The check refuses the whole expunge when one named entity is not one this site can purge,
    // here one it never held, there the identifier of a page named as a document. An attachment
    // named with it, which would otherwise be purged first, is not purged: nothing is kept.
    [Theory]
    [InlineData("never held")]
    [InlineData("of another kind")]
    public async Task An_expunge_naming_an_entity_this_site_cannot_purge_is_refused_and_purges_nothing_it_names(string invalid)
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "bytes"))).Value;
        var named = invalid == "never held"
            ? new EntityRef(EntityKind.Page, new EntityId(Guid.Parse("01900000-0000-7000-8000-0000000000ee")))
            : new EntityRef(EntityKind.Document, page.Id);

        var outcome = await w.Act(new Expunge(w.A, w.Admin, ExpungeTarget.Of(attachment, named), "removed"));

        Assert.Equal(RefusalKind.Invalid, outcome.Refusal?.Kind);
        Assert.Empty(outcome.Changes);
        var registers = await w.Registers(w.A);
        Assert.Empty(registers.PurgeSet);
        Assert.True(registers.Attachments.ContainsKey(attachment.Id));
        Assert.DoesNotContain(registers.AuditEvents.Values, a => a.Action == AuditActions.Expunge);
    }

    // The reason is the one free text of an expunge's audit event (X-7): an expunge without one is
    // refused as invalid at its check, and keeps nothing.
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task An_expunge_without_a_reason_is_refused_as_invalid_and_keeps_nothing(string reason)
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);

        var outcome = await w.Act(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), reason));

        Assert.Equal(RefusalKind.Invalid, outcome.Refusal?.Kind);
        Assert.Empty(outcome.Changes);
        Assert.Empty((await w.Registers(w.A)).PurgeSet);
        Assert.True((await w.Registers(w.A)).Pages.ContainsKey(page.Id));
    }

    // Revisions, versions and attachments are purged first, then pages and documents, then
    // projects, so that each named entity has one purge, issued as named. Since a revision whose
    // page is purged may still be purged (X-6), naming a page with its revision succeeds in either
    // order whatever the order of the purges; what the order still decides is that the revision's
    // purge comes first, while its page lives, and that a page named with its project is purged
    // once, as named, and not again after the project's purge has taken it as content.
    [Theory]
    [InlineData("page, revision")]
    [InlineData("revision, page")]
    [InlineData("project, page")]
    [InlineData("page, project")]
    public async Task An_expunge_purges_each_named_entity_once_the_smaller_before_what_holds_them(string order)
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var revision = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "second"))).Value;
        var (named, expected) = order switch
        {
            "page, revision" => (new[] { page, revision }, new[] { revision, page }),
            "revision, page" => (new[] { revision, page }, new[] { revision, page }),
            "project, page" => (new[] { project, page }, new[] { page, project }),
            _ => (new[] { page, project }, new[] { page, project }),
        };

        var outcome = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(named), "removed"));

        Assert.Equal(expected, outcome.Value.Purged);
        var purges = (await w.Log(w.A)).Changes.Where(c => c.Envelope.Operation == OperationKind.Purge).ToList();
        Assert.Equal(expected, purges.Select(c => new EntityRef(c.Envelope.EntityType, c.Envelope.EntityId)));
        await w.Settle();
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- The audit event and the removal records -----------------------------------------------

    // The audit event of an expunge names its target when it names one entity, and none when it
    // names several.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task The_audit_event_of_an_expunge_targets_the_one_entity_it_names(int count)
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var documents = new List<EntityRef>();
        for (var i = 0; i < count; i++)
        {
            documents.Add((await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, $"Document {i}", "file.txt", "Content"))).Value.Document);
        }

        var outcome = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of([.. documents]), "removed"));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var audit = Assert.Single((await w.Registers(site)).AuditEvents.Values, a => a.Hlc == outcome.Hlc);
            Assert.Equal(AuditActions.Expunge, audit.Action);
            Assert.Equal(count == 1 ? documents[0] : null, audit.Target);
        }
    }

    // Every row a purge removes is recorded with the purge as its cause, naming the purged entity
    // (K-3): a page's row, its revisions, its attachment and its label assignment name the page; a
    // project's row and its membership name the project, while the rows of a page purged with it
    // name that page, whose purge is its own. At the site that issued the purges and at the one that
    // received them.
    [Fact]
    public async Task Each_row_a_purge_removes_is_recorded_with_the_purged_entity_as_its_cause()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var revision = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "second"))).Value;
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "bytes"))).Value;
        var label = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "Label"))).Value;
        var assignment = (await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.LabelAssignment(label, page, true)))).Value;
        var other = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "two", "Two"))).Value;
        var held = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, other, "Held", "Text"))).Value;
        var membership = (await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectMembership(other, w.Admin, Alexandria.Simulation.ProjectRole.Editor)))).Value;
        await w.Settle();

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "page"));
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(other), "project"));
        await w.Settle();

        var expected = new Dictionary<EntityRef, EntityRef>
        {
            [page] = page,
            [first] = page,
            [revision] = page,
            [attachment] = page,
            [assignment] = page,
            [other] = other,
            [membership] = other,
            [held.Page] = held.Page,
            [held.Revision] = held.Page,
        };
        foreach (var site in new[] { w.A, w.B })
        {
            var removals = (await w.Removals(site)).Where(r => r.Cause == RemovalKind.Purge).ToList();
            foreach (var (row, purged) in expected)
            {
                var removal = Assert.Single(removals, r => r.Row == row);
                Assert.True(purged == removal.PurgedEntity, $"K-3: at {site} the removal of {row} names {removal.PurgedEntity}, not {purged}.");
            }
        }
    }

    // ---- What a purge releases and re-projects -------------------------------------------------

    // A creates page p and its child c, then expunges p. B pulls through c: p's creation arrives
    // as a stub and creates nothing, so c waits for its parent. A later pull brings p's purge: the
    // purge set now holds p, which satisfies c's dependency (D-2), and c leaves the buffer applied in
    // that same pull, not at the next exchange (D-5).
    [Fact]
    public async Task A_change_waiting_for_an_entity_is_applied_in_the_pull_that_brings_the_entitys_purge()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        var parent = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Parent", "Text"));
        var child = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Child", "Text") { RequestedParent = parent.Value.Page });
        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(parent.Value.Page), "parent"))).Changes[0];

        var first = await w.PullInOrder(w.B, w.A, child.Changes[0]);
        first.Got(parent.Changes[0]).AssertDisposition(ChangeDisposition.NoOpStub, "p's creation, a stub at A");
        first.Got(child.Changes[0]).AssertBuffered(BufferReason.MissingDependencies, "c, waiting for p");

        var second = await w.PullInOrder(w.B, w.A, purge);

        second.Got(purge).AssertDisposition(ChangeDisposition.Applied, "p's purge");
        second.FromBufferOf(child.Changes[0]).AssertDisposition(ChangeDisposition.Applied, "c, released by p's purge");
        await w.Settle();
        (await w.Replication(w.B)).AssertBufferEmpty();
        await w.AssertFreshOk(w.A, w.B);
    }

    // B's build does not implement the creation of an attachment, so A's attachment on page p waits
    // at B as unknown (D-9) on A's stream. A is restored and rejoins, which retires that stream, and
    // the new instance expunges p. B applies the purge, received on the new stream, and the
    // attachment leaves the buffer as a no-op of the purge: the applied watermark of the retired
    // stream, which nothing else of the batch touched, reaches its received cursor (D-5).
    [Fact]
    public async Task A_purge_that_takes_a_change_of_another_stream_out_of_the_buffer_moves_that_streams_applied_watermark()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Attachment, OperationKind.Create));
        var attachment = await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "bytes"));
        (await w.Pull(w.B, w.A)).Got(attachment.Changes[0]).AssertBuffered(BufferReason.UnknownOperation, "the attachment at B");
        var retired = attachment.Changes[0].Coordinates.Stream;
        var restored = (await w.Restore(new RestoreBackup(backup) { Rejoin = true })).Instance;

        await w.ActAssertCommitted(new Expunge(restored, w.Admin, ExpungeTarget.Of(page), "page"));
        var pull = await w.Pull(w.B, restored);

        pull.FromBufferOf(attachment.Changes[0]).AssertDisposition(ChangeDisposition.NoOpPurged, "the attachment, taken out by p's purge");
        var replication = await w.Replication(w.B);
        replication.AssertBufferEmpty();
        var cursor = replication.CursorOf(retired)!;
        Assert.Equal(cursor.Received, cursor.Applied);
    }

    // P-6 through the removal of a row alone. A deletes project P while cut off from B, which
    // creates a page (or a document) in P. A receives the creation and nothing after it, so it holds
    // the page's row without its revision: unseen content of P. The page is then purged, by A
    // itself or by B, whose purge A receives with the revision as a stub. Its row is the only row
    // the purge removes at A, so its removal alone must recompute P, which has no unseen content
    // any more: at every step the stored projections equal their recomputation, at both sites.
    [Theory]
    [InlineData("page", "A")]
    [InlineData("page", "B")]
    [InlineData("document", "A")]
    [InlineData("document", "B")]
    public async Task A_purged_page_or_document_that_was_a_deleted_projects_only_unseen_content_recomputes_the_project(string kind, string purgedAt)
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, project));
        var (content, creation) = kind == "page"
            ? await CreatedIn(w, new CreatePage(w.B, w.Admin, project, "Unseen", "Text"), c => c.Page)
            : await CreatedIn(w, new CreateDocument(w.B, w.Admin, project, "Unseen", "file.txt", "Content"), c => c.Document);
        await w.Heal(w.A, w.B);

        await w.PullInOrder(w.A, w.B, creation);
        Assert.Equal(new ProjectProjection("ops", false, true, true), (await w.Projections(w.A)).Projects[project.Id]);
        await w.AssertProjectionsMatchRecomputation(w.A);

        if (purgedAt == "A")
        {
            await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(content), "removed"));
        }
        else
        {
            var purge = (await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(content), "removed"))).Changes[0];
            (await w.PullInOrder(w.A, w.B, purge)).Got(purge).AssertDisposition(ChangeDisposition.Applied, "the purge at A");
        }

        Assert.Equal(new ProjectProjection("ops", false, true, false), (await w.Projections(w.A)).Projects[project.Id]);
        await w.AssertProjectionsMatchRecomputation(w.A);
        await w.AssertProjectionsMatchRecomputation(w.B);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(new ProjectProjection("ops", false, true, false), (await w.Projections(site)).Projects[project.Id]);
            await w.AssertProjectionsMatchRecomputation(site);
        }

        await w.AssertFreshOk(w.A, w.B);

        static async Task<(EntityRef Content, ChangeRef Creation)> CreatedIn<T>(SpecWorld w, SiteWrite<T> write, Func<T, EntityRef> content)
        {
            var outcome = await w.ActAssertCommitted(write);
            return (content(outcome.Value), outcome.Changes[0]);
        }
    }

    private static async Task<List<AuditEventRow>> ExpungeAudits(Instance a) =>
        [.. (await a.Read(r => r.All<AuditEventRow>(default))).Where(e => e.Action == AuditActions.Expunge)];

    /// <summary>The details of an expunge's audit event.</summary>
    private sealed record AuditedExpunge(string Reason, IReadOnlyList<EntityRef> Targets, IReadOnlyList<EntityRef> Purged);

    /// <summary>One site on an in-memory database, driven directly, with a clock the test moves and a hook on its transactions.</summary>
    private sealed class Instance : IAsyncDisposable
    {
        private readonly SqliteConnection _keepAlive;

        private Instance(SqliteConnection keepAlive, EfSiteStore store, SiteService site, TestClock clock, TransactionHook transactions)
        {
            _keepAlive = keepAlive;
            Store = store;
            Site = site;
            Clock = clock;
            Transactions = transactions;
        }

        public EfSiteStore Store { get; }

        public SiteService Site { get; }

        public TestClock Clock { get; }

        public TransactionHook Transactions { get; }

        public static async Task<Instance> Create()
        {
            var connection = new SqliteConnectionStringBuilder
            {
                DataSource = "expunge-test-" + Path.GetRandomFileName(),
                Mode = SqliteOpenMode.Memory,
                Cache = SqliteCacheMode.Shared,
                Pooling = false,
            }.ToString();
            var keepAlive = new SqliteConnection(connection);
            await keepAlive.OpenAsync();
            var hook = new TransactionHook();
            var store = new EfSiteStore(new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, connection) { Interceptors = [hook] });
            var clock = new TestClock();
            var random = new TestRandom(7);
            var environment = new SiteEnvironment(SiteA, "A", clock, clock, clock, new Version7IdentifierSource(clock, random), random);
            return new Instance(keepAlive, store, new SiteService(environment, store), clock, hook);
        }

        public Task<T> Read<T>(Func<ISiteReader, Task<T>> read) => Store.Read(read, Cancel);

        public ValueTask DisposeAsync() => _keepAlive.DisposeAsync();
    }

    /// <summary>Runs an action as the n-th database transaction from now begins, before it takes the exclusion.</summary>
    private sealed class TransactionHook : DbTransactionInterceptor
    {
        private readonly Dictionary<int, Action> _at = [];
        private int _started;

        public void At(int nth, Action action) => _at[_started + nth] = action;

        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            Began();
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<DbTransaction> TransactionStarting(
            DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result)
        {
            Began();
            return result;
        }

        private void Began()
        {
            _started++;
            if (_at.Remove(_started, out var action))
            {
                action();
            }
        }
    }

    /// <summary>A wall clock, one boot's monotonic readings and the flag, moved only by the test.</summary>
    private sealed class TestClock : TimeProvider, IMonotonicClock, IClockSynchronisation
    {
        private DateTimeOffset _wall = Start;
        private TimeSpan _sinceBoot;

        public BootId CurrentBoot { get; } = new(Guid.Parse("b0000000-0000-0000-0000-0000000000ea"));

        public TimeSpan SinceBootIncludingSuspend => _sinceBoot;

        public TimeSpan SinceBootAwake => _sinceBoot;

        public bool IsSynchronised => true;

        public override DateTimeOffset GetUtcNow() => _wall;

        public void Advance(TimeSpan duration)
        {
            _wall += duration;
            _sinceBoot += duration;
        }

        public void JumpWall(TimeSpan offset) => _wall += offset;
    }

    private sealed class TestRandom(int seed) : IRandomSource
    {
        private readonly Random _random = new(seed);

        public void Fill(Span<byte> destination) => _random.NextBytes(destination);
    }
}
