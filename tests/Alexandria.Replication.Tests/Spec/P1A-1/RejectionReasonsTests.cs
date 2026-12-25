using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.Forging;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// What decision 140 says of a rejection and no case does (D-7, D-9): which reason is recorded where more than one ground
// holds, and that what a build cannot read waits before any rule of its row judges it. Each change is made by one forgery
// on another: the second is given to the change that the first made.
public sealed class RejectionReasonsTests
{
    [Flags]
    public enum Ground
    {
        /// <summary>The purge scope does not name the source.</summary>
        Contradiction = 1,

        /// <summary>A chunk says page 0.</summary>
        Form = 2,

        /// <summary>A chunk's text holds U+0000 (R-9).</summary>
        Text = 4,

        /// <summary>The hash is that of other chunks.</summary>
        Hash = 8,

        /// <summary>It gives another page than its source has.</summary>
        AnotherPage = 16,
    }

    // Catches: the grounds asked in another order, so that two sites report one change under two reasons.
    [SubjectTheory(Subjects.RejectionReasons, "D-7", "G-3", "140")]
    [InlineData(Ground.Contradiction | Ground.Form, RejectionReason.Fault)]
    [InlineData(Ground.Contradiction | Ground.Hash, RejectionReason.Fault)]
    [InlineData(Ground.Form | Ground.Hash, RejectionReason.MalformedChunk)]
    [InlineData(Ground.Form | Ground.AnotherPage, RejectionReason.MalformedChunk)]
    [InlineData(Ground.Hash | Ground.AnotherPage, RejectionReason.WrongOutputHash)]
    [InlineData(Ground.Contradiction | Ground.Form | Ground.Hash | Ground.AnotherPage, RejectionReason.Fault)]
    public Task Where_more_than_one_ground_holds_the_reason_recorded_is_the_first(Ground grounds, RejectionReason expected) =>
        Rejected(grounds, expected);

    // Catches: a refused text reported as a chunk without its form, or as a wrong hash where the hash is wrong too.
    [SubjectTheory(Subjects.RefusedText, "D-7", "R-9", "G-3", "140")]
    [InlineData(Ground.Text, RejectionReason.Fault)]
    [InlineData(Ground.Form | Ground.Text, RejectionReason.MalformedChunk)]
    [InlineData(Ground.Text | Ground.Hash, RejectionReason.Fault)]
    public Task A_refused_text_comes_after_the_form_and_before_the_hash(Ground grounds, RejectionReason expected) =>
        Rejected(grounds, expected);

    private static async Task Rejected(Ground grounds, RejectionReason reason)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var other = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, d.Project, "Another", "Text"))).Value.Page;
        await w.Settle();
        var forged = await LabelAssertCommitted(w, w.A, "forged");
        var publication = (await P0_15.DerivedSetup.PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("text"))).Last();
        var chunks = ChunksOf("text");
        chunks = grounds.HasFlag(Ground.Form) ? chunks.With(ChunkFault.PageZero) : chunks;
        chunks = grounds.HasFlag(Ground.Text) ? chunks.With(ChunkFault.RefusedText) : chunks;
        var hash = GenerationOutput.OfChunks(grounds.HasFlag(Ground.Hash) ? ChunksOf("another") : chunks);
        await w.Act(new ForgeInLog(w.A, forged, publication, new Forgery.Publication(chunks, hash)));
        if (grounds.HasFlag(Ground.AnotherPage))
        {
            await w.Act(new ForgeInLog(w.A, forged, forged, new Forgery.OtherSourceRoot(other)));
        }

        if (grounds.HasFlag(Ground.Contradiction))
        {
            var root = grounds.HasFlag(Ground.AnotherPage) ? other : d.Page;
            await w.Act(new ForgeInLog(w.A, forged, forged, new Forgery.OtherScope(new PurgeScope([root]))));
        }

        var pulled = await w.PullThrough(w.B, w.A, forged);

        var expected = ChangeDisposition.Rejected(reason);
        pulled.Got(forged).AssertDisposition(expected, grounds.ToString());
        await AssertRejectedAndReported(w, w.B, forged, expected, grounds.ToString());
        Assert.Empty((await w.Registers(w.B)).Generations);
        await AssertPassed(w, w.B, forged);
    }

    // R-5 rejects a second write to a revision, whatever it says. One that the build cannot read says nothing to it.
    // Catches: the row's rule asked before the payload is read, so that a change which a later build may apply is lost.
    [SubjectFact(Subjects.RejectionReasons, "D-9", "D-7", "R-5", "140")]
    public async Task A_second_write_to_a_revision_that_the_build_cannot_read_waits_and_is_not_rejected()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var added = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, (await w.Projections(w.A)).Content[page.Id].CurrentRevision!.Value, "More"));
        await w.Settle();
        var readable = await LabelAssertCommitted(w, w.A, "readable");
        var unreadable = await LabelAssertCommitted(w, w.A, "unreadable");
        foreach (var change in new[] { readable, unreadable })
        {
            await w.Act(new ForgeInLog(w.A, change, added.Last(), new Forgery.SecondWrite()));
        }

        await w.Act(new ForgeInLog(w.A, unreadable, unreadable, new Forgery.UnknownMember("AddedByALaterBuild")));

        var pulled = await w.Pull(w.B, w.A);

        pulled.Got(readable).AssertDisposition(ChangeDisposition.Rejected(RejectionReason.SecondWrite), "the second write that can be read");
        pulled.Got(unreadable).AssertBuffered(BufferReason.UnknownOperation, "the second write that cannot be read");
        (await w.Replication(w.B)).AssertBufferHolds(unreadable, BufferReason.UnknownOperation);
        Assert.DoesNotContain((await w.Report(w.B)).AssertAlertActive(AlertKind.ChangeRejected), a => a.Changes.Contains(unreadable));
    }
}
