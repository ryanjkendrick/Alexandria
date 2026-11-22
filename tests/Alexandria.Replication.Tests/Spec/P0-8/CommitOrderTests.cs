using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_8;

// Rules T-1 (the sequence follows commit order) and T-2 (the HLC follows commit order), case C-001.
// C-001 is honest only with real concurrency: its races run at transaction boundaries on SQLite and
// on two threads on PostgreSQL (package P0-19).
public sealed class CommitOrderTests
{
    private static readonly EntityRef AbsentPage =
        new(EntityKind.Page, new EntityId(Guid.Parse("0190e000-0000-7000-8000-00000000a001")));

    private static readonly EntityRef AbsentProject =
        new(EntityKind.Project, new EntityId(Guid.Parse("0190e000-0000-7000-8000-00000000a002")));

    [CaseFact("C-001", "T-1", "T-2")]
    public async Task C001_writes_that_commit_against_each_other_take_gap_free_sequences_in_hlc_order_and_the_peer_misses_none()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"));
        var p = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project.Value, "First", "Text"));
        var q = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project.Value, "Second", "Text"));
        var written = new List<ValueList<ChangeRef>> { project.Changes, p.Changes, q.Changes };

        var report = await w.Race<WriteOutcome<Done>, WriteOutcome<Done>>(
            "two writes at one site",
            async (world, repetition) =>
            {
                await world.Pull(world.B, world.A);
                return new RacePair<WriteOutcome<Done>, WriteOutcome<Done>>(
                    new UpdatePage(world.A, world.Admin, p.Value.Page) { Title = $"p {repetition}" },
                    new UpdatePage(world.A, world.Admin, q.Value.Page) { Title = $"q {repetition}" });
            },
            (_, run) =>
            {
                run.First.AssertCommitted("the first write");
                run.Second.AssertCommitted("the second write");
                var first = Assert.Single(run.First.Changes);
                var second = Assert.Single(run.Second.Changes);
                Assert.NotEqual(first.Hlc, second.Hlc);
                Assert.NotEqual(first.Coordinates.Sequence, second.Coordinates.Sequence);
                Assert.True(
                    first.Coordinates.Sequence < second.Coordinates.Sequence == first.Hlc < second.Hlc,
                    $"T-2: the HLC is taken under the exclusion that allocates the sequence, so their orders agree (schedule {run.Schedule}).");
                return Task.CompletedTask;
            });

        Assert.Equal(100, report.Runs.Count);
        foreach (var run in report.Runs)
        {
            written.Add(run.First.Changes);
            written.Add(run.Second.Changes);
        }

        await w.Pull(w.B, w.A);

        var stream = await w.CurrentStream(w.A);
        var own = (await w.Log(w.A)).Changes
            .Where(c => c.Envelope.Coordinates.Stream == stream)
            .Select(c => c.Ref)
            .OrderBy(c => c.Coordinates.Sequence)
            .ToList();
        AssertGapFree(own);
        for (var i = 1; i < own.Count; i++)
        {
            Assert.True(own[i - 1].Hlc <= own[i].Hlc, $"T-2: the HLC follows the sequence, but {own[i].Coordinates} is stamped below {own[i - 1].Coordinates}.");
        }

        AssertTransactionsInCommitOrder(written);

        var head = written.SelectMany(c => c).Max(c => c.Coordinates.Sequence);
        Assert.Equal(head, (await w.Replication(w.B)).CursorOf(stream)?.Applied);
        var heldAtB = (await w.Log(w.B)).Changes.Select(c => c.Ref.Id).ToHashSet();
        Assert.All(written.SelectMany(c => c), c => Assert.Contains(c.Id, heldAtB));
        await w.AssertFreshOk(w.A, w.B);
    }

    [CaseFact("C-001", "T-1")]
    public async Task C001_a_pull_that_runs_against_commits_never_passes_a_change_it_has_not_received()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        var stream = await w.CurrentStream(w.A);
        var written = new List<ChangeRef>();

        var report = await w.Race<WriteOutcome<PageCreated>, DeliveryReport>(
            "a write at A against a pull of B from A",
            (world, repetition) => Task.FromResult(new RacePair<WriteOutcome<PageCreated>, DeliveryReport>(
                new CreatePage(world.A, world.Admin, project, $"Page {repetition}", "Text"),
                Pull.Everything(world.B, world.A))),
            async (world, run) =>
            {
                var created = run.First.AssertCommitted("the page creation");
                run.Second.AssertExchange(ExchangeResult.Completed);
                written.AddRange(run.First.Changes);

                var received = (await world.Replication(world.B)).CursorOf(stream)?.Received ?? Sequence.Zero;
                var heldAtB = (await world.Log(world.B)).Changes.Select(c => c.Ref.Id).ToHashSet();
                foreach (var change in written.Where(c => c.Coordinates.Sequence <= received))
                {
                    Assert.Contains(change.Id, heldAtB);
                }

                var registers = await world.Registers(world.B);
                Assert.True(
                    registers.Pages.ContainsKey(created.Page.Id) == registers.Revisions.ContainsKey(created.Revision.Id),
                    $"T-1: one transaction's changes become visible together, so B holds the page and its first revision or neither (schedule {run.Schedule}).");
            });

        Assert.Equal(100, report.Runs.Count);
        await w.Pull(w.B, w.A);

        var head = written.Max(c => c.Coordinates.Sequence);
        Assert.Equal(head, (await w.Replication(w.B)).CursorOf(stream)?.Applied);
        var held = (await w.Log(w.B)).Changes.Select(c => c.Ref.Id).ToHashSet();
        Assert.All(written, c => Assert.Contains(c.Id, held));
        await w.AssertFreshOk(w.A, w.B);
    }

    [CaseFact("C-001", "T-1")]
    public async Task T1_a_refused_write_takes_no_sequence_so_the_next_committed_change_follows_the_last_without_a_gap()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        var before = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "before" });

        var absentTarget = await w.Act(new UpdatePage(w.A, w.Admin, AbsentPage) { Title = "nowhere" });
        Assert.False(absentTarget.IsCommitted, "A write to an absent page is refused.");
        Assert.Empty(absentTarget.Changes);
        var absentProject = await w.Act(new CreatePage(w.A, w.Admin, AbsentProject, "Orphan", "Text"));
        Assert.False(absentProject.IsCommitted, "A page created in an absent project is refused.");
        Assert.Empty(absentProject.Changes);

        // The clock guard refuses at the moment a write would be stamped (T-5); a reboot whose time the
        // operating system corroborates then accepts the new time.
        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromDays(30)));
        (await w.Act(new UpdatePage(w.A, w.Admin, page) { Title = "jumped" }))
            .AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockJumped);
        await w.Clock(w.A, new ClockStep.Reboot(TimeSpan.Zero, OperatingSystemSynchronised: true));

        var after = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "after" });
        var last = before.Last().Coordinates;
        var next = Assert.Single(after.Changes).Coordinates;
        Assert.Equal(last.Stream, next.Stream);
        Assert.Equal(last.Sequence.Value + 1, next.Sequence.Value);
    }

    [CaseFact("C-001", "T-2")]
    public async Task T2_one_transaction_stamps_every_change_register_and_field_it_writes_with_one_hlc()
    {
        await using var w = await SpecWorld.TwoSites();
        var created = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"));
        var project = created.Value;
        var other = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "two", "Two"))).Value;
        var parent = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Parent", "Text"));
        var child = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Child", "Text") { RequestedParent = parent.Value.Page });
        var update = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, parent.Value.Page) { Title = "Renamed", Position = "b" });
        var move = await w.ActAssertCommitted(new Move(w.A, w.Admin, parent.Value.Page, other));
        var user = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Member")))).Value;
        var member = await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectMembership(other, user, ProjectRole.Editor)));

        foreach (var outcome in new[] { created.Changes, parent.Changes, child.Changes, update.Changes, move.Changes, member.Changes })
        {
            Assert.NotEmpty(outcome);
        }

        AssertOneHlc(created.Changes, created.Hlc);
        AssertOneHlc(parent.Changes, parent.Hlc);
        AssertOneHlc(update.Changes, update.Hlc);
        AssertOneHlc(move.Changes, move.Hlc);
        AssertOneHlc(member.Changes, member.Hlc);
        Assert.Equal(2, parent.Changes.Count);
        Assert.Equal(2, move.Changes.Count);
        Assert.Equal(2, member.Changes.Count);

        var r = await w.Registers(w.A);
        var projectView = r.Projects[project.Id];
        Assert.Equal(created.Hlc, projectView.RequestedKey.Hlc);
        Assert.Equal(created.Hlc, projectView.Name.Hlc);
        Assert.Equal(created.Hlc, projectView.Visibility.Hlc);

        var childView = r.Pages[child.Value.Page.Id];
        Assert.Equal(child.Hlc, r.Revisions[child.Value.Revision.Id].Hlc);
        Assert.Equal(child.Hlc, childView.Title.Hlc);
        Assert.Equal(child.Hlc, childView.Position.Hlc);
        Assert.Equal(child.Hlc, childView.RequestedParent.Hlc);
        Assert.Equal(parent.Hlc, r.Revisions[parent.Value.Revision.Id].Hlc);

        var parentView = r.Pages[parent.Value.Page.Id];
        Assert.Equal(update.Hlc, parentView.Title.Hlc);
        Assert.Equal(update.Hlc, parentView.Position.Hlc);
        Assert.Equal(move.Hlc, parentView.ProjectId.Hlc);
        Assert.Equal(move.Hlc, parentView.RequestedParent.Hlc);
        Assert.Equal(new Register<EntityRef>(other, move.Hlc!.Value), r.Pages[child.Value.Page.Id].ProjectId);

        var relation = r.Relations[member.Value.Id];
        Assert.Equal(member.Hlc, relation.Role?.Hlc);
        var audit = Assert.Single(r.AuditEvents.Values, e => e.Origin == member.Changes[1].Coordinates);
        Assert.Equal(member.Hlc, audit.Hlc);
    }

    private static void AssertOneHlc(ValueList<ChangeRef> changes, Hlc? hlc)
    {
        Assert.NotNull(hlc);
        Assert.All(changes, c => Assert.Equal(hlc, c.Hlc));
    }

    private static void AssertGapFree(IReadOnlyList<ChangeRef> ordered)
    {
        Assert.NotEmpty(ordered);

        // I-1: a new incarnation starts at sequence 0; whether its first change is numbered 0 or 1 the
        // rules leave open, so either is accepted here.
        Assert.True(ordered[0].Coordinates.Sequence.Value <= 1, $"T-1: the stream starts at {ordered[0].Coordinates.Sequence}, leaving a gap below it.");
        for (var i = 1; i < ordered.Count; i++)
        {
            Assert.True(
                ordered[i].Coordinates.Sequence.Value == ordered[i - 1].Coordinates.Sequence.Value + 1,
                $"T-1: the sequence is gap-free per origin incarnation, but {ordered[i].Coordinates} follows {ordered[i - 1].Coordinates}.");
        }
    }

    private static void AssertTransactionsInCommitOrder(IEnumerable<ValueList<ChangeRef>> writes)
    {
        var ordered = writes.OrderBy(t => t.Min(c => c.Coordinates.Sequence)).ToList();
        foreach (var transaction in ordered)
        {
            Assert.Single(transaction.Select(c => c.Hlc).Distinct());
        }

        for (var i = 1; i < ordered.Count; i++)
        {
            var earlier = ordered[i - 1];
            var later = ordered[i];
            Assert.True(
                earlier.Max(c => c.Coordinates.Sequence) < later.Min(c => c.Coordinates.Sequence),
                "T-1: the changes of one transaction are not interleaved with another's.");
            Assert.True(
                earlier[0].Hlc < later[0].Hlc,
                $"T-2, T-3: a transaction that commits later has the higher HLC, and no two share one ({earlier[0].Coordinates} and {later[0].Coordinates}).");
        }
    }
}
