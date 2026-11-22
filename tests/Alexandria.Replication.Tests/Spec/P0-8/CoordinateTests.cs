using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_8;

// Rules N-3 (rows record origin coordinates) and N-1 (a row created by a user action has a UUID v7
// key made at its origin).
// - C-121 (N-1, N-3), at P0-9: the rows of that package record the coordinates of the change that
//   created them, the same at origin and peer, and a later write leaves them; those a user action
//   created have version-7 keys; ProjectIdOrigin is the coordinates of the write the register holds.
// - C-112 (D-7, G-3, N-3, N-1), at P0-15: the same for the rows of conversations (P0-14) and of derived
//   data (P0-15), and the vectors of a set share the set's coordinates; a conversation and a
//   message have version-7 keys.
// - C-030 (P-6, N-3), at P0-12: a subtree move, which needs the page tree.
// The coordinates of a derived row created at both sites are with C-066 and C-124 (IdentifierTests).
public sealed class CoordinateTests
{
    // ---- C-121 ------------------------------------------------------------------------------

    [CaseFact("C-121", "N-1", "N-3")]
    public async Task C121_every_row_created_by_a_change_of_its_own_records_its_coordinates_at_origin_and_peer_and_a_later_write_leaves_them_and_a_user_actions_row_has_a_version_7_key()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"));
        var page = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project.Value, "Page", "Text"));
        var document = await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project.Value, "Document", "doc.txt", "Content"));
        var attachment = await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page.Value.Page, "notes.txt", "Notes"));
        var label = await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "release-notes"));
        var user = await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("User")));
        var membership = await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectMembership(project.Value, user.Value, ProjectRole.Viewer)));
        var audit = await w.ActAssertCommitted(new WriteAuditEvent(w.A, w.Admin, AuditClass.Activity, "viewed") { Target = page.Value.Page });
        await w.Settle();

        var expected = new List<(string Row, Func<RegisterState, Coordinates> Read, Coordinates Origin)>
        {
            ("project", r => r.Projects[project.Value.Id].Origin, project.Changes[0].Coordinates),
            ("page", r => r.Pages[page.Value.Page.Id].Origin, page.Changes[0].Coordinates),
            ("page ProjectId", r => r.Pages[page.Value.Page.Id].ProjectIdOrigin, page.Changes[0].Coordinates),
            ("revision", r => r.Revisions[page.Value.Revision.Id].Origin, page.Changes[1].Coordinates),
            ("document", r => r.Documents[document.Value.Document.Id].Origin, document.Changes[0].Coordinates),
            ("document ProjectId", r => r.Documents[document.Value.Document.Id].ProjectIdOrigin, document.Changes[0].Coordinates),
            ("version", r => r.Revisions[document.Value.Version.Id].Origin, document.Changes[1].Coordinates),
            ("attachment", r => r.Attachments[attachment.Value.Id].Origin, attachment.Changes[0].Coordinates),
            ("label", r => r.Labels[label.Value.Id].Origin, label.Changes[0].Coordinates),
            ("principal", r => r.Principals[user.Value.Id].Origin, user.Changes[0].Coordinates),
            ("membership", r => r.Relations[membership.Value.Id].Origin, membership.Changes[0].Coordinates),
            ("audit event", r => r.AuditEvents[audit.Value.Id].Origin, audit.Changes[0].Coordinates),
        };
        await AssertOrigins(w, expected);

        // N-1: a row created by a user action has a UUID v7 key made at its origin, under which both
        // sites hold it. The label and the membership have derived identifiers (N-2).
        foreach (var site in new[] { w.A, w.B })
        {
            var r = await w.Registers(site);
            AssertVersion7Key(site, "project", project.Value, r.Projects.ContainsKey(project.Value.Id));
            AssertVersion7Key(site, "page", page.Value.Page, r.Pages.ContainsKey(page.Value.Page.Id));
            AssertVersion7Key(site, "revision", page.Value.Revision, r.Revisions.ContainsKey(page.Value.Revision.Id));
            AssertVersion7Key(site, "document", document.Value.Document, r.Documents.ContainsKey(document.Value.Document.Id));
            AssertVersion7Key(site, "version", document.Value.Version, r.Revisions.ContainsKey(document.Value.Version.Id));
            AssertVersion7Key(site, "attachment", attachment.Value, r.Attachments.ContainsKey(attachment.Value.Id));
            AssertVersion7Key(site, "principal", user.Value, r.Principals.ContainsKey(user.Value.Id));
            AssertVersion7Key(site, "audit event", audit.Value, r.AuditEvents.ContainsKey(audit.Value.Id));
        }

        // Later writes, made at the peer, to rows that have mutable fields.
        await w.ActAssertCommitted(new UpdateProject(w.B, w.Admin, project.Value) { Name = "Renamed" });
        await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page.Value.Page) { Title = "Renamed" });
        await w.ActAssertCommitted(new UpdateDocument(w.B, w.Admin, document.Value.Document) { Title = "Renamed" });
        await w.ActAssertCommitted(new UpdatePrincipal(w.B, w.Admin, user.Value) { DisplayName = "Renamed" });
        await w.ActAssertCommitted(new SetMember(w.B, w.Admin, new Relation.ProjectMembership(project.Value, user.Value, ProjectRole.Editor)));
        await w.Settle();

        await AssertOrigins(w, expected);
        await w.AssertRegistersEqual(w.A, w.B);
    }

    // The pages and the document stay at their project's root, so no page tree is needed.
    [CaseTheory("C-121", "N-3")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C121_project_id_origin_is_the_coordinates_of_the_write_the_register_holds_not_of_the_write_last_applied(bool laterMoveAtA)
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Document", "doc.txt", "Content"))).Value.Document;
        var two = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "two", "Two"))).Value;
        var three = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "three", "Three"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        var earlierSite = laterMoveAtA ? w.B : w.A;
        var laterSite = laterMoveAtA ? w.A : w.B;
        await w.ActAssertCommitted(new Move(earlierSite, w.Admin, page, three) { WithDescendants = false });
        await w.ActAssertCommitted(new Move(earlierSite, w.Admin, document, three));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var pageMove = await w.ActAssertCommitted(new Move(laterSite, w.Admin, page, two) { WithDescendants = false });
        var documentMove = await w.ActAssertCommitted(new Move(laterSite, w.Admin, document, two));
        await w.Heal(w.A, w.B);
        await w.Settle();

        // At the site that made the later move, the earlier move arrives last and loses: the
        // coordinates stay those of the move the register holds.
        foreach (var site in new[] { w.A, w.B })
        {
            var r = await w.Registers(site);
            Assert.Equal(new Register<EntityRef>(two, pageMove.Hlc!.Value), r.Pages[page.Id].ProjectId);
            Assert.Equal(pageMove.Changes[0].Coordinates, r.Pages[page.Id].ProjectIdOrigin);
            Assert.Equal(new Register<EntityRef>(two, documentMove.Hlc!.Value), r.Documents[document.Id].ProjectId);
            Assert.Equal(documentMove.Changes[0].Coordinates, r.Documents[document.Id].ProjectIdOrigin);
        }

        await w.AssertRegistersEqual(w.A, w.B);
    }

    // ---- N-3, on C-112 ----------------------------------------------------------------------

    [CaseFact("C-112", "N-1", "N-3")]
    public async Task N3_conversation_and_derived_rows_record_the_coordinates_of_their_change_vectors_share_their_sets_and_conversations_and_messages_have_version_7_keys()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var space = await w.ActAssertCommitted(new CreateEmbeddingSpace(
            w.A, w.Admin, new EmbeddingSpaceSpec(ModelBackend.Builtin, "model-file-hash", "settings", 4)));
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(
            w.A, w.Admin, new ModelProfileSpec("Embedding", ModelRole.Embedding, ModelBackend.Builtin, "model-file-hash") { EmbeddingSpace = space.Value }))).Value;
        var configuration = await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 200, 400, 20)));
        await w.ActAssertCommitted(new SetGlobalSetting(w.A, w.Admin, SettingKeys.ActiveChunkingConfigurationId, configuration.Value.Id.ToString()));
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "docs", "Documentation"))).Value;
        var created = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"))).Value;
        var conversation = await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.General));
        var message = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation.Value, MessageRole.User, "Question"));
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space.Value, profile, EmbeddingSpaceRole.Active));
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, space.Value, profile, EmbeddingSpaceRole.Active));
        var generation = await w.ActAssertCommitted(new PublishGeneration(
            w.A, w.Jobs, created.Revision, created.Page, 1, 1, configuration.Value, new ValueList<string>(["first", "second"])));
        await w.Settle();
        var set = await w.ActAssertCommitted(new PublishEmbeddings(w.A, w.Jobs, created.Revision, created.Page, generation.Value.Generation, space.Value));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var r = await w.Registers(site);
            Assert.Equal(conversation.Changes[0].Coordinates, r.Conversations[conversation.Value.Id].Origin);
            AssertVersion7Key(site, "conversation", conversation.Value, r.Conversations.ContainsKey(conversation.Value.Id));
            AssertVersion7Key(site, "message", message.Value, r.Messages.ContainsKey(message.Value.Id));
            Assert.Equal(message.Changes[0].Coordinates, r.Messages[message.Value.Id].Origin);
            Assert.Equal(configuration.Changes[0].Coordinates, r.ChunkingConfigurations[configuration.Value.Id].Origin);
            Assert.Equal(space.Changes[0].Coordinates, r.EmbeddingSpaces[space.Value.Id].Origin);
            Assert.Equal(generation.Last().Coordinates, r.Generations[generation.Value.Generation.Id].Origin);

            var vectors = (await w.Derived(site)).Embeddings.Values.Where(e => e.Space == space.Value).ToList();
            Assert.NotEmpty(vectors);
            Assert.All(vectors, e => Assert.Equal(set.Last().Coordinates, e.Origin));
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- N-3, on C-030 ----------------------------------------------------------------------

    [CaseFact("C-030", "N-3")]
    public async Task N3_a_subtree_move_gives_each_page_the_coordinates_of_its_own_move_and_a_later_write_of_another_field_keeps_them()
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, parent, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var child = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Child", "Text") { RequestedParent = parent });
        var other = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "two", "Two"))).Value;
        Assert.Equal(child.Changes[0].Coordinates, (await w.Registers(w.A)).Pages[child.Value.Page.Id].ProjectIdOrigin);

        var move = await w.ActAssertCommitted(new Move(w.A, w.Admin, parent, other));
        var log = await w.Log(w.A);
        Coordinates MoveOf(EntityRef target) =>
            Assert.Single(move.Changes, c => log.Changes.Single(s => s.Ref.Id == c.Id).Envelope.Entity == target).Coordinates;
        var parentMove = MoveOf(parent);
        var childMove = MoveOf(child.Value.Page);
        Assert.NotEqual(parentMove, childMove);

        await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, child.Value.Page) { Title = "Renamed", RequestedParent = Edit<EntityRef?>.To(null) });
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var r = await w.Registers(site);
            Assert.Equal(parentMove, r.Pages[parent.Id].ProjectIdOrigin);
            Assert.Equal(childMove, r.Pages[child.Value.Page.Id].ProjectIdOrigin);
            Assert.Equal(new Register<EntityRef>(other, move.Hlc!.Value), r.Pages[child.Value.Page.Id].ProjectId);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // N-1: the row is held at the site under its key, and the key is a UUID v7 (RFC 9562 layout).
    private static void AssertVersion7Key(SiteRef site, string row, EntityRef key, bool held)
    {
        Assert.True(held, $"N-1: {site} does not hold the {row} under the key {key} it was created with.");
        var bytes = key.Id.Value.ToByteArray(bigEndian: true);
        Assert.True(bytes[6] >> 4 == 7 && (bytes[8] & 0xC0) == 0x80, $"N-1: the {row}'s key {key} is not a UUID v7.");
    }

    private static async Task AssertOrigins(SpecWorld w, IEnumerable<(string Row, Func<RegisterState, Coordinates> Read, Coordinates Origin)> expected)
    {
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            foreach (var (row, read, origin) in expected)
            {
                Assert.True(read(registers) == origin, $"N-3: at {site} the {row} records {read(registers)}, not the coordinates {origin} of the change that created it.");
            }
        }
    }
}
