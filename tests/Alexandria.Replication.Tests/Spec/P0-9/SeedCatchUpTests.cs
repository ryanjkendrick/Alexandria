using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_9;

// Rules D-7 and R-5 at a seeded site: the replay of a creation whose row is present with the same
// coordinates, the replay of a change at or below the received cursor with no log row, a second
// write and reused coordinates after catch-up; and, beside them, the first admission rule of D-7:
// a change above the fence of a retired incarnation is rejected and reported (I-2), which needs a
// restore (P0-11). That the skew check comes before the check for an unknown type is tested by
// group P0-10 on C-002.
// Cases: C-109 (D-7, R-5); C-010 (I-2).
public sealed class SeedCatchUpTests
{
    // ---- C-109 -----------------------------------------------------------------------------------

    [CaseFact("C-109", "D-7", "R-5")]
    public async Task C109_catch_up_after_a_seed_taken_while_a_change_was_buffered_replays_the_rows_the_seed_holds_and_completes()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.B);
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.B, w.Admin, ConversationKind.Documents))).Value;
        var earlier = await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, first, "before the label"));
        await w.Settle();
        var oldStream = await w.CurrentStream(w.B);
        await w.SetBuild(w.A, Builds.Unknown(EntityKind.Label, OperationKind.Create));

        var label = await w.ActAssertCommitted(new CreateLabel(w.B, w.Admin, "l"));
        var revision = await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, earlier.Value, "after the label"));
        var message = await w.ActAssertCommitted(new AddMessage(w.B, w.Admin, conversation, MessageRole.User, "question"));
        var audit = await w.ActAssertCommitted(new WriteAuditEvent(w.B, w.Admin, AuditClass.Activity, "viewed") { Target = page });
        var directoryUser = await w.ActAssertCommitted(new CreatePrincipal(
            w.B, w.Admin, new PrincipalSpec.DirectoryUser("directory", "example.test", "external-1", "Directory User")));
        var title = await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Title = "after the label" });
        (await w.Pull(w.A, w.B)).Got(label.Last()).AssertBuffered(BufferReason.UnknownOperation, "the label at A");
        var revisionOfA = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, revision.Value, "written at the exporter"));

        var seeded = await w.SeedFrom(await w.ExportSeed(w.A), w.B);

        Assert.Equal(RestoreStep.Open, seeded.Step);
        var b2 = seeded.Instance;
        (await w.Disposition(b2, label.Last())).AssertDisposition(ChangeDisposition.Applied, "the label the exporter had buffered");
        (await w.Disposition(b2, revision.Last())).AssertDisposition(ChangeDisposition.Replayed, "a revision the seed holds");
        (await w.Disposition(b2, message.Last())).AssertDisposition(ChangeDisposition.Replayed, "a message the seed holds");
        (await w.Disposition(b2, audit.Last())).AssertDisposition(ChangeDisposition.Replayed, "an audit event the seed holds");
        (await w.Disposition(b2, directoryUser.Last())).AssertDisposition(
            ChangeDisposition.Replayed, "a derived-identifier row the seed holds with the same coordinates: a replay before an independent creation");
        var atB2 = await w.Registers(b2);
        var atA = await w.Registers(w.A);
        Assert.True(atB2.Labels.ContainsKey(label.Value.Id));
        Assert.Equal(atA.Revisions[revision.Value.Id], atB2.Revisions[revision.Value.Id]);
        Assert.Equal(atA.Messages[message.Value.Id], atB2.Messages[message.Value.Id]);
        Assert.Equal(atA.AuditEvents[audit.Value.Id], atB2.AuditEvents[audit.Value.Id]);
        Assert.Equal(atA.Principals[directoryUser.Value.Id], atB2.Principals[directoryUser.Value.Id]);
        Assert.Equal(new Register<string>("after the label", title.Last().Hlc), atB2.Pages[page.Id].Title);
        (await w.Disposition(b2, title.Last())).AssertDisposition(
            ChangeDisposition.Replayed, "a title update arriving again at a register that holds its own HLC");
        var cursor = Assert.IsType<StreamCursor>((await w.Replication(b2)).CursorOf(oldStream));
        Assert.Equal(title.Last().Coordinates.Sequence, cursor.Applied);
        (await w.Replication(b2)).AssertBufferEmpty();

        // The forgeries, judged by the fixed order of admission (above a fence, seen by identifier,
        // coordinates reused, at or below the received cursor with no log row) before anything else.
        // B's earlier incarnation is retired at B#2, so a forgery at coordinates its origin will never
        // reach would be above the fence there (I-2): the second write is forged on A's stream, which
        // is current at B#2. It names a revision the seed holds and whose change B#2 has no log row
        // for, so B#2 admits it and R-5 rejects it by the row alone.
        var secondWrite = Assert.Single((await w.DeliverForged(b2, revisionOfA.Last(), new Forgery.SecondWrite())).Delivered);
        secondWrite.AssertDisposition(
            ChangeDisposition.Rejected(RejectionReason.SecondWrite), "a second write to a revision the seed holds, forged on a current stream");
        Assert.Contains((await w.Report(b2)).AssertAlertActive(AlertKind.ChangeRejected), a => a.Changes.Contains(secondWrite.Change));
        // The two forgeries below sit at their originals' own coordinates on B's retired stream, at
        // or below its fence, so the fence does not turn them away and the later admission rules
        // decide: B#2's log holds the first revision's change, stored by the catch-up (coordinates
        // reused); it holds no row for the second, which is at or below the seed's cursor (replayed).
        var reused = Assert.Single((await w.DeliverForged(b2, revision.Last(), new Forgery.ReusedCoordinates())).Delivered);
        reused.AssertDisposition(
            ChangeDisposition.Rejected(RejectionReason.CoordinatesReused), "a forgery at the coordinates of a revision the catch-up stored");
        Assert.Contains((await w.Report(b2)).AssertAlertActive(AlertKind.ChangeRejected), a => a.Changes.Contains(reused.Change));
        var belowCursor = Assert.Single((await w.DeliverForged(b2, earlier.Last(), new Forgery.ReusedCoordinates())).Delivered);
        belowCursor.AssertDisposition(
            ChangeDisposition.Replayed, "a forgery at the coordinates of a revision at or below the seed's cursor, which B#2 has no log row to compare with");
        Assert.DoesNotContain((await w.Log(b2)).Changes, c => c.Ref.Id == belowCursor.Change.Id);
        Assert.Equal(atA.Revisions[earlier.Value.Id], (await w.Registers(b2)).Revisions[earlier.Value.Id]);

        await w.SetBuild(w.A, SiteBuild.Current);
        await w.Settle();
        await w.AssertRegistersEqual(w.A, b2);
    }

    // ---- C-010: rule test of I-2 at admission ----------------------------------------------------

    [CaseFact("C-010", "I-2")]
    public async Task C010_a_change_above_the_fence_of_a_retired_incarnation_is_rejected_at_admission_before_it_is_judged()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var oldIncarnation = (await w.Replication(w.A)).CurrentIncarnation;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "late", "Late"))).Last();
        await w.Settle();
        Assert.Equal(RestoreStep.Open, (await w.Restore(new RestoreBackup(backup) { Rejoin = true })).Step);
        await w.Settle();
        Assert.NotNull((await w.Replication(w.B)).IncarnationOf(oldIncarnation)?.Fence);
        var before = await w.Registers(w.B);

        var report = await w.DeliverForged(w.B, project, new Forgery.OtherCoordinates());

        var forged = Assert.Single(report.Delivered);
        forged.AssertDisposition(
                ChangeDisposition.Rejected(RejectionReason.AboveFence),
                "a creation forged above the fence, which judgement would call a fault")
            .AssertMovedClock(false, "a change turned away at admission");
        Assert.Contains((await w.Report(w.B)).AssertAlertActive(AlertKind.ChangeRejected), a => a.Changes.Contains(forged.Change));
        Assert.DoesNotContain((await w.Log(w.B)).Changes, c => c.Ref.Id == forged.Change.Id);
        Assert.Equal(before, await w.Registers(w.B));
    }
}
