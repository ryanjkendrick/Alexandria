using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// Decision 134: a media type that is empty or only white space was not given. No case says so, so the test is one
// of a subject of the package.
public sealed class MediaTypeTests
{
    // Catches: a blank stored as the type of the file, or refused; the type guessed from the file's name.
    [SubjectTheory(Subjects.BlankMediaType, "115", "134")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(" \t\r\n")]
    public async Task A_media_type_that_is_not_given_or_blank_is_the_type_of_any_file(string? blank)
    {
        const string Any = "application/octet-stream";
        await using var w = await SpecWorld.TwoSites();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);

        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Guide", "guide.pdf", "one") { MediaType = blank })).Value;
        var version = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, document.Document, document.Version, "two") { FileName = "guide.pdf", MediaType = blank })).Value;
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "plan.pdf", "three") { MediaType = blank })).Value;
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var rows = await w.Registers(site);
            Assert.Equal(
                (Any, Any, Any),
                (rows.Revisions[document.Version.Id].MediaType, rows.Revisions[version.Id].MediaType, rows.Attachments[attachment.Id].MediaType));
        }
    }

    // Catches: a type that is given trimmed, judged or put in another form with the blank ones.
    [SubjectFact(Subjects.BlankMediaType, "115", "134")]
    public async Task A_media_type_that_is_given_stays_as_it_is_with_the_space_around_it()
    {
        const string Given = " text/plain ";
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.CreateProjectWithPageAssertCommitted(w.A)).Project;

        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Guide", "guide.txt", "one") { MediaType = Given })).Value;
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(Given, (await w.Registers(site)).Revisions[document.Version.Id].MediaType);
        }
    }
}
