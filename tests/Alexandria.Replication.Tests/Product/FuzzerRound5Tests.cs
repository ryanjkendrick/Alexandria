using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// The product's side of the fuzzer's fifth round of P0-17, by the numbers of its report and the
// lead's rulings (decision 51).
public sealed class FuzzerRound5Tests
{
    private static readonly EntityRef NeverArrives = new(EntityKind.Page, new EntityId(Guid.Parse("0190a000-0000-7000-8000-0000000051a2")));

    // 91 (decision 50's 65, I-9; decision 51): an isolated restore that can reach its peer merges
    // what the peer says of incarnations for every site whose row its loaded rows hold. B's backup,
    // taken first, holds A's row. A is restored, rejoins and opens as A#2; B is then restored
    // isolated from its backup: its adoption's call reaches A#2, and B#2 knows A#2 as A's current
    // incarnation and A's first as retired, with the fence A#2 reports.
    [Fact]
    public async Task Finding_91_an_isolated_restore_merges_its_peers_incarnations_of_every_site_whose_row_it_holds()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteA = (await w.Replication(w.A)).Site;
        var backupB = await w.TakeBackup(w.B);
        AssertSetup((await w.Registers(w.B)).SiteRows.ContainsKey(siteA), "B's backup to hold A's row");
        var original = await w.CurrentStream(w.A);
        var a2 = await RestoreAssertStoppedBeforeReplay(w, await w.TakeBackup(w.A));
        // Decision 98: A's backup holds no row of B; the pull that brings it comes before the one in
        // which B's current incarnation reports, after which A#2 opens.
        await w.Pull(a2, w.B);
        await w.CompleteAssertOpen(a2, w.B);
        var atA2 = await w.Replication(a2);
        var fence = atA2.IncarnationOf(original.Incarnation)!.Fence;

        var b2 = await w.Restore(new RestoreBackup(backupB));

