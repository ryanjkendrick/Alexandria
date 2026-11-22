using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_8;

// Rule T-7 (the HLC is not a date: lag is read from wall-clock fields and is never negative) with
// the applied watermark of D-5, case C-120 (P0-9). A stream is kept behind by a change buffered as
// unknown (D-9), so that its applied watermark stops short of the head the peer reported.
public sealed class LagTests
{
    private static readonly SiteBuild AttachmentsUnknown = Builds.Unknown(EntityKind.Attachment, OperationKind.Create);

    [CaseFact("C-120", "T-7", "D-5")]
    public async Task C120_a_stream_of_which_nothing_is_applied_has_no_lag_to_report()
    {
        // A new world is not converged: B's stream holds its adoption and its registration of A,
        // which A has not pulled. A handshake tells A of B's stream and its head, and applies nothing.
        await using var w = await SpecWorld.TwoSites();
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);

        var stream = await w.CurrentStream(w.B);
        var peer = (await w.Replication(w.A)).PeerOf((await w.Replication(w.B)).Site);
        Assert.NotNull(peer);
        Assert.True(peer.ReportedHeads.TryGetValue(stream, out var head) && head.Value >= 1, "A knows B's stream and its head.");
        Assert.Equal(Sequence.Zero, (await w.Replication(w.A)).CursorOf(stream)?.Applied ?? Sequence.Zero);
        Assert.False((await w.Report(w.A)).Lag.ContainsKey(stream), "T-7: a stream of which nothing is applied has no lag to report.");
    }

    [CaseFact("C-120", "T-7", "D-5")]
    public async Task C120_the_lag_of_a_stream_that_is_caught_up_is_zero_however_old_its_last_change()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();

        var x = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "x" });
        await w.Elapse(TimeSpan.FromMinutes(10));
        (await w.Pull(w.B, w.A)).Got(x.Last()).AssertDisposition(ChangeDisposition.Applied, "A's update at B");

        Assert.Equal(TimeSpan.Zero, (await w.Report(w.B)).Lag[await w.CurrentStream(w.A)]);
    }

    [CaseFact("C-120", "T-7", "D-5")]
    public async Task C120_the_lag_of_a_stream_behind_is_the_receivers_wall_clock_less_the_creation_time_of_the_change_at_the_applied_watermark()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.SetBuild(w.B, AttachmentsUnknown);

        var last = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "applied" });
        await w.Elapse(TimeSpan.FromMinutes(5));
        var held = await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "notes.txt", "Notes"));
        await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Position = "after the attachment" });
        await w.Elapse(TimeSpan.FromMinutes(10));
        var pull = await w.Pull(w.B, w.A);
        pull.Got(held.Last()).AssertBuffered(BufferReason.UnknownOperation, "A's attachment at B");

        var stream = await w.CurrentStream(w.A);
        Assert.Equal(last.Last().Coordinates.Sequence, (await w.Replication(w.B)).CursorOf(stream)?.Applied);
        var stored = await w.StoredChange(w.B, last.Last());
        Assert.NotNull(stored);
        var lag = (await w.Report(w.B)).Lag[stream];
        Assert.Equal((await w.Replication(w.B)).Clocks.WallClock - stored.Envelope.CreatedAt, lag);
        Assert.Equal(TimeSpan.FromMinutes(15), lag);
    }

    [CaseFact("C-120", "T-7", "D-5")]
    public async Task C120_lag_is_read_from_the_creation_time_on_the_wall_clock_and_not_from_the_physical_component_of_the_hlc()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.SetBuild(w.B, AttachmentsUnknown);

        // B's clock is thirty seconds fast, within the bound; A takes its HLC from B's change, so A's
        // next write is stamped thirty seconds ahead of A's own wall clock.
        await w.Skew(w.B, TimeSpan.FromSeconds(30));
        var z = await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Position = "from the faster site" });
        (await w.Pull(w.A, w.B)).Got(z.Last()).AssertDisposition(ChangeDisposition.Applied, "B's update at A");
        var wallAtWrite = (await w.Replication(w.A)).Clocks.WallClock;
        var y = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "stamped from the received HLC" });
        Assert.True(y.Hlc > z.Hlc, "T-3: A's clock advanced with B's change.");
        var held = await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "notes.txt", "Notes"));

        await w.Elapse(TimeSpan.FromMinutes(10));
        var pull = await w.Pull(w.B, w.A);
        pull.Got(y.Last()).AssertDisposition(ChangeDisposition.Applied, "A's update at B");
        pull.Got(held.Last()).AssertBuffered(BufferReason.UnknownOperation, "A's attachment at B");

        var stored = await w.StoredChange(w.B, y.Last());
        Assert.NotNull(stored);
        Assert.Equal(wallAtWrite, stored.Envelope.CreatedAt);
        var lag = (await w.Report(w.B)).Lag[await w.CurrentStream(w.A)];
        Assert.Equal((await w.Replication(w.B)).Clocks.WallClock - wallAtWrite, lag);
        Assert.Equal(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(30), lag);
    }

    [CaseFact("C-120", "T-7", "D-5")]
    public async Task C120_the_lag_of_a_stream_behind_is_zero_rather_than_negative_when_the_creation_time_is_ahead_of_the_receivers_wall_clock()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.SetBuild(w.B, AttachmentsUnknown);

        await w.Skew(w.A, TimeSpan.FromSeconds(30));
        var x = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "from the faster site" });
        var held = await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "notes.txt", "Notes"));
        var pull = await w.Pull(w.B, w.A);
        pull.Got(x.Last()).AssertDisposition(ChangeDisposition.Applied, "A's update at B");
        pull.Got(held.Last()).AssertBuffered(BufferReason.UnknownOperation, "A's attachment at B");

        var stream = await w.CurrentStream(w.A);
        Assert.Equal(x.Last().Coordinates.Sequence, (await w.Replication(w.B)).CursorOf(stream)?.Applied);
        var stored = await w.StoredChange(w.B, x.Last());
        Assert.NotNull(stored);
        Assert.True((await w.Replication(w.B)).Clocks.WallClock < stored.Envelope.CreatedAt, "The change at the watermark was created ahead of B's wall clock.");
        Assert.Equal(TimeSpan.Zero, (await w.Report(w.B)).Lag[stream]);
    }
}
