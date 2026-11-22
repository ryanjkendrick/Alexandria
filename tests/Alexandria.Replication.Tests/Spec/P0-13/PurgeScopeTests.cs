using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_13;

// Rule X-9 (every change carries its purge scope, the row of the table its kind belongs to; a
// page's project is not in its scope; an audit event's scope is empty whatever it concerns), with
// X-2 (a change with any entity of its scope purged is a recorded no-op stored as a stub; a
// reference outside the scope is ineffective by projection, and content whose project is purged
// is orphaned) and X-4 (a purge names what it removes: an item that reaches a purged project
// afterwards was not named and is orphaned at both sites; a page moved out meanwhile was named and
// is purged at both).
// Cases: C-089 (X-9), C-090 (X-9, X-2), C-102 (X-2, X-9, X-4), C-042 (X-2, X-4).
// Rule tests beyond the cases: on C-089, a late change of every kind with a scope, after the purge
// of each entity of that scope; on C-090, the scope every change carries at its origin and at its
// peer, and that every stub is marked; on C-102, every other change of a purged project; on C-042,
// the two remedies of an orphan and a page moved out of a project expunged meanwhile.
// Two clauses need a derivation generation (P0-15) and are attached to C-087 (X-9, X-2, D-4), a
// case of that package: the derived data of an orphaned page (C-102), here, and the embedding job
// of a purged source (C-094), in PurgeAtomicityTests. The scope of a generation and of an embedding
// set is likewise not in the run of C-090, which writes nothing of P0-15.
public sealed class PurgeScopeTests
{
    // ---- C-089 -----------------------------------------------------------------------------------

    // During a partition A expunges page p, then writes an audit event about it, which commits:
    // an audit event's scope is empty. B writes an audit event about p and assigns a label to p. At
    // A both arrive after the purge: the audit event is applied, and the label assignment, whose
    // scope is p, is a no-op stored as a stub. At B the purge arrives after both: the audit event
    // stays whole, and the assignment's row is removed with p.
    [CaseFact("C-089", "X-9")]
    public async Task C089_an_audit_event_about_a_purged_page_is_stored_at_both_sites_and_a_late_label_assignment_of_it_is_a_no_op()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        var label = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "x"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed at A"));
        var local = await w.ActAssertCommitted(new WriteAuditEvent(w.A, w.Admin, AuditClass.Activity, "viewed") { Target = page });
        var remote = await w.ActAssertCommitted(new WriteAuditEvent(w.B, w.Admin, AuditClass.Activity, "viewed") { Target = page });
        var assignment = (await w.ActAssertCommitted(new SetMember(w.B, w.Admin, new Relation.LabelAssignment(label, page, true)))).Last();
        await w.Heal(w.A, w.B);
        await w.Settle();