        AssertSetup(b2.Step == RestoreStep.OpenIsolated, $"B#2 to open isolated ({b2.Step})");
        var row = (await w.Registers(b2.Instance)).SiteRows[siteA];
        Assert.Equal(atA2.CurrentIncarnation, row.CurrentIncarnation);
        Assert.True(row.RetiredIncarnations.TryGetValue(original.Incarnation, out var held) && held == fence, $"I-3: A's first incarnation retired at {fence} ({held}).");
        Assert.Contains((await w.Replication(b2.Instance)).Incarnations, i => i.Site == siteA && i.Incarnation == atA2.CurrentIncarnation && i.IsCurrent);
    }

    // 97 (T-5; decision 51): a wall clock set a day ahead is a jump at an instance that is restoring
    // as at any other. A#2, stopped before its replay, has its clock set a day on: its report raises
    // the jump, while its writes are refused first for maintenance.
    [Fact]
    public async Task Finding_97_a_clock_set_a_day_ahead_at_a_restoring_instance_raises_the_jump_alert()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var a2 = await RestoreAssertStoppedBeforeReplay(w, await w.TakeBackup(w.A));
        var wall = (await w.Replication(a2)).Clocks.WallClock;

        await w.Clock(a2, new ClockStep.SetWallClock(wall.AddDays(1)));

        (await w.Report(a2)).AssertAlertActive(AlertKind.ClockJumped);
        Assert.Equal(ReadOnlyReason.Maintenance, (await w.Replication(a2)).ReadOnly);
    }

    // 98 (T-1, T-4, T-6, D-7, X-2, X-5): A's clock runs an hour ahead after a suspend, so B defers
    // A's new page and its revision r19 for skew; A expunges r19, whose purge B defers too. Once the
    // clocks agree and B accepts the skew, the deferred changes are judged in stream order: r19
    // before its purge, so r19 is applied, received whole, and the purge then turns its log row into a
    // stub. A stub is a no-op where it is received as one (X-2), and a change still in the buffer when
    // its purge is applied leaves it as a no-op (X-5); r19 is neither, since no later change of a
    // stream passes the skew check while an earlier one is held (T-4).
    [Fact]
    public async Task Finding_98_a_change_deferred_for_skew_is_judged_before_its_later_purge_and_is_applied_then_stubbed()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        await w.Settle();
        await w.Clock(w.A, new ClockStep.Suspend(TimeSpan.FromHours(1)));
        var g19 = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "g19", "purged 19"));
        var r19 = g19.Changes[1];
        (await w.Pull(w.B, w.A)).Got(r19).AssertBuffered(BufferReason.ClockSkew, "setup: r19 deferred at B");
        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(g19.Value.Revision), "removed"))).Changes[0];
        await w.Clock(w.A, new ClockStep.SetWallClock((await w.Replication(w.B)).Clocks.WallClock));
        (await w.Pull(w.B, w.A)).Got(purge).AssertBuffered(BufferReason.ClockSkew, "setup: the purge deferred at B");

        await w.ActAssertCommitted(new AcceptSkew(w.B, w.Admin, w.A));

        var stored = await w.StoredChange(w.B, r19);
        Assert.Equal((ChangeDisposition.Applied, StoredForm.Stub), (stored!.Disposition, stored.Form));
        Assert.Equal(ChangeDisposition.Applied, await w.Disposition(w.B, purge));
        Assert.True((await w.Registers(w.B)).PurgeSet.ContainsKey(g19.Value.Revision.Id));
    }

    // 92 (K-3, X-5, X-6): one removal is recorded for each row removed, a stub row included. A
    // expunges r1 of a page, whose row becomes a stub, which is no removal; then expunges the page,
    // which removes the page's row, r2's and r1's stub row, one removal each, under the page's purge,
    // at both sites. A stub row is a replicated row (X-6), and the page's purge removes it (X-5).
    [Fact]
    public async Task Finding_92_a_pages_purge_records_one_removal_for_each_row_it_removes_its_revisions_stub_row_included()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var created = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "r1"))).Value;
        var r2 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, created.Page, created.Revision, "r2"))).Value;
        await w.Settle();
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(created.Revision), "removed"));
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            AssertSetup((await w.Registers(site)).Revisions.ContainsKey(created.Revision.Id), $"r1's stub row at {site}");
            Assert.DoesNotContain(await w.Removals(site), r => r.Row == created.Revision);
        }

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(created.Page), "removed"));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var removed = (await w.Removals(site)).Where(r => r.PurgedEntity == created.Page).Select(r => r.Row).ToList();
            Assert.Equal(new[] { created.Page, created.Revision, r2 }.Order().ToList(), removed.OfType<EntityRef>().Order().ToList());
            Assert.False((await w.Registers(site)).Revisions.ContainsKey(created.Revision.Id), $"X-5: the page's purge removes r1's stub row at {site}.");
        }
    }

    // 70 (D-7, N-3; decision 51): the coordinates a row records as its origin are part of the row. In
    // a world where A's identifier is the lower, B's creation of a project's policy row holds the
    // higher HLC; A's creation, equal in time and counter, changes no register at B, but by N-3 its
    // coordinates win, so it is recorded as applied. The adapter reads the row's origin from
    // ProjectModelPolicyRow.Origin.
    [Fact]
    public async Task Finding_70_a_received_creation_that_changes_only_the_rows_origin_coordinates_is_applied()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("A");
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        var atA = await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = false }));
        var atB = await w.ActAssertCommitted(new SetPolicy(w.B, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = false }));
        var hlcA = atA.Hlc!.Value;
        var hlcB = atB.Hlc!.Value;
        AssertSetup(hlcA.PhysicalMilliseconds == hlcB.PhysicalMilliseconds && hlcA.Logical == hlcB.Logical && hlcB > hlcA, "the creations equal in time and counter, B's the higher");
        var before = (await w.Registers(w.B)).ProjectModelPolicies[project.Id];

        var delivered = (await w.Pull(w.B, w.A)).Got(atA.Changes[0]);

        Assert.Equal(ChangeDisposition.Applied, delivered!.Disposition);
        var after = (await w.Registers(w.B)).ProjectModelPolicies[project.Id];
        Assert.Equal((before.IsRestricted, before.DefaultProfile), (after.IsRestricted, after.DefaultProfile));
        Assert.Equal(atB.Changes[0].Coordinates, before.Origin);
        Assert.Equal(atA.Changes[0].Coordinates, after.Origin);
    }

    // 96 (I-7, decision 50's 69; decision 51): the alert of pruned history names the peer whose
    // history was pruned, on every path that raises it: a rejoining restore stopped at step 3, and a
    // replication enable refused for it. In both B, seeded again from A after A's backup, can no
    // longer serve A's stream from where the backup holds it.
    [Theory]
    [InlineData("rejoining restore")]
    [InlineData("refused enable")]
    public async Task Finding_96_the_pruned_history_alert_names_the_peer_whose_history_was_pruned(string path)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "after the backup" });
        await w.Settle();
        var b2 = (await w.SeedFrom(w.A, w.B)).Instance;
        var siteB = (await w.Replication(b2)).Site;

        SiteRef a2;
        if (path == "rejoining restore")
        {
            var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
            AssertSetup(restored.Step == RestoreStep.PrunedHistory, $"the restore to stop at step 3 ({restored.Step})");
            a2 = restored.Instance;
        }
        else
        {
            a2 = (await w.Restore(new RestoreBackup(backup))).Instance;
            AssertSetup((await w.Act(new EnableReplication(a2))).Step == RestoreStep.PrunedHistory, "the enable to be refused for pruned history");
        }

        var alert = Assert.Single((await w.Report(a2)).AssertAlertActive(AlertKind.PrunedHistory));
        Assert.Equal(siteB, alert.Origin);
    }

    // 94 (D-7; decision 51): the restored site's update of its own row reaches a peer that has merged
    // its adoption from the handshake already, at the same HLC: it is the same write arriving again,
    // recorded as replayed. A, its backup taken before it served a space, is restored and rejoins.
    [Fact]
    public async Task Finding_94_the_restored_sites_own_row_update_already_merged_by_the_handshake_is_replayed()
    {
        await using var w = await SpecWorld.TwoSites();
        var backup = await w.TakeBackup(w.A);
        await CreateAssertCommitted(w, w.A);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(await AfterOneMoreExchange(w, restored.Instance) == RestoreStep.Open, $"A#2 to open ({restored.Step})");
        var stream = await w.CurrentStream(restored.Instance);
        var adoption = (await w.Log(restored.Instance)).Changes.First(c => c.Ref.Coordinates.Stream == stream && c.Envelope.EntityType == EntityKind.Site).Ref;

        await w.Settle();

        Assert.Equal(ChangeDisposition.Replayed, await w.Disposition(w.B, adoption));
    }

    // 94, the new rule (R-7, I-9; decision 51): a restored site that has replayed its own retired
    // stream writes its own row again when it opens, above everything it replayed. A serves a space
    // after its backup was taken; A#2, restored from that backup, serves none, but its replay brings
    // back A#1's row saying it serves the space. When A#2 opens, after its replay or once enabled
    // after opening isolated, it writes its row again, and both sites' copies say it serves none.
    [Theory]
    [InlineData("rejoining")]
    [InlineData("isolated, then enabled")]
    public async Task Finding_94_a_restored_site_writes_its_own_row_again_when_it_opens_above_what_it_replayed(string how)
    {
        await using var w = await SpecWorld.TwoSites();
        var siteA = (await w.Replication(w.A)).Site;
        var backup = await w.TakeBackup(w.A);
        var d = await CreateAssertCommitted(w, w.A);
        AssertSetup((await w.Registers(w.B)).SiteRows[siteA].ServedEmbeddingSpaces.Value.Contains(d.Space), "B's copy of A's row to say A serves the space");

        SiteRef a2;
        if (how == "rejoining")
        {
            var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
            AssertSetup(await AfterOneMoreExchange(w, restored.Instance) == RestoreStep.Open, $"A#2 to open ({restored.Step})");
            a2 = restored.Instance;
        }
        else
        {
            a2 = (await w.Restore(new RestoreBackup(backup))).Instance;
            var enabled = await w.Act(new EnableReplication(a2));
            AssertSetup(await AfterOneMoreExchange(w, a2) == RestoreStep.Open, $"A#2 to open once enabled ({enabled.Step})");
        }

        await w.Settle();

        AssertSetup((await w.Derived(a2)).Spaces.Values.All(s => s.Role == EmbeddingSpaceRole.Retired), "A#2 to serve no space, as its backup did not");
        foreach (var site in new[] { a2, w.B })
        {
            Assert.Empty((await w.Registers(site)).SiteRows[siteA].ServedEmbeddingSpaces.Value);
        }
    }

    // 82 (D-10): the alert of lost history names the origin of the waiting change. A forged copy of
    // A's change waits at B for a page that never arrives; past the bound its alert names A.
    [Fact]
    public async Task Finding_82_the_lost_history_alert_names_the_origin_of_the_waiting_change()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        var x = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "x" })).Last();
        await w.Settle();
        Assert.Single((await w.DeliverForged(w.B, x, new Forgery.ExtraDependency(NeverArrives))).Delivered)
            .AssertBuffered(BufferReason.MissingDependencies, "setup: x again, waiting for a page that never arrives");

        await w.Elapse(w.B, TimeSpan.FromDays(8));

        var lost = Assert.Single((await w.Report(w.B)).AssertAlertActive(AlertKind.LostHistory));
        Assert.Equal(siteA, lost.Origin);
    }

    // 84 (D-1, decision 48): expunging the conversations of a principal this site does not hold yet,
    // created at the other site and not pulled, is refused as invalid.
    [Fact]
    public async Task Finding_84_expunging_the_conversations_of_a_principal_not_held_yet_is_refused()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var owner = (await w.ActAssertCommitted(new CreatePrincipal(w.B, w.Admin, new PrincipalSpec.LocalUser("Owner")))).Value;

        (await w.Act(new Expunge(w.A, w.Admin, new ExpungeTarget.ConversationsOf(owner), "removed"))).AssertRefused(RefusalKind.Invalid);

        await w.Settle();
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, new ExpungeTarget.ConversationsOf(owner), "removed"));
    }

    // 85 (D-4, the contract; decision 51): a local publication of embeddings that would write no
    // vector, because the site already holds that generation's vectors in that space, is refused as
    // invalid.
    [Fact]
    public async Task Finding_85_a_second_local_publication_of_the_same_embeddings_is_refused()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("text"))).Value;
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g.Generation, d.Space);

        (await w.Act(new PublishEmbeddings(w.A, w.Jobs, d.Revision, d.Page, g.Generation, d.Space))).AssertRefused(RefusalKind.Invalid);
    }

    // 89 (T-7; decision 51): a seed's cursors carry the creation time of the change at each
    // watermark, and a freshly seeded site's lag is measured from it, not from the import. A writes,
    // an hour passes, and B is seeded from A, stopped before catching up: B#2's lag for A's stream is
    // the hour since that change was created.
    [Fact]
    public async Task Finding_89_a_freshly_seeded_sites_lag_is_measured_from_the_creation_time_its_seed_carries()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var streamA = await w.CurrentStream(w.A);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"));
        await w.Elapse(TimeSpan.FromHours(1));

        var seeded = await w.SeedFrom(w.A, w.B, stop: true);

        Assert.Equal(TimeSpan.FromHours(1), (await w.Report(seeded.Instance)).Lag[streamA]);
    }

    // 93 (R-1; decision 51): a received write whose HLC equals the one stored is that write arriving
    // again and is recorded as replayed, a forged copy at other coordinates included.
    [Fact]
    public async Task Finding_93_a_forged_copy_with_the_stored_hlc_is_recorded_as_replayed()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        var renamed = (await w.ActAssertCommitted(new UpdateProject(w.B, w.Admin, project) { Name = "Renamed" })).Last();
        await w.Settle();

        var forged = Assert.Single((await w.DeliverForged(w.A, renamed, new Forgery.OtherCoordinates())).Delivered);

        Assert.Equal(ChangeDisposition.Replayed, forged.Disposition);
    }

    /// <summary>
    /// Decision 98: a backup that holds no row of the peer, as one taken before the sites first
    /// exchanged, opens only after an exchange that follows the one that brought that row, in which the
    /// peer's current incarnation reports to it. One more pull, and the open check.
    /// </summary>
    private static async Task<RestoreStep> AfterOneMoreExchange(SpecWorld w, SiteRef restored)
    {
        (await w.Pull(restored, w.B)).AssertExchange(ExchangeResult.Completed);
        return (await w.Act(new CompleteRestore(restored))).Step;
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
