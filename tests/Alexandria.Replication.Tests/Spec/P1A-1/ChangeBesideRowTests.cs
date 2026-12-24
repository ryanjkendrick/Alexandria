using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Sites;
using Alexandria.Replication.Tests.Product;
using Alexandria.Simulation.Product;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// The change beside the row (goal 4 of the brief; decision 111): a local write to a replicated table and the
// change that carries it commit in one transaction. For each handler of the slice the rows it wrote are
// compared with the changes it logged, and the same write is made to fail, once as its change is inserted and
// once as its transaction commits, after which neither is there. The handlers of documents and attachments are held in
// FilesByHashTests, since their requests change in this package, and that of a sign-in name in SignInNameTests.
public sealed class ChangeBesideRowTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly SiteId ThirdSite = new(Guid.Parse("0c000000-0000-0000-0000-0000000000ea"));

    private static readonly Dictionary<string, Func<SliceWorld, Task<bool>>> Handlers = new(StringComparer.Ordinal)
    {
        ["create project"] = async w => (await w.Site.CreateProject(w.Administrator, "second", "Second", Cancel)).IsCommitted,
        ["update project"] = async w => (await w.Site.UpdateProject(
            w.Administrator, w.Project, new ProjectEdit(null, new FieldValue<string>("Renamed"), new FieldValue<ProjectVisibility>(ProjectVisibility.Internal), null), Cancel)).IsCommitted,
        ["create page"] = async w => (await w.Site.CreatePage(w.Administrator, w.Project, "Another", "Text", null, null, Cancel)).IsCommitted,
        ["update page"] = async w => (await w.Site.UpdatePage(w.Administrator, w.Page.Id, new PageEdit(new FieldValue<string>("Retitled"), null, null), Cancel)).IsCommitted,
        ["move page"] = async w => (await w.Site.Move(w.Administrator, w.Page, w.OtherProject, null, withDescendants: false, Cancel)).IsCommitted,
        ["add revision"] = async w => (await ProductSlice.AddPageRevision(w.Site, w.Administrator, w.Page.Id, w.Revision, "second", null, Cancel)).IsCommitted,
        ["delete page"] = async w => (await w.Site.Delete(w.Administrator, w.Page, Cancel)).IsCommitted,
        ["restore page"] = async w => (await w.Site.Restore(w.Administrator, w.DeletedPage, Cancel)).IsCommitted,
        ["create principal"] = async w => (await w.Site.CreatePrincipal(w.Administrator, new PrincipalRequest(PrincipalKind.User, "Reader"), Cancel)).IsCommitted,
        ["update principal"] = async w => (await w.Site.UpdatePrincipal(w.Administrator, w.User.Id, new FieldValue<string>("Renamed"), new FieldValue<bool>(true), Cancel)).IsCommitted,
        ["set password"] = async w => (await ProductSlice.SetPassword(w.Site, w.Administrator, w.User.Id, "a-test-value-only", Cancel)).IsCommitted,
        ["add member"] = async w => (await w.Site.SetMember(w.Administrator, new MemberRequest.ProjectMember(w.Project, w.User.Id, ProjectRole.Editor), Cancel)).IsCommitted,
        ["add group member"] = async w => (await w.Site.SetMember(w.Administrator, new MemberRequest.GroupMember(w.Group.Id, w.User.Id, IsMember: true), Cancel)).IsCommitted,
        ["delete project"] = async w => (await w.Site.Delete(w.Administrator, new EntityRef(EntityKind.Project, w.OtherProject), Cancel)).IsCommitted,
        ["register peer"] = async w => (await w.Site.RegisterPeer(w.Administrator, ThirdSite, Cancel)).IsCommitted,
        ["expunge page"] = async w => (await w.Site.Expunge(w.Administrator, [w.Page], "asked for", Cancel)).IsCommitted,
        ["grant role"] = async w => (await w.Site.SetMember(w.Administrator, new MemberRequest.RoleHeld(w.User.Id, SystemRole.ProjectCreator, IsRevoked: false), Cancel)).IsCommitted,
        ["create label"] = async w => (await w.Site.CreateLabel(w.Administrator, "Label", Cancel)).IsCommitted,
        ["write audit event"] = async w => (await w.Site.WriteAuditEvent(w.Administrator, AuditClass.Activity, "looked", null, Cancel)).IsCommitted,
        ["set global setting"] = async w => (await w.Site.SetGlobalSetting(w.Administrator, "Greeting", "Hello", Cancel)).IsCommitted,
        ["create chunking configuration"] = async w =>
            (await w.Site.CreateChunkingConfiguration(w.Administrator, new ChunkingSettingsRequest("words", 200, 240, 20), Cancel)).IsCommitted,
        ["publish generation"] = async w => (await ProductSlice.PublishGeneration(
            w.Site, w.Administrator, new EntityRef(EntityKind.PageRevision, w.Revision), w.Page, w.Configuration, ["one", "two"], Cancel)).IsCommitted,
    };

    public static TheoryData<string> Names => new(Handlers.Keys);

    [SubjectTheory(Subjects.ChangeBesideRowHeld, "N-3", "111", ProductOnly = true)]
    [MemberData(nameof(Names))]
    public async Task A_handler_commits_its_rows_and_their_changes_together(string handler)
    {
        await using var w = await SliceWorld.Create();
        await w.AssertRowsAndChangesTogether(Handlers[handler]);
    }

    [SubjectTheory(Subjects.ChangeBesideRowHeld, "T-1", "111", ProductOnly = true)]
    [MemberData(nameof(Names))]
    public async Task A_handler_that_fails_leaves_neither_row_nor_change(string handler)
    {
        await using var w = await SliceWorld.Create();
        await w.AssertNeitherAfterAFault(Handlers[handler]);
    }
}
