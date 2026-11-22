using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_11;

// Rules I-1 (every restore and every seed is a new incarnation, whose first change has sequence 1,
// with sequences and cursors per site and incarnation) and I-9 (a restored or seeded site writes
// nothing before it adopts), with D-5 (two cursors per origin incarnation) and, at a seeded site,
// N-4 and D-2 (dependencies are satisfied by rows, not by the log).
// Cases: C-033 (I-1, D-5), with a rule test of D-5 across two incarnations of one site, one held
// for skew (beside group P0-9's test on the same case, which holds one back as unknown); C-111
// (I-9, I-1), with a rule test of I-9 at a seeded site; C-122 (N-4, D-2), beside group P0-8's test
// on the same case, here with dependencies that the rebuilt site's own earlier incarnation created.
//
// C-033's sketch prunes the exporter's log first, so that a cursor starting at zero would also
// fail the pruned-history check; pruning is built by package P0-16, so the test here leaves it out.
// A wrong starting cursor still shows: catch-up would deliver the exporter's earlier changes again.
// C-111's credential reset and the wait for break-glass passwords are phase 1A: phase 0 asserts the
// rows. Before P0-12 convergence is asserted on registers.
public sealed class SeedAndAdoptionTests
{
    // ---- C-033 -------------------------------------------------------------------------------

