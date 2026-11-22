using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_13;

// Rule X-2, every write is atomic with a purge: for a write that is not itself a purge, the purge
// check and the write are atomic with the application of a purge of any entity in its scope or
// among its purge references. A local write with a purged entity in its scope, or a creation in or
// a move into a purged project, is refused, whether or not the rows remain, and keeps nothing; a
// replicated one is the no-op. With X-4: a project's expunge is one purge per page and document it
// holds, then the project's own, each in its own transaction, written only once the project holds
// nothing more at the issuing site.
// Cases: C-094 (X-2), C-095 (X-2), C-098 (X-2), C-110 (X-2, X-4). C-095 and C-098 are among the
// cases honest only with real concurrency: on SQLite their races interleave at transaction
// boundaries, and their phase 0 demonstration is the PostgreSQL run of package P0-19. C-110 is
// honest on both.
// Rule tests beyond the cases: on C-094, every kind of write to a purged page, and the order of
// refusals (read-only before purged, purged before invalid); on C-110, the refusal of a creation or
// a move after the expunge, and the shape of a project's expunge.
// The embedding-job clause of C-094 needs a derivation generation (P0-15) and is attached to C-087
// (X-9, X-2, D-4), a case of that package, at the end of this file. That the refused job is
// recorded as finished and not retried is phase 2, as C-094's phase cell says.
public sealed class PurgeAtomicityTests
{
    // ---- C-094 -----------------------------------------------------------------------------------

    // An editor saves a revision into page p after p was purged: by this site's own expunge, by a
    // purge received from the peer, or by a purge that reached this instance only in the seed it
    // was built from. The rows of p are gone in each, so an engine that judged validation first
    // would call the target absent; the purge check is first (finding H3), and the save is refused
    // as purged, naming p, keeping nothing.
    [CaseTheory("C-094", "X-2")]
    [InlineData("own expunge")]
    [InlineData("replicated purge")]
    [InlineData("seed")]
    public async Task C094_an_editor_saving_into_a_page_purged_while_it_was_open_is_refused_as_purged_though_the_pages_rows_are_gone(string howKnown)
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();

