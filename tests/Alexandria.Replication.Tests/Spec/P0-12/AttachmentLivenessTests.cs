using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_12;

// Rule P-7 (an attachment's DeletedHlc and RestoreHlc are two registers that each keep their
// maximum; it is deleted when DeletedHlc > RestoreHlc; it also takes the liveness of its page).
// - C-031 (P-7): an attachment deleted at one site and restored at the other, with the restore
//   earlier and later than the delete; then its page deleted and restored.
public sealed class AttachmentLivenessTests
{
    // The attachment is deleted and settled. During the partition A restores it and deletes it
    // again, and B, which sees it deleted, restores it: B's restore is the earliest of the three
    // writes or the latest. Each site receives the other's writes after its own, so the registers
    // keep their maximum whatever arrives last.
    [CaseTheory("C-031", "P-7")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C031_an_attachment_deleted_at_one_site_and_restored_at_the_other_keeps_the_maximum_of_each_register_and_takes_its_pages_liveness(
        bool restoreLater)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (_, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "notes.txt", "Notes"))).Value;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, attachment));
        await w.Settle();
        await w.Cut(w.A, w.B);

        ChangeRef? earlyRestore = null;
        if (!restoreLater)
        {
            earlyRestore = (await w.ActAssertCommitted(new Restore(w.B, w.Admin, attachment))).Last();
            await w.Elapse(TimeSpan.FromSeconds(1));
        }

        var restoreA = (await w.ActAssertCommitted(new Restore(w.A, w.Admin, attachment))).Last();
        await w.Elapse(TimeSpan.FromSeconds(1));
        var deleteA = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, attachment))).Last();
        if (restoreLater)
        {
            await w.Elapse(TimeSpan.FromSeconds(1));
        }

        var restoreB = earlyRestore ?? (await w.ActAssertCommitted(new Restore(w.B, w.Admin, attachment))).Last();
        Assert.Equal(restoreLater, deleteA.Hlc < restoreB.Hlc);
        var deleteCreatedAt = (await w.StoredChange(w.A, deleteA))!.Envelope.CreatedAt;
        await w.Heal(w.A, w.B);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var registers = (await w.Registers(site)).Attachments[attachment.Id];
            Assert.Equal(new AttachmentDelete(deleteA.Hlc, deleteA.Coordinates, deleteCreatedAt), registers.Deleted);
            Assert.Equal(Hlc.Max(restoreA.Hlc, restoreB.Hlc), registers.RestoreHlc);
            Assert.Equal(!restoreLater, (await w.Projections(site)).AttachmentIsDeleted[attachment.Id]);
        }

        await w.AssertFreshOk(w.A, w.B);

        // It takes the liveness of its page: deleted with it, and back to its own registers when the
        // page is restored.
        await w.ActAssertCommitted(new Delete(w.B, w.Admin, page));
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.True((await w.Projections(site)).AttachmentIsDeleted[attachment.Id], $"P-7: the attachment takes its page's liveness at {site}.");
        }

        await w.AssertFreshOk(w.A, w.B);
        await w.ActAssertCommitted(new Restore(w.A, w.Admin, page));
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(!restoreLater, (await w.Projections(site)).AttachmentIsDeleted[attachment.Id]);
        }

        await w.AssertFreshOk(w.A, w.B);
    }
}
