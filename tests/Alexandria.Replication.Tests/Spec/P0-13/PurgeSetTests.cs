using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_13;

// Rule X-1 (purged is final: the grow-only purge set keyed by entity, decided by membership alone,
// its fields merged the same in every arrival order, travelling in seeds; a purge is never a
// no-op), with P-3 where a purge moves a key and I-8, I-3 where a stale instance's purge reaches
// its peer under the fence it raises.
// Cases: C-043 (X-1), C-023 (P-3, X-1), C-115 (I-8, I-3, X-1). The worked example in
// Spec/Support/Examples and the P0-9 tests already on C-043 (a purge set merged by union, a purge
// of a lower removal version) are not repeated here.
// Rule tests beyond the cases, each on the case of this package whose rules it names: on C-043,
// every purgeable kind in both HLC orders with distinct actors and reasons, a purge delivered
// twice, and the purge set carried by a seed; on C-023, the keys a purge of a holder or of a
// suffixed project hands on; on C-115, a stale instance that learns it is retired as the puller.
// Left to later packages: that Expunged stays set when a retention purge and an expunge of one
// entity meet (retention is P0-16; the case C-091 shows it), and that the set is never pruned
// (K-1, P0-16).
public sealed class PurgeSetTests
{
    private const string ReasonAtA = "reason given at A";
    private const string ReasonAtB = "reason given at B";

    // ---- C-043 -----------------------------------------------------------------------------------

