using System.Security.Cryptography;
using System.Text;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Tests.Product;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Product;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// The handlers that take a file take its hash, its size and its media type and guess nothing (goal 5 of the
// brief; decision 115), and the lines a person writes about a revision or a version: Summary and Comment.
// Whether the blob is there is not asked here: that check is P1A-5's, which these tests must not forbid, so
// none says that a file without a blob is accepted. When P1A-5 adds it, its author gives these a blob first.
// What a site holds and its peer receives is asked through the contract, where a file is its content.
public sealed class FilesByHashTests
{
    private const string Comment = "zqcomment about this version";
    private const string Summary = "zqsummary of this revision";

    // The media type is not the one the name would suggest, and the size not that of any text here.
    private static readonly UploadedFile File1 = new("report.txt", HashOf("first"), 5_000_000_123, "application/x-first");
    private static readonly UploadedFile File2 = new("report.pdf", HashOf("second"), 0, "application/x-second");

    private static readonly Dictionary<string, Func<SliceWorld, Task<bool>>> Handlers = new(StringComparer.Ordinal)
    {
        ["create document"] = async w => (await ProductSlice.CreateDocument(w.Site, w.Administrator, w.Project, "Report", File1, Comment, Cancel)).IsCommitted,
        ["add attachment"] = async w => (await ProductSlice.AddAttachment(w.Site, w.Administrator, w.Page.Id, File1, Cancel)).IsCommitted,
        ["add revision with a summary"] = async w =>
            (await ProductSlice.AddPageRevision(w.Site, w.Administrator, w.Page.Id, w.Revision, "second", Summary, Cancel)).IsCommitted,
    };

    // The handlers whose requests do not change, and the version, which needs a document to add it to.
    private static readonly Dictionary<string, Func<SliceWorld, Task<bool>>> HandlersOfWhatIsThere = new(StringComparer.Ordinal)
    {
        ["add version"] = async w => (await ProductSlice.AddVersion(w.Site, w.Administrator, w.Files!.Document.Id, w.Files.Version.Id, File2, Comment, Cancel)).IsCommitted,
        ["update document"] = async w => (await w.Site.UpdateDocument(
            w.Administrator, w.Files!.Document.Id, new FieldValue<string>("Retitled"), new FieldValue<string>("folder"), Cancel)).IsCommitted,
        ["move document"] = async w => (await w.Site.Move(w.Administrator, w.Files!.Document, w.OtherProject, null, withDescendants: false, Cancel)).IsCommitted,
        ["delete document"] = async w => (await w.Site.Delete(w.Administrator, w.Files!.Document, Cancel)).IsCommitted,
        ["restore document"] = async w => (await w.Site.Restore(w.Administrator, w.Files!.DeletedDocument, Cancel)).IsCommitted,
        ["delete attachment"] = async w => (await w.Site.Delete(w.Administrator, w.Files!.Attachment, Cancel)).IsCommitted,
    };

    public static TheoryData<string> Names => new(Handlers.Keys);

    public static TheoryData<string> NamesOfWhatIsThere => new(HandlersOfWhatIsThere.Keys);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [SubjectTheory(Subjects.FilesByHash, "N-3", "111", "115", ProductOnly = true)]
    [MemberData(nameof(Names))]
    public async Task A_handler_commits_its_rows_and_their_changes_together(string handler)
    {
        await using var w = await SliceWorld.Create();
        await w.AssertRowsAndChangesTogether(Handlers[handler]);
    }

    [SubjectTheory(Subjects.FilesByHash, "T-1", "111", "115", ProductOnly = true)]
    [MemberData(nameof(Names))]
    public async Task A_handler_that_fails_leaves_neither_row_nor_change(string handler)
    {
        await using var w = await SliceWorld.Create();
        await w.AssertNeitherAfterAFault(Handlers[handler]);
    }

    [SubjectTheory(Subjects.FilesByHash, "N-3", "111", "115", ProductOnly = true)]
    [MemberData(nameof(NamesOfWhatIsThere))]
    public async Task A_handler_of_a_document_or_an_attachment_commits_its_rows_and_their_changes_together(string handler)
    {
        await using var w = await SliceWorld.CreateWithFiles(File1);
        await w.AssertRowsAndChangesTogether(HandlersOfWhatIsThere[handler]);
    }

