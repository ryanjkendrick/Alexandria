using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.Forging;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// C-190 (X-2, X-5, X-7, R-5, D-5; decisions 144 and 145): what a purge takes out of a message it takes out of every change of a
// message that a log or a buffer holds, a rejected second write included, and it leaves the site's judgement of the change
// as it was. A writes the message, which cites a revision of each of two pages, so both are its prompt sources too, and a
// second write to it is put in A's stream in the place of a label's creation.
public sealed class MessageSecondWriteTests
{
    private static readonly TimeSpan Skewed = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan PastTheBound = TimeSpan.FromHours(25);

    private static readonly TimeSpan PastRetention = TimeSpan.FromDays(91);

    private static readonly TimeSpan BetweenThePurges = TimeSpan.FromDays(10);

    /// <summary>How the second write comes to B.</summary>
    public enum Came
    {
        /// <summary>As a change of A's stream, which B's cursor passes.</summary>
        InTheStream,

        /// <summary>At coordinates A never reaches, above B's cursor.</summary>
        OutOfTheStream,
    }

    // ---- The log of each holds the second write when the page is purged --------------------------------

    // Catches: a purge that reaches a message's creation and leaves the text in a change the site rejected, or in one of its
    // own stream; a rejection forgotten, or its report ended, when the payload is replaced.
    [CaseTheory("C-190", "X-7", "X-5", "R-5", Phase = "1A")]
    [InlineData("B")]
    [InlineData("A")]
    public async Task C190_an_expunge_redacts_a_second_write_in_the_sites_own_stream_and_one_received_and_rejected(string expungedAt)
    {
        await using var w = await SpecWorld.TwoSites();
        var m = await MessageAssertCommitted(w);
        var second = await SecondWriteAssertLogged(w, w.A, m);
        (await w.Pull(w.B, w.A)).Got(second).AssertDisposition(ChangeDisposition.Rejected(RejectionReason.SecondWrite), "A's second write at B");
        await AssertWhole(w, w.A, second, m);
        await AssertWhole(w, w.B, second, m);
        var creations = (await Envelope(w, w.A, m.Creation), await Envelope(w, w.B, m.Creation));
        var seconds = (await Envelope(w, w.A, second), await Envelope(w, w.B, second));
        var (first, other) = expungedAt == "B" ? (w.B, w.A) : (w.A, w.B);

        await w.ActAssertCommitted(new Expunge(first, w.Admin, ExpungeTarget.Of(m.Page), "removed"));

        await AssertRedactedAt(first);
        await w.Pull(other, first);
        await AssertRedactedAt(other);
        await AssertRejectedAndReported(w, w.B, second, ChangeDisposition.Rejected(RejectionReason.SecondWrite), "the second write");
        Assert.Null(await w.Disposition(w.A, second));

        async Task AssertRedactedAt(SiteRef site)
        {
            var atA = site == w.A;
            await AssertRedactedForm(w, site, atA ? creations.Item1 : creations.Item2);
            await AssertRedactedForm(w, site, atA ? seconds.Item1 : seconds.Item2);
            Assert.Equal(Redacted(m.Written), (await w.Registers(site)).Messages[m.Message.Id]);
            foreach (var marker in m.Markers)
            {
                await w.AssertNoText(site, marker);
            }
        }
    }

