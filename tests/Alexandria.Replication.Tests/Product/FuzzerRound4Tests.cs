using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// The product's side of the fuzzer's fourth round of P0-17, by the numbers of its report and the
// lead's rulings (decision 50).
public sealed class FuzzerRound4Tests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // 74 (T-3; decision 50): a change moves the receiver's clock once, when it is admitted. A writes
    // r21, then r23 on it, and expunges r21; B takes r21's creation as a stub, so r23 waits for r21
    // until the purge arrives in the same pull. It moved B's clock when admitted, and its release
    // reports no move.
    [Fact]
    public async Task Finding_74_a_change_released_from_the_buffer_reports_no_second_move_of_the_clock()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var created = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "r21"))).Value;
        var r23 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, created.Page, created.Revision, "second"))).Last();
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(created.Revision), "removed"));

        var pulled = await w.Pull(w.B, w.A);

        var admitted = Assert.Single(pulled.Delivered, d => d.Change.Id == r23.Id);
        AssertSetup(admitted.Buffered == BufferReason.MissingDependencies && admitted.MovedClock, "r23 to wait at B for r21, having moved its clock");
        var released = Assert.Single(pulled.FromBuffer, d => d.Change.Id == r23.Id);
        Assert.Equal(ChangeDisposition.Applied, released.Disposition);
        Assert.False(released.MovedClock, "T-3: r23 moved B's clock when it was admitted, and moves it no more.");
    }

    // 74's other side (T-3, T-4): a change deferred for skew did not move the clock when it arrived,
    // and moves it when it passes the check and leaves the buffer.
    [Fact]
    public async Task Finding_74_a_change_deferred_for_skew_moves_the_clock_when_it_leaves_the_buffer()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.Skew(w.B, TimeSpan.FromMinutes(2));
        var ahead = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ahead", "Ahead"))).Last();
        var deferred = (await w.Pull(w.A, w.B)).Got(ahead)!;
        AssertSetup(deferred.Buffered == BufferReason.ClockSkew && !deferred.MovedClock, "B's change to be deferred at A, not moving its clock");
        await w.Elapse(w.A, TimeSpan.FromMinutes(2));

        var released = Assert.Single((await w.Pull(w.A, w.B)).FromBuffer, d => d.Change.Id == ahead.Id);

        Assert.Equal(ChangeDisposition.Applied, released.Disposition);
        Assert.True(released.MovedClock);
    }

    // 80 (T-5; decision 50): a reboot whose time the operating system reports as synchronised
    // corroborates the clock at an instance that is restoring as at any other. A#2, stopped before
    // its replay, reboots an hour on with the flag set: its last corroboration is the time it came
    // back with. It then replays and opens as before.
    [Fact]
    public async Task Finding_80_a_synchronised_reboot_corroborates_an_instance_stopped_before_its_replay()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var a2 = await RestoreAssertStoppedBeforeReplay(w, backup);
        var before = (await w.Replication(a2)).Clocks.LastCorroboratedWallClock;

        await w.Clock(a2, new ClockStep.Reboot(TimeSpan.FromHours(1), OperatingSystemSynchronised: true));

        var clocks = (await w.Replication(a2)).Clocks;
        AssertSetup(before != clocks.WallClock, "the reboot to bring a later wall clock");
        Assert.Equal(clocks.WallClock, clocks.LastCorroboratedWallClock);
        Assert.Equal(SiteMode.Maintenance, (await w.Replication(a2)).Mode);
        await w.CompleteAssertOpen(a2, w.B);
    }

    // 75 (X-4; decision 50): an expunge of a project purges the pages it holds, then the documents,
    // each kind in ascending order of identifier, then the project; at both sites the purges carry
    // that order in their HLCs. Pages and documents come from both sites, a day apart.
    [Fact]
    public async Task Finding_75_an_expunge_of_a_project_purges_its_pages_then_its_documents_each_by_identifier_then_the_project()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        var pages = new List<EntityRef>();
        var documents = new List<EntityRef>();
        foreach (var site in new[] { w.B, w.A })
        {
            pages.Add((await w.ActAssertCommitted(new CreatePage(site, w.Admin, project, $"Page at {site}", "Text"))).Value.Page);
            documents.Add((await w.ActAssertCommitted(new CreateDocument(site, w.Admin, project, $"Doc at {site}", "f.txt", "bytes"))).Value.Document);
            await w.Elapse(TimeSpan.FromHours(25));
        }

        await w.Settle();

        var purged = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(project), "removed"))).Value.Purged;

        var expected = pages.OrderBy(p => p.Id).Concat(documents.OrderBy(d => d.Id)).Append(project).ToList();
        Assert.Equal(expected, purged.ToList());
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            var set = (await w.Registers(site)).PurgeSet;
            Assert.Equal(expected, expected.OrderBy(e => set[e.Id].PurgedHlc).ToList());
        }
    }

    // 72 (K-2; decision 50): the running-time counter is persisted, and a restored site starts from
    // the counter its backup holds; no reading the backup holds exceeds it. B reboots and runs
    // twenty-five hours; a write then committed stores the counter at its reading, and B#2,
    // restored from the backup taken next, starts from it. Without a committed write the backup holds
    // the counter as it was last stored, and B#2 starts from that; either way nothing B#2 holds was
    // stored at a reading beyond its counter, so every age and bound it measures is never early.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Finding_72_a_restored_instance_starts_from_the_running_time_its_backup_holds(bool written)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Clock(w.B, new ClockStep.Reboot(TimeSpan.Zero, OperatingSystemSynchronised: false) { WallClockError = written ? TimeSpan.Zero : TimeSpan.FromHours(1) });
        await w.Elapse(TimeSpan.FromHours(25));
        var audit = await w.Act(new WriteAuditEvent(w.B, w.Admin, AuditClass.Activity, "Viewed"));
        AssertSetup(audit.IsCommitted == written, $"the audit event to be {(written ? "committed" : "refused, B's time awaiting corroboration")}");
        var backup = await w.TakeBackup(w.B);

        var restored = await w.Restore(new RestoreBackup(backup) { ReplaceInstance = false, StopBeforeReplay = true });

        var running = (await w.Replication(restored.Instance)).Clocks.RunningTime.Elapsed;
        if (written)
        {
            Assert.Equal(TimeSpan.FromHours(25), running);
        }

        Assert.All((await w.Log(restored.Instance)).Changes, c => Assert.True(c.StoredRunTime.Elapsed <= running, $"K-2: {c.Ref} was stored at {c.StoredRunTime.Elapsed}, beyond the counter {running}."));
    }

    // 64 (G-3; decision 50): the alert that two publications of one generation differ stands while
    // that generation is the lexically active one of its source; a newer generation, the remedy of
    // G-8, ends it.
    [Fact]
    public async Task Finding_64_the_generation_output_alert_ends_once_a_newer_generation_is_lexically_active()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        await w.Cut(w.A, w.B);
        await PublishAssertCommitted(w, w.B, d.Revision, d.Page, d.Configuration, Chunks("Y"));
        await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X"));
        await w.Heal(w.A, w.B);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            AssertSetup((await w.Report(site)).AssertAlertActive(AlertKind.GenerationOutputDiffers).Any(a => a.Subjects.Contains(d.Revision)), $"the alert at {site}");
        }

        var newer = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("X2"), extractor: 2)).Value;
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            AssertSetup((await w.Projections(site)).Sources[d.Revision.Id].LexicallyActiveGeneration == newer.Generation, $"the newer generation to be lexically active at {site}");
            (await w.Report(site)).AssertNoActiveAlert(AlertKind.GenerationOutputDiffers);
        }
    }

    // 65 (I-6, I-7; decision 50): an isolated restore that can reach its peer merges the peer's
    // incarnations and HLCs first. B#2, a rejoining restore beside B#1, has adopted; B#1 wrote on
    // after the backup. B#3, an isolated restore of the same backup, adopts above B#2, knows B#2's
    // incarnation retired, and takes its old stream's fence from what the peer knows, above what the
    // backup holds. It captures no mark and opens isolated.
    [Fact]
    public async Task Finding_65_an_isolated_restore_that_reaches_its_peer_merges_its_incarnations_and_hlcs_first()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var original = await w.CurrentStream(w.B);
        var backup = await w.TakeBackup(w.B);
        var held = (await w.Replication(w.B)).Incarnations.Single(i => i.Site == siteB && i.Incarnation == original.Incarnation);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "after", "After the backup"));
        var rejoined = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(rejoined.Step == RestoreStep.Open, $"B#2 to open ({rejoined.Step})");
        await w.Settle();
        var atA = (await w.Replication(w.A)).Incarnations;
        var b2 = atA.Single(i => i.Site == siteB && i.IsCurrent);
        var fence = atA.Single(i => i.Site == siteB && i.Incarnation == original.Incarnation).Fence;

        var isolated = await w.Restore(new RestoreBackup(backup));

        Assert.Equal(RestoreStep.OpenIsolated, isolated.Step);
        var r = await w.Replication(isolated.Instance);
        var own = r.Incarnations.Single(i => i.Site == siteB && i.IsCurrent);
        Assert.True(own.AdoptionHlc > b2.AdoptionHlc, "I-6: B#3 adopts above B#2, whose adoption HLC the peer reported.");
        Assert.Contains(r.Incarnations, i => i.Site == siteB && i.Incarnation == b2.Incarnation && !i.IsCurrent);
        var oldFence = r.Incarnations.Single(i => i.Site == siteB && i.Incarnation == original.Incarnation).Fence;
        Assert.Equal(fence, oldFence);
        Assert.True(oldFence > held.Fence.GetValueOrDefault(), "I-7: the fence is the highest sequence known, the peer's included.");
        Assert.Empty(r.HighWaterMark);
    }

    // 66 (I-6; decision 50, the contract): while a restore's mark is pending because its peer was
    // out of reach, the high-water mark shows nothing; it shows the mark once captured.
    [Fact]
    public async Task Finding_66_a_pending_mark_shows_nothing_until_it_is_captured()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.Cut(w.A, w.B);
        var backup = await w.TakeBackup(w.A);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        var a2 = restored.Instance;

        Assert.Empty((await w.Replication(a2)).HighWaterMark);

        await w.Heal(a2, w.B);
        await w.Act(new CompleteRestore(a2));
        Assert.NotEmpty((await w.Replication(a2)).HighWaterMark);
    }

    // 67 (T-7, K-1, decisions 45, 47 and 48): at a site restored after its peer pruned, the lag of
    // its own retired stream is zero, its applied watermark at the head the peer last reported; and
    // the peer holds back the restored site's oldest row, ninety-one days old, since a restored site
    // counts no acknowledgement its loaded rows record, so every row it holds but the peer's own
    // current stream is unacknowledged.
    [Fact]
    public async Task Finding_67_a_site_restored_after_its_peer_pruned_shows_no_lag_for_its_own_retired_stream_and_its_oldest_row_held_back()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var original = await w.CurrentStream(w.A);
        await w.ActAssertCommitted(new CreatePrincipal(w.B, w.Admin, new PrincipalSpec.LocalUser("U")));
        var backup = await w.TakeBackup(w.A);
        await w.Elapse(PastTheAge);
        await w.Settle();
        await w.RunJob(w.B, SiteJob.ChangeLogPruning);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });

        var report = await w.Report(restored.Instance);
        Assert.Equal(TimeSpan.Zero, report.Lag[original]);
        Assert.True(report.OldestHeldBackByPeer.TryGetValue(siteB, out var age) && age >= PastTheAge, $"K-1: B holds back A#2's oldest row ({age}).");
    }

    // 68 (G-6; decision 50, the contract): PublishEmbeddings is what the site's embedding job would
    // do, and the job embeds only in a space the site serves; into any other it is refused as invalid.
    // A serves the space and B does not, until it is told to.
    [Fact]
    public async Task Finding_68_embeddings_published_into_a_space_the_site_does_not_serve_are_refused()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var g = (await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("text"))).Value;
        await w.Settle();

        (await w.Act(new PublishEmbeddings(w.B, w.Jobs, d.Revision, d.Page, g.Generation, d.Space))).AssertRefused(RefusalKind.Invalid);

        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, d.Space, d.Profile, EmbeddingSpaceRole.Warming));
        await EmbedAssertCommitted(w, w.B, d.Revision, d.Page, g.Generation, d.Space);
    }

    // 69 (dispute 3's ruling; decision 50): a refused replication enable changes nothing. Refused for
    // pruned history, the instance stays opened isolated, its restore step too, and writes; the alert
    // says why.
    [Fact]
    public async Task Finding_69_a_refused_replication_enable_leaves_the_instance_opened_isolated()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "after the backup" });
        await w.Settle();
        await w.SeedFrom(w.A, w.B);
        var isolated = (await w.Restore(new RestoreBackup(backup))).Instance;

        var enabled = await w.Act(new EnableReplication(isolated));

        AssertSetup(enabled.Step == RestoreStep.PrunedHistory, $"the enable to be refused for pruned history ({enabled.Step})");
        var r = await w.Replication(isolated);
        Assert.Equal((SiteMode.OpenIsolated, RestoreStep.OpenIsolated), (r.Mode, r.RestoreStep));
        (await w.Report(isolated)).AssertAlertActive(AlertKind.PrunedHistory);
        await w.ActAssertCommitted(new CreateProject(isolated, w.Admin, "isolated", "Still isolated"));
    }

    // 71 (K-4; decision 50): a deregistered site is not a peer for ProjectionsMayDiffer either. A
    // runs rule version 2, B 1; once A deregisters B, nothing says projections may differ.
    [Fact]
    public async Task Finding_71_projections_may_differ_ignores_a_deregistered_peer()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.SetBuild(w.A, Builds.Rules(2, 2));
        AssertSetup((await w.Report(w.A)).ProjectionsMayDiffer, "projections to be said to differ while B is a peer");

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));

        Assert.False((await w.Report(w.A)).ProjectionsMayDiffer);
    }

    // 71, the lag (T-7, K-4; decision 50): no lag is reported for a stream of a deregistered site,
    // and its last report is not read. A learns B's head without taking B's last change, and an hour
    // on B's stream lags at A; once A deregisters B the stream has no lag entry. Registered again and
    // pulled from, its lag is reported again.
    [Fact]
    public async Task Finding_71_no_lag_is_reported_for_a_stream_of_a_deregistered_site()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var streamB = await w.CurrentStream(w.B);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "behind", "Not yet at A"));
        await w.Handshake(w.A, w.B);
        await w.Elapse(TimeSpan.FromHours(1));
        AssertSetup((await w.Report(w.A)).Lag.TryGetValue(streamB, out var behind) && behind > TimeSpan.Zero, "B's stream to lag at A");

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));

        Assert.False((await w.Report(w.A)).Lag.ContainsKey(streamB), "T-7, K-4: no lag for a stream of a deregistered site.");
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(TimeSpan.Zero, (await w.Report(w.A)).Lag[streamB]);
    }

    // 70 (T-3, N-2, N-3, R-1; decision 50): identifiers are ordered as RFC 9562 byte strings, which
    // breaks the tie between two HLCs equal in time and counter. In this world B's identifier is the
    // lower, so A's creation of a project's policy row is the higher write of the two: at B it is
    // applied and the register takes its HLC; at A, B's creation is applied for its coordinates, the
    // lowest site's (N-3), and the register keeps A's HLC. Both sites end with A's.
    [Fact]
    public async Task Finding_70_two_creations_equal_in_time_and_counter_are_ordered_by_the_sites_identifiers()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteA = (await w.Replication(w.A)).Site;
        var siteB = (await w.Replication(w.B)).Site;
        AssertSetup(siteB < siteA, "B's identifier to be the lower");
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        await w.Settle();
        var atA = await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = false }));
        var atB = await w.ActAssertCommitted(new SetPolicy(w.B, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = false }));
        var hlcA = atA.Hlc!.Value;
        var hlcB = atB.Hlc!.Value;
        AssertSetup(hlcA.PhysicalMilliseconds == hlcB.PhysicalMilliseconds && hlcA.Logical == hlcB.Logical, "the two creations to be equal in time and counter");

        Assert.Equal(ChangeDisposition.Applied, (await w.Pull(w.A, w.B)).Got(atB.Changes[0])!.Disposition);
        Assert.Equal(ChangeDisposition.Applied, (await w.Pull(w.B, w.A)).Got(atA.Changes[0])!.Disposition);

        Assert.True(hlcA > hlcB);
        foreach (var site in new[] { w.A, w.B })
        {
            var policy = (await w.Registers(site)).ProjectModelPolicies[project.Id];
            Assert.Equal(new Register<bool>(false, hlcA), policy.IsRestricted);
        }
    }

    // 73 (I-6; decision 50): a rejoining restore whose peer cannot be reached does not open without
    // the operator's acknowledgement given when it started, and opens degraded with it. B's own
    // restore was stopped by the pruned-history check, so B#2 has adopted nothing and takes part in
    // no exchange: A#2, restored to rejoin, cannot reach it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Finding_73_a_rejoining_restore_whose_peer_cannot_be_reached_opens_only_on_the_acknowledgement(bool acknowledged)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backupB = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "later", "After B's backup"));
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        var b2 = await w.Restore(new RestoreBackup(backupB) { Rejoin = true });
        AssertSetup(b2.Step == RestoreStep.PrunedHistory, $"B's restore to stop for pruned history ({b2.Step})");
        var backupA = await w.TakeBackup(w.A);

        var restored = await w.Restore(new RestoreBackup(backupA) { Rejoin = true, StopBeforeReplay = true, OpenDegradedIfUnreachable = acknowledged });
        var completed = await w.Act(new CompleteRestore(restored.Instance));

        Assert.Equal(acknowledged ? RestoreStep.OpenDegraded : RestoreStep.Replaying, completed.Step);
        Assert.Equal(acknowledged ? SiteMode.OpenDegraded : SiteMode.Maintenance, (await w.Replication(restored.Instance)).Mode);
    }

    // 76 (K-1; decision 50): a row is pruned only when every peer has acknowledged it. A forged copy
    // of A's creation, stored at A at coordinates beyond anything B holds of A's stream, is never
    // acknowledged: once A is restored and ninety-one days pass, A#2 prunes the genuine rows of its
    // old stream and keeps the forged one.
    [Fact]
    public async Task Finding_76_a_forged_row_beyond_what_the_peer_holds_is_not_pruned()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var created = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Last();
        await w.Settle();
        var forged = Assert.Single((await w.DeliverForged(w.A, created, new Forgery.OtherCoordinates())).Delivered);
        var backup = await w.TakeBackup(w.A);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, $"A#2 to open ({restored.Step})");
        var a2 = restored.Instance;
        AssertSetup(await w.StoredChange(a2, forged.Change) is not null, "A#2 to hold the forged row");
        await w.Elapse(PastTheAge);
        await w.Settle();

        var pruned = (await w.RunJob(a2, SiteJob.ChangeLogPruning)).ChangesPruned;

        AssertSetup(pruned.Any(c => c.Id == created.Id), "the genuine creation, which B acknowledged, to be pruned");
        Assert.DoesNotContain(pruned, c => c.Id == forged.Change.Id);
        Assert.NotNull(await w.StoredChange(a2, forged.Change));
    }

    // 77 (decision 50): a rejoining restore made from the backup of an instance that was opened
    // isolated replays and opens; it is not opened isolated because its backup was.
    [Fact]
    public async Task Finding_77_a_rejoining_restore_from_an_isolated_instances_backup_replays_and_opens()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var isolated = await w.Restore(new RestoreBackup(await w.TakeBackup(w.B)));
        AssertSetup(isolated.Step == RestoreStep.OpenIsolated, $"B#2 to open isolated ({isolated.Step})");
        var backup = await w.TakeBackup(isolated.Instance);

        var rejoining = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, StopBeforeReplay = true });

        AssertSetup(rejoining.Step == RestoreStep.Adopted, $"B#3 to stop before its replay ({rejoining.Step})");
        await w.CompleteAssertOpen(rejoining.Instance, w.A);
        Assert.Equal(SiteMode.Open, (await w.Replication(rejoining.Instance)).Mode);
    }

    // 78 (decision 50): an instance restored for a site runs the build last set for that site; and a
    // site learns another site's incarnations only once it holds that site's row, at the merge of an
    // adoption too (I-9). A's backup is taken before A holds B's row; A then runs a build with a
    // removal version; A#2 runs that build, and its incarnation call teaches it nothing of B.
    [Fact]
    public async Task Finding_78_a_restored_instance_runs_its_sites_build_and_learns_nothing_of_a_site_whose_row_it_lacks()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteB = (await w.Replication(w.B)).Site;
        AssertSetup(!(await w.Registers(w.A)).SiteRows.ContainsKey(siteB), "A not to hold B's row yet");
        var backup = await w.TakeBackup(w.A);
        var build = Builds.Removal(EntityKind.Page, 2);
        await w.SetBuild(w.A, build);

        var a2 = await RestoreAssertStoppedBeforeReplay(w, backup);

        var r = await w.Replication(a2);
        Assert.Equal(build, r.Build);
        Assert.DoesNotContain(r.Incarnations, i => i.Site == siteB);
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
