using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_12;

// Rule P-3 (project keys: projects are taken in the order of their key registers' HLCs; each
// receives its requested key if no earlier allocation holds it, otherwise the first free
// "<key>-n"; a deleted project keeps its key; a key moves only when its holder is purged or
// renamed; the owner is told only that the key was taken).
// - C-021 (P-3): a key created, renamed and concurrently reused, with the rename before or after
//   the reuse.
// - C-022 (P-3): "ops", "ops" and "ops-2" in every delivery order at a restored observer; deleting
//   and restoring the first holder moves no key; renaming it frees its key.
// - Rule tests of P-3 at P0-12: a rename takes its place by its own HLC (on C-021); the first free
//   suffix is taken, and only a suffixed key reports the key as taken; keys compare in lower case
//   and a key with another character is refused (on C-022). That a deleted project keeps its key
//   against a later creation is on C-050 with P-1's tombstone exception. The purge clauses are
//   C-023's (P0-13).
// By the lead's ruling a key is ASCII letters, digits and hyphens, and its normalised form is its
// lower-case form. Ties between key registers cannot arise: every project's key register is
// written by a transaction of its own.
public sealed class ProjectKeyTests
{
    // ---- C-021 ---------------------------------------------------------------------------------

    [CaseTheory("C-021", "P-3")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C021_a_key_freed_by_a_rename_goes_to_the_project_that_reused_it_concurrently_at_both_sites(bool renameFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var first = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "First"))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        EntityRef second;
        await w.Elapse(TimeSpan.FromSeconds(1));
        if (renameFirst)
        {
            await w.ActAssertCommitted(new UpdateProject(w.A, w.Admin, first) { RequestedKey = "infra" });
            await w.Elapse(TimeSpan.FromSeconds(1));
            second = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ops", "Second"))).Value;
        }
        else
        {
            second = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ops", "Second"))).Value;
            await w.Elapse(TimeSpan.FromSeconds(1));
            await w.ActAssertCommitted(new UpdateProject(w.A, w.Admin, first) { RequestedKey = "infra" });
        }

        // B has not seen the rename: "ops" is held there, so the reuse is suffixed and its owner is
        // told only that the key was taken.
        var atB = (await w.Projections(w.B)).Projects;
        Assert.Equal(new ProjectProjection("ops", false, false, false), atB[first.Id]);
        Assert.Equal(new ProjectProjection("ops-2", true, false, false), atB[second.Id]);
        Assert.Equal(new ProjectProjection("infra", false, false, false), (await w.Projections(w.A)).Projects[first.Id]);

        await w.Heal(w.A, w.B);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            var projects = (await w.Projections(site)).Projects;
            Assert.Equal(new ProjectProjection("infra", false, false, false), projects[first.Id]);
            Assert.Equal(new ProjectProjection("ops", false, false, false), projects[second.Id]);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- C-022 ---------------------------------------------------------------------------------

    // P1 (A, "ops"), P2 (B, "ops") and P3 (A, "ops-2") one second apart, so their key registers'
    // HLCs are in that order: P1 "ops", P2 "ops-2", P3 "ops-2-2". The restored observer B#2
    // receives A's stream (P1 then P3) and B's old stream (P2) in one of the three interleavings
    // that keep P1 before P3, and after each arrival holds the keys of the projects it has.
    [CaseTheory("C-022", "P-3")]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task C022_keys_ops_ops_and_ops_2_are_allocated_by_hlc_order_in_every_delivery_order(int order)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var (p1, p2, p3) = await CreateOpsOpsOps2DuringPartitionAssertKeys(w);

        var expected = new Dictionary<EntityRef, ProjectProjection>
        {
            [p1.Project] = new("ops", false, false, false),
            [p2.Project] = new("ops-2", true, false, false),
            [p3.Project] = new("ops-2-2", true, false, false),
        };
        foreach (var site in new[] { w.A, w.B })
        {
            await AssertKeys(w, site, expected);
        }

        await w.AssertConverged(w.A, w.B);

        var b2 = await RestoreAssertStoppedBeforeReplay(w, backup);
        var delivery = Orders.Interleavings<ChangeRef>([p1.Change, p3.Change], [p2.Change])[order];
        var arrived = new HashSet<ChangeRef>();
        foreach (var change in delivery)
        {
            await w.PullInOrder(b2, w.A, change);
            arrived.Add(change);
            await w.AssertProjectionsMatchRecomputation(b2);
            var projects = (await w.Projections(b2)).Projects;
            foreach (var (project, key) in KeysOfArrived(arrived, p1, p2, p3))
            {
                Assert.True(projects.TryGetValue(project.Id, out var actual), $"P-3: B#2 holds {project} but has no key for it.");
                Assert.True(key == actual, $"P-3: after {arrived.Count} arrival(s) {project} is {actual} at B#2, but the allocation gives {key}.");
            }
        }