    // Both sites purge one entity while partitioned, by different administrators with different
    // reasons, so that a row that kept the wrong purge's actor, reason or coordinates differs from
    // the expected one. Order of HLCs: the first expunge is issued, every clock moves one second,
    // then the second is issued, so every purge of the first is below every purge of the second
    // (the wall clocks move together and neither site has seen the other's HLC since the cut). Run
    // in both orders, so the lower purge is once A's and once B's; each site receives the other's
    // purge after its own, and merges it.
    [CaseTheory("C-043", "X-1")]
    [InlineData("page", true)]
    [InlineData("page", false)]
    [InlineData("document", true)]
    [InlineData("document", false)]
    [InlineData("attachment", true)]
    [InlineData("attachment", false)]
    [InlineData("revision", true)]
    [InlineData("revision", false)]
    [InlineData("project", true)]
    [InlineData("project", false)]
    public async Task C043_an_entity_purged_at_both_sites_ends_with_one_row_holding_the_lowest_hlc_purge_with_its_reason_actor_and_coordinates(
        string kind, bool aFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        var second = await SecondAdministrator(w);
        var (project, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Document", "file.txt", "Content"))).Value.Document;
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "Content"))).Value;
        var revision = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "Second text"));
        await w.Settle();
        var target = kind switch
        {
            "page" => page,
            "document" => document,
            "attachment" => attachment,
            "revision" => revision.Value,
            _ => project,
        };
        await w.Cut(w.A, w.B);

        WriteOutcome<ExpungeResult> atA;
        WriteOutcome<ExpungeResult> atB;
        if (aFirst)
        {
            atA = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(target), ReasonAtA));
            await w.Elapse(TimeSpan.FromSeconds(1));
            atB = await w.ActAssertCommitted(new Expunge(w.B, second, ExpungeTarget.Of(target), ReasonAtB));
        }
        else
        {
            atB = await w.ActAssertCommitted(new Expunge(w.B, second, ExpungeTarget.Of(target), ReasonAtB));
            await w.Elapse(TimeSpan.FromSeconds(1));
            atA = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(target), ReasonAtA));
        }

        var purgesByA = await PurgesOf(w, w.A, atA);
        var purgesByB = await PurgesOf(w, w.B, atB);
        Assert.Equal(purgesByA.Keys.Order(), purgesByB.Keys.Order());
        Assert.Contains(target, purgesByA.Keys);
        await w.Heal(w.A, w.B);
        await w.Settle();

        var registersA = await w.Registers(w.A);
        var registersB = await w.Registers(w.B);
        var (lowerActor, lowerReason) = aFirst ? (w.Admin, ReasonAtA) : (second, ReasonAtB);
        foreach (var (entity, fromA) in purgesByA)
        {
            var fromB = purgesByB[entity];
            var lower = fromA.Hlc < fromB.Hlc ? fromA : fromB;
            Assert.True(lower == (aFirst ? fromA : fromB), "Setup: the purge issued first has the lower HLC.");

            var row = registersA.PurgeSet[entity.Id];
            Assert.Equal(row, registersB.PurgeSet[entity.Id]);
            Assert.Equal(entity, row.Entity);
            Assert.Equal(PurgeReason.Expunge, row.Reason);
            Assert.True(lower.Hlc == row.PurgedHlc, $"X-1: PurgedHlc is the lowest among the purges of {entity}.");
            Assert.Equal(lower.Coordinates, row.Origin);
            Assert.Equal(lowerActor.Id, row.ActorId);
            var expunge = Assert.IsType<ExpungeDetails>(row.Expunge);
            Assert.Equal(lowerReason, expunge.Reason);
            Assert.Equal(lowerActor.Id, expunge.ActorId);
            Assert.True(lower.Hlc == expunge.Hlc, "X-1: the expunge details are those of the lowest-HLC expunge.");
            if (entity.Kind.IsRevisionKind)
            {
                // X-1: the stub fields of two purges of one revision are equal, being taken from the revision.
                var stub = Assert.IsType<RevisionStub>(row.Stub);
                Assert.True(revision.Last().Hlc == stub.Hlc, "X-1, X-6: the stub carries the revision's own HLC.");
                Assert.Equal(revision.Last().Coordinates, stub.Origin);
            }

            (await w.Disposition(w.A, fromB)).AssertDisposition(ChangeDisposition.Merged, $"B's purge of {entity.Kind} at A");
            (await w.Disposition(w.B, fromA)).AssertDisposition(ChangeDisposition.Merged, $"A's purge of {entity.Kind} at B");
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    [CaseFact("C-043", "X-1")]
    public async Task C043_a_purge_delivered_a_second_time_is_skipped_as_already_seen_and_leaves_the_row_as_the_first_delivery_made_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "shared by mistake"))).Changes[0];

        // One exchange in which every batch is delivered and applied twice, as after a lost
        // acknowledgement: the second delivery of the purge is the same change, already seen by its
        // identifier (D-7 admission), and not a second purge to merge.
        var report = await w.Pull(w.B, w.A, new PullSelection.Everything(), pull => pull with { DeliverTwice = true });

        report.Delivered.FirstOrDefault(d => d.Change.Id == purge.Id).AssertDisposition(ChangeDisposition.Applied, "the first delivery of A's purge at B");
        report.Got(purge).AssertDisposition(ChangeDisposition.Replayed, "the second delivery of A's purge at B");
        (await w.Disposition(w.B, purge)).AssertDisposition(ChangeDisposition.Applied, "the row of A's purge at B");
        Assert.Equal((await w.Registers(w.A)).PurgeSet[page.Id], (await w.Registers(w.B)).PurgeSet[page.Id]);
        await w.AssertFreshOk(w.A, w.B);
    }

    [CaseFact("C-043", "X-1")]
    public async Task C043_the_purge_set_travels_in_a_seed_and_a_site_seeded_from_it_holds_the_same_row_and_no_row_of_the_entity()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "shared by mistake"));
        var row = (await w.Registers(w.A)).PurgeSet[page.Id];

        var seed = await w.ExportSeed(w.A);
        var contents = await w.SeedContents(seed);
        Assert.Equal(row, contents.Registers.PurgeSet[page.Id]);
        Assert.False(contents.Registers.Pages.ContainsKey(page.Id), "X-1: the seed carries the purge row, not the purged page.");
        Assert.False(contents.Registers.Revisions.ContainsKey(first.Id), "X-1: the seed carries no revision of the purged page.");

        var seeded = (await w.SeedFrom(seed, w.B)).Instance;
        var registers = await w.Registers(seeded);
        Assert.Equal(row, registers.PurgeSet[page.Id]);
        Assert.False(registers.Pages.ContainsKey(page.Id), $"X-1: the page is purged at {seeded}.");
        await w.AssertFreshOk(w.A, seeded);
    }

    // ---- C-023 -----------------------------------------------------------------------------------

    // P1 requests "ops" first and is deleted, so it keeps the key and P2, requesting it later, gets
    // "ops-2" (P-3: a delete moves no key). During a partition B restores P1 and A expunges it. Run
    // in both HLC orders of the restore and the expunge: whether an entity is purged is decided by
    // membership alone, so the restore loses either way (X-1). A restore moves no key, so B keeps
    // "ops-2" until the purge reaches it; the purge removes P1 from the inputs of P-3, so P2 then
    // receives "ops" at both sites.
    [CaseTheory("C-023", "P-3", "X-1")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C023_a_key_moves_on_the_purge_of_its_holder_and_not_on_its_delete_or_restore_and_the_purged_project_cannot_be_restored(
        bool restoreFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        var p1 = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "First"))).Value;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, p1));
        await w.Settle();
        var p2 = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ops", "Second"))).Value;
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            var projections = (await w.Projections(site)).Projects;
            Assert.Equal(new ProjectProjection("ops", false, true, false), projections[p1.Id]);
            Assert.Equal("ops-2", projections[p2.Id].Key);
            Assert.True(projections[p2.Id].KeyTaken, $"P-3: the deleted P1 keeps its key at {site}.");
        }

        await w.Cut(w.A, w.B);
        WriteOutcome<Done> restore;
        if (restoreFirst)
        {
            restore = await w.ActAssertCommitted(new Restore(w.B, w.Admin, p1));
            await w.Elapse(TimeSpan.FromSeconds(1));
            await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(p1), "removed for good"));
        }
        else
        {
            await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(p1), "removed for good"));
            await w.Elapse(TimeSpan.FromSeconds(1));
            restore = await w.ActAssertCommitted(new Restore(w.B, w.Admin, p1));
        }

        var atB = (await w.Projections(w.B)).Projects;
        Assert.False(atB[p1.Id].IsDeleted, "Setup: B restored P1.");
        Assert.Equal("ops-2", atB[p2.Id].Key);
        Assert.Equal("ops", atB[p1.Id].Key);
        Assert.Equal("ops", (await w.Projections(w.A)).Projects[p2.Id].Key);

        await w.Heal(w.A, w.B);
        await w.Settle();

        (await w.Disposition(w.A, restore.Last())).AssertDisposition(ChangeDisposition.NoOpPurged, "B's restore of P1 at A");
        foreach (var site in new[] { w.A, w.B })
        {
            var registers = await w.Registers(site);
            Assert.True(registers.PurgeSet.ContainsKey(p1.Id), $"X-1: P1 is purged at {site}.");
            Assert.False(registers.Projects.ContainsKey(p1.Id), $"X-1: no row of P1 is left at {site}.");
            var projections = (await w.Projections(site)).Projects;
            Assert.False(projections.ContainsKey(p1.Id));
            Assert.Equal("ops", projections[p2.Id].Key);
            Assert.False(projections[p2.Id].KeyTaken, $"P-3: once P1 is purged nothing earlier holds \"ops\" at {site}.");
            var refusal = (await w.Act(new Restore(site, w.Admin, p1))).AssertRefused(RefusalKind.Purged);
            Assert.Equal(p1, refusal.Entity);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // Three projects request "ops" in this order of HLCs (each is created after the previous one
    // has been settled, so its key register's HLC is higher): P1 holds "ops", P2 "ops-2", P3
    // "ops-3". Purging P1 hands "ops" to P2 and "ops-2" to P3; purging P2 leaves P1 its key and
    // hands "ops-2" to P3. The purge is issued at B, the site that did not create P1 and P3.
    [CaseTheory("C-023", "P-3", "X-1")]
    [InlineData(1)]
    [InlineData(2)]
    public async Task C023_a_purge_reallocates_every_later_request_for_the_key_in_the_order_of_their_hlcs(int purged)
    {
        await using var w = await SpecWorld.TwoSites();
        var p1 = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "First"))).Value;
        await w.Settle();
        var p2 = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ops", "Second"))).Value;
        await w.Settle();
        var p3 = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Third"))).Value;
        await w.Settle();
        var before = (await w.Projections(w.B)).Projects;
        Assert.Equal(new[] { "ops", "ops-2", "ops-3" }, new[] { before[p1.Id].Key, before[p2.Id].Key, before[p3.Id].Key });

        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(purged == 1 ? p1 : p2), "removed for good"));
        await w.Settle();

        var remaining = purged == 1 ? p2 : p1;
        foreach (var site in new[] { w.A, w.B })
        {
            var projections = (await w.Projections(site)).Projects;
            Assert.Equal(new ProjectProjection("ops", false, false, false), projections[remaining.Id]);
            Assert.Equal("ops-2", projections[p3.Id].Key);
            Assert.True(projections[p3.Id].KeyTaken, $"P-3: P3's requested key is still held by an earlier allocation at {site}.");
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-115 -----------------------------------------------------------------------------------

    // A is restored as A#2 while A keeps running (a stale instance). B learns from A#2 that A's old
    // incarnation is retired, with a fence at what A had written before the backup. Cut off from B,
    // the stale A expunges p: a purge and its audit event, above that fence, each in a transaction
    // of its own. At the next exchange A learns it is retired, as the responder of B's pull or as
    // the puller of its own, fences itself and raises its fence to the last change it wrote (I-8,
    // I-3), and B, which merges that fence before it admits the changes, takes both. B then serves
    // A's old stream to A#2 (I-7), so p is purged at both and nothing of its text survives.
    [CaseTheory("C-115", "I-8", "I-3", "X-1")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C115_a_stale_instances_expunge_reaches_the_peer_under_the_fence_it_raises_and_the_entity_is_purged_at_the_peer_and_the_restored_instance(
        bool learnsAsResponder)
    {
        await using var w = await SpecWorld.TwoSites();
        var marker = Marker.Of("C115-page");
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A, text: marker)).Page;
        await w.Settle();
        var oldIncarnation = (await w.Replication(w.A)).CurrentIncarnation;
        var backup = await w.TakeBackup(w.A);

        var restored = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false })).Instance;
        await w.Cut(w.A, w.B);
        await w.Pull(w.B, restored);
        var fenceBefore = (await w.Replication(w.B)).IncarnationOf(oldIncarnation)?.Fence;
        Assert.NotNull(fenceBefore);

        var expunge = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed at the stale instance"));
        var purge = expunge.Changes[0];
        var written = expunge.Last();
        Assert.True(fenceBefore < purge.Coordinates.Sequence, "Setup: the stale instance's purge is above the fence B learned from A#2.");
        await w.Heal(w.A, w.B);

        DeliveryReport atB;
        if (learnsAsResponder)
        {
            atB = (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed).AssertResponderFenced();
        }
        else
        {
            (await w.Pull(w.A, w.B)).AssertPullerFenced();
            atB = (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        }

        atB.Got(purge).AssertDisposition(ChangeDisposition.Applied, "the stale instance's purge at B");
        atB.Got(written).AssertDisposition(ChangeDisposition.Applied, "the stale instance's last write at B");
        Assert.Equal(written.Coordinates.Sequence, (await w.Replication(w.B)).IncarnationOf(oldIncarnation)?.Fence);
        var stale = await w.Replication(w.A);
        Assert.Equal(written.Coordinates.Sequence, stale.IncarnationOf(oldIncarnation)?.Fence);
        Assert.Equal(ReadOnlyReason.IncarnationRetired, stale.ReadOnly);
        (await w.Report(w.A)).AssertAlertActive(AlertKind.SelfFenced);
        (await w.Act(new UpdatePage(w.A, w.Admin, page) { Title = "after the fence" }))
            .AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.IncarnationRetired);

        (await w.Pull(restored, w.B)).Got(purge).AssertDisposition(ChangeDisposition.Applied, "the stale instance's purge at A#2");

        var row = (await w.Registers(w.B)).PurgeSet[page.Id];
        Assert.Equal(purge.Coordinates, row.Origin);
        foreach (var site in new[] { w.B, restored })
        {
            var registers = await w.Registers(site);
            Assert.Equal(row, registers.PurgeSet[page.Id]);
            Assert.False(registers.Pages.ContainsKey(page.Id), $"X-1: no row of the page is left at {site}.");
            Assert.DoesNotContain(registers.Revisions.Values, r => r.Owner == page);
        }

        await w.AssertNoTextAnywhere(marker);
        await w.AssertFreshOk(restored, w.B);
    }

    // ---- Helpers ---------------------------------------------------------------------------------

    /// <summary>A second System Administrator, made at A; the caller settles.</summary>
    private static async Task<EntityRef> SecondAdministrator(SpecWorld w)
    {
        var principal = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Second administrator")))).Value;
        await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.RoleAssignment(principal, SystemRole.SystemAdministrator, IsRevoked: false)));
        return principal;
    }

    /// <summary>The purges an expunge logged, by the entity each purges, read from the issuing site's log.</summary>
    private static async Task<Dictionary<EntityRef, ChangeRef>> PurgesOf(SpecWorld w, SiteRef site, WriteOutcome<ExpungeResult> outcome)
    {
        var purges = new Dictionary<EntityRef, ChangeRef>();
        foreach (var change in outcome.Changes)
        {
            var stored = await w.StoredChange(site, change);
            Assert.NotNull(stored);
            if (stored.Envelope.Operation == OperationKind.Purge)
            {
                purges.Add(stored.Envelope.Entity, change);
            }
        }

        return purges;
    }
}
