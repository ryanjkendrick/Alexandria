using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_11;

// Cases added to the rules after group P0-11 was written:
// - C-126 (I-7, I-3): a site re-seeded while its peer holds more of the site's retired stream than
//   the seed does. The cursor of that stream starts at what the seed holds; its fence and the
//   replay's high-water mark are the highest sequence known, the peer's; the gap is pulled before
//   the site opens.
// - C-127 (N-2, N-3, D-7; placed by hand at P0-11, since it needs a restore): one row with a
//   derived identifier created by two incarnations of one site. Between two creations from one
//   site the one with the lower HLC wins (N-2), and both sites record its coordinates (N-3),
//   whichever arrived first. The second creation is neither a replay (its coordinates differ) nor
//   a fault (the identifier is derived): D-7 hands it to the row's rule, and it is never rejected.
// - C-130 (I-6): a seed whose exporter is out of reach at its load, or refuses it as not
//   registered, opens, not degraded, and catches up once the exporter is reached and has registered
//   it. That a seed opens and not degraded can be observed before P0-11, but no case of an earlier
//   package lists I-6, so the clause stays here with its case.
//
// Before P0-12 convergence is asserted on registers, after a settle, between the instances that
// hold the current incarnations.
public sealed class ReseedAndSecondCreationTests
{
    // ---- C-126 -------------------------------------------------------------------------------

    // B writes three changes, which A takes: A's applied watermark of B's stream is h, and the seed
    // exported then starts that stream at h. B writes two more, which A takes too, so A holds the
    // stream to h + 2. B is rebuilt from the earlier seed and stopped before its replay: its
    // cursor of its own retired stream is h, what the seed holds; the incarnation call reported
    // the head h + 2, which is the fence and the high-water mark. The open check finds the stream
    // short of the mark; one pull from A brings h + 1 and h + 2; then the site opens.
    [CaseFact("C-126", "I-7", "I-3")]
    public async Task C126_a_site_reseeded_while_its_peer_holds_more_of_its_retired_stream_starts_its_cursor_at_the_seed_and_pulls_the_gap_up_to_the_peers_fence_before_it_opens()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (original, before, after, export) = await WriteAroundExportAssertPeerHolds(w);
        var h = before[^1].Coordinates.Sequence;
        var head = after[^1].Coordinates.Sequence;

        var seeded = await w.SeedFrom(export, w.B, stop: true);

        Assert.Equal(RestoreStep.Adopted, seeded.Step);
        var r = await w.Replication(seeded.Instance);
        Assert.Equal(new StreamCursor(h, h), r.CursorOf(original));
        var known = Assert.IsType<KnownIncarnation>(r.IncarnationOf(original.Incarnation));
        Assert.False(known.IsCurrent);
        Assert.Equal(head, known.Fence);
        Assert.True(r.HighWaterMark.TryGetValue(original, out var mark), "The high-water mark names the site's own retired stream.");
        Assert.Equal(head, mark);
        var early = await w.Act(new CompleteRestore(seeded.Instance));
        Assert.Equal(RestoreStep.Replaying, early.Step);
        Assert.Null(early.Refusal);

        var replay = (await w.Pull(seeded.Instance, w.A)).AssertExchange(ExchangeResult.Completed);

        foreach (var change in after)
        {
            replay.Got(change).AssertDisposition(ChangeDisposition.Applied, $"B's earlier change {change.Coordinates.Sequence}, between the seed's cursor and the fence");
        }