    [CaseFact("C-033", "I-1", "D-5")]
    public async Task C033_a_seed_export_starts_the_exporters_own_stream_at_the_exporters_head_so_catch_up_delivers_only_what_came_after_the_export()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var exporterStream = await w.CurrentStream(w.A);
        var siteB = (await w.Replication(w.B)).Site;
        var original = (await w.Replication(w.B)).CurrentIncarnation;
        var before = new List<ChangeRef>();
        for (var i = 1; i <= 3; i++)
        {
            before.Add((await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, $"before{i}", $"Before {i}"))).Last());
        }

        await w.Settle();
        var export = await w.ExportSeed(w.A);
        var head = before[^1].Coordinates.Sequence;
        var startingCursors = (await w.SeedContents(export)).StartingCursors;
        Assert.True(startingCursors.TryGetValue(exporterStream, out var start), "The seed export holds a starting cursor for the exporter's own stream.");
        Assert.Equal(head, start);

        var after = new List<ChangeRef>();
        for (var i = 1; i <= 2; i++)
        {
            after.Add((await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, $"after{i}", $"After {i}"))).Last());
        }

        var seeded = await w.SeedFrom(export, w.B);

        Assert.Equal(RestoreStep.Open, seeded.Step);
        var log = (await w.Log(seeded.Instance)).Changes;
        Assert.Equal(
            after.Select(c => c.Id).Order(),
            log.Where(c => c.Envelope.Coordinates.Stream == exporterStream).Select(c => c.Ref.Id).Order());
        foreach (var change in after)
        {
            (await w.Disposition(seeded.Instance, change)).AssertDisposition(ChangeDisposition.Applied, $"the exporter's change {change.Coordinates.Sequence}, made after the export");
        }

        var r = await w.Replication(seeded.Instance);
        Assert.Equal(new StreamCursor(after[^1].Coordinates.Sequence, after[^1].Coordinates.Sequence), r.CursorOf(exporterStream));

        // I-1: the seed is a new incarnation of B, with its own stream from sequence 1.
        Assert.NotEqual(original, r.CurrentIncarnation);
        Assert.Equal(seeded.Incarnation, r.CurrentIncarnation);
        var own = log.Where(c => c.Envelope.Coordinates.Stream == new OriginStream(siteB, r.CurrentIncarnation))
            .Select(c => c.Envelope.Coordinates.Sequence.Value)
            .Order()
            .ToList();
        Assert.NotEmpty(own);
        Assert.Equal(Enumerable.Range(1, own.Count).Select(i => (long)i), own);

        await w.Settle();
        await w.AssertRegistersEqual(w.A, seeded.Instance);
    }

    // B holds two incarnations of A: the stale original, still running, and a restored one whose
    // clock runs two minutes ahead after a reboot (more than the 60-second skew bound; the operating
    // system's flag corroborates the time). The restored instance's write is held at B for skew;
    // the stale instance's later write, in the other incarnation, is applied, and each stream's
    // applied watermark is its own.
    [CaseFact("C-033", "D-5")]
    public async Task C033_a_change_of_one_incarnation_held_for_skew_holds_back_no_change_of_another_incarnation_of_the_same_site()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var oldStream = await w.CurrentStream(w.A);
        var backup = await w.TakeBackup(w.A);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false });
        Assert.Equal(RestoreStep.Open, restored.Step);
        (await w.Pull(w.B, restored.Instance)).AssertExchange(ExchangeResult.Completed);
        var newStream = await w.CurrentStream(restored.Instance);
        Assert.NotEqual(oldStream, newStream);

        await w.Skew(restored.Instance, TimeSpan.FromMinutes(2));
        var ahead = (await w.ActAssertCommitted(new UpdatePage(restored.Instance, w.Admin, page) { Title = "from two minutes ahead" })).Last();
        var stale = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Position = "from the stale instance" })).Last();
        Assert.Equal(oldStream, stale.Coordinates.Stream);
        Assert.Equal(newStream, ahead.Coordinates.Stream);

        (await w.Pull(w.B, restored.Instance)).Got(ahead).AssertBuffered(BufferReason.ClockSkew, "the restored instance's write, two minutes ahead, at B");
        (await w.Pull(w.B, w.A)).Got(stale).AssertDisposition(ChangeDisposition.Applied, "the stale instance's write at B, in the other incarnation");

        var r = await w.Replication(w.B);
        r.AssertBufferHolds(ahead, BufferReason.ClockSkew);
        Assert.Equal(new StreamCursor(stale.Coordinates.Sequence, stale.Coordinates.Sequence), r.CursorOf(oldStream));
        Assert.Equal(
            new StreamCursor(ahead.Coordinates.Sequence, new Sequence(ahead.Coordinates.Sequence.Value - 1)),
            r.CursorOf(newStream));
        Assert.Equal(new Register<string>("from the stale instance", stale.Hlc), (await w.Registers(w.B)).Pages[page.Id].Position);
    }

    // ---- C-111 -------------------------------------------------------------------------------

    // A writes to sequence 100, is backed up, and writes 101 to 120, which B takes. The restore
    // replaces A. Had it written anything under the old incarnation before adopting, that write
    // would have taken sequence 101, which B already holds for another change. The adoption, a
    // break-glass password set afterwards and everything else the restored instance writes are in
    // its new incarnation, from sequence 1, and every change of the old incarnation above 100 that
    // it holds was received, not written, by it.
    [CaseFact("C-111", "I-9", "I-1")]
    public async Task C111_a_backup_at_sequence_100_restored_while_the_peer_holds_later_changes_writes_nothing_under_the_old_incarnation_and_converges_after_replay()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        var keeper = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Break-glass keeper")))).Value;
        await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, keeper) { Password = "set before the backup", IsBreakGlass = true });
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var oldStream = await w.CurrentStream(w.A);

        var n = 0;
        ChangeRef last;
        do
        {
            n++;
            last = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = $"before the backup {n}" })).Last();
        }
        while (last.Coordinates.Sequence.Value < 100);

        Assert.Equal(100, last.Coordinates.Sequence.Value);
        var backup = await w.TakeBackup(w.A);
        var later = new List<ChangeRef>();
        for (var i = 1; i <= 20; i++)
        {
            later.Add((await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = $"after the backup {i}" })).Last());
        }

        Assert.Equal(120, later[^1].Coordinates.Sequence.Value);
        await w.Settle();

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });

        Assert.Equal(RestoreStep.Open, restored.Step);
        var incarnation = (await w.Replication(restored.Instance)).CurrentIncarnation;
        Assert.NotEqual(oldStream.Incarnation, incarnation);
        var newStream = new OriginStream(siteA, incarnation);
        var password = await w.ActAssertCommitted(new SetCredential(restored.Instance, w.Admin, keeper) { Password = "set after the restore" });
        Assert.All(password.Changes, c => Assert.Equal(newStream, c.Coordinates.Stream));
        await w.Settle();

        var logRestored = (await w.Log(restored.Instance)).Changes;
        var logB = (await w.Log(w.B)).Changes;

        // The adoption logged the site row and its audit event in the new incarnation, which
        // starts at sequence 1 and runs on without a gap.
        var own = logRestored.Where(c => c.Envelope.Coordinates.Stream == newStream).OrderBy(c => c.Envelope.Coordinates.Sequence).ToList();
        Assert.Equal(Enumerable.Range(1, own.Count).Select(i => (long)i), own.Select(c => c.Envelope.Coordinates.Sequence.Value));
        Assert.Contains(own, c => c.Envelope.EntityType == EntityKind.Site && c.Envelope.Operation == OperationKind.Update);
        Assert.Contains(
            (await w.Registers(restored.Instance)).AuditEvents.Values,
            e => e.Action == AuditActions.IncarnationAdopted && e.Origin.Stream == newStream);

        // Of the old incarnation above 100 the restored instance holds exactly A's 101 to 120, each
        // received from B (a change the instance wrote itself has no disposition).
        var oldAbove = logRestored.Where(c => c.Envelope.Coordinates.Stream == oldStream && c.Envelope.Coordinates.Sequence.Value > 100).ToList();
        Assert.Equal(later.Select(c => c.Id).Order(), oldAbove.Select(c => c.Ref.Id).Order());
        Assert.All(oldAbove, c => Assert.NotNull(c.Disposition));

        // No coordinates name two change identifiers across the two logs.
        Assert.All(
            logRestored.Concat(logB).GroupBy(c => c.Envelope.Coordinates),
            g => Assert.Single(g.Select(c => c.Envelope.Id).Distinct()));

        var credentialAtB = (await w.Registers(w.B)).Credentials[keeper.Id];
        Assert.Equal(password.Hlc, credentialAtB.PasswordHash.Hlc);
        Assert.Equal(incarnation, credentialAtB.PasswordHash.Hlc.Incarnation);
        await w.AssertRegistersEqual(restored.Instance, w.B);
    }

    // A seed carries no log, so every change a seeded instance stores without a disposition is one
    // it wrote itself: each is in its new incarnation, from sequence 1, and none reuses the
    // coordinates of a change the exporter holds.
    [CaseFact("C-111", "I-9", "I-1")]
    public async Task C111_a_seeded_site_writes_nothing_before_it_adopts_so_everything_it_wrote_is_in_its_new_incarnation_from_sequence_1()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var original = (await w.Replication(w.B)).CurrentIncarnation;
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "made-at-b", "Made at B"));
        await w.Settle();

        var seeded = await w.SeedFrom(w.A, w.B);

        Assert.Equal(RestoreStep.Open, seeded.Step);
        var incarnation = (await w.Replication(seeded.Instance)).CurrentIncarnation;
        Assert.NotEqual(original, incarnation);
        var newStream = new OriginStream(siteB, incarnation);
        var written = (await w.ActAssertCommitted(new CreateProject(seeded.Instance, w.Admin, "after-the-seed", "After the seed"))).Last();
        Assert.Equal(newStream, written.Coordinates.Stream);
        await w.Settle();
        (await w.Replication(seeded.Instance)).AssertBufferEmpty();

        var log = (await w.Log(seeded.Instance)).Changes;
        var ownWrites = log.Where(c => c.Disposition is null).ToList();
        Assert.All(ownWrites, c => Assert.Equal(newStream, c.Envelope.Coordinates.Stream));
        Assert.Equal(
            Enumerable.Range(1, ownWrites.Count).Select(i => (long)i),
            ownWrites.Select(c => c.Envelope.Coordinates.Sequence.Value).Order());
        Assert.Contains(ownWrites, c => c.Envelope.EntityType == EntityKind.Site && c.Envelope.Operation == OperationKind.Update);
        Assert.Contains(
            (await w.Registers(seeded.Instance)).AuditEvents.Values,
            e => e.Action == AuditActions.IncarnationAdopted && e.Origin.Stream == newStream);
        Assert.All(
            log.Concat((await w.Log(w.A)).Changes).GroupBy(c => c.Envelope.Coordinates),
            g => Assert.Single(g.Select(c => c.Envelope.Id).Distinct()));
        await w.AssertRegistersEqual(w.A, seeded.Instance);
    }

    // ---- C-122 -------------------------------------------------------------------------------

    // The project and the parent page were created by B's first incarnation; the seed carries them
    // as rows and no change of that incarnation. A's page in that project, under that parent, and a
    // revision of the parent page, depend on those rows, and apply at once.
    [CaseFact("C-122", "N-4", "D-2")]
    public async Task C122_a_seeded_site_applies_changes_whose_dependencies_are_rows_its_own_earlier_incarnation_created_and_the_seed_carried()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "made-at-b", "Made at B"));
        var parent = await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project.Value, "Parent", "Text"));
        await w.Settle();

        var seeded = await w.SeedFrom(w.A, w.B);

        Assert.Equal(RestoreStep.Open, seeded.Step);
        var b2 = seeded.Instance;
        foreach (var change in project.Changes.Concat(parent.Changes))
        {
            Assert.Null(await w.StoredChange(b2, change));
        }

        var registers = await w.Registers(b2);
        Assert.True(registers.Projects.ContainsKey(project.Value.Id), "The seed carries the project as a row.");
        Assert.True(registers.Pages.ContainsKey(parent.Value.Page.Id), "The seed carries the parent page as a row.");
        Assert.True(registers.Revisions.ContainsKey(parent.Value.Revision.Id), "The seed carries the parent's revision as a row.");

        var child = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project.Value, "Child", "Text") { RequestedParent = parent.Value.Page });
        var revision = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, parent.Value.Page, parent.Value.Revision, "Second"));
        var pull = await w.Pull(b2, w.A);

        pull.Got(child.Changes[0]).AssertDisposition(ChangeDisposition.Applied, "a page whose project and parent arrived as rows of the seed");
        pull.Got(child.Changes[1]).AssertDisposition(ChangeDisposition.Applied, "the new page's first revision");
        pull.Got(revision.Last()).AssertDisposition(ChangeDisposition.Applied, "a revision whose page and parent revision arrived as rows of the seed");
        (await w.Replication(b2)).AssertBufferEmpty();
        await w.Settle();
        await w.AssertRegistersEqual(w.A, b2);
    }
}
