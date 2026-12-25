using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.Forging;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// Case C-175 (D-7, D-4, D-2, X-5, X-9; decision 135): a publication and an embedding set whose scope leaves out the
// page, met where the page was purged and took their source with it. The purge check reads the scope and lets them by,
// and their source never arrives, so they are judged before anything asks for it.
public sealed class PurgedPageScopeTests
{
    private static readonly TimeSpan TenMinutes = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan PastEveryBound = TimeSpan.FromDays(2);

    /// <summary>Where the two changes are at B when it expunges the page.</summary>
    public enum When
    {
        NotReceived,
        HeldForSkew,
        HeldAsUnknown,
    }

    // Catches: the judgement made after the dependencies, so that both wait for a revision that will not come back:
    // the watermark stands still, lost history is reported, and a restore that replays them never opens; the
    // judgement left out for a change that comes from the buffer; the change taken for a no-op of the purge, with
    // nobody told of the fault.
    [CaseTheory("C-175", "D-7", "D-4", "D-2", "X-5", "X-9", Phase = "1A")]
    [InlineData(When.NotReceived)]
    [InlineData(When.HeldForSkew)]
    [InlineData(When.HeldAsUnknown)]
    public async Task C175_a_publication_and_a_set_that_leave_a_purged_page_out_of_their_scope_are_rejected_and_wait_for_nothing(When when)
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        if (when == When.HeldForSkew)
        {
            await w.Skew(w.A, TenMinutes);
        }

        var published = await Forging.PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, ChunksOf("text"));
        ChangeRef[] both =
        [
            published.Last(),
            (await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, published.Value.Generation, d.Space)).Last(),
        ];
        foreach (var change in both)
        {
            await w.Act(new ForgeInLog(w.A, change, change, new Forgery.OtherScope(new PurgeScope([d.Revision]))));
        }

        var last = await LabelAssertCommitted(w, w.A, "after them");
        if (when != When.NotReceived)
        {
            if (when == When.HeldAsUnknown)
            {
                var types = new List<ChangeType>();
                foreach (var change in both)
                {
                    var envelope = (await w.StoredChange(w.A, change))!.Envelope;
                    types.Add(new ChangeType(envelope.EntityType, envelope.Operation));
                }

                await w.SetBuild(w.B, SiteBuild.Current with { UnknownChangeTypes = new ValueSet<ChangeType>(types) });
            }

            await w.Pull(w.B, w.A);
            var held = await w.Replication(w.B);
            Assert.All(both, c => held.AssertBufferHolds(c, when == When.HeldForSkew ? BufferReason.ClockSkew : BufferReason.UnknownOperation));
        }

        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(d.Page), "removed at once"));
        var backup = await w.TakeBackup(w.B);
        await w.SetBuild(w.B, SiteBuild.Current);
        await w.Elapse(TenMinutes);

        await w.Pull(w.B, w.A);

        await AssertRejectedAndPassed(w, w.B, both, last);
        await w.Elapse(PastEveryBound);
        await w.Pull(w.B, w.A);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.LostHistory);

        // B is lost, and restored from the backup it took before it judged either.
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        Assert.Equal(RestoreStep.Open, restored.Step);
        await AssertRejectedAndPassed(w, restored.Instance, both, last);
        (await w.Report(restored.Instance)).AssertNoActiveAlert(AlertKind.LostHistory);
    }

    private static async Task AssertRejectedAndPassed(SpecWorld w, SiteRef site, IEnumerable<ChangeRef> both, ChangeRef last)
    {
        foreach (var change in both)
        {
            await AssertRejectedAndReported(w, site, change, ChangeDisposition.Rejected(RejectionReason.Fault), "a change that leaves the page out of its scope");
        }

        (await w.Replication(site)).AssertBufferEmpty();
        await AssertPassed(w, site, last);
        var rows = await w.Registers(site);
        Assert.Empty(rows.Generations);
        Assert.Empty((await w.Derived(site)).Embeddings);
    }
}