    [SubjectTheory(Subjects.FilesByHash, "T-1", "111", "115", ProductOnly = true)]
    [MemberData(nameof(NamesOfWhatIsThere))]
    public async Task A_handler_of_a_document_or_an_attachment_that_fails_leaves_neither_row_nor_change(string handler)
    {
        await using var w = await SliceWorld.CreateWithFiles(File1);
        await w.AssertNeitherAfterAFault(HandlersOfWhatIsThere[handler]);
    }

    // The size is not that of any text here, and the change's envelope names the hash, by which the peer fetches the
    // blob and the collector counts it (K-5). The contract gives a file as its content, so only the handler can be asked.
    [SubjectFact(Subjects.FilesByHash, "K-5", "115", ProductOnly = true)]
    public async Task A_handler_takes_the_hash_and_the_size_as_they_are_given()
    {
        await using var w = await SliceWorld.Create();
        var (document, first) = (await ProductSlice.CreateDocument(w.Site, w.Administrator, w.Project, "Report", File1, Comment, Cancel)).AssertCommitted();
        var second = (await ProductSlice.AddVersion(w.Site, w.Administrator, document.Id, first.Id, File2, null, Cancel)).AssertCommitted();
        var attachment = (await ProductSlice.AddAttachment(w.Site, w.Administrator, w.Page.Id, File1, Cancel)).AssertCommitted();

        AssertHolds(File1, await w.Direct.Read(r => r.Find<DocumentVersionRow>(first.Id, Cancel)));
        AssertHolds(File2, await w.Direct.Read(r => r.Find<DocumentVersionRow>(second.Id, Cancel)));
        var row = await w.Direct.Read(r => r.Find<AttachmentRow>(attachment.Id, Cancel));
        Assert.Equal((File1.FileName, File1.Hash, File1.MediaType), (row!.FileName, row.BlobHash, row.MediaType));
        Assert.Equal(
            [File1.SizeBytes.ToString(System.Globalization.CultureInfo.InvariantCulture)],
            await RawDatabase.Query(w.Direct.ConnectionString, TestDatabases.OnPostgreSql, "SELECT \"SizeBytes\" FROM \"Attachment\""));
        var changes = await w.Direct.Read(r => r.Changes(Cancel));
        foreach (var (id, file) in new[] { (first.Id, File1), (second.Id, File2), (attachment.Id, File1) })
        {
            Assert.Contains(file.Hash.ToString(), changes.Single(c => c.EntityId == id).BlobHashes, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ---- Through the contract --------------------------------------------------------------------------

    [SubjectFact(Subjects.FilesByHash, "X-9", "115")]
    public async Task A_version_holds_its_files_hash_size_and_media_type_and_its_comment_at_both_sites()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "project", "Project"))).Value;
        var (document, first) = (await w.ActAssertCommitted(
            new CreateDocument(w.A, w.Admin, project, "Report", "report.txt", "Straße") { Comment = Comment, MediaType = "application/x-first" })).Value!;
        var second = (await w.ActAssertCommitted(
            new AddRevision(w.A, w.Admin, document, first, "second") { FileName = "report.pdf", MediaType = "application/x-second" })).Value;
        var third = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, document, second, "") { FileName = "report.pdf" })).Value;
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var revisions = (await w.Registers(site)).Revisions;
            Assert.Equal(("report.txt", HashOf("Straße"), 7L, "application/x-first", Comment), Of(revisions[first.Id]));
            Assert.Equal(("report.pdf", HashOf("second"), 6L, "application/x-second", null), Of(revisions[second.Id]));
            Assert.Equal(("report.pdf", HashOf(""), 0L, "application/octet-stream", null), Of(revisions[third.Id]));
            Assert.All(new[] { first, second, third }, v => Assert.Null(revisions[v.Id].Summary));
        }

        static (string?, ContentHash?, long?, string?, string?) Of(RevisionView version) =>
            (version.FileName, version.BlobHash, version.SizeBytes, version.MediaType, version.Comment);
    }

    [SubjectFact(Subjects.FilesByHash, "P-7", "115")]
    public async Task An_attachment_holds_its_files_hash_size_and_media_type_at_both_sites()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "Straße") { MediaType = "application/x-first" })).Value;
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var held = (await w.Registers(site)).Attachments[attachment.Id];
            Assert.Equal(("file.txt", HashOf("Straße"), 7L, "application/x-first"), (held.FileName, held.BlobHash, held.SizeBytes, held.MediaType));
        }
    }

    [SubjectFact(Subjects.FilesByHash, "P-4", "115")]
    public async Task A_revision_holds_its_summary_at_both_sites_and_one_without_holds_none()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var second = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "second") { Summary = Summary })).Value;
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var revisions = (await w.Registers(site)).Revisions;
            Assert.Equal(Summary, revisions[second.Id].Summary);
            Assert.Null(revisions[first.Id].Summary);
            Assert.Null(revisions[second.Id].Comment);
        }
    }

    // Two forms of nothing would make two screens differ over a difference no person made.
    [SubjectTheory(Subjects.FilesByHash, "P-4", "115", "123")]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(" \t\r\n")]
    public async Task An_empty_or_blank_comment_or_summary_is_none(string nothing)
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, initial) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var (document, first) = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Report", "report.txt", "first") { Comment = nothing })).Value!;
        var second = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, document, first, "second") { FileName = "report.txt", Comment = nothing })).Value;
        var third = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, document, second, "third") { FileName = "report.txt", Comment = Comment })).Value;
        var revision = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, initial, "second") { Summary = nothing })).Value;
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var revisions = (await w.Registers(site)).Revisions;
            Assert.Equal((null, null, Comment), (revisions[first.Id].Comment, revisions[second.Id].Comment, revisions[third.Id].Comment));
            Assert.Null(revisions[revision.Id].Summary);
        }
    }

    // Whatever the name would suggest: nothing is guessed.
    [SubjectFact(Subjects.FilesByHash, "115", "123")]
    public async Task The_media_type_is_that_of_unknown_bytes_where_the_write_gives_none()
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var (document, first) = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Report", "report.pdf", "first"))).Value!;
        var second = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, document, first, "second") { FileName = "report.txt" })).Value;
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "image.png", "bytes"))).Value;
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.Equal(
                ("application/octet-stream", "application/octet-stream", "application/octet-stream"),
                (registers.Revisions[first.Id].MediaType, registers.Revisions[second.Id].MediaType, registers.Attachments[attachment.Id].MediaType));
        }
    }

    // X-9: the change that creates a document holds nothing of its version, so that a purge of the version has no
    // other payload to redact. The comment and the media type are the version's.
    [SubjectFact(Subjects.FilesByHash, "X-9", "115")]
    public async Task The_change_that_creates_a_document_holds_nothing_of_its_version()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "project", "Project"))).Value;
        var created = await w.ActAssertCommitted(
            new CreateDocument(w.A, w.Admin, project, "Title", "zqname.txt", "text") { Comment = Comment, MediaType = "application/x-zqtype" });
        var (creation, addition) = (created.Changes[0], created.Changes[1]);

        foreach (var marker in new[] { Comment, "zqname.txt", "application/x-zqtype" })
        {
            var changes = (await w.FindText(w.A, marker)).Found.Select(f => f.Change).OfType<ChangeRef>().ToList();
            Assert.Contains(addition, changes);
            Assert.DoesNotContain(creation, changes);
        }
    }

    // X-6: an expunged version's or revision's stub holds its place in the graph and no word a person wrote.
    [SubjectFact(Subjects.FilesByHash, "X-6", "115")]
    public async Task The_comment_and_the_summary_of_what_was_expunged_are_nowhere_at_either_site()
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, initial) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var (document, version) = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Report", "report.txt", "first") { Comment = Comment })).Value!;
        await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, document, version, "second") { FileName = "report.txt" });
        var revision = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, initial, "second") { Summary = Summary })).Value;
        await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, revision, "third"));
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.False((await w.FindText(site, Comment)).IsEmpty, $"Setup: the comment was expected at {site}.");
            Assert.False((await w.FindText(site, Summary)).IsEmpty, $"Setup: the summary was expected at {site}.");
        }

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, new ExpungeTarget.Entities(new ValueList<EntityRef>([version, revision])), "asked for"));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Empty((await w.FindText(site, Comment)).Found);
            Assert.Empty((await w.FindText(site, Summary)).Found);
            var revisions = (await w.Registers(site)).Revisions;
            Assert.All(
                new[] { revisions[version.Id], revisions[revision.Id] },
                r => Assert.Equal((true, null, null, null, null, null), (r.IsStub, r.Summary, r.Comment, r.BlobHash, r.SizeBytes, r.MediaType)));
        }
    }

    private static void AssertHolds(UploadedFile file, DocumentVersionRow? row) =>
        Assert.Equal((file.FileName, file.Hash, file.SizeBytes, file.MediaType), (row!.FileName, row.BlobHash!.Value, row.SizeBytes, row.MediaType));

    private static ContentHash HashOf(string text) => ContentHash.FromBytes(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
