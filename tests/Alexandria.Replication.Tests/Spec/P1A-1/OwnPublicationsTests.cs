using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// What decision 140 says of a site's own publication and embedding set, and no case does (D-7): the site refuses as
// invalid what its peer would reject, and stores nothing.
public sealed class OwnPublicationsTests
{
    public enum Wrong
    {
        PublicationOfAnotherPage,
        SetOfAnotherPage,
        SetOfAnotherSourcesGeneration,
        SetOfAGenerationNotHere,
    }

    // A holds two pages of one project, each with a published generation, and B publishes a third generation that A has
    // not received.
    // Catches: a change written that every other site rejects for good; a set that waits for its generation at its origin.
    [SubjectTheory(Subjects.OwnPublicationsHeld, "D-7", "D-1", "140")]
    [InlineData(Wrong.PublicationOfAnotherPage)]
    [InlineData(Wrong.SetOfAnotherPage)]
    [InlineData(Wrong.SetOfAnotherSourcesGeneration)]
    [InlineData(Wrong.SetOfAGenerationNotHere)]
    public async Task A_publication_or_a_set_that_its_receiver_would_reject_is_refused_as_invalid_and_stores_nothing(Wrong wrong)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var other = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, d.Project, "Another", "Text"))).Value;
        await w.Settle();
        var own = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("text"))).Value.Generation;
        var others = (await PublishAssertCommitted(w, w.A, other.Revision, other.Page, d.Configuration, Chunks("another"))).Value.Generation;
        var notHere = (await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks("text"), extractor: 2)).Value.Generation;
        var (log, registers, derived) = ((await w.Log(w.A)).Changes, await w.Registers(w.A), await w.Derived(w.A));

        switch (wrong)
        {
            case Wrong.PublicationOfAnotherPage:
                (await w.Act(new PublishGeneration(w.A, w.Jobs, d.Revision, other.Page, 3, 1, d.Configuration, Chunks("text")))).AssertRefused(RefusalKind.Invalid);
                break;
            case Wrong.SetOfAnotherPage:
                (await w.Act(new PublishEmbeddings(w.A, w.Jobs, d.Revision, other.Page, own, d.Space))).AssertRefused(RefusalKind.Invalid);
                break;
            case Wrong.SetOfAnotherSourcesGeneration:
                (await w.Act(new PublishEmbeddings(w.A, w.Jobs, d.Revision, d.Page, others, d.Space))).AssertRefused(RefusalKind.Invalid);
                break;
            default:
                (await w.Act(new PublishEmbeddings(w.A, w.Jobs, d.Revision, d.Page, notHere, d.Space))).AssertRefused(RefusalKind.Invalid);
                break;
        }

        Assert.Equal(log, (await w.Log(w.A)).Changes);
        Assert.Equal(registers, await w.Registers(w.A));
        Assert.Equal(derived, await w.Derived(w.A));

        // Nothing else was in the way of it.
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, own, d.Space);
    }
}
