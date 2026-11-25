using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the third round of the fuzzer of P0-17 showed wrong or to be ruled, one test
// for each finding the contract can observe, through the contract only. Numbers are those of the
// round-three report. Rule tests: none is attached to a case.
public sealed class FuzzRoundThreeModelTests
{
    private static readonly EntityRef NeverArrives = new(EntityKind.Page, new EntityId(Guid.Parse("0190a000-0000-7000-8000-0000000017d1")));

    // ---- 49: K-4 ---------------------------------------------------------------------------------

    [RuleFact("K-4", "P-9")]
    public async Task F49_the_below_minimum_alert_is_dropped_when_the_peer_is_deregistered()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.SetBuild(w.A, Builds.Rules(2, 2));
        (await w.Report(w.A)).AssertAlertActive(AlertKind.PeerBelowMinimumRuleVersion);

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));

        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PeerBelowMinimumRuleVersion);
    }

    // ---- 51: decision 47 -------------------------------------------------------------------------

    // An update that sets no field changes nothing and writes nothing, whatever it updates.
    [RuleFact("N-2", "R-1")]
    public async Task F51_an_update_that_sets_no_field_writes_nothing_whatever_it_updates()
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Doc", "doc.txt", "text"))).Value.Document;
        var principal = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("User")))).Value;
        await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, principal) { Password = "secret" });
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(w.A, w.Admin, new ModelProfileSpec("Chat", ModelRole.Chat, ModelBackend.Builtin, "chat")))).Value;
        await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = true }));
        var before = (await w.Log(w.A)).Changes.Count;

        var outcomes = new[]
        {
            (await w.ActAssertCommitted(new UpdateProject(w.A, w.Admin, project))).Changes.Count,
            (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page))).Changes.Count,
            (await w.ActAssertCommitted(new UpdateDocument(w.A, w.Admin, document))).Changes.Count,
            (await w.ActAssertCommitted(new UpdatePrincipal(w.A, w.Admin, principal))).Changes.Count,
            (await w.ActAssertCommitted(new SetCredential(w.A, w.Admin, principal))).Changes.Count,
            (await w.ActAssertCommitted(new UpdateModelProfile(w.A, w.Admin, profile))).Changes.Count,
            (await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project)))).Changes.Count,
        };

        Assert.All(outcomes, count => Assert.Equal(0, count));
        Assert.Equal(before, (await w.Log(w.A)).Changes.Count);
    }

    // ---- 53: P-6 ---------------------------------------------------------------------------------

    [RuleFact("P-6")]
    public async Task F53_a_write_to_a_deleted_project_or_to_anything_in_it_is_refused_as_invalid_a_policy_entry_and_a_membership_among_them()
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(w.A, w.Admin, new ModelProfileSpec("Chat", ModelRole.Chat, ModelBackend.Builtin, "chat")))).Value;
        var label = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "tag"))).Value;
        var member = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Member")))).Value;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, project));

        (await w.Act(new SetMember(w.A, w.Admin, new Relation.ProjectModelPolicyEntry(project, profile, true)))).AssertRefused(RefusalKind.Invalid);
        (await w.Act(new SetMember(w.A, w.Admin, new Relation.ProjectMembership(project, member, ProjectRole.Viewer)))).AssertRefused(RefusalKind.Invalid);
        (await w.Act(new SetMember(w.A, w.Admin, new Relation.LabelAssignment(label, page, true)))).AssertRefused(RefusalKind.Invalid);
    }

    // ---- 54: X-3 ---------------------------------------------------------------------------------

    // While a site has one peer, everything in its buffer came through that peer: a forged lost-history
    // change waiting for its dependency stops the peer from being current.
    [RuleFact("X-3", "D-10")]
    public async Task F54_with_one_peer_any_buffered_change_but_a_set_waiting_under_step_9_makes_the_peer_not_current()
    {
        await using var w = await SpecWorld.TwoSites();
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 200, 400, 20)))).Last();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        AssertSetup((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent, "B to be current at A");

        var forged = Assert.Single((await w.DeliverForged(w.A, configuration, new Forgery.ExtraDependency(NeverArrives))).Delivered);
        forged.AssertBuffered(BufferReason.MissingDependencies, "the forged change");

        Assert.False((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent);
    }

    // ---- 56: forgeries have coordinates of their own ------------------------------------------------

    [RuleFact("D-7")]
    public async Task F56_two_forgeries_do_not_share_coordinates_unless_the_kind_reuses_them_on_purpose()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p", "P"))).Last();
        await w.Settle();

        var first = Assert.Single((await w.DeliverForged(w.B, project, new Forgery.OtherCoordinates())).Delivered);
        var second = Assert.Single((await w.DeliverForged(w.B, project, new Forgery.ExtraDependency(NeverArrives))).Delivered);

        Assert.NotEqual(first.Change.Coordinates, second.Change.Coordinates);
        second.AssertBuffered(BufferReason.MissingDependencies, "the second forgery, not rejected as coordinates reused");
    }

    // ---- 57: D-7 ---------------------------------------------------------------------------------

    [RuleFact("D-7", "R-1")]
    public async Task F57_a_received_creation_of_a_policy_row_that_raises_the_hlc_of_a_register_is_applied()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p", "P"))).Value;
        await w.Settle();
        await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = false }));
        var creation = (await w.ActAssertCommitted(new SetPolicy(w.B, w.Admin, new Policy.ProjectModelPolicy(project)))).Last();

        var pulled = await w.Pull(w.A, w.B);

        pulled.Got(creation).AssertDisposition(ChangeDisposition.Applied, "B's creation of the policy row at A");
    }

    // ---- 58: an exception is never an answer --------------------------------------------------------

    [RuleTheory("D-7", "X-2")]
    [InlineData("purge", "reused")]
    [InlineData("purge", "second")]
    [InlineData("purge", "dependency")]
    [InlineData("purge", "other")]
    [InlineData("stub", "reused")]
    [InlineData("stub", "second")]
    [InlineData("stub", "dependency")]
    [InlineData("stub", "other")]
    public async Task F58_a_forgery_of_any_kind_built_from_a_purge_or_a_stub_is_judged_as_any_received_change(string original, string kind)
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, _) = await w.CreateProjectWithPageAssertCommitted(w.B);
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.B, w.Admin, page, "file.txt", "bytes"))).Value;
        await w.Settle();
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(attachment), "removed"));
        await w.Settle();
        var changes = (await w.Log(w.B)).Changes;
        var source = original == "purge"
            ? changes.Last(c => c.Envelope.Operation == OperationKind.Purge).Ref
            : changes.Last(c => c.Envelope.IsStub).Ref;
        Forgery forgery = kind switch
        {
            "reused" => new Forgery.ReusedCoordinates(),
            "second" => new Forgery.SecondWrite(),
            "dependency" => new Forgery.ExtraDependency(NeverArrives),
            _ => new Forgery.OtherCoordinates(),
        };

        var report = await w.DeliverForged(w.A, source, forgery);

        Assert.Single(report.Delivered);
        if (kind == "reused")
        {
            report.Delivered[0].AssertDisposition(ChangeDisposition.Rejected(RejectionReason.CoordinatesReused), "a second use of coordinates");
        }
    }

    // ---- 60, 62: I-6, I-7 --------------------------------------------------------------------------

    [RuleFact("I-6", "I-7")]
    public async Task F60_an_isolated_restore_asks_no_peer_and_captures_no_high_water_mark()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"));
        await w.Settle();
        var backup = await w.TakeBackup(w.B);

        var restored = await w.Restore(new RestoreBackup(backup) { ReplaceInstance = false });

        Assert.Equal(RestoreStep.OpenIsolated, restored.Step);
        Assert.Empty((await w.Replication(restored.Instance)).HighWaterMark);
    }

    [RuleFact("I-6")]
    public async Task F62_completing_an_isolated_restore_leaves_it_opened_isolated()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { StopBeforeReplay = true });
        AssertSetup(restored.Step == RestoreStep.Adopted, "the isolated restore to stop before opening");

        var completed = await w.Act(new CompleteRestore(restored.Instance));

        Assert.Equal(RestoreStep.OpenIsolated, completed.Step);
        Assert.Equal(SiteMode.OpenIsolated, (await w.Replication(restored.Instance)).Mode);
    }

    // ---- 55: K-4, I-7 ----------------------------------------------------------------------------

    // A deregisters B and, 91 days later, prunes. B registered again does not catch up on what A
    // pruned: it is refused by the pruned-history check and returns only by being seeded.
    [RuleFact("K-4", "I-7")]
    public async Task F55_a_peer_deregistered_and_registered_again_after_the_site_pruned_does_not_catch_up()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        var streamA = await w.CurrentStream(w.A);
        var audit = (await w.Registers(w.A)).AuditEvents.Values.Where(e => e.Origin.Stream == streamA).OrderBy(e => e.Hlc).Last();
        await w.Elapse(TimeSpan.FromDays(91));
        var pruned = (await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned;
        AssertSetup(pruned.Any(c => c.Coordinates == audit.Origin), "A to prune the deregistration's audit event, with no peer to wait for");
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));

        await w.Pull(w.B, w.A);

        var atB = await w.Replication(w.B);
        Assert.True(atB.CursorOf(streamA)!.Received < audit.Origin.Sequence, "B did not receive the deregistration's audit event, which A pruned.");
        Assert.DoesNotContain((await w.Log(w.B)).Changes, c => c.Envelope.Coordinates == audit.Origin);
    }

    // ---- 50: the figure of held-back rows ------------------------------------------------------------

    // B is backed up, a page is written at B, and B is restored beside its old instance; A pulls from
    // the old instance. The rows A holds of B's retired stream above what the restored instance
    // reported are the unacknowledged ones, and A has just stored them: the figure is zero. The fence
    // of a retired stream keeps rows for pruning; it is not part of the acknowledgement.
    [RuleFact("K-1", "K-4")]
    public async Task F50_the_oldest_held_back_counts_the_rows_the_peer_has_not_acknowledged_and_not_the_rows_a_retired_streams_fence_keeps()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.B);
        await w.Elapse(TimeSpan.FromSeconds(1));
        await w.CreateProjectWithPageAssertCommitted(w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(restored.Step == RestoreStep.Open, "the restore to open beside the old instance");

        await w.Pull(w.A, w.B);

        Assert.Equal(TimeSpan.Zero, (await w.Report(w.A)).OldestHeldBackByPeer[siteB]);
    }

    // ---- 61: X-5, K-3 ----------------------------------------------------------------------------

    [RuleFact("X-5", "K-3")]
    public async Task F61_the_purge_of_a_page_removes_its_generations_and_their_chunks_each_removal_recorded_under_the_pages_purge()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first", "second"));

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(d.Page), "removed"));

        var removals = await w.Removals(w.A);
        Assert.Contains(removals, r => r.Table == "DerivationGeneration" && r.Cause == RemovalKind.Purge && r.PurgedEntity == d.Page);
        Assert.Equal(2, removals.Count(r => r.Table == "Chunk" && r.Cause == RemovalKind.Purge && r.PurgedEntity == d.Page));
    }

    // ---- 59 (the model's half): I-7 -------------------------------------------------------------------

    // A restore refused by the pruned-history check has adopted no incarnation and reports none.
    [RuleFact("I-7", "I-1")]
    public async Task F59_a_restore_refused_by_the_pruned_history_check_adopts_no_incarnation_and_reports_none()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var siteB = (await w.Replication(w.B)).Site;
        var before = (await w.Replication(w.B)).Incarnations.Count(i => i.Site == siteB);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "x", "X"));
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(91));
        await w.Settle();
        await w.RunJob(w.A, SiteJob.ChangeLogPruning);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });

        Assert.Equal(RestoreStep.PrunedHistory, restored.Step);
        Assert.Null(restored.Incarnation);
        Assert.Equal(before, (await w.Replication(restored.Instance)).Incarnations.Count(i => i.Site == siteB));
    }

    // ---- 47: no actor in an adoption --------------------------------------------------------------

    [RuleFact("I-9")]
    public async Task F47_the_changes_of_an_adoption_its_audit_event_included_carry_no_actor()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, "the restore to open");
        var siteA = (await w.Replication(restored.Instance)).Site;
        var incarnation = (await w.CurrentStream(restored.Instance)).Incarnation;

        var adoption = (await w.Log(restored.Instance)).Changes
            .Where(c => c.Envelope.Coordinates.Incarnation == incarnation && c.Envelope.Coordinates.Origin == siteA)
            .OrderBy(c => c.Envelope.Coordinates.Sequence).TakeWhile(c => true).ToList();
        var first = adoption[0].Envelope.Hlc;

        var transaction = adoption.Where(c => c.Envelope.Hlc == first).ToList();
        Assert.True(transaction.Count >= 2, "the adoption's site row and its audit event");
        Assert.All(transaction, c => Assert.Null(c.Envelope.ActorId));
    }

    // ---- 48: G-6 ---------------------------------------------------------------------------------

    [RuleFact("G-6", "G-7")]
    public async Task F48_a_restored_site_serves_what_its_backup_says_it_served_and_a_seeded_site_serves_no_space_until_told()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var siteA = (await w.Replication(w.A)).Site;
        var seeded = await w.SeedFrom(w.A, w.B);
        var siteB = (await w.Replication(seeded.Instance)).Site;
        Assert.Empty((await w.Registers(seeded.Instance)).SiteRows[siteB].ServedEmbeddingSpaces.Value);

        var backup = await w.TakeBackup(w.A);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Contains(d.Space, (await w.Registers(restored.Instance)).SiteRows[siteA].ServedEmbeddingSpaces.Value);
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}; the world did not reach the state the test arranged.");
}
