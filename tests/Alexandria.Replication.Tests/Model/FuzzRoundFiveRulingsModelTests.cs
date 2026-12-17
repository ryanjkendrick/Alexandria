using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the rulings after the traces of round five of the fuzzer of P0-17 changed, one
// test for each, through the contract only. The histories are the fuzzer's own, step for step (the numbers are
// the findings'; the seeds are named at each test).
public sealed class FuzzRoundFiveRulingsModelTests
{
    // ---- 81: G-6, D-4 step 6 -----------------------------------------------------------------------

    // The fuzzer's seed 41: B publishes n16 (extractor 1) and A, which has not received it, n18 (extractor 2);
    // B embeds n16. At A the publication of n16 is applied and its chunks are stored whatever its rank, so the set
    // finds them at step 6 and is applied, though n18 is the lexically active generation there.
    [RuleFact("G-6", "D-4")]
    public async Task F81_an_applied_publication_stores_its_chunks_whatever_the_rank_of_its_generation()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.A);
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "Embedding");
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page", "derived 14"))).Value;
        await w.Settle();
        var g16 = await PublishAssertCommitted(w, w.B, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk two"), 1, 1);
        var g18 = await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk three"), 2, 1);
        var set = (await EmbedAssertCommitted(w, w.B, page.Revision, page.Page, g16.Value.Generation, space, 1)).Last();

        await w.Settle();

        AssertSetup((await w.Projections(w.A)).Sources[page.Revision.Id].LexicallyActiveGeneration == g18.Value.Generation, "n18 to be the lexically active generation at A");
        await AssertChunksHeld(w, w.A, g16.Value.Generation, g16.Value.OutputHash);
        (await w.Disposition(w.A, set)).AssertDisposition(ChangeDisposition.Applied, "B's set for n16 at A (step 6)");
    }

    // ---- 83: T-8 ---------------------------------------------------------------------------------

    // The fuzzer's seed 130: A accepts B's change, which is 300 s ahead; A is suspended three days and stamps a
    // revision; the clocks are then aligned down to the earliest, which sets A's wall clock back three days. A's HLC
    // is now its own stamp, ahead of its wall clock: the alert names A, and not the origin it remembered earlier.
    [RuleFact("T-8")]
    public async Task F83_the_hlc_ahead_alert_names_the_site_whose_own_stamp_gave_the_hlc_its_physical_time_after_a_wall_clock_set_back()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteA = (await w.Replication(w.A)).Site;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        await w.Settle();
        await w.Clock(w.B, new ClockStep.Elapse(TimeSpan.FromSeconds(300)));
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page", "text 25"))).Value;
        await Converge(w);
        await w.Clock(w.A, new ClockStep.Suspend(TimeSpan.FromSeconds(259200)));
        await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page.Page, page.Revision, "edit 48"));

        await Converge(w);

        var alert = Assert.Single((await w.Report(w.A)).AssertAlertActive(AlertKind.HlcAheadOfWallClock));
        Assert.Equal(TimeSpan.FromDays(3), alert.Figure);
        Assert.Equal(siteA, alert.Origin);
    }

    // ---- 87: I-7 ---------------------------------------------------------------------------------

    // The fuzzer's seed 7: A is restored (rejoining, stopped, replacing); the link goes down; the new instance is backed
    // up and restored again with its peer out of reach; then the sites converge. The mark of the first restore's stream
    // holds what the loaded rows hold of it, 2, though the peer, once reached, reports none of it.
    [RuleFact("I-7")]
    public async Task F87_the_mark_holds_what_the_loaded_rows_hold_when_it_is_captured_after_the_peer_answers()
    {
        await using var w = await SpecWorld.TwoSites();
        var first = await w.TakeBackup(w.A);
        var a2 = (await w.Restore(new RestoreBackup(first) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;
        await w.Cut(a2, w.B);
        var second = await w.TakeBackup(a2);
        var a3 = (await w.Restore(new RestoreBackup(second) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;
        var streamOfA2 = await w.CurrentStream(a2);

        await w.Heal(a3, w.B);
        await w.Pull(a3, w.B);
        await w.Act(new CompleteRestore(a3));
        await w.Settle();

        var mark = (await w.Replication(a3)).HighWaterMark;
        Assert.True(mark.TryGetValue(streamOfA2, out var held), "the mark of the first restore's stream is held");
        Assert.Equal(2, held.Value);
    }

    // ---- 94: D-7, R-1 ----------------------------------------------------------------------------

    // The fuzzer's seed 132: A is backed up, then serves a space; A is restored from the backup (rejoining, not stopped,
    // replacing). The restore's handshake taught B the incarnation, so the update of A's own row that B then receives
    // holds the HLC B already has for that field: it is replayed.
    [RuleFact("D-7", "R-1")]
    public async Task F94_a_restored_sites_update_of_its_own_row_at_an_hlc_the_receiver_already_holds_is_replayed()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteA = (await w.Replication(w.A)).Site;
        var backup = await w.TakeBackup(w.A);
        await ServeSpace(w);
        var restored = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = true, OpenDegradedIfUnreachable = true })).Instance;
        await OpenAfterOneExchangeMore(w, restored);
        var incarnation = (await w.CurrentStream(restored)).Incarnation;

        var reports = await w.Settle();

        var adoption = Assert.Single(reports.SelectMany(r => r.Delivered), d =>
            d.Type == new ChangeType(EntityKind.Site, OperationKind.Update) && d.Change.Coordinates.Origin == siteA && d.Change.Coordinates.Incarnation == incarnation && d.Change.Coordinates.Sequence.Value == 1);
        adoption.AssertDisposition(ChangeDisposition.Replayed, "the restored site's update of its own row, at an HLC B holds");
    }

    // The same history: the restored site replays its earlier incarnation's stream, which says it serves the space that it
    // does not (its backup is older), and writes its own row again as it opens, above everything it replayed. The row says
    // what the site now is, at both sites.
    [RuleFact("R-7", "I-9")]
    public async Task F94_a_restored_site_that_replayed_its_own_stream_writes_its_own_row_again_when_it_opens()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteA = (await w.Replication(w.A)).Site;
        var backup = await w.TakeBackup(w.A);
        await ServeSpace(w);
        var before = (await w.Registers(w.B)).SiteRows[siteA].ServedEmbeddingSpaces;
        AssertSetup(before.Value.Count == 1, "the earlier incarnation's row to say it serves the space");
        var restored = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = true, OpenDegradedIfUnreachable = true })).Instance;
        await OpenAfterOneExchangeMore(w, restored);

        await w.Settle();

        foreach (var site in new[] { restored, w.B })
        {
            var served = (await w.Registers(site)).SiteRows[siteA].ServedEmbeddingSpaces;
            Assert.Empty(served.Value);
            Assert.True(served.Hlc > before.Hlc, $"the row at {site} is written above what the restore replayed");
        }
    }

    /// <summary>
    /// I-10 (decision 98): a restore whose loaded rows hold no row of its peer opens only after one exchange more once that row has arrived. The backups of F94 are
    /// taken before A has pulled from B, so the restore pulls again and completes.
    /// </summary>
    private static async Task OpenAfterOneExchangeMore(SpecWorld w, SiteRef restored)
    {
        (await w.Pull(restored, w.B)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Act(new CompleteRestore(restored))).Step == RestoreStep.Open, "the restore to open after one exchange more");
    }

    // ---- 95: T-4, D-10 -----------------------------------------------------------------------------

    // The fuzzer's seed 133: A, three days ahead after a suspend, creates a project and expunges it; B is restored from a
    // backup taken before, a day ahead, keeping the old instance. The alert of changes deferred for skew names the two that
    // are deferred, the purge and the audit event; the stub of the creation is never deferred and joins the alert only once
    // the bound of D-10 has passed.
    [RuleFact("T-4", "D-10")]
    public async Task F95_the_skew_deferred_alert_names_the_changes_that_are_deferred_and_a_stub_only_after_the_bound()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Clock(w.A, new ClockStep.Suspend(TimeSpan.FromSeconds(259200)));
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "dev", "dev"))).Value;
        var backup = await w.TakeBackup(w.B);
        var expunge = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(project), "reason 37"));

        var restored = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = false, WallClockOffset = TimeSpan.FromSeconds(86400) })).Instance;

        var alert = Assert.Single((await w.Report(restored)).AssertAlertActive(AlertKind.ClockSkewDeferred));
        Assert.Equal(expunge.Changes.Select(c => c.Id).OrderBy(i => i), alert.Changes.Select(c => c.Id).OrderBy(i => i));
    }

    // ---- 98: T-4, T-6, D-7 -------------------------------------------------------------------------

    // The fuzzer's seed 72: A, an hour ahead after a suspend, creates a page and expunges its revision; B defers what
    // it received, then the sites converge and B accepts the skew. B judges the deferred changes in stream order: the
    // revision's creation is applied, and the purge then stubs it; it is no no-op.
    [RuleFact("T-4", "T-6", "D-7")]
    public async Task F98_the_override_judges_the_deferred_changes_of_a_stream_in_order_so_a_revision_is_applied_before_its_purge_stubs_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        await w.Settle();
        await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g4", "text 4"));
        await w.ActAssertCommitted(new Restore(w.B, w.Admin, project));
        await w.ActAssertCommitted(new Restore(w.A, w.Admin, project));
        await w.Clock(w.A, new ClockStep.Suspend(TimeSpan.FromSeconds(3600)));
        var page = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g19", "purged 19"));
        await w.Settle();
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page.Value.Revision), "reason 24"));

        await Converge(w);

        var creation = page.Changes[1];
        var stored = await w.StoredChange(w.B, creation);
        Assert.Equal(StoredForm.Stub, stored!.Form);
        (await w.Disposition(w.B, creation)).AssertDisposition(ChangeDisposition.Applied, "the revision's creation, deferred before its own purge");
    }

    // The other path (T-4: "no later change of a stream passes the skew check while an earlier one is held"): the same history,
    // but the deferred changes are released by time, when B's clock catches up, and not by the override. They are judged one at a
    // time in stream order too: the revision is applied, and the purge then stubs it.
    [RuleFact("T-4", "D-7")]
    public async Task F98_deferred_changes_released_by_time_are_judged_in_stream_order_so_a_revision_is_applied_before_its_purge_stubs_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        await w.Settle();
        await w.Clock(w.A, new ClockStep.Suspend(TimeSpan.FromSeconds(3600)));
        var page = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g19", "purged 19"));
        await w.Settle();
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page.Value.Revision), "reason 24"));
        await w.Settle();
        var creation = page.Changes[1];
        AssertSetup(await w.Disposition(w.B, creation) is null, "B to hold the creation deferred for skew");

        await w.Elapse(w.B, TimeSpan.FromSeconds(3700));
        await w.Settle();

        Assert.Equal(StoredForm.Stub, (await w.StoredChange(w.B, creation))!.Form);
        (await w.Disposition(w.B, creation)).AssertDisposition(ChangeDisposition.Applied, "the revision's creation, deferred before its own purge and released by time");
    }

    // ---- 94, the content test -----------------------------------------------------------------------

    // A site that opens with its row already right writes nothing: a restore of a backup that holds all the site served, with
    // nothing since, has the adoption's two changes (the row and its audit event) and no third at the open.
    [RuleFact("R-7", "I-9")]
    public async Task F94_a_restored_site_whose_row_already_says_what_it_is_writes_nothing_when_it_opens()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteA = (await w.Replication(w.A)).Site;
        await ServeSpace(w);
        var backup = await w.TakeBackup(w.A);
        var restored = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = true, OpenDegradedIfUnreachable = true })).Instance;
        var incarnation = (await w.CurrentStream(restored)).Incarnation;

        var reports = await w.Settle();

        var own = reports.SelectMany(r => r.Delivered).Where(d => d.Change.Coordinates.Origin == siteA && d.Change.Coordinates.Incarnation == incarnation).ToList();
        Assert.Equal(2, own.Count);
        Assert.Single((await w.Registers(restored)).SiteRows[siteA].ServedEmbeddingSpaces.Value);
    }

    // ---- 92: X-6, X-5, K-3 -------------------------------------------------------------------------

    // The fuzzer's seed 128, reduced to what the removal needs: B expunges a page's first revision, which every site holds as
    // a stub row from then on; A deletes the page and, after the retention period, purges it. The purge of the page
    // removes the stub row with the rest, and the removal is recorded under the page.
    [RuleFact("X-6", "X-5", "K-3")]
    public async Task F92_the_purge_of_a_page_records_the_removal_of_each_stub_row_it_removes()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        await w.Settle();
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g24", "purged 24"))).Value;
        await w.ActAssertCommitted(new AddAttachment(w.B, w.Admin, page.Page, "t25.bin", "file"));
        await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page.Page, page.Revision, "second"));
        await w.Settle();
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page.Revision), "reason 29"));
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page.Page));
        await w.Elapse(TimeSpan.FromSeconds(7862400));
        await w.Settle();
        Assert.Contains(page.Page, (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);

        var removals = await w.Removals(w.A);

        Assert.Contains(removals, r => r.Cause == RemovalKind.Purge && r.Row == page.Revision && r.PurgedEntity == page.Page);
    }

    // ---- helpers ---------------------------------------------------------------------------------

    /// <summary>A serves a space from a model profile: the site's own row then says so (G-6).</summary>
    private static async Task ServeSpace(SpecWorld w)
    {
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "Embedding");
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        await w.Settle();
    }

    /// <summary>
    /// The fuzzer's converge step as far as these histories need it: the wall clocks set to the earliest, the sites
    /// settled, the skew deferred anywhere accepted, and settled again, until nothing changes, at most three rounds.
    /// </summary>
    private static async Task Converge(SpecWorld w)
    {
        var a = (await w.Replication(w.A)).Clocks.WallClock;
        var b = (await w.Replication(w.B)).Clocks.WallClock;
        var earliest = a < b ? a : b;
        foreach (var (site, wall) in new[] { (w.A, a), (w.B, b) })
        {
            if (wall != earliest)
            {
                await w.Clock(site, new ClockStep.SetWallClock(earliest));
            }
        }

        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        for (var round = 0; round < 3; round++)
        {
            var acted = false;
            foreach (var site in new[] { w.A, w.B })
            {
                var alerts = (await w.Report(site)).Alerts.Where(x => x.IsActive && x.Kind == AlertKind.ClockSkewDeferred && x.Origin is not null);
                foreach (var origin in alerts.Select(x => x.Origin!.Value).Distinct().ToList())
                {
                    await w.Act(new AcceptSkew(site, w.Admin, origin == siteA ? w.A : w.B));
                    acted = true;
                }
            }

            await w.Settle();
            if (!acted)
            {
                break;
            }
        }
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}; the world did not reach the state the test arranged.");
}