    // Catches: a purge that looks for changes only up to the site's cursor.
    [CaseFact("C-190", "X-7", "R-5", Phase = "1A")]
    public async Task C190_an_expunge_redacts_a_second_write_that_was_rejected_at_coordinates_above_the_cursor()
    {
        await using var w = await SpecWorld.TwoSites();
        var m = await MessageAssertCommitted(w);
        var second = Assert.Single((await w.DeliverForged(w.B, m.Creation, new Forgery.SecondWrite())).Delivered);
        second.AssertDisposition(ChangeDisposition.Rejected(RejectionReason.SecondWrite), "the second write");
        await AssertWhole(w, w.B, second.Change, m);
        var before = await Envelope(w, w.B, second.Change);

        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(m.Page), "removed"));

        await AssertRedactedForm(w, w.B, before);
        await AssertRejectedAndReported(w, w.B, second.Change, ChangeDisposition.Rejected(RejectionReason.SecondWrite), "the second write");
        Assert.Equal(Redacted(m.Written), (await w.Registers(w.B)).Messages[m.Message.Id]);
        await AssertNothingLeft(w, m);
    }

    // Two messages, each on a page of its own, each with a second write. One page is expunged.
    // Catches: an expunge that redacts every second write, or every change of a conversation.
    [CaseFact("C-190", "X-7", "X-5", Phase = "1A")]
    public async Task C190_an_expunge_leaves_whole_the_second_write_that_does_not_name_the_expunged_page()
    {
        await using var w = await SpecWorld.TwoSites();
        var m = await MessageAssertCommitted(w);
        var kept = await MessageAssertCommitted(w, "kept");
        var second = await SecondWriteAssertLogged(w, w.A, m);
        var keptSecond = await SecondWriteAssertLogged(w, w.A, kept);
        await w.Pull(w.B, w.A);

        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(m.Page), "removed"));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(StoredForm.Redacted, (await w.StoredChange(site, second))?.Form);
            await AssertWhole(w, site, keptSecond, kept);
            await AssertWhole(w, site, kept.Creation, kept);
            Assert.Equal(kept.Written, (await w.Registers(site)).Messages[kept.Message.Id]);
        }

        await AssertNothingLeft(w, m);
    }

    // ---- The restored origin ---------------------------------------------------------------------------

    // A is put back to a backup that holds the message and not the second write, and B serves it that change before the
    // expunge. The purge set A comes back with holds another page.
    // Catches: a rejected change left out of what the origin is served, and so a gap; a message redacted, or its creation,
    // because a faulty change of it came redacted; a site that asks whether its purge set is empty and not what is in it.
    [CaseFact("C-190", "X-7", "D-5", "R-5", Phase = "1A")]
    public async Task C190_the_restored_origin_is_served_its_second_write_redacted_and_its_message_stays_whole_until_the_purge_arrives()
    {
        await using var w = await SpecWorld.TwoSites();
        var m = await MessageAssertCommitted(w);
        var unrelated = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, m.Project, "Unrelated", "Text"))).Value.Page;
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(unrelated), "removed"));
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var second = await SecondWriteAssertLogged(w, w.A, m);
        var after = await LabelAssertCommitted(w, w.A, "after");
        await w.Pull(w.B, w.A);
        var purge = (await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(m.Page), "removed"))).Changes[0];
        var served = await Envelope(w, w.B, second);
        var a2 = await RestoreAssertStoppedBeforeReplay(w, backup);
        Assert.Contains(unrelated.Id, (await w.Registers(a2)).PurgeSet.Keys);

        var pulled = await w.PullThrough(a2, w.B, second);

        pulled.Got(second).AssertDisposition(ChangeDisposition.Rejected(RejectionReason.SecondWrite), "the second write, served to its origin");
        Assert.DoesNotContain(m.Page.Id, (await w.Registers(a2)).PurgeSet.Keys);
        await AssertPassed(w, a2, second);
        await AssertRedactedForm(w, a2, served);
        foreach (var marker in m.Markers)
        {
            Assert.False(await Carries(w, a2, second, marker), $"X-7: the second write came to {a2} with {marker}.");
        }

        await AssertWhole(w, a2, m.Creation, m);
        Assert.Equal(m.Written, (await w.Registers(a2)).Messages[m.Message.Id]);

        (await w.PullThrough(a2, w.B, after)).Got(after).AssertDisposition(ChangeDisposition.Applied, "the change after the second write");
        await w.CompleteAssertOpen(a2, w.B);

        Assert.NotNull(await w.StoredChange(a2, purge));
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(a2, m.Creation))?.Form);
        await AssertRedactedForm(w, a2, served);
        Assert.Equal(Redacted(m.Written), (await w.Registers(a2)).Messages[m.Message.Id]);
        await AssertRejectedAndReported(w, a2, second, ChangeDisposition.Rejected(RejectionReason.SecondWrite), "the second write, at its origin");
        await AssertNothingLeft(w, m);
        await w.AssertFreshOk(a2, w.B);
    }

    // The same after a retention purge: the text goes from what the origin is served, and the message keeps its own. A blank
    // text is not marked as a redaction is, so until the origin holds the purge the change is one that came whole.
    // Catches: a blank quoted text taken from a faulty change into the message or its creation; a form shown that the site
    // can know only of a purge it does not hold, or not shown once it holds it.
    [CaseFact("C-190", "X-5", "D-5", "R-5", Phase = "1A")]
    public async Task C190_the_restored_origin_is_served_its_second_write_without_the_quoted_text_of_a_page_purged_by_retention()
    {
        await using var w = await SpecWorld.TwoSites();
        var m = await MessageAssertCommitted(w);
        await AssertDueForRetention(w, m);
        var backup = await w.TakeBackup(w.A);
        var second = await SecondWriteAssertLogged(w, w.A, m);
        await w.Pull(w.B, w.A);
        Assert.Contains(m.Page, (await w.RunJob(w.B, SiteJob.Retention)).PurgesIssued);
        var a2 = await RestoreAssertStoppedBeforeReplay(w, backup);

        (await w.PullThrough(a2, w.B, second)).Got(second)
            .AssertDisposition(ChangeDisposition.Rejected(RejectionReason.SecondWrite), "the second write, served to its origin");

        Assert.DoesNotContain(m.Page.Id, (await w.Registers(a2)).PurgeSet.Keys);
        await AssertPassed(w, a2, second);
        Assert.Equal((true, false, true), await Holds(w, a2, second, m));
        Assert.Equal(StoredForm.Whole, (await w.StoredChange(a2, second))?.Form);
        await AssertWhole(w, a2, m.Creation, m);
        Assert.Equal(m.Written, (await w.Registers(a2)).Messages[m.Message.Id]);

        await w.CompleteAssertOpen(a2, w.B);

        await AssertBlankedOfThePage(w, a2, m.Creation, m);
        await AssertBlankedOfThePage(w, a2, second, m);
        Assert.Equal(WithoutTheQuotedTextOfThePage(m), (await w.Registers(a2)).Messages[m.Message.Id]);
        await w.AssertFreshOk(a2, w.B);
    }

    // Here the backup is from before the message, so its creation comes without the quoted text too.
    // Catches: the form of the creation told by whether a quoted text is blank and not by the purge.
    [CaseFact("C-190", "X-5", Phase = "1A")]
    public async Task C190_the_restored_origin_shows_a_creation_that_came_without_the_quoted_text_as_whole_until_it_holds_the_purge()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var m = await MessageAssertCommitted(w);
        var second = await SecondWriteAssertLogged(w, w.A, m);
        await AssertDueForRetention(w, m);
        Assert.Contains(m.Page, (await w.RunJob(w.B, SiteJob.Retention)).PurgesIssued);
        var a2 = await RestoreAssertStoppedBeforeReplay(w, backup);

        await w.PullThrough(a2, w.B, second);

        Assert.DoesNotContain(m.Page.Id, (await w.Registers(a2)).PurgeSet.Keys);
        foreach (var change in new[] { m.Creation, second })
        {
            Assert.Equal((true, false, true), await Holds(w, a2, change, m));
            Assert.Equal(StoredForm.Whole, (await w.StoredChange(a2, change))?.Form);
        }

        await w.CompleteAssertOpen(a2, w.B);

        await AssertBlankedOfThePage(w, a2, m.Creation, m);
        await AssertBlankedOfThePage(w, a2, second, m);
        Assert.Equal(WithoutTheQuotedTextOfThePage(m), (await w.Registers(a2)).Messages[m.Message.Id]);
        await w.AssertFreshOk(a2, w.B);
    }

    // ---- A second write that arrives after the expunge -------------------------------------------------

    // B has expunged the page and A has not heard of it, so the second write leaves A whole; or A has heard, and it leaves A
    // redacted.
    // Catches: the text stored because the change was going to be rejected anyway.
    [CaseTheory("C-190", "X-2", "X-7", "R-5", Phase = "1A")]
    [InlineData(Came.InTheStream, true)]
    [InlineData(Came.InTheStream, false)]
    [InlineData(Came.OutOfTheStream, true)]
    public async Task C190_a_second_write_that_arrives_after_the_expunge_is_stored_redacted_and_rejected(Came came, bool whole)
    {
        await using var w = await SpecWorld.TwoSites();
        var m = await MessageAssertCommitted(w);
        ChangeRef? second = came == Came.InTheStream ? await SecondWriteAssertLogged(w, w.A, m) : null;
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(m.Page), "removed"));
        if (!whole)
        {
            await w.Pull(w.A, w.B);
            Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.A, second!.Value))?.Form);
        }

        var got = second is null
            ? Assert.Single((await w.DeliverForged(w.B, m.Creation, new Forgery.SecondWrite())).Delivered)
            : (await w.Pull(w.B, w.A)).Delivered.Single(c => c.Change.Id == second.Value.Id);

        got.AssertDisposition(ChangeDisposition.Rejected(RejectionReason.SecondWrite), "the second write, after the expunge");
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.B, got.Change))?.Form);
        await AssertRejectedAndReported(w, w.B, got.Change, ChangeDisposition.Rejected(RejectionReason.SecondWrite), "the second write, after the expunge");
        foreach (var marker in m.Markers)
        {
            await w.AssertNoText(w.B, marker);
        }

        await AssertNothingLeft(w, m);
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(Redacted(m.Written), (await w.Registers(site)).Messages[m.Message.Id]);
        }
    }

    // Catches: a rejected change stored as it came once the message has lost its quoted text.
    [CaseFact("C-190", "X-2", "X-5", "R-5", Phase = "1A")]
    public async Task C190_a_second_write_that_arrives_after_a_retention_purge_is_stored_without_the_quoted_text_and_rejected()
    {
        await using var w = await SpecWorld.TwoSites();
        var m = await MessageAssertCommitted(w);
        await AssertDueForRetention(w, m);
        var second = await SecondWriteAssertLogged(w, w.A, m);
        Assert.Contains(m.Page, (await w.RunJob(w.B, SiteJob.Retention)).PurgesIssued);

        (await w.Pull(w.B, w.A)).Got(second).AssertDisposition(ChangeDisposition.Rejected(RejectionReason.SecondWrite), "the second write");

        await AssertBlankedOfThePage(w, w.B, second, m);
        await AssertRejectedAndReported(w, w.B, second, ChangeDisposition.Rejected(RejectionReason.SecondWrite), "the second write");
    }

    // ---- A second write that waits for clock skew ------------------------------------------------------

    // A's clock is ten minutes ahead when it logs the change, and right again afterwards. A retention purge cannot meet a
    // change that waits so in these histories: a site that holds one back is not current, and issues none (X-3).
    // Catches: an expunge that passes over the buffer; a change released in the form it arrived in.
    [CaseFact("C-190", "X-7", "R-5", Phase = "1A")]
    public async Task C190_a_second_write_that_waits_for_clock_skew_is_redacted_while_it_waits_and_rejected_when_it_is_judged_again()
    {
        await using var w = await SpecWorld.TwoSites();
        var m = await MessageAssertCommitted(w);
        await w.Skew(w.A, Skewed);
        var second = await SecondWriteAssertLogged(w, w.A, m);
        (await w.Pull(w.B, w.A)).Got(second).AssertBuffered(BufferReason.ClockSkew, "the second write, ten minutes ahead");
        await w.Skew(w.A, TimeSpan.Zero);
        await AssertWhole(w, w.B, second, m);
        var before = await Envelope(w, w.B, second);

        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(m.Page), "removed"));

        (await w.Replication(w.B)).AssertBufferHolds(second, BufferReason.ClockSkew);
        await AssertRedactedAtB();
        await w.Elapse(Skewed + Skewed);
        await w.Pull(w.B, w.A);

        (await w.Replication(w.B)).AssertBufferEmpty();
        await AssertRejectedAndReported(w, w.B, second, ChangeDisposition.Rejected(RejectionReason.SecondWrite), "the second write, judged again");
        await AssertPassed(w, w.B, second);
        await AssertRedactedAtB();

        async Task AssertRedactedAtB()
        {
            await AssertRedactedForm(w, w.B, before);
            foreach (var marker in m.Markers)
            {
                await w.AssertNoText(w.B, marker);
            }
        }
    }

    // ---- Retention -------------------------------------------------------------------------------------

    // The message cites two pages, and retention purges one.
    // Catches: the quoted text left in a rejected change, since a retention purge redacts nothing; the content taken with
    // it, or the quoted text of the page that stays.
    [CaseTheory("C-190", "X-5", "R-5", Phase = "1A")]
    [InlineData(Came.InTheStream)]
    [InlineData(Came.OutOfTheStream)]
    public async Task C190_a_retention_purge_takes_its_pages_quoted_text_from_the_second_write_and_leaves_its_content(Came came)
    {
        await using var w = await SpecWorld.TwoSites();
        var m = await MessageAssertCommitted(w);
        await AssertDueForRetention(w, m);
        var second = came == Came.InTheStream
            ? await SecondWriteAssertLogged(w, w.A, m)
            : Assert.Single((await w.DeliverForged(w.B, m.Creation, new Forgery.SecondWrite())).Delivered).Change;
        await w.Pull(w.B, w.A);
        await AssertWhole(w, w.B, second, m);
        SiteRef[] holders = came == Came.InTheStream ? [w.B, w.A] : [w.B];

        Assert.Contains(m.Page, (await w.RunJob(w.B, SiteJob.Retention)).PurgesIssued);
        await w.Settle();

        foreach (var site in holders)
        {
            await AssertBlankedOfThePage(w, site, second, m);
            await AssertBlankedOfThePage(w, site, m.Creation, m);
        }

        await AssertRejectedAndReported(w, w.B, second, ChangeDisposition.Rejected(RejectionReason.SecondWrite), "the second write");
        await w.AssertNoTextAnywhere(m.Quote);
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(WithoutTheQuotedTextOfThePage(m), (await w.Registers(site)).Messages[m.Message.Id]);
        }
    }

    // ---- Two cited pages purged in turn ----------------------------------------------------------------

    /// <summary>How the second of the two cited pages is purged, ten days after the first was by retention.</summary>
    public enum Then
    {
        ByRetention,
        ByExpunge,
    }

    // Retention purges the first page the message cites, and the second is purged after
    // it, both at B, which received the second write and rejected it. A, whose own the second write is, receives the two
    // purges in one pull or in two.
    // Catches: a change passed over by a purge because an earlier one has given it a form already, so that the quoted text
    // of the second page, or after an expunge the content, stays in the log.
    [CaseTheory("C-190", "X-5", "X-7", "R-5", Phase = "1A")]
    [InlineData(Then.ByRetention, true)]
    [InlineData(Then.ByRetention, false)]
    [InlineData(Then.ByExpunge, true)]
    [InlineData(Then.ByExpunge, false)]
    public async Task C190_a_purge_of_a_second_cited_page_reaches_the_changes_of_a_message_that_an_earlier_purge_has_blanked(Then then, bool inOnePull)
    {
        await using var w = await SpecWorld.TwoSites();
        var m = await MessageAssertCommitted(w);
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, m.Page));
        await w.Settle();
        await w.Elapse(BetweenThePurges);
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, m.Other));
        await w.Settle();
        await w.Elapse(PastRetention - BetweenThePurges);
        await w.Settle();
        var second = await SecondWriteAssertLogged(w, w.A, m);
        (await w.Pull(w.B, w.A)).Got(second).AssertDisposition(ChangeDisposition.Rejected(RejectionReason.SecondWrite), "A's second write at B");
        var creations = (AtA: await Envelope(w, w.A, m.Creation), AtB: await Envelope(w, w.B, m.Creation));
        var seconds = (AtA: await Envelope(w, w.A, second), AtB: await Envelope(w, w.B, second));
        var judged = (AtA: await w.Disposition(w.A, m.Creation), AtB: await w.Disposition(w.B, m.Creation));

        Assert.Equal([m.Page], (await w.RunJob(w.B, SiteJob.Retention)).PurgesIssued);
        await AssertBlankedOfTheFirst(w.B);
        if (!inOnePull)
        {
            await w.Pull(w.A, w.B);
            await AssertBlankedOfTheFirst(w.A);
        }

        await w.Elapse(BetweenThePurges);
        await w.Pull(w.B, w.A);
        if (then == Then.ByRetention)
        {
            Assert.Equal([m.Other], (await w.RunJob(w.B, SiteJob.Retention)).PurgesIssued);
        }
        else
        {
            await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(m.Other), "removed"));
        }

        await AssertPurgedOfBoth(w.B, creations.AtB, seconds.AtB);
        Assert.Equal(!inOnePull, (await w.Registers(w.A)).PurgeSet.ContainsKey(m.Page.Id));
        Assert.DoesNotContain(m.Other.Id, (await w.Registers(w.A)).PurgeSet.Keys);
        await w.Pull(w.A, w.B);
        await AssertPurgedOfBoth(w.A, creations.AtA, seconds.AtA);

        await AssertRejectedAndReported(w, w.B, second, ChangeDisposition.Rejected(RejectionReason.SecondWrite), "the second write");
        Assert.Null(await w.Disposition(w.A, second));
        Assert.Equal(judged, (await w.Disposition(w.A, m.Creation), await w.Disposition(w.B, m.Creation)));

        async Task AssertBlankedOfTheFirst(SiteRef site)
        {
            await AssertBlankedOfThePage(w, site, m.Creation, m);
            await AssertBlankedOfThePage(w, site, second, m);
        }

        async Task AssertPurgedOfBoth(SiteRef site, ChangeEnvelope creation, ChangeEnvelope secondWrite)
        {
            await w.AssertNoText(site, m.Quote);
            await w.AssertNoText(site, m.OtherQuote);
            var stored = (await w.Registers(site)).Messages[m.Message.Id];
            if (then == Then.ByExpunge)
            {
                await w.AssertNoText(site, m.Content);
                await AssertRedactedForm(w, site, creation);
                await AssertRedactedForm(w, site, secondWrite);
                Assert.Equal(Redacted(m.Written), stored);
                return;
            }

            foreach (var change in new[] { m.Creation, second })
            {
                Assert.Equal((true, false, false), await Holds(w, site, change, m));
                Assert.Equal(StoredForm.QuotedTextBlanked, (await w.StoredChange(site, change))?.Form);
            }

            Assert.Equal(Redacted(m.Written) with { IsRedacted = false, Content = m.Content }, stored);
        }
    }

    // ---- One of the two changes came redacted ----------------------------------------------------------

    // A expunges the page after it has logged the second write, so that A serves the second write redacted before the purge.
    // B holds the message whole and hears no more for longer than the bound of the report.
    // Catches: a message held whole taken for a redacted one, and reported, because a faulty change of it came redacted.
    [CaseFact("C-190", "X-7", "R-5", Phase = "1A")]
    public async Task C190_a_second_write_received_redacted_redacts_nothing_and_is_not_reported_as_a_redaction_without_an_expunge()
    {
        await using var w = await SpecWorld.TwoSites();
        var m = await MessageAssertCommitted(w);
        var second = await SecondWriteAssertLogged(w, w.A, m);
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(m.Page), "removed"));

        (await w.PullThrough(w.B, w.A, second)).Got(second).AssertDisposition(ChangeDisposition.Rejected(RejectionReason.SecondWrite), "the redacted second write");

        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.B, second))?.Form);
        await AssertMessageWhole();
        await w.Cut(w.A, w.B);
        await w.Elapse(PastTheBound);
        await AssertMessageWhole();
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.RedactionWithoutExpunge);

        async Task AssertMessageWhole()
        {
            Assert.DoesNotContain(m.Page.Id, (await w.Registers(w.B)).PurgeSet.Keys);
            await AssertWhole(w, w.B, m.Creation, m);
            Assert.Equal(m.Written, (await w.Registers(w.B)).Messages[m.Message.Id]);
        }
    }

    // B holds the message as A served it after its expunge, which B has not heard of. The second write comes whole, from a
    // copy of A made before the expunge.
    // Catches: a second write redacted because of the message it is about; one left whole when the expunge comes, because
    // the message was redacted already and nothing seemed left to do.
    [CaseFact("C-190", "X-7", "X-5", Phase = "1A")]
    public async Task C190_a_second_write_that_came_whole_beside_a_creation_that_came_redacted_stays_whole_until_the_expunge_is_applied()
    {
        await using var w = await SpecWorld.TwoSites();
        var m = await MessageAssertCommitted(w, reached: false);
        var copy = await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { ReplaceInstance = false, StopBeforeReplay = true });
        AssertSetup((await w.StoredChange(copy.Instance, m.Creation))?.Form == StoredForm.Whole, "a copy of A that holds the message whole");
        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(m.Page), "removed"))).Changes[0];
        await w.PullThrough(w.B, w.A, m.Creation);
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.B, m.Creation))?.Form);

        var second = Assert.Single((await w.DeliverForged(w.B, m.Creation, new Forgery.SecondWrite())).Delivered);

        second.AssertDisposition(ChangeDisposition.Rejected(RejectionReason.SecondWrite), "the whole second write");
        await AssertWhole(w, w.B, second.Change, m);
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.B, m.Creation))?.Form);
        Assert.Equal(Redacted(m.Written), (await w.Registers(w.B)).Messages[m.Message.Id]);

        (await w.Pull(w.B, w.A)).Got(purge).AssertDisposition(ChangeDisposition.Applied, "A's expunge at B");

        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.B, second.Change))?.Form);
        foreach (var marker in m.Markers)
        {
            await w.AssertNoText(w.B, marker);
        }
    }

    // B holds the message as A served it after its expunge, which B has not heard of. The second write is made of that
    // redacted creation, since no instance holds it whole any more.
    // Catches: the second write named in the report of the message, or reported beside it.
    [CaseFact("C-190", "X-7", "R-5", Phase = "1A")]
    public async Task C190_the_report_of_a_redaction_without_an_expunge_names_the_creation_and_not_the_second_write()
    {
        await using var w = await SpecWorld.TwoSites();
        var m = await MessageAssertCommitted(w, reached: false);
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(m.Page), "removed"));
        await w.PullThrough(w.B, w.A, m.Creation);
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.B, m.Creation))?.Form);

        var second = Assert.Single((await w.DeliverForged(w.B, m.Creation, new Forgery.SecondWrite())).Delivered);

        second.AssertDisposition(ChangeDisposition.Rejected(RejectionReason.SecondWrite), "a second write to a redacted message");
        Assert.Equal(StoredForm.Redacted, (await w.StoredChange(w.B, second.Change))?.Form);
        await w.Cut(w.A, w.B);
        await w.Elapse(PastTheBound);
        var alert = Assert.Single((await w.Report(w.B)).AssertAlertActive(AlertKind.RedactionWithoutExpunge));
        Assert.Equal([m.Creation], alert.Changes);
        Assert.Contains(m.Message, alert.Subjects);
    }

    // ---- A second creation of the message that comes redacted ---------------------------------------------

    // Catches: a second creation taken for the message's own because it is a creation too, so that it redacts the message,
    // or is reported as a redaction that no expunge accounts for.
    [CaseFact("C-190", "X-7", "D-7", "D-10", Phase = "1A")]
    public async Task C190_a_second_creation_that_comes_redacted_at_other_coordinates_is_rejected_and_redacts_and_reports_nothing()
    {
        await using var w = await SpecWorld.TwoSites();
        var (m, b, forged) = await RedactedSecondCreationAssertRejected(w);

        await w.Cut(w.A, b);
        await w.Elapse(PastTheBound);

        await AssertHeldWholeWithoutAnExpunge(w, b, m);
        await AssertRejectedAndReported(w, b, forged, ChangeDisposition.Rejected(RejectionReason.Fault), "the redacted second creation");
        (await w.Report(b)).AssertNoActiveAlert(AlertKind.RedactionWithoutExpunge);

        await w.Heal(w.A, b);
        await w.Pull(b, w.A);

        Assert.Equal(Redacted(m.Written), (await w.Registers(b)).Messages[m.Message.Id]);
        (await w.Disposition(b, forged)).AssertDisposition(ChangeDisposition.Rejected(RejectionReason.Fault), "the redacted second creation, after the expunge");
        await AssertNothingLeft(w, m);
    }

    // A asks B, and so acknowledges its own changes to it, but B hears no more from A. The hold of K-1 is of the creation
    // that the message's row records, and that one came whole.
    // Catches: a change kept for good because it is a creation in the redacted form, whichever message it belongs to.
    [SubjectFact(Subjects.RedactedSecondCreation, "K-1", "X-7", "145")]
    public async Task A_second_creation_that_comes_redacted_at_other_coordinates_is_pruned_as_any_other_change()
    {
        await using var w = await SpecWorld.TwoSites();
        var (m, b, forged) = await RedactedSecondCreationAssertRejected(w);
        await w.Elapse(PastRetention);
        await w.Handshake(w.A, b);
        await AssertHeldWholeWithoutAnExpunge(w, b, m);

        var pruned = (await w.RunJob(b, SiteJob.ChangeLogPruning)).ChangesPruned;

        Assert.Contains(forged, pruned);
        Assert.Null(await w.StoredChange(b, forged));
        await AssertHeldWholeWithoutAnExpunge(w, b, m);
    }

    /// <summary>
    /// B was seeded from A, so it holds the message whole and no copy of its creation. A then logged another change,
    /// expunged the page, and had the redacted creation put in the place of that change, which B has received; it has not
    /// received the expunge, which follows it.
    /// </summary>
    private static async Task<(Answer Message, SiteRef B, ChangeRef Forged)> RedactedSecondCreationAssertRejected(SpecWorld w)
    {
        var m = await MessageAssertCommitted(w, reached: false);
        var seeded = await w.SeedFrom(w.A, w.B);
        AssertSetup(seeded.Step == RestoreStep.Open, $"the seeded B to open ({seeded.Step})");
        var b = seeded.Instance;
        AssertSetup(await w.StoredChange(b, m.Creation) is null, "B to hold no copy of the creation");
        var forged = await LabelAssertCommitted(w, w.A, $"second creation of {m.Message.Id}");
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(m.Page), "removed"));
        AssertSetup((await w.StoredChange(w.A, m.Creation))?.Form == StoredForm.Redacted, "A to hold the creation redacted");
        await w.Act(new ForgeInLog(w.A, forged, m.Creation, new Forgery.OtherCoordinates()));

        (await w.PullThrough(b, w.A, forged)).Got(forged).AssertDisposition(ChangeDisposition.Rejected(RejectionReason.Fault), "the redacted second creation");

        var stored = await w.StoredChange(b, forged);
        Assert.Equal(StoredForm.Redacted, stored?.Form);
        Assert.Equal((m.Message.Id, OperationKind.Create), (stored!.Envelope.EntityId, stored.Envelope.Operation));
        await AssertPassed(w, b, forged);
        await AssertHeldWholeWithoutAnExpunge(w, b, m);
        return (m, b, forged);
    }

    private static async Task AssertHeldWholeWithoutAnExpunge(SpecWorld w, SiteRef site, Answer m)
    {
        var registers = await w.Registers(site);
        Assert.DoesNotContain(m.Page.Id, registers.PurgeSet.Keys);
        Assert.Equal(m.Written, registers.Messages[m.Message.Id]);
    }

    // ---- Helpers ---------------------------------------------------------------------------------------

    /// <summary>
    /// A message at A, citing a revision of each of two pages, with a generation of each, all of A's. It has reached B,
    /// unless the test says that its last change has not.
    /// </summary>
    private static async Task<Answer> MessageAssertCommitted(SpecWorld w, string label = "answer", bool reached = true)
    {
        await w.Settle();
        var (content, quote, otherQuote) = (Marker.Of($"C190-{label}-content"), Marker.Of($"C190-{label}-quote"), Marker.Of($"C190-{label}-other"));
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.A);
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, label, "Of the " + label))).Value;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"))).Value;
        var other = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Other", "Text"))).Value;
        var generation = (await DerivedSetup.PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("one"))).Value.Generation;
        var otherGeneration = (await DerivedSetup.PublishAssertCommitted(w, w.A, other.Revision, other.Page, configuration, Chunks("two"))).Value.Generation;
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        await w.Settle();
        var message = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, content)
        {
            Citations = new ValueList<CitationSpec>(
            [
                new CitationSpec(page.Revision, page.Page, generation, 0, quote),
                new CitationSpec(other.Revision, other.Page, otherGeneration, 0, otherQuote),
            ]),
        });
        if (reached)
        {
            await w.Settle();
        }

        var written = (await w.Registers(w.A)).Messages[message.Value.Id];
        AssertSetup(written.Content == content && !written.IsRedacted, "the message whole at A");
        return new Answer(project, page.Page, page.Revision, other.Page, conversation, message.Value, message.Last(), written, content, quote, otherQuote);
    }

    /// <summary>A second write to the message, with all its text, as the newest change of an instance's own stream.</summary>
    private static async Task<ChangeRef> SecondWriteAssertLogged(SpecWorld w, SiteRef site, Answer m)
    {
        var change = await LabelAssertCommitted(w, site, $"second write to {m.Message.Id}");
        await w.Act(new ForgeInLog(site, change, m.Creation, new Forgery.SecondWrite()));
        await AssertWhole(w, site, change, m);
        var envelope = await Envelope(w, site, change);
        AssertSetup(envelope.EntityId == m.Message.Id && envelope.Operation != OperationKind.Create, "a write to the message that does not create it");
        return change;
    }

    /// <summary>The message's page is deleted and 91 days have passed at both sites, which have exchanged since.</summary>
    private static async Task AssertDueForRetention(SpecWorld w, Answer m)
    {
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, m.Page));
        await w.Settle();
        await w.Elapse(PastRetention);
        await w.Settle();
        Assert.DoesNotContain(m.Page.Id, (await w.Registers(w.B)).PurgeSet.Keys);
    }

    private static async Task<ChangeEnvelope> Envelope(SpecWorld w, SiteRef site, ChangeRef change)
    {
        var stored = await w.StoredChange(site, change);
        Assert.True(stored is not null, $"{site} does not hold the change at {change.Coordinates}.");
        return stored!.Envelope;
    }

    /// <summary>Whether the payload of a change in an instance's log holds a marker.</summary>
    private static async Task<bool> Carries(SpecWorld w, SiteRef site, ChangeRef change, string marker) =>
        (await w.FindText(site, marker)).Found.Any(o => o.Change?.Id == change.Id);

    /// <summary>Which of the message's texts a change in an instance's log holds.</summary>
    private static async Task<(bool Content, bool Quote, bool OtherQuote)> Holds(SpecWorld w, SiteRef site, ChangeRef change, Answer m) =>
        (await Carries(w, site, change, m.Content), await Carries(w, site, change, m.Quote), await Carries(w, site, change, m.OtherQuote));

    /// <summary>The change is held whole, with all the text of the message.</summary>
    private static async Task AssertWhole(SpecWorld w, SiteRef site, ChangeRef change, Answer m)
    {
        Assert.Equal(StoredForm.Whole, (await w.StoredChange(site, change))?.Form);
        Assert.Equal((true, true, true), await Holds(w, site, change, m));
    }

    /// <summary>
    /// The change has lost the quoted text of the message's page, and keeps its content and the quoted text of the other. The
    /// instance holds the purge, so the form has its name.
    /// </summary>
    private static async Task AssertBlankedOfThePage(SpecWorld w, SiteRef site, ChangeRef change, Answer m)
    {
        Assert.Equal((true, false, true), await Holds(w, site, change, m));
        Assert.Equal(StoredForm.QuotedTextBlanked, (await w.StoredChange(site, change))?.Form);
    }

    /// <summary>The change is in the redacted form, and is in all but its payload what it was.</summary>
    private static async Task AssertRedactedForm(SpecWorld w, SiteRef site, ChangeEnvelope before)
    {
        var stored = Assert.Single((await w.Log(site)).Changes, c => c.Envelope.Id == before.Id);
        Assert.Equal((StoredForm.Redacted, false), (stored.Form, stored.Envelope.IsStub));
        Assert.NotNull(stored.Envelope.Payload);
        Assert.Equal(before.Coordinates, stored.Envelope.Coordinates);
        Assert.Equal(before.Hlc, stored.Envelope.Hlc);
        Assert.Equal((before.EntityType, before.EntityId, before.Operation), (stored.Envelope.EntityType, stored.Envelope.EntityId, stored.Envelope.Operation));
        Assert.Equal(before.PurgeScope, stored.Envelope.PurgeScope);
        Assert.Equal(before.Dependencies, stored.Envelope.Dependencies);
    }

    /// <summary>No running instance holds any of the message's text, in a row or in a change.</summary>
    private static async Task AssertNothingLeft(SpecWorld w, Answer m)
    {
        await w.Settle();
        foreach (var marker in m.Markers)
        {
            await w.AssertNoTextAnywhere(marker);
        }
    }

    private static MessageView Redacted(MessageView message) => message with
    {
        IsRedacted = true,
        Content = null,
        Citations = new ValueList<CitationView>(message.Citations.Select(c => c with { QuotedText = string.Empty })),
    };

    private static MessageView WithoutTheQuotedTextOfThePage(Answer m) => m.Written with
    {
        Citations = new ValueList<CitationView>(m.Written.Citations.Select(c => c.Root == m.Page ? c with { QuotedText = string.Empty } : c)),
    };

    private sealed record Answer(
        EntityRef Project,
        EntityRef Page,
        EntityRef Revision,
        EntityRef Other,
        EntityRef Conversation,
        EntityRef Message,
        ChangeRef Creation,
        MessageView Written,
        string Content,
        string Quote,
        string OtherQuote)
    {
        public string[] Markers => [Content, Quote, OtherQuote];
    }
}
