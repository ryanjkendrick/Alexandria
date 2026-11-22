using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_9;

// Rule D-5 (buffering never stalls a stream: the received cursor advances past every change
// stored, applied or buffered and drives the next pull; the applied watermark is the highest
// sequence below which nothing is buffered and drives lag and acknowledgement). A change of a type
// the receiver does not know (D-9) is the buffered change that never applies on its own.
// Cases: C-017 (D-5); the rule test that needs two streams at one receiver, and so a restore, is
// attached to C-033 (I-1, D-5).
public sealed class CursorTests
{
    private static readonly SiteBuild AttachmentsUnknown = Builds.Unknown(EntityKind.Attachment, OperationKind.Create);

    // ---- C-017 -----------------------------------------------------------------------------------

    [CaseFact("C-017", "D-5")]
    public async Task C017_one_permanently_buffered_change_does_not_stall_more_than_a_batch_of_later_changes()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.SetBuild(w.B, AttachmentsUnknown);

        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "content"))).Last();
        var later = await WriteTitles(w, page, 25);
        var report = await w.Pull(w.B, w.A, new PullSelection.Everything(), p => p with { BatchSize = 10 });

        report.Got(attachment).AssertBuffered(BufferReason.UnknownOperation, "the attachment at B");
        var cursor = Assert.IsType<StreamCursor>((await w.Replication(w.B)).CursorOf(await w.CurrentStream(w.A)));
        Assert.Equal(later[^1].Coordinates.Sequence, cursor.Received);
        Assert.Equal(Before(attachment), cursor.Applied);
        foreach (var change in later)
        {
            (await w.Disposition(w.B, change)).AssertDisposition(ChangeDisposition.Applied, "a later write at B");
        }

        Assert.Equal(new Register<string>("title 25", later[^1].Hlc), (await w.Registers(w.B)).Pages[page.Id].Title);
        var replication = await w.Replication(w.B);
        replication.AssertBufferHolds(attachment, BufferReason.UnknownOperation);
        Assert.Single(replication.Buffer);
    }

    // ---- C-017: rule tests of D-5 ----------------------------------------------------------------

    [CaseFact("C-017", "D-5")]
    public async Task C017_the_received_cursor_drives_the_next_pull_so_a_buffered_change_is_not_delivered_again()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.SetBuild(w.B, AttachmentsUnknown);
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "content"))).Last();
        await w.Pull(w.B, w.A);

        var next = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "next" })).Last();
        var report = await w.Pull(w.B, w.A);

        Assert.Equal(new[] { next.Id }, report.Delivered.Select(d => d.Change.Id).ToList());
        (await w.Replication(w.B)).AssertBufferHolds(attachment, BufferReason.UnknownOperation);
    }

    [CaseFact("C-017", "D-5")]
    public async Task C017_the_applied_watermark_reaches_the_received_cursor_once_the_buffered_change_applies()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.SetBuild(w.B, AttachmentsUnknown);
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "content"))).Last();
        var later = await WriteTitles(w, page, 3);
        await w.Pull(w.B, w.A);

        await w.SetBuild(w.B, SiteBuild.Current);
        (await w.Pull(w.B, w.A)).FromBufferOf(attachment).AssertDisposition(ChangeDisposition.Applied, "the attachment after the upgrade");

        var cursor = Assert.IsType<StreamCursor>((await w.Replication(w.B)).CursorOf(await w.CurrentStream(w.A)));
        Assert.Equal(later[^1].Coordinates.Sequence, cursor.Received);
        Assert.Equal(later[^1].Coordinates.Sequence, cursor.Applied);
        (await w.Replication(w.B)).AssertBufferEmpty();
    }

    [CaseTheory("C-017", "D-5")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C017_with_two_changes_buffered_the_applied_watermark_stays_below_the_earlier_one_still_buffered(bool earlierLeavesFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var attachmentType = new ChangeType(EntityKind.Attachment, OperationKind.Create);
        var labelType = new ChangeType(EntityKind.Label, OperationKind.Create);
        await w.SetBuild(w.B, SiteBuild.Current with { UnknownChangeTypes = new ValueSet<ChangeType>([attachmentType, labelType]) });

        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "content"))).Last();
        await WriteTitles(w, page, 3);
        var label = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "x"))).Last();
        var last = (await WriteTitles(w, page, 3))[^1];
        await w.Pull(w.B, w.A);
        var stream = await w.CurrentStream(w.A);
        Assert.Equal(Before(attachment), Assert.IsType<StreamCursor>((await w.Replication(w.B)).CursorOf(stream)).Applied);

        await w.SetBuild(w.B, earlierLeavesFirst ? Builds.Unknown(EntityKind.Label, OperationKind.Create) : AttachmentsUnknown);
        await w.Pull(w.B, w.A);
        var cursor = Assert.IsType<StreamCursor>((await w.Replication(w.B)).CursorOf(stream));
        Assert.Equal(last.Coordinates.Sequence, cursor.Received);
        Assert.Equal(earlierLeavesFirst ? Before(label) : Before(attachment), cursor.Applied);

        await w.SetBuild(w.B, SiteBuild.Current);
        await w.Pull(w.B, w.A);
        cursor = Assert.IsType<StreamCursor>((await w.Replication(w.B)).CursorOf(stream));
        Assert.Equal(last.Coordinates.Sequence, cursor.Applied);
    }

    [CaseFact("C-017", "D-5")]
    public async Task C017_the_acknowledgement_a_puller_sends_is_its_applied_watermark_not_its_received_cursor()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.SetBuild(w.B, AttachmentsUnknown);
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "content"))).Last();
        await WriteTitles(w, page, 3);
        await w.Pull(w.B, w.A);

        await w.Handshake(w.B, w.A);

        var siteB = (await w.Replication(w.B)).Site;
        var peer = Assert.IsType<PeerView>((await w.Replication(w.A)).PeerOf(siteB));
        Assert.Equal(Before(attachment), peer.AcknowledgedWatermarks[await w.CurrentStream(w.A)]);
    }

    [CaseFact("C-017", "D-5")]
    public async Task C017_lag_is_measured_from_the_change_at_the_applied_watermark_while_a_change_waits()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.SetBuild(w.B, AttachmentsUnknown);
        await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "at the watermark" });
        await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "content"));
        await w.Elapse(TimeSpan.FromHours(1));
        await WriteTitles(w, page, 5);

        await w.Pull(w.B, w.A);

        var stream = await w.CurrentStream(w.A);
        if (!(await w.Report(w.B)).Lag.TryGetValue(stream, out var lag))
        {
            Assert.Fail($"D-5: B reports no lag for A's stream {stream}, from which it has received changes.");
        }

        Assert.True(
            lag >= TimeSpan.FromHours(1),
            $"D-5: the applied watermark drives lag, and it is held below the buffered change made an hour ago, so the lag is at least an hour; it is {lag}.");
    }

    [CaseFact("C-017", "D-5")]
    public async Task C017_after_a_crash_in_the_middle_of_a_batch_the_received_cursor_has_passed_no_change_the_site_did_not_store()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var writes = await WriteTitles(w, page, 12);

        (await w.Pull(w.B, w.A, new PullSelection.Everything(), p => p with { BatchSize = 10, StopAfterApplying = 5 }))
            .AssertExchange(ExchangeResult.PullerStopped);

        var cursor = Assert.IsType<StreamCursor>((await w.Replication(w.B)).CursorOf(await w.CurrentStream(w.A)));
        var stored = (await w.Log(w.B)).Changes.Select(c => c.Ref.Id).ToHashSet();
        foreach (var change in writes.Where(c => c.Coordinates.Sequence <= cursor.Received))
        {
            Assert.True(stored.Contains(change.Id), $"D-5: the received cursor is at {cursor.Received}, past {change.Coordinates}, which B does not store.");
        }

        Assert.True(cursor.Applied <= cursor.Received, "D-5: the applied watermark never passes the received cursor.");
        await w.StartInstance(w.B);
        await w.Pull(w.B, w.A);
        cursor = Assert.IsType<StreamCursor>((await w.Replication(w.B)).CursorOf(await w.CurrentStream(w.A)));
        Assert.Equal(writes[^1].Coordinates.Sequence, cursor.Received);
        Assert.Equal(writes[^1].Coordinates.Sequence, cursor.Applied);
    }

    // ---- C-033: rule test of D-5 with two streams at one receiver ---------------------------------

    [CaseFact("C-033", "D-5")]
    public async Task C033_each_origin_incarnation_has_its_own_cursors_so_a_change_buffered_in_one_stream_holds_back_no_other()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var oldStreamOfA = await w.CurrentStream(w.A);
        var lastOfA = (await WriteTitles(w, page, 3))[^1];
        await w.Settle();
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.B, w.Admin, page, "file.txt", "content"))).Last();
        var lastOfB = (await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Position = "from B" })).Last();
        await w.Settle();

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(RestoreStep.Adopted, restored.Step);
        await w.SetBuild(restored.Instance, AttachmentsUnknown);
        await w.Pull(restored.Instance, w.B);

        var replication = await w.Replication(restored.Instance);
        replication.AssertBufferHolds(attachment, BufferReason.UnknownOperation);
        var ofB = Assert.IsType<StreamCursor>(replication.CursorOf(await w.CurrentStream(w.B)));
        Assert.Equal(lastOfB.Coordinates.Sequence, ofB.Received);
        Assert.Equal(Before(attachment), ofB.Applied);
        var ofA = Assert.IsType<StreamCursor>(replication.CursorOf(oldStreamOfA));
        Assert.Equal(lastOfA.Coordinates.Sequence, ofA.Received);
        Assert.Equal(lastOfA.Coordinates.Sequence, ofA.Applied);
    }

    private static Sequence Before(ChangeRef change) => new(change.Coordinates.Sequence.Value - 1);

    private static async Task<List<ChangeRef>> WriteTitles(SpecWorld w, EntityRef page, int count)
    {
        var changes = new List<ChangeRef>();
        for (var i = 1; i <= count; i++)
        {
            changes.Add((await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = $"title {i}" })).Last());
        }

        return changes;
    }
}