        await w.CompleteAssertOpen(b2, w.A);
        await AssertKeys(w, b2, expected);
        await w.AssertFreshOk(w.A, b2);
    }

    [CaseFact("C-022", "P-3")]
    public async Task C022_deleting_and_restoring_the_first_holder_moves_no_key_and_renaming_it_frees_its_key()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var (p1, p2, p3) = await CreateOpsOpsOps2DuringPartitionAssertKeys(w);

        await w.ActAssertCommitted(new Delete(w.A, w.Admin, p1.Project));
        await w.Settle();
        await AssertKeysAtBoth(w, new()
        {
            [p1.Project] = new("ops", false, true, false),
            [p2.Project] = new("ops-2", true, false, false),
            [p3.Project] = new("ops-2-2", true, false, false),
        });

        await w.ActAssertCommitted(new Restore(w.B, w.Admin, p1.Project));
        await w.Settle();
        await AssertKeysAtBoth(w, new()
        {
            [p1.Project] = new("ops", false, false, false),
            [p2.Project] = new("ops-2", true, false, false),
            [p3.Project] = new("ops-2-2", true, false, false),
        });

        await w.ActAssertCommitted(new UpdateProject(w.A, w.Admin, p1.Project) { RequestedKey = "x" });
        await w.Settle();
        await AssertKeysAtBoth(w, new()
        {
            [p1.Project] = new("x", false, false, false),
            [p2.Project] = new("ops", false, false, false),
            [p3.Project] = new("ops-2", false, false, false),
        });

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- P-3 rule tests ----------------------------------------------------------------------

    // P1 requests "a" and P2 "b", created in that order; then P1 is renamed to "b". The rename's HLC
    // puts P1 after P2, so P2 keeps "b" and P1 is suffixed, although P1 was created first. Run with
    // the rename at either site.
    [CaseTheory("C-021", "P-3")]
    [InlineData("A")]
    [InlineData("B")]
    public async Task C021_a_renamed_project_takes_its_place_by_the_hlc_of_the_rename_after_a_project_created_before_the_rename(string renamingSite)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var renamer = renamingSite == "A" ? w.A : w.B;
        var other = renamingSite == "A" ? w.B : w.A;
        var first = (await w.ActAssertCommitted(new CreateProject(renamer, w.Admin, "a", "First"))).Value;
        await w.Elapse(TimeSpan.FromSeconds(1));
        var second = (await w.ActAssertCommitted(new CreateProject(other, w.Admin, "b", "Second"))).Value;
        await w.Settle();
        await w.Elapse(TimeSpan.FromSeconds(1));

        await w.ActAssertCommitted(new UpdateProject(renamer, w.Admin, first) { RequestedKey = "b" });
        await w.Settle();

        await AssertKeysAtBoth(w, new()
        {
            [second] = new("b", false, false, false),
            [first] = new("b-2", true, false, false),
        });
        await w.AssertFreshOk(w.A, w.B);
    }

    // P1 "ops", P2 "ops-2" and P3 "ops", in that HLC order: P3 finds "ops" and "ops-2" held and takes
    // "ops-3". P2 asked for "ops-2" and got it, so its key was not taken, though it has a suffix's
    // shape.
    [CaseFact("C-022", "P-3")]
    public async Task C022_a_project_takes_the_first_suffix_no_earlier_allocation_holds_and_only_a_suffixed_key_is_reported_taken()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var p1 = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "First"))).Value;
        await w.Settle();
        await w.Elapse(TimeSpan.FromSeconds(1));
        var p2 = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ops-2", "Second"))).Value;
        await w.Settle();
        await w.Elapse(TimeSpan.FromSeconds(1));
        var p3 = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Third"))).Value;
        await w.Settle();

        await AssertKeysAtBoth(w, new()
        {
            [p1] = new("ops", false, false, false),
            [p2] = new("ops-2", false, false, false),
            [p3] = new("ops-3", true, false, false),
        });
        await w.AssertFreshOk(w.A, w.B);
    }

    // A key is ASCII letters, digits and hyphens, and its normalised form, the one stored and compared,
    // is its lower-case form (the lead's ruling on P-3). "OPS" therefore collides with "ops", and a
    // key with any other character is refused as invalid, at creation and at a rename.
    [CaseFact("C-022", "P-3")]
    public async Task C022_keys_are_compared_in_their_lower_case_form_and_a_key_with_another_character_is_refused()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var first = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "First"))).Value;
        await w.Settle();
        await w.Elapse(TimeSpan.FromSeconds(1));
        var shouted = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "OPS", "Second"))).Value;
        var mixed = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "Infra-2", "Third"))).Value;
        await w.Settle();
        await AssertKeysAtBoth(w, new()
        {
            [first] = new("ops", false, false, false),
            [shouted] = new("ops-2", true, false, false),
            [mixed] = new("infra-2", false, false, false),
        });

        var before = await w.Registers(w.A);
        (await w.Act(new CreateProject(w.A, w.Admin, "ops_x", "Underscore"))).AssertRefused(RefusalKind.Invalid);
        (await w.Act(new CreateProject(w.A, w.Admin, "ops x", "Space"))).AssertRefused(RefusalKind.Invalid);
        (await w.Act(new CreateProject(w.A, w.Admin, "opé", "Accent"))).AssertRefused(RefusalKind.Invalid);
        (await w.Act(new UpdateProject(w.A, w.Admin, first) { RequestedKey = "ops.x" })).AssertRefused(RefusalKind.Invalid);
        Assert.Equal(before, await w.Registers(w.A));
        await w.AssertFreshOk(w.A, w.B);
    }

    /// <summary>
    /// After a settle, cuts the link and creates P1 (A, "ops"), P2 (B, "ops") and P3 (A, "ops-2"), one
    /// second apart, then heals and settles. Before the heal A holds P1 "ops" and P3 "ops-2", and B
    /// holds P2 "ops": each key is suffixed only once the earlier allocation arrives.
    /// </summary>
    private static async Task<(Created P1, Created P2, Created P3)> CreateOpsOpsOps2DuringPartitionAssertKeys(SpecWorld w)
    {
        await w.Cut(w.A, w.B);
        await w.Elapse(TimeSpan.FromSeconds(1));
        var p1 = Created.Of(await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "First")));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var p2 = Created.Of(await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ops", "Second")));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var p3 = Created.Of(await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops-2", "Third")));
        Assert.True(p1.Change.Hlc < p2.Change.Hlc && p2.Change.Hlc < p3.Change.Hlc, "Setup: the key registers' HLCs are in the order P1, P2, P3.");

        var atA = (await w.Projections(w.A)).Projects;
        Assert.Equal(new ProjectProjection("ops", false, false, false), atA[p1.Project.Id]);
        Assert.Equal(new ProjectProjection("ops-2", false, false, false), atA[p3.Project.Id]);
        Assert.Equal(new ProjectProjection("ops", false, false, false), (await w.Projections(w.B)).Projects[p2.Project.Id]);

        await w.Heal(w.A, w.B);
        await w.Settle();
        return (p1, p2, p3);
    }

    // The keys the allocation gives to the projects that have arrived, by the subsets an observer
    // can hold (P3 never arrives before P1, its stream's earlier change).
    private static IEnumerable<(EntityRef Project, ProjectProjection Key)> KeysOfArrived(
        IReadOnlySet<ChangeRef> arrived, Created p1, Created p2, Created p3)
    {
        var has1 = arrived.Contains(p1.Change);
        var has2 = arrived.Contains(p2.Change);
        var has3 = arrived.Contains(p3.Change);
        if (has1)
        {
            yield return (p1.Project, new ProjectProjection("ops", false, false, false));
        }

        if (has2)
        {
            yield return (p2.Project, has1 ? new ProjectProjection("ops-2", true, false, false) : new ProjectProjection("ops", false, false, false));
        }

        if (has3)
        {
            yield return (p3.Project, has2 ? new ProjectProjection("ops-2-2", true, false, false) : new ProjectProjection("ops-2", false, false, false));
        }
    }

    private static async Task AssertKeys(SpecWorld w, SiteRef site, IReadOnlyDictionary<EntityRef, ProjectProjection> expected)
    {
        var projects = (await w.Projections(site)).Projects;
        foreach (var (project, key) in expected)
        {
            Assert.True(projects.TryGetValue(project.Id, out var actual), $"P-3: {site} has no key for {project}.");
            Assert.True(key == actual, $"P-3: at {site} {project} is {actual}, but the allocation gives {key}.");
        }
    }

    private static async Task AssertKeysAtBoth(SpecWorld w, Dictionary<EntityRef, ProjectProjection> expected)
    {
        await AssertKeys(w, w.A, expected);
        await AssertKeys(w, w.B, expected);
    }

    private static async Task<SiteRef> RestoreAssertStoppedBeforeReplay(SpecWorld w, BackupRef backup)
    {
        var report = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(RestoreStep.Adopted, report.Step);
        return report.Instance;
    }

    private sealed record Created(EntityRef Project, ChangeRef Change)
    {
        public static Created Of(WriteOutcome<EntityRef> outcome) => new(outcome.Value, outcome.Last());
    }
}
