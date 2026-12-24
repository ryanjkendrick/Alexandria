using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Model;

// A file's fields and the lines a person writes about a version or a revision, in the model (decision 115; X-6). These run on the model alone, whichever implementation
// the run selects.
public sealed class FileFieldsModelTests
{
    // The SHA-256 of the three bytes 61 C3 A9, written out so that the test computes nothing.
    private const string HashOfText = "561951c2b8c47984b8b4b8ae1f173a03d9c703f66cf36f145e27bc6145499f74";

    // The fields are the row's, so a seed carries them (I-9), and a version that merges two holds its own.
    [RuleFact("P-4", "P-7", "I-9")]
    public async Task A_seed_carries_the_files_fields_the_comment_and_the_summary()
    {
        await using var w = await ModelWorld();
        var (project, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var revision = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "text") { Summary = "a summary" })).Value;
        var (document, version) = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Report", "report.txt", "other"))).Value!;
        var left = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, document, version, "left") { FileName = "report.txt" })).Value;
        var right = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, document, version, "right") { FileName = "report.txt" })).Value;
        var merged = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, document, left, "a\u00E9")
        {
            MergedFrom = new ValueList<EntityRef>([right]),
            FileName = "report.txt",
            Comment = "a comment",
            MediaType = "text/plain",
        })).Value;
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "a\u00E9"))).Value;
        await w.Settle();

        var seeded = await w.SeedFrom(w.A, w.B);

        foreach (var site in new[] { w.A, seeded.Instance })
        {
            var rows = await w.Registers(site);
            var held = rows.Revisions[merged.Id];
            Assert.Equal((HashOfText, 3L, "text/plain", "a comment", null), (held.BlobHash?.ToString(), held.SizeBytes, held.MediaType, held.Comment, held.Summary));
            var file = rows.Attachments[attachment.Id];
            Assert.Equal((HashOfText, 3L, "application/octet-stream"), (file.BlobHash?.ToString(), file.SizeBytes, file.MediaType));
            var written = rows.Revisions[revision.Id];
            Assert.Equal(("a summary", null, null, null, null), (written.Summary, written.Comment, written.BlobHash, written.SizeBytes, written.MediaType));
        }
    }

    // "A comment or a summary that is empty or blank is none: the handler stores null" (decision 123): the change does not hold it either. One that holds a word is kept as
    // it was written, the blanks around it included.
    [RuleTheory("P-4")]
    [InlineData("", null)]
    [InlineData(" \u00A0\u3000\n", null)]
    [InlineData(" a word ", " a word ")]
    public async Task A_blank_comment_or_summary_is_none_and_any_other_is_kept_as_written(string written, string? kept)
    {
        await using var w = await ModelWorld();
        var (project, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var created = await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Report", "report.txt", "text") { Comment = written });
        var revised = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "text") { Summary = written });

        var revisions = (await w.Registers(w.A)).Revisions;
        Assert.Equal((kept, kept), (revisions[created.Value!.Version.Id].Comment, revisions[revised.Value.Id].Summary));
        Assert.Equal(kept is not null, (await w.StoredChange(w.A, created.Changes[1]))!.Envelope.Payload!.Contains("\"Comment\"", StringComparison.Ordinal));
        Assert.Equal(kept is not null, (await w.StoredChange(w.A, revised.Changes[0]))!.Envelope.Payload!.Contains("\"Summary\"", StringComparison.Ordinal));
    }

    // The envelope's BlobHashes are the "blobs the change references" (multi-site-replication.md), by which an unpruned change row keeps a blob (K-5): the change that brings a
    // file names it at both sites, the change that creates the document names none, and a stub, which holds nothing of what was removed (X-2), names none either.
    [RuleFact("K-5", "X-2")]
    public async Task The_change_that_brings_a_file_names_its_hash_until_it_is_a_stub()
    {
        await using var w = await ModelWorld();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var created = await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Report", "report.txt", "a\u00E9"));
        var attached = await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "a\u00E9"));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Empty(await Named(site, created.Changes[0]));
            Assert.Equal([HashOfText], await Named(site, created.Changes[1]));
            Assert.Equal([HashOfText], await Named(site, attached.Last()));
        }

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(created.Value!.Document), "asked for"));
        await w.Settle();

        Assert.Empty(await Named(w.A, created.Changes[1]));
        Assert.Empty(await Named(w.B, created.Changes[1]));

        async Task<IEnumerable<string>> Named(SiteRef site, ChangeRef change) => (await w.StoredChange(site, change))!.Envelope.BlobHashes.Select(h => h.ToString());
    }

    private static async Task<SpecWorld> ModelWorld(WorldSpec? spec = null) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(spec ?? WorldSpec.TwoSites, TestContext.Current.CancellationToken));
}
