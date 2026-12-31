using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// The product's side of the fuzzer's third round of P0-17, by the numbers of its report and the
// lead's rulings (decision 49). The fuzzer's 59 is in UnadoptedInstanceTests.
public sealed class FuzzerRound3Tests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);
    private static readonly EntityRef NeverArrives = new(EntityKind.Page, new EntityId(Guid.Parse("0190a000-0000-7000-8000-0000000031a4")));

    // 52 (P-5, P-4; decision 49): the heads a delete observes are the effective heads, and a stub is
    // transparent. A writes r6 then r8 on a page or document and expunges r8; once B has it, B's
    // delete observes r6, not the stub r8, and depends on r6, and both sites record it so.
    [Theory]
    [InlineData("page")]
    [InlineData("document")]
    public async Task Finding_52_a_delete_after_the_head_is_expunged_observes_and_depends_on_the_effective_heads_not_the_stub(string kind)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var (target, first) = kind == "page"
            ? await Page(w, project)
            : await Document(w, project);
        var r6 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, target, first, "r6"))).Value;
        var r8 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, target, r6, "r8"))).Value;
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(r8), "removed"));
        await w.Settle();
        AssertSetup((await w.Registers(w.B)).Revisions.ContainsKey(r8.Id), "B to hold r8's stub");

        var deleted = await w.ActAssertCommitted(new Delete(w.B, w.Admin, target));
        await w.Settle();

        Assert.Equal(new[] { r6 }, (await w.StoredChange(w.B, deleted.Last()))!.Envelope.Dependencies.ToArray());
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            var deletes = kind == "page" ? registers.Pages[target.Id].Deletes : registers.Documents[target.Id].Deletes;
            Assert.Equal(new ValueSet<EntityId>([r6.Id]), Assert.Single(deletes).DeletedHeads);
            var content = (await w.Projections(site)).Content[target.Id];
            Assert.True(content.IsDeleted && !content.IsDeleteConflicted, $"P-5: the delete covers every effective head at {site}.");
        }
    }

    // 49 (K-4; decision 49): a deregistered site is not a peer, so the alert that a peer is below
    // this site's minimum rule version is dropped when the peer is deregistered.
    [Fact]
    public async Task Finding_49_the_alert_of_a_peer_below_the_minimum_is_dropped_once_the_peer_is_deregistered()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        await w.SetBuild(w.A, Builds.Rules(2, 2));
        AssertSetup((await w.Report(w.A)).AssertAlertActive(AlertKind.PeerBelowMinimumRuleVersion).Any(a => a.Origin == siteB), "the alert to name B");

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));

        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PeerBelowMinimumRuleVersion);
    }

    // 53 (P-6; decision 49): a write to a deleted project, or to anything in it, is refused as
    // invalid; a policy entry for the project among them, and its policy.
    [Fact]
    public async Task Finding_53_a_policy_entry_for_a_deleted_project_is_refused_as_invalid()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var (_, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "Embedding");
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, project));

        (await w.Act(new SetMember(w.A, w.Admin, new Relation.ProjectModelPolicyEntry(project, profile, true)))).AssertRefused(RefusalKind.Invalid);
        (await w.Act(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = true }))).AssertRefused(RefusalKind.Invalid);
    }

    // 54 (X-3; decision 49): any change buffered from the peer, but an embedding set waiting under
    // step 9, makes the peer not current; a forged lost-history change waiting for its dependency
    // does. A forged copy of A's own creation of a chunking configuration, waiting at A for a page
    // that never arrives, leaves B not current at A however often they settle.
    [Fact]
    public async Task Finding_54_a_forged_lost_history_change_waiting_for_its_dependency_makes_the_peer_not_current()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings))).Last();
        await w.Settle();
        AssertSetup((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent, "B to be current at A before the forgery");

        var forged = Assert.Single((await w.DeliverForged(w.A, configuration, new Forgery.ExtraDependency(NeverArrives))).Delivered);
        forged.AssertBuffered(BufferReason.MissingDependencies, "setup: the forged copy waits for a page that never arrives");
        await w.Settle();

        Assert.False((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent, "X-3: a change waits in A's buffer.");
    }

    // 60 and 62 (I-6, I-7, Semantics.cs; decision 49): an isolated restore asks no peer and captures
    // no high-water mark, and completing it leaves it opened isolated: it opens only through
    // replication enable. B is restored isolated beside its old instance, stopped before its replay
    // or not, and completed.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Findings_60_and_62_an_isolated_restore_captures_no_mark_and_completing_it_leaves_it_isolated(bool stop)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "after", "After the backup"));
        await w.Settle();

        var restored = await w.Restore(new RestoreBackup(backup) { ReplaceInstance = false, StopBeforeReplay = stop });
        var b2 = restored.Instance;
        Assert.Empty((await w.Replication(b2)).HighWaterMark);

        var completed = await w.Act(new CompleteRestore(b2));

        Assert.Equal(RestoreStep.OpenIsolated, completed.Step);
        var r = await w.Replication(b2);
        Assert.Equal(SiteMode.OpenIsolated, r.Mode);
        Assert.Empty(r.HighWaterMark);
    }

    // 55 (K-4; decision 49): after A deregisters B, A's later changes (its deregistration's audit
    // event at least) never reach B, and A's pruning no longer waits for B. Once A has pruned them, a
    // B registered again fails the pruned-history check: it does not take A's stream across the gap,
    // and reports the pruned history naming A; it returns only by being seeded (C-049).
    [Fact]
    public async Task Finding_55_a_peer_registered_again_after_the_deregistering_site_pruned_fails_the_pruned_history_check()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        var streamA = await w.CurrentStream(w.A);
        var held = (await w.Replication(w.B)).CursorOf(streamA)!.Received;
        var deregistered = (await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister))).Last();
        var later = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "later", "Later"))).Last();
        await w.Elapse(PastTheAge);
        var pruned = (await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned;
        AssertSetup(pruned.Any(c => c.Id == deregistered.Id) && pruned.Any(c => c.Id == later.Id), "A to prune what B never received");
        // Both are asked about, since B acknowledged neither (decision 122).
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register) { AcknowledgedPrunedChanges = 2 });

        await w.Pull(w.B, w.A);
        await w.Settle();

        Assert.Equal(held, (await w.Replication(w.B)).CursorOf(streamA)!.Received);
        Assert.Null(await w.StoredChange(w.B, deregistered));
        Assert.Null(await w.StoredChange(w.B, later));
        Assert.Contains((await w.Report(w.B)).AssertAlertActive(AlertKind.PrunedHistory), a => a.Origin == siteA);
    }

    // 61 (X-5, K-3; decision 49): the purge of a page removes its generations and their chunks, and
    // every one of those removals is recorded under the purge of the page, the entity purged, chunks
    // included. B creates a page and publishes two generations of its revision, then expunges it.
    [Fact]
    public async Task Finding_61_a_pages_purge_records_the_removal_of_its_generations_and_chunks_under_the_page()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, d.Project, "At B", "Text"))).Value;
        var first = (await PublishAssertCommitted(w, w.B, page.Revision, page.Page, d.Configuration, Chunks("one", "two"))).Value;
        var second = (await PublishAssertCommitted(w, w.B, page.Revision, page.Page, d.Configuration, Chunks("three"), extractor: 2)).Value;
        AssertSetup(first.ChunksStored && second.ChunksStored, "B to hold the chunks of both generations");
        await w.Settle();

        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page.Page), "removed"));

        var removals = await w.Removals(w.B);
        foreach (var generation in new[] { first.Generation, second.Generation })
        {
            Assert.Contains(removals, r => r.Table == "DerivationGeneration" && r.Row == generation && r.Cause == RemovalKind.Purge && r.PurgedEntity == page.Page);
        }

        Assert.Equal(3, removals.Count(r => r.Table == "Chunk" && r.Cause == RemovalKind.Purge && r.PurgedEntity == page.Page));
        Assert.DoesNotContain(removals, r => r.Table is "DerivationGeneration" or "Chunk" && r.PurgedEntity != page.Page);
    }

    // 47 (decision 49): the changes of an adoption, its audit event included, carry no actor, as those
    // of an initialisation: the site adopts, not a principal. B's adoption at the seed the world was
    // built from, and A#2's at its restore.
    [Fact]
    public async Task Finding_47_the_changes_of_an_adoption_and_its_audit_event_carry_no_actor()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await AssertAdoptionCarriesNoActor(w, w.B);
        var backup = await w.TakeBackup(w.A);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true });

        AssertSetup(restored.Step == RestoreStep.Open, $"A#2 to open ({restored.Step})");
        await AssertAdoptionCarriesNoActor(w, restored.Instance);
    }

    // 48 (G-6, decision 44; decision 49): a restored site serves what its backup says it served. A
    // serves the space as active when its backup is taken; A#2, stopped before its replay and then
    // opened, serves it with the same profile, and its site row says so.
    [Fact]
    public async Task Finding_48_a_restored_site_serves_what_its_backup_served()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var siteA = (await w.Replication(w.A)).Site;
        var backup = await w.TakeBackup(w.A);

        var a2 = await RestoreAssertStoppedBeforeReplay(w, backup);

        var served = new SpaceAtSite(d.Space, d.Profile, EmbeddingSpaceRole.Active);
        Assert.Equal(served, (await w.Derived(a2)).Spaces[d.Space.Id]);
        Assert.Contains(d.Space, (await w.Registers(a2)).SiteRows[siteA].ServedEmbeddingSpaces.Value);
        await w.CompleteAssertOpen(a2, w.B);
        Assert.Equal(served, (await w.Derived(a2)).Spaces[d.Space.Id]);
    }

    /// <summary>The changes of an instance's adoption, its new stream's first transaction, carry no actor.</summary>
    private static async Task AssertAdoptionCarriesNoActor(SpecWorld w, SiteRef instance)
    {
        var stream = await w.CurrentStream(instance);
        var own = (await w.Log(instance)).Changes.Where(c => c.Ref.Coordinates.Stream == stream).OrderBy(c => c.Ref.Coordinates.Sequence).ToList();
        var adoption = own.Where(c => c.Ref.Hlc == own[0].Ref.Hlc).ToList();
        AssertSetup(adoption.Any(c => c.Envelope.EntityType == EntityKind.AuditEvent), $"the adoption at {instance} to log its audit event");
        Assert.All(adoption, c => Assert.Null(c.Envelope.ActorId));
    }

    private static async Task<(EntityRef Target, EntityRef First)> Page(SpecWorld w, EntityRef project)
    {
        var created = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "r0"))).Value;
        return (created.Page, created.Revision);
    }

    private static async Task<(EntityRef Target, EntityRef First)> Document(SpecWorld w, EntityRef project)
    {
        var created = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Doc", "doc.txt", "v0"))).Value;
        return (created.Document, created.Version);
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
