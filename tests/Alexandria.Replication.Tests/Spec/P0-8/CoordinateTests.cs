using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_8;

// Rule N-3 (rows record origin coordinates), attached to case C-030, whose unseen-content flag
// reads the coordinates a page's ProjectId register holds. The coordinates of a derived row created
// at both sites are asserted with C-052 (IdentifierTests); those of a generation are G-3's (C-112).
public sealed class CoordinateTests
{
    [CaseFact("C-030", "N-3")]
    public async Task N3_every_row_created_by_a_change_of_its_own_records_that_changes_coordinates_at_the_origin_and_the_peer()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"));
        var page = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project.Value, "Page", "Text"));
        var document = await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project.Value, "Document", "doc.txt", "Content"));
        var attachment = await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page.Value.Page, "notes.txt", "Notes"));
        var label = await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "release-notes"));
        var user = await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("User")));
        var membership = await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectMembership(project.Value, user.Value, ProjectRole.Viewer)));
        var conversation = await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.General));
        var message = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation.Value, MessageRole.User, "Question"));
        var audit = await w.ActAssertCommitted(new WriteAuditEvent(w.A, w.Admin, AuditClass.Activity, "viewed") { Target = page.Value.Page });
        var configuration = await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 200, 400, 20)));
        var space = await w.ActAssertCommitted(new CreateEmbeddingSpace(w.A, w.Admin, new EmbeddingSpaceSpec(ModelBackend.Builtin, "model-file-hash", "settings", 4)));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var r = await w.Registers(site);
            Assert.Equal(project.Changes[0].Coordinates, r.Projects[project.Value.Id].Origin);
            Assert.Equal(page.Changes[0].Coordinates, r.Pages[page.Value.Page.Id].Origin);
            Assert.Equal(page.Changes[0].Coordinates, r.Pages[page.Value.Page.Id].ProjectIdOrigin);
            Assert.Equal(page.Changes[1].Coordinates, r.Revisions[page.Value.Revision.Id].Origin);
            Assert.Equal(document.Changes[0].Coordinates, r.Documents[document.Value.Document.Id].Origin);
            Assert.Equal(document.Changes[0].Coordinates, r.Documents[document.Value.Document.Id].ProjectIdOrigin);
            Assert.Equal(document.Changes[1].Coordinates, r.Revisions[document.Value.Version.Id].Origin);
            Assert.Equal(attachment.Changes[0].Coordinates, r.Attachments[attachment.Value.Id].Origin);
            Assert.Equal(label.Changes[0].Coordinates, r.Labels[label.Value.Id].Origin);
            Assert.Equal(user.Changes[0].Coordinates, r.Principals[user.Value.Id].Origin);
            Assert.Equal(membership.Changes[0].Coordinates, r.Relations[membership.Value.Id].Origin);
            Assert.Equal(conversation.Changes[0].Coordinates, r.Conversations[conversation.Value.Id].Origin);
            Assert.Equal(message.Changes[0].Coordinates, r.Messages[message.Value.Id].Origin);
            Assert.Equal(audit.Changes[0].Coordinates, r.AuditEvents[audit.Value.Id].Origin);
            Assert.Equal(configuration.Changes[0].Coordinates, r.ChunkingConfigurations[configuration.Value.Id].Origin);
            Assert.Equal(space.Changes[0].Coordinates, r.EmbeddingSpaces[space.Value.Id].Origin);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    [CaseTheory("C-030", "N-3")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task N3_project_id_origin_is_the_coordinates_of_the_write_the_register_holds_not_of_the_write_last_applied(bool laterMoveAtA)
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
        await w.ActAssertCommitted(new Move(earlierSite, w.Admin, page, three));
        await w.ActAssertCommitted(new Move(earlierSite, w.Admin, document, three));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var pageMove = await w.ActAssertCommitted(new Move(laterSite, w.Admin, page, two));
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

        await w.AssertFreshOk(w.A, w.B);
    }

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
}
