using System.Collections;
using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_13;

// Rule X-5 (what a purge removes: the entity's rows, its revisions with any stub rows among them,
// attachments and label assignments, a project's memberships, model policy and policy entries,
// derived data; a citation keeps its row and loses its quoted text whenever it arrives, in its row
// and in the payload of its change; the entity's other change-log rows become stubs, so sequences
// stay gap-free (T-1) and no peer or seed is sent the content again; a buffered change with the
// entity in its scope becomes a stub and leaves the buffer, so the applied watermark is not held
// back (D-5)), with N-5 (the only referring rows a purge changes are a citation's quoted text and a
// redacted message).
// - C-064 (X-5, T-1): a page expunged with a revision, an attachment, a label assignment, a
//   generation with its chunks and vectors, and a citing message. Needs derived data: first
//   passes at P0-15.
// - C-088 (X-5, D-5): a revision buffered at a restored observer for a missing parent when its
//   page's purge arrives. Rule test: a change buffered for skew or as unknown when the page is
//   purged at the receiver itself.
// - C-097 (N-5, X-5): every row that refers to an expunged page is unchanged but for the quoted
//   text of citations and the redaction of the messages that drew on it. Needs a generation for
//   the citations (P0-15) and the redaction (P0-14): first passes at P0-15. The first wave's tests
//   on C-097 (Spec/P0-8/ReferenceTests.cs, Spec/P0-9/DependencyTests.cs) pass at P0-13.
// - C-103 (X-5): a cited page purged by retention. Rule test: a citation that arrives after the
//   retention purge. Needs retention: first passes at P0-16.
// - Rule tests of X-5 that pass at P0-13, attached to C-099 (X-6, X-5, X-1): a page or a document
//   expunged at either site leaves no row, stubs of its changes with gap-free sequences at both
//   sites, and a seed taken afterwards that carries none of it; a project expunged leaves no
//   membership, model policy or policy entry.
// Markers sit in titles, file names, revision text, chunk text and quoted text, which are columns of
// rows and fields of payloads. They are never put in the bytes of an attachment or a document
// version: those are blobs, which X-5 leaves unreferenced for the collector (K-5, phase 1A).
public sealed class PurgeRemovalTests
{
    private const string Reason = "removed by an administrator";

    // ---- C-064 ---------------------------------------------------------------------------------