        (await w.Disposition(w.A, remote.Last())).AssertDisposition(ChangeDisposition.Applied, "B's audit event about the purged page, at A");
        (await w.Disposition(w.B, local.Last())).AssertDisposition(ChangeDisposition.Applied, "A's audit event about the purged page, at B");
        (await w.Disposition(w.A, assignment)).AssertDisposition(ChangeDisposition.NoOpPurged, "B's label assignment of the purged page, at A");
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.Equal(page, registers.AuditEvents[local.Value.Id].Target);
            Assert.Equal(page, registers.AuditEvents[remote.Value.Id].Target);
            Assert.True(registers.Labels.ContainsKey(label.Id), $"X-9: a label has an empty scope and stays at {site}.");
            Assert.DoesNotContain(registers.Relations.Values, r => r.Subject == label && r.Object == page);
            Assert.Equal(StoredForm.Whole, (await w.StoredChange(site, remote.Last()))?.Form);
            Assert.Equal(StoredForm.Whole, (await w.StoredChange(site, local.Last()))?.Form);
            Assert.Equal(StoredForm.Stub, (await w.StoredChange(site, assignment))?.Form);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // For each kind of change whose scope holds two entities, the purge of either makes it a no-op
    // (a revision's of its page; an attachment's of its page or of itself); for each other kind,
    // the purge of the one entity its scope holds. The stub A stores carries the scope the table
    // gives the kind, so that it can be judged though the rows are gone.
    [CaseTheory("C-089", "X-9")]
    [InlineData("page metadata")]
    [InlineData("document metadata")]
    [InlineData("page revision")]
    [InlineData("document version")]
    [InlineData("attachment of a purged page")]
    [InlineData("attachment delete, its page purged")]
    [InlineData("attachment delete, the attachment purged")]
    [InlineData("label assignment of a purged document")]
    public async Task C089_a_late_change_is_a_no_op_when_any_entity_of_the_scope_the_table_gives_its_kind_is_purged(string late)
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Document", "file.txt", "Content"))).Value;
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "Bytes"))).Value;
        var label = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "x"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        var purged = late switch
        {
            "document metadata" or "document version" or "label assignment of a purged document" => document.Document,
            "attachment delete, the attachment purged" => attachment,
            _ => page,
        };
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(purged), "removed at A"));
        var (change, scope) = await WriteLate(w, late, page, first, document, attachment, label);
        Assert.Contains(purged, scope);
        await w.Heal(w.A, w.B);

        (await w.Pull(w.A, w.B)).Got(change).AssertDisposition(ChangeDisposition.NoOpPurged, $"B's late change ({late}) at A");
        var stub = (await w.StoredChange(w.A, change))!;
        Assert.Equal(StoredForm.Stub, stub.Form);
        Assert.Equal(scope, stub.Envelope.PurgeScope.Entities);
        await w.Settle();

        Assert.Equal(StoredForm.Stub, (await w.StoredChange(w.B, change))?.Form);
        if (purged == attachment)
        {
            foreach (var site in new[] { w.A, w.B })
            {
                var registers = await w.Registers(site);
                Assert.False(registers.Attachments.ContainsKey(attachment.Id), $"X-6: the attachment is purged at {site}.");
                Assert.True(registers.Pages.ContainsKey(page.Id), $"X-9: the attachment's purge leaves its page at {site}.");
            }
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-090 -----------------------------------------------------------------------------------

    [CaseFact("C-090", "X-9", "X-2")]
    public async Task C090_every_change_type_has_the_row_of_the_purge_scope_table_its_kind_belongs_to_the_log_has_a_stub_flag_and_no_column_is_undeclared()
    {
        await using var w = await SpecWorld.TwoSites();
        await WriteOneOfEachKind(w);
        await w.Settle();

        var model = await w.Model();
        var described = new HashSet<ChangeType>();
        foreach (var description in model.ChangeTypes)
        {
            Assert.True(description.Type.Entity.IsKnown, $"X-9: {description.Type} is of a kind the table of purge scopes does not name.");
            Assert.True(ExpectedRow(description.Type) == description.ScopeRow, $"X-9: {description.Type} belongs to the row {ExpectedRow(description.Type)}, not {description.ScopeRow}.");
            described.Add(description.Type);
        }

        foreach (var site in new[] { w.A, w.B })
        {
            foreach (var row in (await w.Log(site)).Changes)
            {
                Assert.True(described.Contains(row.Envelope.Type), $"X-9: {row.Envelope.Type}, written in this run, has no purge scope in the model.");
            }
        }

        Assert.Contains(model.Tables.SelectMany(t => t.Columns), c => c.Role == ColumnRole.StubFlag);
        Assert.Empty(model.Tables.Where(t => t.IsReplicated)
            .SelectMany(t => t.Columns.Where(c => c.Role == ColumnRole.Undeclared).Select(c => $"{t.Name}.{c.Name}")));
    }

    [CaseFact("C-090", "X-9")]
    public async Task C090_every_change_carries_the_purge_scope_of_its_kind_at_its_origin_and_at_its_peer()
    {
        await using var w = await SpecWorld.TwoSites();
        var expected = await WriteOneOfEachKind(w);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            foreach (var (change, scope) in expected)
            {
                var stored = await w.StoredChange(site, change);
                Assert.NotNull(stored);
                Assert.True(
                    scope.Equals(stored.Envelope.PurgeScope.Entities),
                    $"X-9: {stored.Envelope.Type} at {site} carries the scope {stored.Envelope.PurgeScope}, but its row of the table gives {scope}.");
            }
        }
    }

    // A run that stores stubs at both sites: B writes to page p while A edits and expunges it. A
    // records B's writes as no-ops and stubs its own; B records A's stubbed edit as a stub and
    // stubs its own writes when A's purge arrives.
    [CaseFact("C-090", "X-2")]
    public async Task C090_every_stored_stub_is_marked_as_one_every_no_op_is_stored_as_a_stub_and_no_purge_is_ever_a_stub()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "Bytes"));
        await w.Settle();
        await w.Cut(w.A, w.B);

        await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Title = "at B" });
        await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, first, "Text at B"));
        await w.ActAssertCommitted(new AddAttachment(w.B, w.Admin, page, "late.txt", "Bytes at B"));
        await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "at A" });
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed at A"));
        await w.Heal(w.A, w.B);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var stubs = 0;
            foreach (var row in (await w.Log(site)).Changes)
            {
                var envelope = row.Envelope;
                Assert.True((row.Form == StoredForm.Stub) == envelope.IsStub, $"X-2: the row of {envelope.Type} at {site} is stored as {row.Form} but marked IsStub={envelope.IsStub}.");
                if (envelope.Operation == OperationKind.Purge)
                {
                    Assert.Equal(StoredForm.Whole, row.Form);
                }

                if (row.Disposition?.Kind is DispositionKind.NoOpPurged or DispositionKind.NoOpStub)
                {
                    Assert.Equal(StoredForm.Stub, row.Form);
                }

                if (envelope.IsStub)
                {
                    stubs++;
                    Assert.Null(envelope.Payload);
                    Assert.Null(envelope.ActorId);
                    Assert.Empty(envelope.Dependencies);
                    Assert.Empty(envelope.BlobHashes);
                }
            }

            Assert.True(stubs > 0, $"Setup: the run stores stubs at {site}.");
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-102 -----------------------------------------------------------------------------------

    // During a partition A expunges the empty project P2 while B moves page p into it and makes a
    // principal a member of it. P2's purge named nothing that p's move brought, so p is orphaned at
    // both sites (X-4, X-2). The membership's scope is P2: a no-op at A, and removed with P2 at B.
    // A page's project is not in its scope (X-9), so later edits of the orphan, made at either
    // site, apply at both.
    [CaseFact("C-102", "X-2", "X-9", "X-4")]
    public async Task C102_an_orphaned_pages_later_edits_apply_at_both_sites_and_a_late_membership_of_its_purged_project_is_a_no_op()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var target = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "dest", "Destination"))).Value;
        var member = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Member")))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(target), "removed at A"));
        await w.ActAssertCommitted(new Move(w.B, w.Admin, page, target));
        var membership = (await w.ActAssertCommitted(new SetMember(w.B, w.Admin, new Relation.ProjectMembership(target, member, ProjectRole.Editor)))).Changes[0];
        await w.Heal(w.A, w.B);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.True((await w.Projections(site)).Content[page.Id].IsOrphaned, $"Setup: the page is orphaned at {site}.");
        }

        var edit = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "edited while orphaned" });
        var revision = await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, first, "Revised while orphaned"));
        await w.Settle();

        (await w.Disposition(w.B, edit.Last())).AssertDisposition(ChangeDisposition.Applied, "A's edit of the orphan, at B");
        (await w.Disposition(w.A, revision.Last())).AssertDisposition(ChangeDisposition.Applied, "B's revision of the orphan, at A");
        (await w.Disposition(w.A, membership)).AssertDisposition(ChangeDisposition.NoOpPurged, "B's membership of the purged project, at A");
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.Equal(new Register<string>("edited while orphaned", edit.Hlc!.Value), registers.Pages[page.Id].Title);
            Assert.Equal(page, registers.Revisions[revision.Value.Id].Owner);
            Assert.Equal(target, registers.Pages[page.Id].ProjectId.Value);
            Assert.DoesNotContain(registers.Relations.Values, r => r.Subject == target);
            Assert.Equal(StoredForm.Stub, (await w.StoredChange(site, membership))?.Form);
            Assert.True((await w.Projections(site)).Content[page.Id].IsOrphaned, $"X-2: the page stays orphaned at {site}.");
            Assert.Contains(page, (await w.Report(site)).Orphaned);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // Every other change whose scope is a project (its rename, delete, model policy and policy
    // entry) is a no-op once the project is purged, and its row is a stub at both sites.
    [CaseTheory("C-102", "X-9", "X-2")]
    [InlineData("rename")]
    [InlineData("delete")]
    [InlineData("model policy")]
    [InlineData("policy entry")]
    public async Task C102_a_late_change_of_a_purged_project_is_a_no_op_whatever_its_kind(string late)
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(
            w.A, w.Admin, new ModelProfileSpec("Chat", ModelRole.Chat, ModelBackend.Builtin, "chat-model-file-hash")))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(project), "removed at A"));
        var change = late switch
        {
            "rename" => (await w.ActAssertCommitted(new UpdateProject(w.B, w.Admin, project) { Name = "Renamed" })).Changes[0],
            "delete" => (await w.ActAssertCommitted(new Delete(w.B, w.Admin, project))).Changes[0],
            "model policy" => (await w.ActAssertCommitted(new SetPolicy(w.B, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = true }))).Changes[0],
            _ => (await w.ActAssertCommitted(new SetMember(w.B, w.Admin, new Relation.ProjectModelPolicyEntry(project, profile, true)))).Changes[0],
        };
        await w.Heal(w.A, w.B);

        (await w.Pull(w.A, w.B)).Got(change).AssertDisposition(ChangeDisposition.NoOpPurged, $"B's late {late} of the purged project, at A").AssertMovedClock(false);
        Assert.Equal(new ValueSet<EntityRef>([project]), (await w.StoredChange(w.A, change))?.Envelope.PurgeScope.Entities);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.False(registers.Projects.ContainsKey(project.Id), $"X-1: no row of the project is left at {site}.");
            Assert.False(registers.ProjectModelPolicies.ContainsKey(project.Id), $"X-2: no model policy of the purged project is left at {site}.");
            Assert.DoesNotContain(registers.Relations.Values, r => r.Subject == project);
            Assert.Equal(StoredForm.Stub, (await w.StoredChange(site, change))?.Form);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-042 -----------------------------------------------------------------------------------

    // During a partition A expunges the empty project P2 while B moves page p (with its child c)
    // and document d into it. A's expunge named nothing those moves brought: at A they arrive
    // after the purge, their scopes (the page, the child, the document) are not purged and the
    // project is only a purge reference, so they are applied; at B the purge arrives after them and
    // removes P2's own rows only. All three are orphaned at both sites. Both HLC orders, one second
    // apart.
    [CaseTheory("C-042", "X-2", "X-4")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C042_content_moved_into_a_project_purged_meanwhile_is_kept_and_orphaned_at_both_sites(bool purgeFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var child = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Child", "Text") { RequestedParent = page })).Value.Page;
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Document", "file.txt", "Content"))).Value.Document;
        var target = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "dest", "Destination"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        var moves = new List<ChangeRef>();
        if (purgeFirst)
        {
            await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(target), "removed at A"));
            await w.Elapse(TimeSpan.FromSeconds(1));
        }

        moves.AddRange((await w.ActAssertCommitted(new Move(w.B, w.Admin, page, target))).Changes);
        moves.AddRange((await w.ActAssertCommitted(new Move(w.B, w.Admin, document, target))).Changes);
        if (!purgeFirst)
        {
            await w.Elapse(TimeSpan.FromSeconds(1));
            await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(target), "removed at A"));
        }

        await w.Heal(w.A, w.B);
        await w.Settle();

        foreach (var move in moves)
        {
            (await w.Disposition(w.A, move)).AssertDisposition(ChangeDisposition.Applied, "B's move into the purged project, at A");
        }

        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.True(registers.PurgeSet.ContainsKey(target.Id), $"Setup: the project is purged at {site}.");
            Assert.False(registers.Projects.ContainsKey(target.Id));
            Assert.Equal(target, registers.Pages[page.Id].ProjectId.Value);
            Assert.Equal(target, registers.Pages[child.Id].ProjectId.Value);
            Assert.Equal(target, registers.Documents[document.Id].ProjectId.Value);
            var content = (await w.Projections(site)).Content;
            foreach (var item in new[] { page, child, document })
            {
                Assert.True(content[item.Id].IsOrphaned, $"X-2: {item.Kind} is orphaned at {site}.");
            }

            Assert.Equal(new ValueSet<EntityRef>([page, child, document]), (await w.Report(site)).Orphaned);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // An orphan stays visible to administrators until one moves it to a project or expunges it.
    [CaseTheory("C-042", "X-2")]
    [InlineData("moved back")]
    [InlineData("expunged")]
    public async Task C042_an_orphan_is_no_longer_orphaned_once_an_administrator_moves_it_to_a_project_or_expunges_it(string remedy)
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var target = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "dest", "Destination"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(target), "removed at A"));
        await w.ActAssertCommitted(new Move(w.B, w.Admin, page, target));
        await w.Heal(w.A, w.B);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Contains(page, (await w.Report(site)).Orphaned);
        }

        if (remedy == "moved back")
        {
            await w.ActAssertCommitted(new Move(w.A, w.Admin, page, project));
        }
        else
        {
            await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "orphan removed"));
        }

        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Empty((await w.Report(site)).Orphaned);
            var registers = await w.Registers(site);
            if (remedy == "moved back")
            {
                Assert.Equal(project, registers.Pages[page.Id].ProjectId.Value);
                Assert.False((await w.Projections(site)).Content[page.Id].IsOrphaned, $"X-2: the page moved back is not orphaned at {site}.");
            }
            else
            {
                Assert.True(registers.PurgeSet.ContainsKey(page.Id), $"X-2: the orphan is purged at {site}.");
                Assert.False(registers.Pages.ContainsKey(page.Id));
            }
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // During a partition A expunges project P, naming its page p, while B moves p out to P3. The
    // purge of p names p whatever project it is in: at A, B's move arrives after p's purge and is a
    // no-op; at B, p's purge arrives after the move and purges p in P3. Nothing is orphaned.
    [CaseFact("C-042", "X-2", "X-4")]
    public async Task C042_a_page_moved_out_of_a_project_expunged_meanwhile_was_named_by_the_expunge_and_is_purged_at_both_sites()
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var other = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "other", "Other"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        var expunge = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(project), "removed at A"));
        Assert.Equal(new[] { page, project }, expunge.Value.Purged);
        var move = (await w.ActAssertCommitted(new Move(w.B, w.Admin, page, other))).Last();
        await w.Heal(w.A, w.B);
        await w.Settle();

        (await w.Disposition(w.A, move)).AssertDisposition(ChangeDisposition.NoOpPurged, "B's move of the named page, at A");
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.True(registers.PurgeSet.ContainsKey(page.Id), $"X-4: the page the expunge named is purged at {site}, though it was moved out.");
            Assert.True(registers.PurgeSet.ContainsKey(project.Id));
            Assert.False(registers.Pages.ContainsKey(page.Id));
            Assert.True(registers.Projects.ContainsKey(other.Id));
            Assert.Empty((await w.Report(site)).Orphaned);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-087 (P0-15): the derived-data clause of C-102 -------------------------------------------

    // The page is orphaned as in C-102. A generation of its revision has the scope of the revision
    // and its page, not the purged project, so it is published and applied at both sites.
    [CaseFact("C-087", "X-9", "X-2")]
    public async Task C087_a_generation_of_an_orphaned_pages_revision_is_applied_at_both_sites()
    {
        await using var w = await SpecWorld.TwoSites();
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 200, 400, 20)))).Value;
        await w.ActAssertCommitted(new SetGlobalSetting(w.A, w.Admin, SettingKeys.ActiveChunkingConfigurationId, configuration.Id.ToString()));
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var target = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "dest", "Destination"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(target), "removed at A"));
        await w.ActAssertCommitted(new Move(w.B, w.Admin, page, target));
        await w.Heal(w.A, w.B);
        await w.Settle();

        var published = await w.ActAssertCommitted(new PublishGeneration(
            w.B, w.Jobs, first, page, 1, 1, configuration, new ValueList<string>(["first chunk", "second chunk"])));
        await w.Settle();

        (await w.Disposition(w.A, published.Last())).AssertDisposition(ChangeDisposition.Applied, "B's generation of the orphan's revision, at A");
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(first, (await w.Registers(site)).Generations[published.Value.Generation.Id].Source);
            Assert.True((await w.Projections(site)).Content[page.Id].IsOrphaned, $"Setup: the page is orphaned at {site}.");
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- Helpers ---------------------------------------------------------------------------------

    private static async Task<(ChangeRef Change, ValueSet<EntityRef> Scope)> WriteLate(
        SpecWorld w, string late, EntityRef page, EntityRef first, DocumentCreated document, EntityRef attachment, EntityRef label)
    {
        switch (late)
        {
            case "page metadata":
                return ((await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Title = "late" })).Last(), Scope(page));
            case "document metadata":
                return ((await w.ActAssertCommitted(new UpdateDocument(w.B, w.Admin, document.Document) { Title = "late" })).Last(), Scope(document.Document));
            case "page revision":
                var revision = await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, first, "late"));
                return (revision.Last(), Scope(revision.Value, page));
            case "document version":
                var version = await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, document.Document, document.Version, "late bytes") { FileName = "late.txt" });
                return (version.Last(), Scope(version.Value, document.Document));
            case "attachment of a purged page":
                var added = await w.ActAssertCommitted(new AddAttachment(w.B, w.Admin, page, "late.txt", "late bytes"));
                return (added.Last(), Scope(added.Value, page));
            case "attachment delete, its page purged":
            case "attachment delete, the attachment purged":
                return ((await w.ActAssertCommitted(new Delete(w.B, w.Admin, attachment))).Last(), Scope(attachment, page));
            default:
                return ((await w.ActAssertCommitted(new SetMember(w.B, w.Admin, new Relation.LabelAssignment(label, document.Document, true)))).Last(), Scope(document.Document));
        }
    }

    /// <summary>
    /// Writes at A one change of every kind phase 0 can write before P0-15, and returns each change
    /// with the scope its row of the X-9 table gives it. A write that also logs an audit event (a
    /// relation, a policy, an expunge) has that event's empty scope after its first change.
    /// </summary>
    private static async Task<List<(ChangeRef Change, ValueSet<EntityRef> Scope)>> WriteOneOfEachKind(SpecWorld w)
    {
        var expected = new List<(ChangeRef, ValueSet<EntityRef>)>();
        var a = w.A;
        var admin = w.Admin;

        void Each<T>(WriteOutcome<T> outcome, params EntityRef[] scope) =>
            expected.AddRange(outcome.Changes.Select(c => (c, Scope(scope))));

        void FirstThenEmpty<T>(WriteOutcome<T> outcome, params EntityRef[] scope)
        {
            expected.Add((outcome.Changes[0], Scope(scope)));
            expected.AddRange(outcome.Changes.Skip(1).Select(c => (c, Scope())));
        }

        var created = await w.ActAssertCommitted(new CreateProject(a, admin, "ops", "Ops"));
        var project = created.Value;
        Each(created, project);
        Each(await w.ActAssertCommitted(new UpdateProject(a, admin, project) { Name = "Operations" }), project);

        var page = await w.ActAssertCommitted(new CreatePage(a, admin, project, "Page", "Text"));
        var p = page.Value.Page;
        expected.Add((page.Changes[0], Scope(p)));
        expected.Add((page.Changes[1], Scope(page.Value.Revision, p)));
        Each(await w.ActAssertCommitted(new UpdatePage(a, admin, p) { Title = "Renamed" }), p);

        var target = await w.ActAssertCommitted(new CreateProject(a, admin, "dest", "Destination"));
        var p2 = target.Value;
        Each(target, p2);
        Each(await w.ActAssertCommitted(new Move(a, admin, p, p2)), p);

        var document = await w.ActAssertCommitted(new CreateDocument(a, admin, p2, "Document", "file.txt", "Content"));
        var d = document.Value.Document;
        expected.Add((document.Changes[0], Scope(d)));
        expected.Add((document.Changes[1], Scope(document.Value.Version, d)));
        Each(await w.ActAssertCommitted(new UpdateDocument(a, admin, d) { Title = "Renamed" }), d);

        var revision = await w.ActAssertCommitted(new AddRevision(a, admin, p, page.Value.Revision, "Second text"));
        Each(revision, revision.Value, p);
        var version = await w.ActAssertCommitted(new AddRevision(a, admin, d, document.Value.Version, "Second bytes") { FileName = "file-2.txt" });
        Each(version, version.Value, d);

        var attachment = await w.ActAssertCommitted(new AddAttachment(a, admin, p, "file.txt", "Bytes"));
        Each(attachment, attachment.Value, p);
        Each(await w.ActAssertCommitted(new Delete(a, admin, attachment.Value)), attachment.Value, p);
        Each(await w.ActAssertCommitted(new Restore(a, admin, attachment.Value)), attachment.Value, p);
        Each(await w.ActAssertCommitted(new Delete(a, admin, p)), p);
        Each(await w.ActAssertCommitted(new Restore(a, admin, p)), p);

        var label = await w.ActAssertCommitted(new CreateLabel(a, admin, "x"));
        Each(label);
        Each(await w.ActAssertCommitted(new SetMember(a, admin, new Relation.LabelAssignment(label.Value, d, true))), d);

        var member = await w.ActAssertCommitted(new CreatePrincipal(a, admin, new PrincipalSpec.LocalUser("Member")));
        Each(member);
        Each(await w.ActAssertCommitted(new UpdatePrincipal(a, admin, member.Value) { DisplayName = "Member of staff" }));
        FirstThenEmpty(await w.ActAssertCommitted(new SetMember(a, admin, new Relation.ProjectMembership(p2, member.Value, ProjectRole.Editor))), p2);
        FirstThenEmpty(await w.ActAssertCommitted(new SetPolicy(a, admin, new Policy.ProjectModelPolicy(p2) { IsRestricted = true })), p2);
        var profile = await w.ActAssertCommitted(new CreateModelProfile(
            a, admin, new ModelProfileSpec("Chat", ModelRole.Chat, ModelBackend.Builtin, "chat-model-file-hash")));
        Each(profile);
        FirstThenEmpty(await w.ActAssertCommitted(new SetMember(a, admin, new Relation.ProjectModelPolicyEntry(p2, profile.Value, true))), p2);
        Each(await w.ActAssertCommitted(new SetPolicy(a, admin, new Policy.ModelProfileAccess(profile.Value, true))));
        Each(await w.ActAssertCommitted(new SetMember(a, admin, new Relation.ModelProfileAccessEntry(profile.Value, member.Value, true))));
        var group = await w.ActAssertCommitted(new CreatePrincipal(a, admin, new PrincipalSpec.LocalGroup("Group")));
        Each(group);
        Each(await w.ActAssertCommitted(new SetMember(a, admin, new Relation.LocalGroupMembership(group.Value, member.Value, true))));
        Each(await w.ActAssertCommitted(new SetMember(a, admin, new Relation.RoleAssignment(member.Value, SystemRole.ProjectCreator, false))));
        Each(await w.ActAssertCommitted(new WriteAuditEvent(a, admin, AuditClass.Activity, "viewed") { Target = d }));

        var conversation = await w.ActAssertCommitted(new CreateConversation(a, admin, ConversationKind.Documents));
        Each(conversation, conversation.Value);
        Each(await w.ActAssertCommitted(new AddMessage(a, admin, conversation.Value, MessageRole.User, "A question")), conversation.Value);

        Each(await w.ActAssertCommitted(new Delete(a, admin, p2)), p2);
        Each(await w.ActAssertCommitted(new Restore(a, admin, p2)), p2);

        var gone = await w.ActAssertCommitted(new CreatePage(a, admin, project, "Gone", "Text"));
        expected.Add((gone.Changes[0], Scope(gone.Value.Page)));
        expected.Add((gone.Changes[1], Scope(gone.Value.Revision, gone.Value.Page)));
        Each(await w.ActAssertCommitted(new Expunge(a, admin, ExpungeTarget.Of(gone.Value.Page), "removed")));
        return expected;
    }

    private static PurgeScopeRow ExpectedRow(ChangeType type)
    {
        var kind = type.Entity;
        if (type.Operation == OperationKind.Purge)
        {
            return PurgeScopeRow.Purge;
        }

        if (kind == EntityKind.Project)
        {
            return PurgeScopeRow.Project;
        }

        if (kind == EntityKind.ProjectMembership || kind == EntityKind.ProjectModelPolicy || kind == EntityKind.ProjectModelPolicyEntry)
        {
            return PurgeScopeRow.ProjectMembershipOrPolicy;
        }

        if (kind == EntityKind.Page || kind == EntityKind.Document)
        {
            return PurgeScopeRow.PageOrDocument;
        }

        if (kind.IsRevisionKind)
        {
            return PurgeScopeRow.RevisionOrVersion;
        }

        if (kind == EntityKind.Attachment)
        {
            return PurgeScopeRow.Attachment;
        }

        if (kind == EntityKind.DerivationGeneration || kind == EntityKind.EmbeddingSet)
        {
            return PurgeScopeRow.DerivedData;
        }

        if (kind == EntityKind.LabelAssignment)
        {
            return PurgeScopeRow.LabelAssignment;
        }

        return kind == EntityKind.Conversation || kind == EntityKind.Message ? PurgeScopeRow.ConversationOrMessage : PurgeScopeRow.Empty;
    }

    private static ValueSet<EntityRef> Scope(params EntityRef[] entities) => new(entities);
}
