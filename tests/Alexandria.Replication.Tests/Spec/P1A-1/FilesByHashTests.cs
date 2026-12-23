using System.Security.Cryptography;
using System.Text;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Tests.Product;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Product;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// The handlers that take a file take its hash, its size and its media type and guess nothing (goal 5 of the
// brief; decision 115), and the lines a person writes about a revision or a version: Summary and Comment.
// Whether the blob is there is not asked here: that check is P1A-5's, which these tests must not forbid, so
// none says that a file without a blob is accepted. When P1A-5 adds it, its author gives these a blob first.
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

    public static TheoryData<string> Names => new(Handlers.Keys);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [SubjectTheory(Subjects.FilesByHash, "N-3", "111", "115")]
    [MemberData(nameof(Names))]
    public async Task A_handler_commits_its_rows_and_their_changes_together(string handler)
    {
        await using var w = await SliceWorld.Create();
        await w.AssertRowsAndChangesTogether(Handlers[handler]);
    }

    [SubjectTheory(Subjects.FilesByHash, "T-1", "111", "115")]
    [MemberData(nameof(Names))]
    public async Task A_handler_that_fails_leaves_neither_row_nor_change(string handler)
    {
        await using var w = await SliceWorld.Create();
        await w.AssertNeitherAfterAFault(Handlers[handler]);
    }

    [SubjectFact(Subjects.FilesByHash, "X-9", "115")]
    public async Task A_version_holds_the_hash_size_and_media_type_it_was_given_at_both_sites()
    {
        await using var w = await SliceWorld.Create();
        var (document, first) = (await ProductSlice.CreateDocument(w.Site, w.Administrator, w.Project, "Report", File1, Comment, Cancel)).AssertCommitted();
        var second = (await ProductSlice.AddVersion(w.Site, w.Administrator, document.Id, first.Id, File2, null, Cancel)).AssertCommitted();
        await w.Peer.PullFrom(w.Direct);

        foreach (var site in new[] { w.Direct, w.Peer })
        {
            AssertHolds(File1, await site.Read(r => r.Find<DocumentVersionRow>(first.Id, Cancel)));
            var added = await site.Read(r => r.Find<DocumentVersionRow>(second.Id, Cancel));
            AssertHolds(File2, added);
            Assert.Equal(first.Id, added!.ParentVersionId);
            Assert.Equal(["null", Comment], (await Column(site, "DocumentVersion", "Comment")).Order(StringComparer.Ordinal));
        }

        // The hash is on the envelope, by which the peer fetches the blob and the collector counts it (K-5).
        var change = (await w.Direct.Read(r => r.Changes(Cancel))).Single(c => c.EntityId == first.Id);
        Assert.Contains(File1.Hash.ToString(), change.BlobHashes, StringComparison.OrdinalIgnoreCase);
    }

    [SubjectFact(Subjects.FilesByHash, "P-7", "115")]
    public async Task An_attachment_holds_the_hash_size_and_media_type_it_was_given_at_both_sites()
    {
        await using var w = await SliceWorld.Create();
        var attachment = (await ProductSlice.AddAttachment(w.Site, w.Administrator, w.Page.Id, File1, Cancel)).AssertCommitted();
        await w.Peer.PullFrom(w.Direct);

        foreach (var site in new[] { w.Direct, w.Peer })
        {
            var row = await site.Read(r => r.Find<AttachmentRow>(attachment.Id, Cancel));
            Assert.Equal((File1.FileName, File1.Hash, File1.MediaType), (row!.FileName, row.BlobHash, row.MediaType));
            Assert.Equal([File1.SizeBytes.ToString(System.Globalization.CultureInfo.InvariantCulture)], await Column(site, "Attachment", "SizeBytes"));
        }
    }

    [SubjectFact(Subjects.FilesByHash, "P-4", "115")]
    public async Task A_revision_holds_its_summary_at_both_sites_and_one_without_holds_none()
    {
        await using var w = await SliceWorld.Create();
        (await ProductSlice.AddPageRevision(w.Site, w.Administrator, w.Page.Id, w.Revision, "second", Summary, Cancel)).AssertCommitted();
        await w.Peer.PullFrom(w.Direct);

        foreach (var site in new[] { w.Direct, w.Peer })
        {
            // The two others are the first revisions of the world's two pages.
            Assert.Equal(["null", "null", Summary], (await Column(site, "PageRevision", "Summary")).Order(StringComparer.Ordinal));
        }
    }

    // X-9: the change that creates a document holds nothing of its version, so that a purge of the version
    // has no other payload to redact. The comment is the version's.
    [SubjectFact(Subjects.FilesByHash, "X-9", "115")]
    public async Task The_change_that_creates_a_document_holds_nothing_of_its_version()
    {
        await using var w = await SliceWorld.Create();
        var (document, version) = (await ProductSlice.CreateDocument(w.Site, w.Administrator, w.Project, "Title", File1, Comment, Cancel)).AssertCommitted();

        var changes = await w.Direct.Read(r => r.Changes(Cancel));
        var payload = changes.Single(c => c.EntityId == document.Id).Payload!;
        Assert.All(
            new[] { Comment, File1.FileName, File1.MediaType, File1.Hash.ToString() },
            text => Assert.DoesNotContain(text, payload, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(Comment, changes.Single(c => c.EntityId == version.Id).Payload!, StringComparison.Ordinal);
    }

    // X-6: an expunged version's or revision's stub holds its place in the graph and no word a person wrote.
    [SubjectFact(Subjects.FilesByHash, "X-6", "115")]
    public async Task The_comment_and_the_summary_of_what_was_expunged_are_nowhere_at_either_site()
    {
        await using var w = await SliceWorld.Create();
        var (document, first) = (await ProductSlice.CreateDocument(w.Site, w.Administrator, w.Project, "Report", File1, Comment, Cancel)).AssertCommitted();
        (await ProductSlice.AddVersion(w.Site, w.Administrator, document.Id, first.Id, File2, null, Cancel)).AssertCommitted();
        var revision = (await ProductSlice.AddPageRevision(w.Site, w.Administrator, w.Page.Id, w.Revision, "second", Summary, Cancel)).AssertCommitted();
        (await ProductSlice.AddPageRevision(w.Site, w.Administrator, w.Page.Id, revision.Id, "third", null, Cancel)).AssertCommitted();
        await w.Peer.PullFrom(w.Direct);
        foreach (var site in new[] { w.Direct, w.Peer })
        {
            Assert.NotEmpty(await site.Store.FindText(Comment, Cancel));
            Assert.NotEmpty(await site.Store.FindText(Summary, Cancel));
        }

        (await w.Site.Expunge(w.Administrator, [first, revision], "asked for", Cancel)).AssertCommitted();
        await w.Peer.PullFrom(w.Direct);

        foreach (var site in new[] { w.Direct, w.Peer })
        {
            Assert.Empty(await site.Store.FindText(Comment, Cancel));
            Assert.Empty(await site.Store.FindText(Summary, Cancel));
            Assert.True((await site.Read(r => r.Find<DocumentVersionRow>(first.Id, Cancel)))!.IsStub);
            Assert.True((await site.Read(r => r.Find<PageRevisionRow>(revision.Id, Cancel)))!.IsStub);
        }
    }

    private static void AssertHolds(UploadedFile file, DocumentVersionRow? row) =>
        Assert.Equal((file.FileName, file.Hash, file.SizeBytes, file.MediaType), (row!.FileName, row.BlobHash!.Value, row.SizeBytes, row.MediaType));

    private static Task<IReadOnlyList<string>> Column(DirectSite site, string table, string column) =>
        RawDatabase.Query(site.ConnectionString, TestDatabases.OnPostgreSql, $"SELECT \"{column}\" FROM \"{table}\"");

    private static ContentHash HashOf(string text) => ContentHash.FromBytes(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