    // Everything is written at A and settled, so B holds every change as a received one. A expunges
    // the page. The message cites p's revision r1, so its root p is a purge reference of it: its
    // citation keeps its row and loses its quoted text. The expunge also redacts it (X-7), which
    // this test does not assert, naming only X-5 and T-1. A purge by retention is C-103.
    [CaseFact("C-064", "X-5", "T-1")]
    public async Task C064_a_purged_page_leaves_no_row_revision_attachment_generation_chunk_or_vector_its_payloads_are_stubs_with_gap_free_sequences_and_a_later_seed_carries_none_of_it()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var marker = Marker.Of("C064");
        var (space, profile, configuration) = await CreateEmbeddingSetupAssertCommitted(w);
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var created = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, marker, marker));
        var page = created.Value.Page;
        var r1 = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, created.Value.Revision, marker));
        var attachment = await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, marker + ".txt", "attached bytes"));
        var label = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "reviewed"))).Value;
        var assignment = await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.LabelAssignment(label, page, true)));
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var generation = await w.ActAssertCommitted(new PublishGeneration(
            w.A, w.Jobs, r1.Value, page, 1, 1, configuration, new ValueList<string>([marker + " first chunk", "second chunk"])));
        var embeddings = await w.ActAssertCommitted(new PublishEmbeddings(w.A, w.Jobs, r1.Value, page, generation.Value.Generation, space));
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        var message = (await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, "answer")
        {
            Citations = new ValueList<CitationSpec>([new CitationSpec(r1.Value, page, generation.Value.Generation, 0, marker)]),
        })).Value;
        await w.Settle();

        var g = generation.Value.Generation;
        var derivedBefore = await w.Derived(w.A);
        Assert.True(derivedBefore.Generations.TryGetValue(g.Id, out var held) && held.ChunksPresent, "Setup: A holds the generation's chunks.");
        var vectors = derivedBefore.Embeddings.Keys.Where(k => k.Space == space).ToList();
        Assert.NotEmpty(vectors);
        var citationsBefore = (await w.Registers(w.A)).Messages[message.Id].Citations;
        var originals = await AssertStoredEnvelopes(w, w.A, created.Changes[0], created.Changes[1], r1.Changes[0], attachment.Changes[0],
            assignment.Changes[0], generation.Changes[0], embeddings.Changes[0]);
        var sources = new[] { created.Value.Revision, r1.Value, attachment.Value };

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            AssertNoRowOfEntity(registers, page, site);
            Assert.DoesNotContain(registers.Generations.Values, v => sources.Contains(v.Source));
            var derived = await w.Derived(site);
            Assert.False(derived.Generations.ContainsKey(g.Id), $"X-5: no chunk of the purged page's generation is held at {site}.");
            Assert.DoesNotContain(derived.Embeddings.Keys, vectors.Contains);
            Assert.DoesNotContain(derived.SemanticallyActive.Keys, k => sources.Contains(k.Source));

            Assert.True(registers.Messages.ContainsKey(message.Id), $"X-5: the citing message keeps its row at {site}.");
            Assert.Equal(new ValueList<CitationView>(citationsBefore.Select(c => c with { QuotedText = string.Empty })), registers.Messages[message.Id].Citations);

            var log = await w.Log(site);
            foreach (var original in originals)
            {
                AssertStoredAsStubOf(log, original, site);
            }

            AssertEveryChangeInScopeIsAStub(log, page, site);
            Assert.NotEqual(StoredForm.Whole, log.Changes.Single(c => c.Envelope.EntityId == message.Id).Form);
            AssertSequencesGapFree(log, site);
        }

        await w.AssertNoTextAnywhere(marker);
        var seed = await w.ExportSeed(w.B);
        await w.AssertNoTextInSeed(seed, marker);
        var seeded = (await w.SeedContents(seed)).Registers;
        AssertNoRowOfEntity(seeded, page, w.B);
        Assert.True(seeded.PurgeSet.ContainsKey(page.Id), "X-1: the purge set travels in a seed.");
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-088 ---------------------------------------------------------------------------------

    // p and r0 at A, settled; a backup of B; r1 on r0 at B, settled; r2 on r1 at A, settled. B#2,
    // restored from the backup, pulls A's stream through r2: r1 is in B's old stream, not pulled
    // yet, so r2 waits for it. A then expunges p and B#2 pulls A's stream through the purge: r2
    // becomes a stub and leaves the buffer as a no-op, and the applied watermark of A's stream
    // reaches the purge. On completion B#2 receives B's old stream from A, where A's purge has
    // stubbed r1: a no-op too.
    [CaseFact("C-088", "X-5", "D-5")]
    public async Task C088_a_revision_buffered_for_a_missing_parent_when_its_page_is_purged_becomes_a_stub_leaves_the_buffer_and_the_watermark_advances()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, r0) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var r1 = await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, r0, "from B"));
        await w.Settle();
        var marker = Marker.Of("C088");
        var r2 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r1.Value, marker))).Changes[0];
        await w.Settle();
        var streamA = await w.CurrentStream(w.A);
        var original = await AssertStoredEnvelope(w, w.A, r2);

        var b2 = await RestoreAssertStoppedBeforeReplay(w, backup);
        (await w.PullThrough(b2, w.A, r2)).Got(r2).AssertBuffered(BufferReason.MissingDependencies, "r2 at B#2, its parent r1 not yet pulled");
        var waiting = await w.Replication(b2);
        Assert.Equal(new ValueSet<EntityRef>([r1.Value]), waiting.AssertBufferHolds(r2, BufferReason.MissingDependencies).MissingDependencies);
        Assert.True(waiting.CursorOf(streamA)!.Applied < r2.Coordinates.Sequence, "D-5: the applied watermark stops before the buffered r2.");

        var x = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason))).Changes[0];
        var report = await w.PullThrough(b2, w.A, x);

        report.Got(x).AssertDisposition(ChangeDisposition.Applied, "the purge of p at B#2");
        report.FromBufferOf(r2).AssertDisposition(ChangeDisposition.NoOpPurged, "r2, leaving the buffer once its page is purged");
        var after = await w.Replication(b2);
        after.AssertBufferEmpty();
        Assert.Equal(x.Coordinates.Sequence, after.CursorOf(streamA)!.Applied);
        AssertStoredAsStubOf(await w.Log(b2), original, b2);
        await w.AssertNoText(b2, marker);

        await w.CompleteAssertOpen(b2, w.A);
        (await w.Disposition(b2, r1.Changes[0])).AssertDisposition(ChangeDisposition.NoOpStub, "r1 from B's old stream, stubbed at A by the purge");
        AssertNoRowOfEntity(await w.Registers(b2), page, b2);
        await w.AssertNoTextAnywhere(marker);
        await w.AssertFreshOk(w.A, b2);
    }

    // ---- C-088: rule test of X-5 and D-5 -------------------------------------------------------

    // X-5 turns out of the buffer every change with the purged entity in its scope, whatever it
    // waits for. A's title edit of p waits at B, for skew (A's clock 90 s ahead, beyond the 60 s
    // bound) or as unknown (B's build does not know Page.Update). B then expunges p itself: the
    // edit becomes a stub and leaves the buffer, and B's applied watermark of A's stream passes it.
    // An engine that cleared only changes waiting for a dependency would keep the edit, and with
    // it the marker and the watermark.
    [CaseTheory("C-088", "X-5", "D-5")]
    [InlineData("skew")]
    [InlineData("unknown")]
    public async Task C088_a_change_buffered_for_skew_or_as_unknown_when_its_page_is_purged_at_the_receiver_becomes_a_stub_and_leaves_the_buffer(string waitsFor)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var streamA = await w.CurrentStream(w.A);
        var marker = Marker.Of("C088-" + waitsFor);
        BufferReason reason;
        if (waitsFor == "skew")
        {
            await w.Skew(w.A, TimeSpan.FromSeconds(90));
            reason = BufferReason.ClockSkew;
        }
        else
        {
            await w.SetBuild(w.B, Builds.Unknown(EntityKind.Page, OperationKind.Update));
            reason = BufferReason.UnknownOperation;
        }

        var edit = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = marker })).Last();
        var original = await AssertStoredEnvelope(w, w.A, edit);
        (await w.Pull(w.B, w.A)).Got(edit).AssertBuffered(reason, "A's edit of p at B");
        Assert.True((await w.Replication(w.B)).CursorOf(streamA)!.Applied < edit.Coordinates.Sequence, "D-5: the applied watermark stops before the buffered edit.");

        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page), Reason));

        var atB = await w.Replication(w.B);
        atB.AssertBufferEmpty();
        Assert.Equal(edit.Coordinates.Sequence, atB.CursorOf(streamA)!.Applied);
        (await w.Disposition(w.B, edit)).AssertDisposition(ChangeDisposition.NoOpPurged, "the buffered edit, once its page is purged");
        AssertStoredAsStubOf(await w.Log(w.B), original, w.B);
        await w.AssertNoText(w.B, marker);

        if (waitsFor == "unknown")
        {
            await w.SetBuild(w.B, SiteBuild.Current);
        }

        await w.AssertFreshOk(w.A, w.B);
        await w.AssertNoTextAnywhere(marker);
    }

    // ---- C-097 ---------------------------------------------------------------------------------

    // The rows that refer to p: q, whose requested parent is p; m1, which cites p's revision r (so
    // r is a prompt source of it); m2, which drew on r without citing it; an audit event about p.
    // m3, in another conversation, cites another page o, and o, its revision and generation do not
    // refer to p at all. A expunges p. Every row held before is then unchanged at both sites, but
    // for p's own rows, which are gone (p, r, r's generation, p's label assignment), the quoted text
    // of m1's citation, now blank (X-5), and m1 and m2, now redacted: no content, everything else
    // kept. Nothing failed for the references, and every row removal was the purge's.
    [CaseFact("C-097", "N-5", "X-5")]
    public async Task C097_a_citations_quoted_text_and_a_redaction_are_the_only_changes_an_expunge_makes_to_rows_that_refer_to_the_purged_page()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var configuration = await CreateActiveConfigurationAssertCommitted(w);
        var (project, page, r) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var other = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Other", "Other text"))).Value;
        await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Child", "Text") { RequestedParent = page });
        var label = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "reviewed"))).Value;
        var assignment = (await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.LabelAssignment(label, page, true)))).Value;
        var g = (await w.ActAssertCommitted(new PublishGeneration(
            w.A, w.Jobs, r, page, 1, 1, configuration, new ValueList<string>(["from p"])))).Value.Generation;
        var otherG = (await w.ActAssertCommitted(new PublishGeneration(
            w.A, w.Jobs, other.Revision, other.Page, 1, 1, configuration, new ValueList<string>(["from o"])))).Value.Generation;
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        var m1 = (await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, "cites p")
        {
            Citations = new ValueList<CitationSpec>([new CitationSpec(r, page, g, 0, "quoted from p")]),
        })).Value;
        var m2 = (await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, "drew on p")
        {
            PromptSources = new ValueList<PromptSource>([new PromptSource(r, page)]),
        })).Value;
        var otherConversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        var m3 = (await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, otherConversation, MessageRole.Assistant, "cites o")
        {
            Citations = new ValueList<CitationSpec>([new CitationSpec(other.Revision, other.Page, otherG, 0, "quoted from o")]),
        })).Value;
        await w.ActAssertCommitted(new WriteAuditEvent(w.B, w.Admin, AuditClass.Activity, "viewed") { Target = page });
        await w.Settle();
        var before = await w.Registers(w.A);
        Assert.True(before.Messages.ContainsKey(m3.Id), "Setup: the control message is held.");

        var expunge = await w.Act(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), Reason));
        expunge.AssertCommitted("the expunge of a page that other rows refer to (N-5)");
        await w.Settle();

        var removed = new HashSet<EntityId> { page.Id, r.Id, g.Id, assignment.Id };
        var expected = new Dictionary<EntityId, MessageView>
        {
            [m1.Id] = Redacted(before.Messages[m1.Id]),
            [m2.Id] = Redacted(before.Messages[m2.Id]),
        };
        foreach (var site in new[] { w.A, w.B })
        {
            var after = await w.Registers(site);
            Assert.True(after.PurgeSet.ContainsKey(page.Id), $"The page is purged at {site}.");
            AssertOnlyThePurgedRowsAndTheReferringMessagesChanged(before, after, removed, expected, site);
            Assert.All(await w.Removals(site), removal => Assert.Equal(RemovalKind.Purge, removal.Cause));
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-099: rule tests of X-5 --------------------------------------------------------------

    // The entity is created at A, with a second revision or version at A; for a page, an attachment
    // and the label assignment are made at B, so that each site holds changes of its own and the
    // other's. The variant names the kind and the purging site. After the purge, at both sites: no
    // row of the entity, its revisions, attachments or label assignment; each of its changes is
    // still in the log at its coordinates as a stub, the purge's own whole; sequences gap-free per
    // stream. A seed taken at B afterwards holds none of it and the purge row, and A seeded from it
    // and settled holds none of it either: no peer or seed is sent the content again.
    [CaseTheory("C-099", "X-5")]
    [InlineData("page", "A")]
    [InlineData("page", "B")]
    [InlineData("document", "A")]
    [InlineData("document", "B")]
    public async Task C099_a_purge_removes_the_entitys_rows_leaves_stubs_with_gap_free_sequences_at_both_sites_and_no_seed_taken_afterwards_carries_it(
        string kind, string purgingSite)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var marker = Marker.Of("C099-" + kind);
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var label = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "reviewed"))).Value;
        EntityRef entity;
        var changes = new List<ChangeRef>();
        if (kind == "page")
        {
            var created = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, marker, marker));
            entity = created.Value.Page;
            var r1 = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, entity, created.Value.Revision, marker));
            await w.Settle();
            var attachment = await w.ActAssertCommitted(new AddAttachment(w.B, w.Admin, entity, marker + ".txt", "attached bytes"));
            changes.AddRange([created.Changes[0], created.Changes[1], r1.Changes[0], attachment.Changes[0]]);
        }
        else
        {
            var created = await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, marker, marker + ".txt", "first bytes"));
            entity = created.Value.Document;
            var v1 = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, entity, created.Value.Version, "second bytes") { FileName = marker + "-2.txt" });
            await w.Settle();
            changes.AddRange([created.Changes[0], created.Changes[1], v1.Changes[0]]);
        }

        var assignment = await w.ActAssertCommitted(new SetMember(w.B, w.Admin, new Relation.LabelAssignment(label, entity, true)));
        changes.Add(assignment.Changes[0]);
        await w.Settle();
        var originals = await AssertStoredEnvelopes(w, w.A, [.. changes]);
        var labelBefore = (await w.Registers(w.A)).Labels[label.Id];

        var x = (await w.ActAssertCommitted(new Expunge(purgingSite == "A" ? w.A : w.B, w.Admin, ExpungeTarget.Of(entity), Reason))).Changes[0];
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            AssertNoRowOfEntity(registers, entity, site);
            Assert.True(registers.PurgeSet.ContainsKey(entity.Id), $"The {kind} is purged at {site}.");
            Assert.Equal(labelBefore, registers.Labels[label.Id]);
            Assert.True(registers.Projects.ContainsKey(project.Id), $"X-5: the project of a purged {kind} is not removed with it, at {site}.");

            var log = await w.Log(site);
            foreach (var original in originals)
            {
                AssertStoredAsStubOf(log, original, site);
            }

            AssertEveryChangeInScopeIsAStub(log, entity, site);
            Assert.Equal(StoredForm.Whole, log.Changes.Single(c => c.Ref.Id == x.Id).Form);
            AssertSequencesGapFree(log, site);
        }

        await w.AssertNoTextAnywhere(marker);
        var seed = await w.ExportSeed(w.B);
        await w.AssertNoTextInSeed(seed, marker);
        var inSeed = (await w.SeedContents(seed)).Registers;
        AssertNoRowOfEntity(inSeed, entity, w.B);
        Assert.True(inSeed.PurgeSet.ContainsKey(entity.Id), "X-1: the purge set travels in a seed.");

        var reseeded = await w.SeedFrom(seed, w.A);
        Assert.Equal(RestoreStep.Open, reseeded.Step);
        await w.AssertFreshOk(reseeded.Instance, w.B);
        await w.AssertNoText(reseeded.Instance, marker);
        AssertNoRowOfEntity(await w.Registers(reseeded.Instance), entity, reseeded.Instance);
    }

    // A project's purge removes its memberships, its model policy and its policy entries with its
    // own row (X-5), and their changes become stubs. The principal and the profile they named, and
    // the audit events the writes logged (scope empty, X-9), are not the project's and stay. The
    // membership and the policy are written at A, the entry at B.
    [CaseFact("C-099", "X-5")]
    public async Task C099_a_purged_project_leaves_no_membership_model_policy_or_policy_entry_and_their_changes_are_stubs()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var marker = Marker.Of("C099-project");
        var project = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", marker));
        var user = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Member")))).Value;
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(
            w.A, w.Admin, new ModelProfileSpec("chat", ModelRole.Chat, ModelBackend.Builtin, "chat-model")))).Value;
        var membership = await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectMembership(project.Value, user, ProjectRole.Editor)));
        var policy = await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project.Value) { IsRestricted = true }));
        await w.Settle();
        var entry = await w.ActAssertCommitted(new SetMember(w.B, w.Admin, new Relation.ProjectModelPolicyEntry(project.Value, profile, true)));
        await w.Settle();
        var before = await w.Registers(w.A);
        Assert.True(before.ProjectModelPolicies.ContainsKey(project.Value.Id), "Setup: the project has a model policy.");
        Assert.Equal(2, before.Relations.Values.Count(v => v.Subject == project.Value));
        var originals = await AssertStoredEnvelopes(w, w.A, project.Changes[0], membership.Changes[0], policy.Changes[0], entry.Changes[0]);

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(project.Value), Reason));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.False(registers.Projects.ContainsKey(project.Value.Id), $"X-5: the project's row is gone at {site}.");
            Assert.False(registers.ProjectModelPolicies.ContainsKey(project.Value.Id), $"X-5: the project's model policy is gone at {site}.");
            Assert.DoesNotContain(registers.Relations.Values, v => v.Subject == project.Value);
            Assert.True(registers.PurgeSet.ContainsKey(project.Value.Id), $"The project is purged at {site}.");
            Assert.Equal(before.Principals[user.Id], registers.Principals[user.Id]);
            Assert.Equal(before.ModelProfiles[profile.Id], registers.ModelProfiles[profile.Id]);
            Assert.All(before.AuditEvents, e => Assert.Equal(e.Value, registers.AuditEvents[e.Key]));

            var log = await w.Log(site);
            foreach (var original in originals)
            {
                AssertStoredAsStubOf(log, original, site);
            }

            AssertEveryChangeInScopeIsAStub(log, project.Value, site);
            AssertSequencesGapFree(log, site);
        }

        await w.AssertNoTextAnywhere(marker);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-103 ---------------------------------------------------------------------------------

    // m, at A, cites p's revision r. A deletes p; 91 days pass on every clock (above the 90-day
    // minimum age, K-2) and the sites settle, so B has acknowledged the delete and A's pull from B
    // is fresh: A's retention purges p (X-3). The message keeps its row as it was, its citation's
    // quoted text blank, in its row and in the payload of its change, at both sites. A retention
    // purge is not an expunge, so nothing else of the message changes.
    [CaseFact("C-103", "X-5")]
    public async Task C103_a_cited_page_purged_by_retention_leaves_the_citations_quoted_text_blank_in_its_row_and_in_its_changes_payload_at_both_sites()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var marker = Marker.Of("C103");
        var configuration = await CreateActiveConfigurationAssertCommitted(w);
        var (_, page, r) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var g = (await w.ActAssertCommitted(new PublishGeneration(
            w.A, w.Jobs, r, page, 1, 1, configuration, new ValueList<string>(["first chunk"])))).Value.Generation;
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        var message = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, "answer")
        {
            Citations = new ValueList<CitationSpec>([new CitationSpec(r, page, g, 0, marker)]),
        });
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Settle();
        var before = (await w.Registers(w.A)).Messages[message.Value.Id];
        await w.Elapse(TimeSpan.FromDays(91));
        await w.Settle();

        Assert.Contains(page, (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(Blanked(before), (await w.Registers(site)).Messages[message.Value.Id]);
            Assert.Equal(StoredForm.QuotedTextBlanked, (await w.StoredChange(site, message.Changes[0]))?.Form);
        }

        await w.AssertNoTextAnywhere(marker);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-103: rule test of X-5 ---------------------------------------------------------------

    // "Whenever the citation arrives": the same setup without the message, which B writes after
    // the 91 days, citing r. A runs retention before pulling it: its last pull from B is fresh and
    // covered the heads B reported then, so B is current and p is purged. A then receives the
    // message after its purge, and B the purge after its message. At both the citation's quoted
    // text is blank in the row and in the payload, and the message is otherwise as written.
    [CaseFact("C-103", "X-5")]
    public async Task C103_a_citation_that_arrives_after_a_retention_purge_of_its_page_is_stored_with_blank_quoted_text_and_so_is_one_the_purge_finds()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var marker = Marker.Of("C103-late");
        var configuration = await CreateActiveConfigurationAssertCommitted(w);
        var (_, page, r) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var g = (await w.ActAssertCommitted(new PublishGeneration(
            w.A, w.Jobs, r, page, 1, 1, configuration, new ValueList<string>(["first chunk"])))).Value.Generation;
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(91));
        await w.Settle();

        var message = await w.ActAssertCommitted(new AddMessage(w.B, w.Admin, conversation, MessageRole.Assistant, "answer")
        {
            Citations = new ValueList<CitationSpec>([new CitationSpec(r, page, g, 0, marker)]),
        });
        var written = (await w.Registers(w.B)).Messages[message.Value.Id];
        var retention = await w.RunJob(w.A, SiteJob.Retention);
        Assert.Contains(page, retention.PurgesIssued);
        var purge = (await w.Log(w.A)).Changes.Single(c => c.Envelope.Operation == OperationKind.Purge && c.Envelope.EntityId == page.Id).Ref;

        (await w.Pull(w.A, w.B)).Got(message.Changes[0]).AssertDisposition(ChangeDisposition.Applied, "the citing message at A, after the purge");
        (await w.Pull(w.B, w.A)).Got(purge).AssertDisposition(ChangeDisposition.Applied, "the retention purge at B, after the message");

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(Blanked(written), (await w.Registers(site)).Messages[message.Value.Id]);
            Assert.Equal(StoredForm.QuotedTextBlanked, (await w.StoredChange(site, message.Changes[0]))?.Form);
        }

        await w.AssertNoTextAnywhere(marker);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- helpers -------------------------------------------------------------------------------

    private static async Task<EntityRef> CreateActiveConfigurationAssertCommitted(SpecWorld w)
    {
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 200, 400, 20)))).Value;
        await w.ActAssertCommitted(new SetGlobalSetting(w.A, w.Admin, SettingKeys.ActiveChunkingConfigurationId, configuration.Id.ToString()));
        return configuration;
    }

    private static async Task<(EntityRef Space, EntityRef Profile, EntityRef Configuration)> CreateEmbeddingSetupAssertCommitted(SpecWorld w)
    {
        var space = (await w.ActAssertCommitted(new CreateEmbeddingSpace(
            w.A, w.Admin, new EmbeddingSpaceSpec(ModelBackend.Builtin, "model-file-hash", "settings", 4)))).Value;
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(
            w.A, w.Admin, new ModelProfileSpec("Embedding", ModelRole.Embedding, ModelBackend.Builtin, "model-file-hash") { EmbeddingSpace = space }))).Value;
        return (space, profile, await CreateActiveConfigurationAssertCommitted(w));
    }

    private static MessageView Blanked(MessageView message) =>
        message with { Citations = new ValueList<CitationView>(message.Citations.Select(c => c with { QuotedText = string.Empty })) };

    private static MessageView Redacted(MessageView message) => Blanked(message) with { IsRedacted = true, Content = null };

    private static void AssertNoRowOfEntity(RegisterState registers, EntityRef entity, SiteRef where)
    {
        Assert.False(registers.Pages.ContainsKey(entity.Id), $"X-5: the purged entity's row is gone at {where}.");
        Assert.False(registers.Documents.ContainsKey(entity.Id), $"X-5: the purged entity's row is gone at {where}.");
        Assert.DoesNotContain(registers.Revisions.Values, v => v.Owner == entity);
        Assert.DoesNotContain(registers.Attachments.Values, v => v.Page == entity);
        Assert.DoesNotContain(registers.Relations.Values, v => v.Object == entity);
    }

    private static async Task<ChangeEnvelope> AssertStoredEnvelope(SpecWorld w, SiteRef site, ChangeRef change)
    {
        var stored = await w.StoredChange(site, change);
        Assert.True(stored is not null, $"Setup: {site} stores the change at {change.Coordinates}.");
        return stored!.Envelope;
    }

    private static async Task<IReadOnlyList<ChangeEnvelope>> AssertStoredEnvelopes(SpecWorld w, SiteRef site, params ChangeRef[] changes)
    {
        var envelopes = new List<ChangeEnvelope>();
        foreach (var change in changes)
        {
            envelopes.Add(await AssertStoredEnvelope(w, site, change));
        }

        return envelopes;
    }

    /// <summary>
    /// The change's row is still in the log at its coordinates, as a stub: marked, keeping the
    /// identifier, coordinates, HLC, creation time, entity, purge scope, operation and, for a
    /// revision, its graph fields, and naming no actor, dependency or blob (X-2, X-5, X-6).
    /// </summary>
    private static void AssertStoredAsStubOf(ChangeLogState log, ChangeEnvelope original, SiteRef where)
    {
        var what = $"the {original.Type} at {original.Coordinates}, at {where}";
        var stored = log.Changes.SingleOrDefault(c => c.Ref.Id == original.Id);
        Assert.True(stored is not null, $"X-5: {what} keeps its row in the log as a stub, so that sequences stay gap-free (T-1), but the row is gone.");
        Assert.True(stored!.Form == StoredForm.Stub, $"X-5: {what} is replaced by a stub, but it is stored {stored.Form}.");
        var e = stored.Envelope;
        Assert.True(e.IsStub, $"X-2: the stub of {what} is marked as one.");
        Assert.Equal(
            (original.Id, original.Coordinates, original.Hlc, original.CreatedAt, original.EntityType, original.EntityId, original.Operation),
            (e.Id, e.Coordinates, e.Hlc, e.CreatedAt, e.EntityType, e.EntityId, e.Operation));
        Assert.Equal(original.PurgeScope, e.PurgeScope);
        Assert.Equal(original.RevisionGraph, e.RevisionGraph);
        Assert.Null(e.Payload);
        Assert.Null(e.ActorId);
        Assert.Empty(e.Dependencies);
        Assert.Empty(e.BlobHashes);
    }

    /// <summary>Every change row with the purged entity in its purge scope is stored as a stub (X-5); there is at least one.</summary>
    private static void AssertEveryChangeInScopeIsAStub(ChangeLogState log, EntityRef entity, SiteRef where)
    {
        var inScope = log.Changes.Where(c => c.Envelope.PurgeScope.Contains(entity)).ToList();
        Assert.NotEmpty(inScope);
        foreach (var change in inScope)
        {
            Assert.True(
                change.Form == StoredForm.Stub,
                $"X-5: the {change.Envelope.Type} at {change.Envelope.Coordinates} has {entity} in its purge scope and is stored {change.Form} at {where}, not as a stub.");
        }
    }

    /// <summary>
    /// T-1 and X-5: per origin incarnation, the sequences of the rows a site's log holds have no gap
    /// and no repeat. A seeded site's log of the exporter's stream starts after the seed's cursor,
    /// so the run is checked from the lowest sequence held, not from 1.
    /// </summary>
    private static void AssertSequencesGapFree(ChangeLogState log, SiteRef where)
    {
        foreach (var stream in log.Changes.GroupBy(c => c.Envelope.Coordinates.Stream))
        {
            var sequences = stream.Select(c => c.Envelope.Coordinates.Sequence.Value).OrderBy(s => s).ToList();
            Assert.True(
                sequences.Distinct().Count() == sequences.Count && sequences[^1] - sequences[0] + 1 == sequences.Count,
                $"T-1, X-5: the sequences of {stream.Key} at {where} are gap-free, but the log holds {string.Join(", ", sequences)}.");
        }
    }

    /// <summary>
    /// N-5 and X-5: every row of <paramref name="before"/> is in <paramref name="after"/> unchanged,
    /// except the purged entity's own rows, which are absent, and the messages that referred to it,
    /// which equal their expected form. Rows added since (the purge row, the expunge's audit event)
    /// are not judged.
    /// </summary>
    private static void AssertOnlyThePurgedRowsAndTheReferringMessagesChanged(
        RegisterState before,
        RegisterState after,
        IReadOnlySet<EntityId> removed,
        IReadOnlyDictionary<EntityId, MessageView> expectedMessages,
        SiteRef where)
    {
        foreach (var property in typeof(RegisterState).GetProperties())
        {
            var was = Entries(property.GetValue(before)!);
            var now = Entries(property.GetValue(after)!);
            foreach (var (key, value) in was)
            {
                var place = $"{property.Name}[{key}] at {where}";
                if (key is EntityId id && removed.Contains(id))
                {
                    Assert.False(now.ContainsKey(key), $"X-5: {place} is a row of the purged page and is removed.");
                    continue;
                }

                Assert.True(now.TryGetValue(key, out var current), $"N-5: {place} refers to the purged page or not at all, and is kept, but it is gone.");
                var expected = key is EntityId messageId && expectedMessages.TryGetValue(messageId, out var message) ? message : value;
                var differences = SnapshotDiff.Differences(expected, current);
                Assert.True(
                    differences.Count == 0,
                    $"N-5: the only changes a purge makes to a referring row are a citation's quoted text and a redaction, but {place} differs at: " +
                    string.Join("; ", differences));
            }
        }
    }

    private static Dictionary<object, object?> Entries(object map)
    {
        var entries = new Dictionary<object, object?>();
        foreach (var entry in (IEnumerable)map)
        {
            var type = entry!.GetType();
            entries[type.GetProperty("Key")!.GetValue(entry)!] = type.GetProperty("Value")!.GetValue(entry);
        }

        return entries;
    }

    /// <summary>
    /// Restores B from a backup with the peer reachable, stopping before the replay, asserts that it
    /// stopped there, and returns the new instance, which then receives the streams in the order the
    /// test pulls them.
    /// </summary>
    private static async Task<SiteRef> RestoreAssertStoppedBeforeReplay(SpecWorld w, BackupRef backup)
    {
        var report = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(RestoreStep.Adopted, report.Step);
        return report.Instance;
    }
}