        var site = w.A;
        switch (howKnown)
        {
            case "own expunge":
                await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed at A"));
                break;
            case "replicated purge":
                await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page), "removed at B"));
                await w.Pull(w.A, w.B);
                break;
            default:
                await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page), "removed at B"));
                await w.Settle();
                var seeded = await w.SeedFrom(w.B, w.A);
                Assert.Equal(RestoreStep.Open, seeded.Step);
                site = seeded.Instance;
                break;
        }

        Assert.False((await w.Registers(site)).Pages.ContainsKey(page.Id), $"Setup: the page's rows are gone at {site}.");
        var logBefore = await w.Log(site);
        var registersBefore = await w.Registers(site);

        var refusal = (await w.Act(new AddRevision(site, w.Admin, page, first, "saved after the purge") { ThroughEditor = true }))
            .AssertRefused(RefusalKind.Purged);

        Assert.Equal(page, refusal.Entity);
        Assert.Equal(logBefore, await w.Log(site));
        Assert.Equal(registersBefore, await w.Registers(site));
    }

    // Every local write whose scope holds the purged page is refused as purged and names it: its
    // metadata, a revision through the API, its restore, its delete, a move of it, an attachment,
    // a write to an attachment of it, and a label assignment of it.
    [CaseTheory("C-094", "X-2")]
    [InlineData("update")]
    [InlineData("revision through the API")]
    [InlineData("restore")]
    [InlineData("delete")]
    [InlineData("move")]
    [InlineData("new attachment")]
    [InlineData("attachment delete")]
    [InlineData("label assignment")]
    public async Task C094_every_local_write_with_a_purged_page_in_its_scope_is_refused_as_purged_and_keeps_nothing(string write)
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "Bytes"))).Value;
        var label = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "x"))).Value;
        var other = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "other", "Other"))).Value;
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed at A"));
        var logBefore = await w.Log(w.A);

        var refusal = write switch
        {
            "update" => (await w.Act(new UpdatePage(w.A, w.Admin, page) { Title = "late" })).AssertRefused(RefusalKind.Purged),
            "revision through the API" => (await w.Act(new AddRevision(w.A, w.Admin, page, first, "late") { ThroughEditor = false })).AssertRefused(RefusalKind.Purged),
            "restore" => (await w.Act(new Restore(w.A, w.Admin, page))).AssertRefused(RefusalKind.Purged),
            "delete" => (await w.Act(new Delete(w.A, w.Admin, page))).AssertRefused(RefusalKind.Purged),
            "move" => (await w.Act(new Move(w.A, w.Admin, page, other))).AssertRefused(RefusalKind.Purged),
            "new attachment" => (await w.Act(new AddAttachment(w.A, w.Admin, page, "late.txt", "late bytes"))).AssertRefused(RefusalKind.Purged),
            "attachment delete" => (await w.Act(new Delete(w.A, w.Admin, attachment))).AssertRefused(RefusalKind.Purged),
            _ => (await w.Act(new SetMember(w.A, w.Admin, new Relation.LabelAssignment(label, page, true)))).AssertRefused(RefusalKind.Purged),
        };

        Assert.Equal(page, refusal.Entity);
        Assert.Equal(logBefore, await w.Log(w.A));
    }

    // When several refusals apply, read-only (here, a stopped instance) is given before purged.
    [CaseFact("C-094", "X-2")]
    public async Task C094_a_write_to_a_purged_page_at_a_stopped_instance_is_refused_as_read_only_before_purged()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed at A"));
        await w.StopInstance(w.A);

        (await w.Act(new AddRevision(w.A, w.Admin, page, first, "late"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.Stopped);
    }

    // When several refusals apply, purged is given before invalid. Page q is in project P, which A
    // sees as deleted, so a write to q is invalid there (P-6); a move of q into the purged P2 is
    // also refused as purged, by its purge reference, and purged is the refusal given.
    [CaseFact("C-094", "X-2")]
    public async Task C094_a_move_into_a_purged_project_of_a_page_in_a_deleted_project_is_refused_as_purged_before_invalid()
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var target = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "dest", "Destination"))).Value;
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(target), "removed at A"));
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, project));
        Assert.True((await w.Projections(w.A)).Projects[project.Id].IsDeleted, "Setup: A sees the page's project as deleted.");

        var refusal = (await w.Act(new Move(w.A, w.Admin, page, target))).AssertRefused(RefusalKind.Purged);
        Assert.Equal(target, refusal.Entity);
    }

    // ---- C-095 -----------------------------------------------------------------------------------

    // Each repetition makes a fresh page p at A, settles so that B holds it, and has B expunge it.
    // Then A saves a revision of p while A applies B's purge, pulled through that purge. If the save
    // commits first, the purge applied after it removes the revision and stubs its change; if the
    // purge is applied first, the save is refused. Either way no row of p and no copy of the saved
    // text is left at A. Nothing reaches A between the expunge and the race, since nothing moves
    // without a pull.
    [CaseFact("C-095", "X-2")]
    public async Task C095_a_local_save_raced_against_the_application_of_its_pages_purge_never_leaves_a_row_or_its_text_in_the_purged_page()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        var repetitions = new Dictionary<int, (EntityRef Page, ChangeRef Purge, string Marker)>();
        var refused = 0;
        var committedFirst = 0;

        var report = await w.Race<WriteOutcome<EntityRef>, DeliveryReport>(
            "a revision saved at A against A's application of B's purge of its page",
            async (world, repetition) =>
            {
                var created = (await world.ActAssertCommitted(new CreatePage(world.A, world.Admin, project, $"Page {repetition}", "Text"))).Value;
                await world.Settle();
                var purge = (await world.ActAssertCommitted(new Expunge(world.B, world.Admin, ExpungeTarget.Of(created.Page), "raced"))).Changes[0];
                var marker = Marker.Of($"C095-{repetition}");
                repetitions[repetition] = (created.Page, purge, marker);
                return new RacePair<WriteOutcome<EntityRef>, DeliveryReport>(
                    new AddRevision(world.A, world.Admin, created.Page, created.Revision, marker),
                    new Pull(world.A, world.B, new PullSelection.Through(purge)));
            },
            async (world, run) =>
            {
                var (page, purge, marker) = repetitions[run.Repetition];
                run.Second.AssertExchange(ExchangeResult.Completed);
                run.Second.Got(purge).AssertDisposition(ChangeDisposition.Applied, $"B's purge at A (schedule {run.Schedule})");
                if (run.First.IsCommitted)
                {
                    committedFirst++;
                    Assert.Equal(StoredForm.Stub, (await world.StoredChange(world.A, run.First.Changes[0]))?.Form);
                }
                else
                {
                    refused++;
                    Assert.Equal(page, run.First.AssertRefused(RefusalKind.Purged).Entity);
                }

                var registers = await world.Registers(world.A);
                Assert.False(registers.Pages.ContainsKey(page.Id), $"X-2: no row of the purged page is left at A (schedule {run.Schedule}).");
                Assert.DoesNotContain(registers.Revisions.Values, r => r.Owner == page);
                await world.AssertNoText(world.A, marker);
            });

        Assert.Equal(100, report.Runs.Count);

        // On the in-memory engine the scheduler draws the order from the race's fixed seed, so both
        // outcomes are certain to occur; on PostgreSQL the database decides the order, and package
        // P0-19 decides whether this assertion applies there.
        Assert.True(refused > 0 && committedFirst > 0, $"The race exercised one order only ({committedFirst} saves committed before the purge, {refused} refused after it).");
        await w.Settle();
        foreach (var (_, _, marker) in repetitions.Values)
        {
            await w.AssertNoTextAnywhere(marker);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-098 -----------------------------------------------------------------------------------

    // Each repetition makes a fresh page p at A, settles, and has B add a revision of it. Then A
    // applies B's revision, pulled through it, while an administrator at A expunges p. If the
    // revision is applied first, the purge removes it and stubs its change; if the purge is first,
    // the revision is a no-op stored as a stub. Either way no row and no payload of p is left at A.
    [CaseFact("C-098", "X-2")]
    public async Task C098_a_replicated_revision_applied_while_its_page_is_expunged_leaves_no_row_and_no_payload_of_the_page()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        var repetitions = new Dictionary<int, (EntityRef Page, ChangeRef Revision, string Marker)>();
        var appliedFirst = 0;
        var purgedFirst = 0;

        var report = await w.Race<DeliveryReport, WriteOutcome<ExpungeResult>>(
            "A applying B's revision against an expunge of its page at A",
            async (world, repetition) =>
            {
                var created = (await world.ActAssertCommitted(new CreatePage(world.A, world.Admin, project, $"Page {repetition}", "Text"))).Value;
                await world.Settle();
                var marker = Marker.Of($"C098-{repetition}");
                var revision = (await world.ActAssertCommitted(new AddRevision(world.B, world.Admin, created.Page, created.Revision, marker))).Last();
                repetitions[repetition] = (created.Page, revision, marker);
                return new RacePair<DeliveryReport, WriteOutcome<ExpungeResult>>(
                    new Pull(world.A, world.B, new PullSelection.Through(revision)),
                    new Expunge(world.A, world.Admin, ExpungeTarget.Of(created.Page), "raced"));
            },
            async (world, run) =>
            {
                var (page, revision, marker) = repetitions[run.Repetition];
                run.First.AssertExchange(ExchangeResult.Completed);
                Assert.Contains(page, run.Second.AssertCommitted("the expunge").Purged);
                var disposition = run.First.Got(revision)?.Disposition;
                if (disposition == ChangeDisposition.Applied)
                {
                    appliedFirst++;
                }
                else
                {
                    disposition.AssertDisposition(ChangeDisposition.NoOpPurged, $"B's revision at A, after the purge (schedule {run.Schedule})");
                    purgedFirst++;
                }

                var registers = await world.Registers(world.A);
                Assert.False(registers.Pages.ContainsKey(page.Id), $"X-2: no row of the purged page is left at A (schedule {run.Schedule}).");
                Assert.DoesNotContain(registers.Revisions.Values, r => r.Owner == page);
                Assert.Equal(StoredForm.Stub, (await world.StoredChange(world.A, revision))?.Form);
                await world.AssertNoText(world.A, marker);
            });

        Assert.Equal(100, report.Runs.Count);

        // On the in-memory engine the scheduler draws the order from the race's fixed seed, so both
        // outcomes are certain to occur; on PostgreSQL the database decides the order, and package
        // P0-19 decides whether this assertion applies there.
        Assert.True(appliedFirst > 0 && purgedFirst > 0, $"The race exercised one order only ({appliedFirst} revisions applied before the purge, {purgedFirst} after it).");
        await w.Settle();
        foreach (var (_, _, marker) in repetitions.Values)
        {
            await w.AssertNoTextAnywhere(marker);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-110 -----------------------------------------------------------------------------------

    // Each repetition makes a fresh project P holding one page, and races a page creation in P
    // against the expunge of P, both at A. The expunge purges each page it finds, then P, looking
    // again under the atomicity of X-2 until P holds nothing (X-4): a page created before it looks
    // for the last time is among its purges; one created after P's purge is refused. No orphan is
    // left at A, nor at B once it has pulled everything.
    [CaseFact("C-110", "X-2", "X-4")]
    public async Task C110_a_page_creation_raced_against_its_projects_expunge_is_refused_or_purged_with_the_project_and_leaves_no_orphan()
    {
        await using var w = await SpecWorld.TwoSites();
        var projects = new Dictionary<int, EntityRef>();
        var refused = 0;
        var purged = 0;

        var report = await w.Race<WriteOutcome<PageCreated>, WriteOutcome<ExpungeResult>>(
            "a page created in P against the expunge of P, at A",
            async (world, repetition) =>
            {
                var project = (await world.ActAssertCommitted(new CreateProject(world.A, world.Admin, $"race-{repetition}", $"Race {repetition}"))).Value;
                await world.ActAssertCommitted(new CreatePage(world.A, world.Admin, project, "Existing", "Text"));
                projects[repetition] = project;
                return new RacePair<WriteOutcome<PageCreated>, WriteOutcome<ExpungeResult>>(
                    new CreatePage(world.A, world.Admin, project, "Raced", "Text"),
                    new Expunge(world.A, world.Admin, ExpungeTarget.Of(project), "raced"));
            },
            async (world, run) =>
            {
                var project = projects[run.Repetition];
                var expunge = run.Second.AssertCommitted("the expunge");
                Assert.Equal(project, expunge.Purged[^1]);
                if (run.First.IsCommitted)
                {
                    purged++;
                    Assert.Contains(run.First.Value.Page, expunge.Purged);
                }
                else
                {
                    refused++;
                    Assert.Equal(project, run.First.AssertRefused(RefusalKind.Purged).Entity);
                }

                await AssertNothingLeftIn(world, world.A, project);
            });

        Assert.Equal(100, report.Runs.Count);

        // On the in-memory engine the scheduler draws the order from the race's fixed seed, so both
        // outcomes are certain to occur; on PostgreSQL the database decides the order, and package
        // P0-19 decides whether this assertion applies there.
        Assert.True(refused > 0 && purged > 0, $"The race exercised one order only ({purged} creations purged with the project, {refused} refused).");
        await w.Settle();
        Assert.Empty((await w.Report(w.B)).Orphaned);
        await w.AssertFreshOk(w.A, w.B);
    }

    // As above, with a move into P of a fresh page q of another project in place of a creation. A
    // move refused leaves q where it was; a move committed first puts q in P, and the expunge
    // purges it.
    [CaseFact("C-110", "X-2", "X-4")]
    public async Task C110_a_move_raced_against_the_expunge_of_its_destination_is_refused_or_purged_with_the_project_and_leaves_no_orphan()
    {
        await using var w = await SpecWorld.TwoSites();
        var origin = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "origin", "Origin"))).Value;
        var repetitions = new Dictionary<int, (EntityRef Project, EntityRef Page)>();
        var refused = 0;
        var purged = 0;

        var report = await w.Race<WriteOutcome<Done>, WriteOutcome<ExpungeResult>>(
            "a page moved into P against the expunge of P, at A",
            async (world, repetition) =>
            {
                var project = (await world.ActAssertCommitted(new CreateProject(world.A, world.Admin, $"race-{repetition}", $"Race {repetition}"))).Value;
                await world.ActAssertCommitted(new CreatePage(world.A, world.Admin, project, "Existing", "Text"));
                var page = (await world.ActAssertCommitted(new CreatePage(world.A, world.Admin, origin, $"Moved {repetition}", "Text"))).Value.Page;
                repetitions[repetition] = (project, page);
                return new RacePair<WriteOutcome<Done>, WriteOutcome<ExpungeResult>>(
                    new Move(world.A, world.Admin, page, project),
                    new Expunge(world.A, world.Admin, ExpungeTarget.Of(project), "raced"));
            },
            async (world, run) =>
            {
                var (project, page) = repetitions[run.Repetition];
                var expunge = run.Second.AssertCommitted("the expunge");
                Assert.Equal(project, expunge.Purged[^1]);
                var registers = await world.Registers(world.A);
                if (run.First.IsCommitted)
                {
                    purged++;
                    Assert.Contains(page, expunge.Purged);
                    Assert.False(registers.Pages.ContainsKey(page.Id), $"X-4: the page moved in is purged with the project (schedule {run.Schedule}).");
                }
                else
                {
                    refused++;
                    Assert.Equal(project, run.First.AssertRefused(RefusalKind.Purged).Entity);
                    Assert.Equal(origin, registers.Pages[page.Id].ProjectId.Value);
                }

                await AssertNothingLeftIn(world, world.A, project);
            });

        Assert.Equal(100, report.Runs.Count);

        // On the in-memory engine the scheduler draws the order from the race's fixed seed, so both
        // outcomes are certain to occur; on PostgreSQL the database decides the order, and package
        // P0-19 decides whether this assertion applies there.
        Assert.True(refused > 0 && purged > 0, $"The race exercised one order only ({purged} moves purged with the project, {refused} refused).");
        await w.Settle();
        Assert.Empty((await w.Report(w.B)).Orphaned);
        await w.AssertFreshOk(w.A, w.B);
    }

    // After a project's purge, at the site that issued it and at the peer it reached, a creation in
    // it or a move into it is refused as purged, naming the project: the project is a purge
    // reference of the write, and its rows are gone.
    [CaseTheory("C-110", "X-2")]
    [InlineData("page creation", "A")]
    [InlineData("page creation", "B")]
    [InlineData("document creation", "A")]
    [InlineData("document creation", "B")]
    [InlineData("page move", "A")]
    [InlineData("page move", "B")]
    [InlineData("document move", "A")]
    [InlineData("document move", "B")]
    public async Task C110_a_creation_in_or_a_move_into_a_purged_project_is_refused_as_purged_naming_the_project(string write, string siteName)
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Document", "file.txt", "Content"))).Value.Document;
        var target = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "dest", "Destination"))).Value;
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(target), "removed at A"));
        await w.Settle();
        var site = siteName == "A" ? w.A : w.B;
        var logBefore = await w.Log(site);

        var refusal = write switch
        {
            "page creation" => (await w.Act(new CreatePage(site, w.Admin, target, "Late", "Text"))).AssertRefused(RefusalKind.Purged),
            "document creation" => (await w.Act(new CreateDocument(site, w.Admin, target, "Late", "late.txt", "Content"))).AssertRefused(RefusalKind.Purged),
            "page move" => (await w.Act(new Move(site, w.Admin, page, target))).AssertRefused(RefusalKind.Purged),
            _ => (await w.Act(new Move(site, w.Admin, document, target))).AssertRefused(RefusalKind.Purged),
        };

        Assert.Equal(target, refusal.Entity);
        Assert.Equal(logBefore, await w.Log(site));
        Assert.Empty((await w.Report(site)).Orphaned);
    }

    // A project's expunge issues one purge per page and document it holds, each in a transaction of
    // its own, then the project's own last; each is an expunge, since the project's purge is.
    [CaseFact("C-110", "X-4")]
    public async Task C110_a_projects_expunge_purges_each_of_its_pages_and_documents_in_its_own_transaction_then_the_project_each_as_an_expunge()
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var child = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Child", "Text") { RequestedParent = page })).Value.Page;
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Document", "file.txt", "Content"))).Value.Document;
        var bystander = (await w.CreateProjectWithPageAssertCommitted(w.A, key: "other")).Page;
        await w.Settle();

        var expunge = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(project), "project removed"));

        var named = expunge.Value.Purged;
        Assert.Equal(project, named[^1]);
        Assert.Equal(new ValueSet<EntityRef>([page, child, document, project]), new ValueSet<EntityRef>(named));
        Assert.Equal(named.Count, named.Distinct().Count());
        var purges = new List<ChangeRef>();
        foreach (var change in expunge.Changes)
        {
            var envelope = (await w.StoredChange(w.A, change))!.Envelope;
            if (envelope.Operation == OperationKind.Purge)
            {
                purges.Add(change);
                Assert.Equal(named[purges.Count - 1], envelope.Entity);
            }
        }

        Assert.Equal(named.Count, purges.Count);
        for (var i = 1; i < purges.Count; i++)
        {
            Assert.True(purges[i - 1].Hlc < purges[i].Hlc, "X-4, T-2: each purge is applied in a transaction of its own, after the one before.");
            Assert.True(purges[i - 1].Coordinates.Sequence < purges[i].Coordinates.Sequence);
        }

        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            foreach (var entity in named)
            {
                var row = registers.PurgeSet[entity.Id];
                Assert.Equal(PurgeReason.Expunge, row.Reason);
                Assert.True(row.Expunged, $"X-4: the purge of {entity.Kind} is an expunge, as the project's is, at {site}.");
                Assert.Equal("project removed", row.Expunge!.Reason);
            }

            Assert.True(registers.Pages.ContainsKey(bystander.Id), $"X-4: a purge names what it removes; another project's page stays at {site}.");
            Assert.Empty((await w.Report(site)).Orphaned);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-087 (P0-15): the embedding-job clause of C-094 --------------------------------------

    // The ingestion and embedding jobs at A publish for a source (revision r1 of page p) after the
    // page or the revision alone was expunged there. Each job's write is refused as purged, naming
    // the purged entity of its scope, though the rows are gone, and keeps nothing.
    [CaseTheory("C-087", "X-2")]
    [InlineData("page")]
    [InlineData("revision")]
    public async Task C087_an_embedding_job_and_an_ingestion_job_publishing_for_a_purged_source_are_refused_as_purged(string purged)
    {
        await using var w = await SpecWorld.TwoSites();
        var space = (await w.ActAssertCommitted(new CreateEmbeddingSpace(
            w.A, w.Admin, new EmbeddingSpaceSpec(ModelBackend.Builtin, "model-file-hash", "settings", 4)))).Value;
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(
            w.A, w.Admin, new ModelProfileSpec("Embedding", ModelRole.Embedding, ModelBackend.Builtin, "model-file-hash") { EmbeddingSpace = space }))).Value;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 200, 400, 20)))).Value;
        await w.ActAssertCommitted(new SetGlobalSetting(w.A, w.Admin, SettingKeys.ActiveChunkingConfigurationId, configuration.Id.ToString()));
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var source = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "Second text"))).Value;
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var generation = (await w.ActAssertCommitted(new PublishGeneration(
            w.A, w.Jobs, source, page, 1, 1, configuration, new ValueList<string>(["first chunk", "second chunk"])))).Value.Generation;
        var target = purged == "page" ? page : source;
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(target), "removed at A"));
        var logBefore = await w.Log(w.A);

        var embeddings = (await w.Act(new PublishEmbeddings(w.A, w.Jobs, source, page, generation, space))).AssertRefused(RefusalKind.Purged);
        var ingestion = (await w.Act(new PublishGeneration(
            w.A, w.Jobs, source, page, 2, 1, configuration, new ValueList<string>(["first chunk", "second chunk"])))).AssertRefused(RefusalKind.Purged);

        Assert.Equal(target, embeddings.Entity);
        Assert.Equal(target, ingestion.Entity);
        Assert.Equal(logBefore, await w.Log(w.A));
    }

    /// <summary>Asserts that no page or document of the project is left at the instance, that the project is purged, and that nothing is orphaned there.</summary>
    private static async Task AssertNothingLeftIn(SpecWorld w, SiteRef site, EntityRef project)
    {
        var registers = await w.Registers(site);
        Assert.True(registers.PurgeSet.ContainsKey(project.Id), $"X-4: the project is purged at {site}.");
        Assert.DoesNotContain(registers.Pages.Values, p => p.ProjectId.Value == project);
        Assert.DoesNotContain(registers.Documents.Values, d => d.ProjectId.Value == project);
        Assert.Empty((await w.Report(site)).Orphaned);
    }
}
