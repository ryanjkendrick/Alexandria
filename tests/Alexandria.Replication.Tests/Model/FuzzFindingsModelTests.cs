using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the fuzzer of P0-17 showed wrong, silent or to be ruled, one test for
// each finding the contract can observe, through the contract only. The number of a finding is the
// one of the table "Disagreements found" of docs/implementation/fuzzer.md. Rule tests: none is
// attached to a case.
public sealed class FuzzFindingsModelTests
{
    // ---- 1: T-5, R-1 -----------------------------------------------------------------------------

    // The world builds B from a seed of A within one millisecond. B's adoption is stamped above every
    // HLC its seed holds, so that no local follow-up write of B is dropped as superseded.
    [RuleFact("T-5", "R-1")]
    public async Task F01_a_seeded_sites_adoption_is_stamped_above_every_hlc_its_seed_holds()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteA = (await w.Replication(w.A)).Site;
        var atB = await w.Replication(w.B);
        var current = atB.Incarnations.Single(i => i.Site == atB.Site && i.IsCurrent);
        var fromA = (await w.Registers(w.B)).AuditEvents.Values.Where(e => e.Origin.Origin == siteA).Select(e => e.Hlc).DefaultIfEmpty().Max();

        Assert.True(current.AdoptionHlc > fromA, "T-5, R-1: the adoption is stamped above the HLCs the seed holds.");
    }

    // ---- 2, 30: SiteInitialised ------------------------------------------------------------------

    [RuleFact("I-1")]
    public async Task F02_initialising_the_first_site_writes_the_site_initialised_event_with_its_change()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteA = (await w.Replication(w.A)).Site;

        var initialised = Assert.Single((await w.Registers(w.A)).AuditEvents.Values, e => e.Action == AuditActions.SiteInitialised);

        Assert.Equal(AuditClass.Administrative, initialised.Class);
        Assert.Equal(siteA, initialised.Origin.Origin);
        Assert.Contains((await w.Log(w.A)).Changes, c => c.Ref.Coordinates == initialised.Origin);
    }

    [RuleFact("I-1", "K-1")]
    public async Task F30_the_site_initialised_row_is_pruned_like_any_other_row_once_acknowledged_and_aged()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var initialised = Assert.Single((await w.Registers(w.A)).AuditEvents.Values, e => e.Action == AuditActions.SiteInitialised);
        await w.Elapse(TimeSpan.FromDays(91));
        await w.Settle();

        var pruned = (await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned;

        Assert.Contains(pruned, c => c.Coordinates == initialised.Origin);
    }

    // ---- 3, 4: T-7 -------------------------------------------------------------------------------

    // B was seeded from A and has never pulled: no head has been reported, and something of A's
    // stream is applied, so the lag is measured from the creation time at the watermark.
    [RuleFact("T-7")]
    public async Task F03_where_no_head_has_been_reported_the_lag_is_measured_from_the_creation_time_at_the_watermark()
    {
        await using var w = await SpecWorld.TwoSites();
        var streamA = await w.CurrentStream(w.A);
        await w.Elapse(TimeSpan.FromSeconds(1));

        var lag = (await w.Report(w.B)).Lag;

        Assert.True(lag.TryGetValue(streamA, out var value) && value == TimeSpan.FromSeconds(1), "T-7: one second since the creation time the cursor keeps.");
    }

    // A site is seeded, and A writes y. The seeded site has no log row at its watermark and the seed
    // carried no creation time: the lag is measured from the creation time its cursor keeps.
    [RuleFact("T-7")]
    public async Task F04_the_cursor_keeps_the_creation_time_at_the_watermark_and_the_lag_is_measured_from_it_where_the_log_row_is_gone()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var streamA = await w.CurrentStream(w.A);
        var seeded = await w.SeedFrom(w.A, w.B);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "y", "Y"));
        await w.Handshake(seeded.Instance, w.A);
        await w.Elapse(TimeSpan.FromSeconds(10));

        var lag = (await w.Report(seeded.Instance)).Lag;

        Assert.True(lag.TryGetValue(streamA, out var value) && value >= TimeSpan.FromSeconds(10), "T-7: the lag is measured from the kept creation time.");
    }

    // ---- 5: a document version carries no content in phase 0 -----------------------------------------

    [RuleFact("N-5")]
    public async Task F05_a_document_versions_view_carries_no_content_in_phase_0()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "docs", "Docs"))).Value;
        var created = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Doc", "doc.txt", "bytes of the document"))).Value;

        var version = Assert.Single((await w.Registers(w.A)).Revisions.Values, r => r.Owner == created.Document);

        Assert.Null(version.Content);
    }

    // ---- 6, 31: D-1 ------------------------------------------------------------------------------

    // The change an update writes lists no dependency for its own row, and an update that arrives
    // before its row's creation is buffered with the row named as missing.
    [RuleFact("D-1")]
    public async Task F06_an_update_lists_no_dependency_for_its_own_row_and_is_buffered_with_the_row_named_when_it_arrives_first()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p", "P"));
        var update = (await w.ActAssertCommitted(new UpdateProject(w.A, w.Admin, project.Value) { Name = "Renamed" })).Last();

        Assert.Empty((await w.StoredChange(w.A, update))!.Envelope.Dependencies);

        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Project, OperationKind.Create));
        var report = await w.Pull(w.B, w.A);
        report.Got(project.Last()).AssertBuffered(BufferReason.UnknownOperation, "the creation, which B's build cannot read");
        report.Got(update).AssertBuffered(BufferReason.MissingDependencies, "an update before its row exists");
        Assert.Contains(project.Value, (await w.Replication(w.B)).BufferEntryOf(update)!.MissingDependencies);
    }

    [RuleFact("D-1")]
    public async Task F31_a_model_profiles_creation_lists_no_embedding_space()
    {
        await using var w = await SpecWorld.TwoSites();
        var space = (await w.ActAssertCommitted(new CreateEmbeddingSpace(w.A, w.Admin, new EmbeddingSpaceSpec(ModelBackend.Builtin, "model-file-hash", "mean-pooling", 4)))).Value;
        var profile = await w.ActAssertCommitted(new CreateModelProfile(
            w.A, w.Admin, new ModelProfileSpec("Embedding", ModelRole.Embedding, ModelBackend.Builtin, "model-file-hash") { EmbeddingSpace = space }));

        var stored = (await w.StoredChange(w.A, profile.Last()))!.Envelope;

        Assert.DoesNotContain(space, stored.Dependencies);
    }

    // ---- 7: D-7 ----------------------------------------------------------------------------------

    [RuleFact("D-7", "R-1")]
    public async Task F07_an_update_that_alters_a_register_at_the_receiver_is_applied()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p", "P"))).Value;
        await w.Settle();
        var archive = (await w.ActAssertCommitted(new UpdateProject(w.B, w.Admin, project) { IsArchived = true })).Last();

        var pulled = await w.Pull(w.A, w.B);

        pulled.Got(archive).AssertDisposition(ChangeDisposition.Applied, "B's archive flag at A");
    }

    // ---- 8: refusals -----------------------------------------------------------------------------

    [RuleFact("N-2")]
    public async Task F08_a_local_group_membership_whose_group_is_a_directory_group_is_refused_as_invalid()
    {
        await using var w = await SpecWorld.TwoSites();
        var group = (await w.ActAssertCommitted(new CreatePrincipal(w.B, w.Admin, new PrincipalSpec.DirectoryGroup("idp", "realm", "g-1", "Directory group")))).Value;
        var user = (await w.ActAssertCommitted(new CreatePrincipal(w.B, w.Admin, new PrincipalSpec.LocalUser("User")))).Value;

        (await w.Act(new SetMember(w.B, w.Admin, new Relation.LocalGroupMembership(group, user, true)))).AssertRefused(RefusalKind.Invalid);
    }

    // ---- 9: a stopped instance counts no peer current ----------------------------------------------

    [RuleFact("X-3")]
    public async Task F09_a_stopped_instance_counts_no_peer_as_current()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        AssertSetup((await w.Replication(w.B)).PeerOf(siteA)!.IsCurrent, "A to be current at B");

        await w.StopInstance(w.B);

        Assert.False((await w.Replication(w.B)).PeerOf(siteA)!.IsCurrent);
    }

    // ---- 10: X-7 ---------------------------------------------------------------------------------

    [RuleFact("X-7")]
    public async Task F10_the_expunges_audit_event_targets_the_entity_the_administrator_named()
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, _, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(project), "removed"));

        var audit = Assert.Single((await w.Registers(w.A)).AuditEvents.Values, e => e.Action == AuditActions.Expunge);

        Assert.Equal(project, audit.Target);
    }

    // ---- 11, 22 (second half): X-3 ----------------------------------------------------------------

    // A pull of which B applied one change answers with a head B has not applied: B records it as the
    // last success, with the heads reported then, and A is not current.
    [RuleFact("X-3")]
    public async Task F11_the_last_success_is_the_last_exchange_the_peers_current_incarnation_answered_with_the_heads_it_reported_then()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var streamA = await w.CurrentStream(w.A);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "one", "One"));
        var last = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "two", "Two"))).Last();
        await w.Elapse(TimeSpan.FromMinutes(1));

        await w.PullBatch(w.B, w.A, streamA, 1);

        var atB = await w.Replication(w.B);
        var peer = atB.PeerOf(siteA)!;
        Assert.Equal(atB.Clocks.WallClock, peer.LastSuccessAt);
        Assert.Equal(last.Coordinates.Sequence, peer.ReportedHeads[streamA]);
        Assert.False(peer.IsCurrent, "X-3: the heads of the last answer are not applied.");
    }

    // ---- 12, 23: SkewAccepted --------------------------------------------------------------------

    [RuleFact("T-6")]
    public async Task F12_the_skew_accepted_alert_names_the_origin_whose_deferred_changes_were_accepted_and_stands_until_the_wall_clock_has_passed_its_event()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        await w.Skew(w.A, TimeSpan.FromHours(1));
        var ahead = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "ahead" })).Last();
        (await w.Pull(w.B, w.A)).Got(ahead).AssertBuffered(BufferReason.ClockSkew, "setup: A's write an hour ahead");

        await w.ActAssertCommitted(new AcceptSkew(w.B, w.Admin, w.A));

        Assert.Contains((await w.Report(w.B)).AssertAlertActive(AlertKind.SkewAccepted), a => a.Origin == siteA);

        await w.Elapse(TimeSpan.FromMinutes(30));
        Assert.Contains((await w.Report(w.B)).AssertAlertActive(AlertKind.SkewAccepted), a => a.Origin == siteA);

        await w.Elapse(TimeSpan.FromMinutes(40));
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.SkewAccepted);
    }

    // ---- 13: T-8 ---------------------------------------------------------------------------------

    [RuleFact("T-8")]
    public async Task F13_the_hlc_ahead_alert_names_the_origin_of_the_received_change_that_carried_the_clock_ahead()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        await w.Skew(w.A, TimeSpan.FromHours(2));
        var ahead = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "ahead" })).Last();
        (await w.Pull(w.B, w.A)).Got(ahead).AssertBuffered(BufferReason.ClockSkew, "setup");
        await w.ActAssertCommitted(new AcceptSkew(w.B, w.Admin, w.A));
        await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Position = "later" });

        var alerts = (await w.Report(w.B)).AssertAlertActive(AlertKind.HlcAheadOfWallClock);

        Assert.Contains(alerts, a => a.Origin == siteA);
    }

    // ---- 14: R-1, N-2 ----------------------------------------------------------------------------

    [RuleFact("R-1", "N-2")]
    public async Task F14_every_register_of_a_policy_row_is_stamped_by_the_write_that_creates_it_and_its_audit_event_targets_the_policy_row()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p", "P"))).Value;
        var write = await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = true }));

        var policy = (await w.Registers(w.A)).ProjectModelPolicies[project.Id];

        Assert.Equal(write.Hlc, policy.IsRestricted.Hlc);
        Assert.Equal(write.Hlc, policy.DefaultProfile.Hlc);
        var audit = (await w.Registers(w.A)).AuditEvents.Values.Single(e => e.Action == AuditActions.PermissionChanged && e.Hlc == write.Hlc);
        Assert.Equal(new EntityRef(EntityKind.ProjectModelPolicy, project.Id), audit.Target);
    }

    // ---- 17: ChangeRejected ----------------------------------------------------------------------

    [RuleFact("I-2", "D-7")]
    public async Task F17_the_change_rejected_alert_names_the_origin_and_the_entity_of_the_rejected_change()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Last();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, "the restore to open");
        var report = await w.DeliverForged(restored.Instance, project, new Forgery.OtherCoordinates());
        var forged = Assert.Single(report.Delivered);

        var alerts = (await w.Report(restored.Instance)).AssertAlertActive(AlertKind.ChangeRejected);

        var alert = Assert.Single(alerts, a => a.Changes.Contains(forged.Change));
        Assert.Equal(siteA, alert.Origin);
        Assert.Contains(new EntityRef(EntityKind.Project, (await w.StoredChange(w.A, project))!.Envelope.EntityId), alert.Subjects);
    }

    // ---- 19: EnableReplication -------------------------------------------------------------------

    [RuleFact("I-1")]
    public async Task F19_enabling_replication_on_a_site_that_was_not_opened_isolated_is_refused_as_invalid()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();

        var report = await w.Act(new EnableReplication(w.A) { StopBeforeReplay = true });

        Assert.Equal(RefusalKind.Invalid, report.Refusal?.Kind);
        Assert.Null((await w.Replication(w.A)).ReadOnly);
    }

    // ---- 22 (second half), 9 follow F11 -------------------------------------------------------------

    // ---- 24: X-6 ---------------------------------------------------------------------------------

    [RuleFact("X-6")]
    public async Task F24_a_purged_revision_is_a_stub_and_has_no_source_projection()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var added = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "second"))).Value;
        await w.Settle();
        AssertSetup((await w.Projections(w.A)).Sources.ContainsKey(added.Id), "the revision to be a source before the purge");

        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(added), "removed"));
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.True((await w.Registers(site)).Revisions[added.Id].IsStub);
            Assert.False((await w.Projections(site)).Sources.ContainsKey(added.Id), "X-6: a stub is transparent: it is no source.");
        }
    }

    // ---- 25: G-1 ---------------------------------------------------------------------------------

    [RuleFact("G-1")]
    public async Task F25_the_output_hash_is_over_big_endian_ordinals_and_lengths()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, revision) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 200, 400, 20)))).Value;
        var chunks = new ValueList<string>(["chunk one", "other two"]);

        var published = await w.ActAssertCommitted(new PublishGeneration(w.A, w.Jobs, revision, page, 1, 1, configuration, chunks));

        var hash = (await w.Registers(w.A)).Generations[published.Value.Generation.Id].OutputHash;
        using var stream = new MemoryStream();
        for (var i = 0; i < chunks.Count; i++)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(chunks[i]);
            var number = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(number, i);
            stream.Write(number);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(number, bytes.Length);
            stream.Write(number);
            stream.Write(bytes);
        }

        Assert.Equal(ContentHash.FromBytes(System.Security.Cryptography.SHA256.HashData(stream.ToArray())), hash);
    }

    // ---- 26: P-9 ---------------------------------------------------------------------------------

    [RuleFact("P-9")]
    public async Task F26_the_below_minimum_alert_stands_as_soon_as_the_site_is_upgraded_past_its_peers_last_report()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;

        await w.SetBuild(w.A, Builds.Rules(2, 2));

        Assert.Contains((await w.Report(w.A)).AssertAlertActive(AlertKind.PeerBelowMinimumRuleVersion), a => a.Origin == siteB);
    }

    // ---- 28: D-7 order ---------------------------------------------------------------------------

    [RuleFact("D-7", "R-5")]
    public async Task F28_a_second_write_whose_dependencies_are_absent_is_buffered_not_rejected()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var page = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "p", "P"))).Value;
        var created = await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, page, "Page", "text"));
        await w.Settle();
        var added = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, created.Value.Page, created.Value.Revision, "second"))).Last();

        var forged = Assert.Single((await w.DeliverForged(w.A, added, new Forgery.SecondWrite())).Delivered);

        forged.AssertBuffered(BufferReason.MissingDependencies, "a second write of a revision A does not hold");
    }

    // ---- 29: I-5, I-8 ----------------------------------------------------------------------------

    [RuleFact("I-5", "I-8")]
    public async Task F29_the_responder_of_a_seeds_catch_up_merges_the_incarnations_the_request_names()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var oldA = (await w.CurrentStream(w.A)).Incarnation;

        var seeded = await w.SeedFrom(w.B, w.A);
        AssertSetup(seeded.Step == RestoreStep.Open, "the seeded site to open");

        var atB = await w.Replication(w.B);
        Assert.False(atB.IncarnationOf(oldA)!.IsCurrent, "I-8: B learned that A's earlier incarnation is retired.");
    }

    // ---- 32: the figure of held-back changes ----------------------------------------------------------

    [RuleFact("K-4", "K-1")]
    public async Task F32_the_oldest_held_back_holds_the_age_of_the_oldest_row_the_peer_has_not_acknowledged_and_omits_a_peer_that_has_acknowledged_all()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "held", "Held"));
        await w.Elapse(TimeSpan.FromHours(1));

        Assert.Equal(TimeSpan.FromHours(1), (await w.Report(w.A)).OldestHeldBackByPeer[siteB]);

        await w.Heal(w.A, w.B);
        await w.Settle();

        Assert.False((await w.Report(w.A)).OldestHeldBackByPeer.ContainsKey(siteB));
    }

    // ---- 31, the actor: R-7 -----------------------------------------------------------------------

    // A site's own row is written only by that site and re-asserts the site's own facts: every change
    // to it carries no actor, whatever caused it (initialisation, an adoption, an administrator
    // setting the role of an embedding space). The administrator is in the audit event.
    [RuleFact("R-7")]
    public async Task F31_a_change_to_a_sites_own_row_carries_no_actor_whatever_caused_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var space = (await w.ActAssertCommitted(new CreateEmbeddingSpace(w.A, w.Admin, new EmbeddingSpaceSpec(ModelBackend.Builtin, "model-file-hash", "mean-pooling", 4)))).Value;
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(
            w.A, w.Admin, new ModelProfileSpec("Embedding", ModelRole.Embedding, ModelBackend.Builtin, "model-file-hash") { EmbeddingSpace = space }))).Value;
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, "the restore to open");

        var siteA = (await w.Replication(restored.Instance)).Site;
        var siteChanges = (await w.Log(restored.Instance)).Changes.Where(c => c.Envelope.EntityType == EntityKind.Site && c.Envelope.Coordinates.Origin == siteA).ToList();

        Assert.True(siteChanges.Count >= 3, "the creation, the role and the adoption of the restore");
        Assert.All(siteChanges, c => Assert.Null(c.Envelope.ActorId));
        Assert.Contains((await w.Registers(restored.Instance)).AuditEvents.Values, e => e.Action == AuditActions.EmbeddingRoleChanged);
    }

    // ---- 22, first half: I-9 ---------------------------------------------------------------------

    // At the start of a fresh world A holds no row of B's site: it arrives with B's stream. A, as the
    // responder of B's pull, merges nothing of what B's request says of B's incarnations, and learns
    // them once the row is there.
    [RuleFact("I-9", "I-5")]
    public async Task F22_a_responder_that_holds_no_row_of_the_pullers_site_merges_nothing_of_its_incarnations_until_the_row_arrives()
    {
        await using var w = await SpecWorld.TwoSites();
        var siteB = (await w.Replication(w.B)).Site;
        var incarnationB = (await w.CurrentStream(w.B)).Incarnation;
        AssertSetup(!(await w.Registers(w.A)).SiteRows.ContainsKey(siteB), "A to hold no row of B's site at the world's start");

        await w.Pull(w.B, w.A);

        Assert.Null((await w.Replication(w.A)).IncarnationOf(incarnationB));

        await w.Pull(w.A, w.B);
        await w.Pull(w.B, w.A);

        Assert.True((await w.Replication(w.A)).IncarnationOf(incarnationB)?.IsCurrent, "A holds B's row now and knows its incarnation.");
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}; the world did not reach the state the test arranged.");
}