        Assert.Equal(new StreamCursor(head, head), (await w.Replication(seeded.Instance)).CursorOf(original));
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(seeded.Instance))).Step);
        await AssertProjectsHeld(w, seeded.Instance, after);
        await w.Settle();
        await w.AssertRegistersEqual(w.A, seeded.Instance);
    }

    // The same, without stopping: the seed's own replay pulls the gap, and it opens only then.
    [CaseFact("C-126", "I-7", "I-3")]
    public async Task C126_a_reseeded_site_that_does_not_stop_pulls_the_gap_of_its_retired_stream_in_its_replay_and_then_opens()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (original, _, after, export) = await WriteAroundExportAssertPeerHolds(w);
        var head = after[^1].Coordinates.Sequence;

        var seeded = await w.SeedFrom(export, w.B);

        Assert.Equal(RestoreStep.Open, seeded.Step);
        var r = await w.Replication(seeded.Instance);
        Assert.Equal(new StreamCursor(head, head), r.CursorOf(original));
        Assert.Equal(head, r.IncarnationOf(original.Incarnation)?.Fence);
        foreach (var change in after)
        {
            (await w.Disposition(seeded.Instance, change)).AssertDisposition(ChangeDisposition.Applied, $"B's earlier change {change.Coordinates.Sequence}, pulled in the replay");
        }

        await AssertProjectsHeld(w, seeded.Instance, after);
        await w.Settle();
        await w.AssertRegistersEqual(w.A, seeded.Instance);
    }

    // ---- C-127 -------------------------------------------------------------------------------

    // A is backed up; thirty seconds later A creates the label "x" (l1, under its first incarnation),
    // which B takes. A is restored isolated from the backup, whose rows lack the label, and creates
    // "x" again (l2, under the new incarnation): the same derived identifier, other coordinates.
    //
    //   the earlier creation wins: a minute more passes, the restore keeps A's machine and reaches
    //     B, so l2 is stamped 90 s after T and l1 (30 s after T) has the lower HLC.
    //   the later creation wins: the restore runs out of reach on a machine an hour behind, so it
    //     merges nothing and stamps on from the backup's last HLC, at T: l2 has the lower HLC. When
    //     l1 then reaches it, l1 is 30 s ahead of its reference time (its own HLC, T), within the
    //     skew bound, so l1 is judged and not deferred.
    //
    // Replication is then enabled and the world settled. The restored instance meets l1 after l2,
    // and B meets l2 after l1, so in each row one site receives the winner first and the other
    // second: an engine that kept the first arrival would leave the sites apart.
    [CaseTheory("C-127", "N-2", "N-3", "D-7")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task C127_one_derived_row_created_by_two_incarnations_of_one_site_records_at_both_sites_the_creation_with_the_lower_hlc(bool laterCreationIsLower)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var original = await w.CurrentStream(w.A);
        var backup = await w.TakeBackup(w.A);
        await w.Elapse(TimeSpan.FromSeconds(30));
        var first = await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "x"));
        await w.Settle();

        RestoreReport restored;
        if (laterCreationIsLower)
        {
            await w.Cut(w.A, w.B);
            restored = await w.Restore(new RestoreBackup(backup) { WallClockOffset = TimeSpan.FromHours(-1) });
        }
        else
        {
            await w.Elapse(TimeSpan.FromMinutes(1));
            restored = await w.Restore(new RestoreBackup(backup));
        }

        Assert.Equal(RestoreStep.OpenIsolated, restored.Step);
        Assert.False((await w.Registers(restored.Instance)).Labels.ContainsKey(first.Value.Id), "The backup predates the first creation.");
        var second = await w.ActAssertCommitted(new CreateLabel(restored.Instance, w.Admin, "x"));
        var l1 = Assert.Single(first.Changes);
        var l2 = Assert.Single(second.Changes);
        Assert.Equal(first.Value, second.Value);
        Assert.Equal(original, l1.Coordinates.Stream);
        Assert.NotEqual(original, l2.Coordinates.Stream);
        Assert.Equal(original.Site, l2.Coordinates.Origin);
        Assert.True(
            laterCreationIsLower ? l2.Hlc < l1.Hlc : l1.Hlc < l2.Hlc,
            "The row's HLC order is the one this run sets out to exercise.");

        if (laterCreationIsLower)
        {
            await w.Heal(restored.Instance, w.B);
        }

        Assert.Equal(RestoreStep.Open, (await w.Act(new EnableReplication(restored.Instance))).Step);
        await w.Settle();

        var winner = laterCreationIsLower ? l2 : l1;
        foreach (var site in new[] { w.B, restored.Instance })
        {
            var label = (await w.Registers(site)).Labels[first.Value.Id];
            Assert.Equal(winner.Coordinates, label.Origin);
        }

        // Each creation arriving where the other is held: applied where it wins and changes the
        // recorded coordinates, superseded where it loses and changes nothing; never rejected. A
        // label has no register, so its losing creation alters nothing and is superseded; the
        // losing creation of a relation row could still win its register and be applied, so this
        // row kind is not interchangeable with one.
        (await w.Disposition(restored.Instance, l1)).AssertDisposition(
            laterCreationIsLower ? ChangeDisposition.Superseded : ChangeDisposition.Applied,
            "the first incarnation's creation at the restored instance, which holds the second's");
        (await w.Disposition(w.B, l2)).AssertDisposition(
            laterCreationIsLower ? ChangeDisposition.Applied : ChangeDisposition.Superseded,
            "the restored incarnation's creation at B, which holds the first's");
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.ChangeRejected);
        (await w.Report(restored.Instance)).AssertNoActiveAlert(AlertKind.ChangeRejected);
        await w.AssertRegistersEqual(restored.Instance, w.B);
    }

    // ---- C-130 -------------------------------------------------------------------------------

    // The exporter is out of reach at the load: the incarnation call reaches nobody, and the seed
    // was taken just now, so its time needs no corroboration (T-5). A seed lacks nothing but what
    // replication brings, so it opens, not degraded, and writes. When the link returns, the two
    // exchange what each wrote meanwhile.
    [CaseFact("C-130", "I-6")]
    public async Task C130_a_seed_whose_exporter_is_out_of_reach_at_its_load_opens_not_degraded_and_catches_up_once_the_exporter_is_reached()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var export = await w.ExportSeed(w.A);
        await w.Cut(w.A, w.B);

        var seeded = await w.SeedFrom(export, w.B);

        Assert.Equal(RestoreStep.Open, seeded.Step);
        var r = await w.Replication(seeded.Instance);
        Assert.Equal(SiteMode.Open, r.Mode);
        Assert.Null(r.ReadOnly);
        var fromSeeded = (await w.ActAssertCommitted(new CreateProject(seeded.Instance, w.Admin, "seeded", "Written while the exporter was out of reach"))).Last();
        var fromA = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "written meanwhile at A" })).Last();

        await w.Heal(w.A, seeded.Instance);
        await w.Settle();

        (await w.Disposition(w.A, fromSeeded)).AssertDisposition(ChangeDisposition.Applied, "the seeded instance's write at A");
        (await w.Disposition(seeded.Instance, fromA)).AssertDisposition(ChangeDisposition.Applied, "A's write at the seeded instance");
        await w.AssertRegistersEqual(w.A, seeded.Instance);
    }

    // A world built without registrations: A never registers B. The world's own seed of B met the
    // refusal at its incarnation call and opened, not degraded. B is now seeded again: the
    // incarnation call is refused as not registered, and so is the replay's pull, so A is a peer the
    // load cannot reach (K-4, I-6); the seed opens, not degraded, and writes. Loading the seed
    // registered A at the seeded instance, so once A registers B, which it never had, the two
    // exchange.
    [CaseFact("C-130", "I-6")]
    public async Task C130_a_seed_whose_exporter_refuses_it_as_not_registered_opens_not_degraded_and_catches_up_once_the_exporter_has_registered_it()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var built = await w.Replication(w.B);
        Assert.Equal(SiteMode.Open, built.Mode);
        Assert.Null(built.ReadOnly);

        var seeded = await w.SeedFrom(w.A, w.B);

        Assert.Equal(RestoreStep.Open, seeded.Step);
        var r = await w.Replication(seeded.Instance);
        Assert.Equal(SiteMode.Open, r.Mode);
        Assert.Null(r.ReadOnly);
        var fromSeeded = (await w.ActAssertCommitted(new CreateProject(seeded.Instance, w.Admin, "seeded", "Written before the exporter registered it"))).Last();

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        await w.Settle();

        (await w.Disposition(w.A, fromSeeded)).AssertDisposition(ChangeDisposition.Applied, "the seeded instance's write at A");
        await w.AssertRegistersEqual(w.A, seeded.Instance);
    }

    // ---- Helpers -------------------------------------------------------------------------------

    /// <summary>
    /// B writes three projects, which A takes; a seed is exported at A; B writes two more, which A
    /// takes. Asserts that the seed starts B's stream at the third and that A then holds the fifth.
    /// </summary>
    private static async Task<(OriginStream Original, List<ChangeRef> Before, List<ChangeRef> After, SeedRef Export)> WriteAroundExportAssertPeerHolds(SpecWorld w)
    {
        var original = await w.CurrentStream(w.B);
        var before = new List<ChangeRef>();
        for (var i = 1; i <= 3; i++)
        {
            before.Add((await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, $"before{i}", $"Before the export {i}"))).Last());
        }

        await w.Settle();
        var export = await w.ExportSeed(w.A);
        Assert.True((await w.SeedContents(export)).StartingCursors.TryGetValue(original, out var start), "The seed holds a starting cursor for B's stream.");
        Assert.Equal(before[^1].Coordinates.Sequence, start);

        var after = new List<ChangeRef>();
        for (var i = 1; i <= 2; i++)
        {
            after.Add((await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, $"after{i}", $"After the export {i}"))).Last());
        }

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(after[^1].Coordinates.Sequence, (await w.Replication(w.A)).CursorOf(original)?.Received);
        return (original, before, after, export);
    }

    private static async Task AssertProjectsHeld(SpecWorld w, SiteRef instance, IEnumerable<ChangeRef> creations)
    {
        var projects = (await w.Registers(instance)).Projects;
        foreach (var creation in creations)
        {
            Assert.Contains(projects.Values, p => p.Origin == creation.Coordinates);
        }
    }
}
