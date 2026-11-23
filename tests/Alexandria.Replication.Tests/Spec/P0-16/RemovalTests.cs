using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_16;

// Rules R-3 (removal is a value: every relation row has a removal register and a removed value, and
// is kept) and K-3 (a replicated row leaves a site only by a purge, the retention of activity audit
// events, or the removal of derived rows; change rows are pruned by K-1 and are not replicated
// entities), read from the replicated model the product describes and from the run-time record of
// removals.
// Case: C-060 (R-3, K-3).
//
// The run exercises every removal phase 0 has: an expunge of a page, an expunge of a single
// revision and of an attachment, a retention purge, chunk collection and the reconciler, and the
// pruning of the change log, at both sites; and relation rows set and then removed. The retention
// of activity audit events has no job or setting in the contract (its period is two years by
// default), so the run cannot make that removal happen; the model is still checked to name no
// other kind.
public sealed class RemovalTests
{
    private static readonly RemovalKind[] TheThreeRemovals = [RemovalKind.Purge, RemovalKind.ActivityAuditRetention, RemovalKind.DerivedRows];

    /// <summary>The relation rows R-3 names, as the data model names their tables.</summary>
    private static readonly string[] RelationTables =
        ["ProjectMembership", "LocalGroupMembership", "LabelAssignment", "RoleAssignment", "ProjectModelPolicyEntry", "ModelProfileAccessEntry"];

    // ---- C-060 -----------------------------------------------------------------------------------

    [CaseFact("C-060", "R-3", "K-3")]
    public async Task C060_every_replicated_relation_has_a_removed_value_and_no_handler_removes_a_replicated_row_outside_the_three_removals()
    {
        await using var w = await SpecWorld.TwoSites();
        var model = await w.Model();
        var replicated = model.Tables.Where(t => t.IsReplicated).ToList();
        Assert.NotEmpty(replicated);

        var undeclared = replicated.SelectMany(t => t.Columns.Where(c => c.Role == ColumnRole.Undeclared).Select(c => $"{t.Name}.{c.Name}")).ToList();
        Assert.True(undeclared.Count == 0, $"Every column of a replicated table has a declared role; the schema checks read the real model. Undeclared: {string.Join(", ", undeclared)}.");

        foreach (var name in RelationTables)
        {
            var table = Assert.Single(model.Tables, t => t.Name == name);
            Assert.True(table.IsReplicated && table.Relation is not null, $"R-3: {name} is a replicated relation row.");
        }

        foreach (var table in model.Tables.Where(t => t.Relation is not null))
        {
            var relation = table.Relation!;
            Assert.False(string.IsNullOrWhiteSpace(relation.RemovalColumn), $"R-3: {table.Name} has a removal register.");
            Assert.False(string.IsNullOrWhiteSpace(relation.RemovedValue), $"R-3: {table.Name} has a removed value.");
            var column = Assert.Single(table.Columns, c => c.Name == relation.RemovalColumn);
            Assert.Equal(ColumnRole.Register, column.Role);
        }

        foreach (var removal in model.Removals)
        {
            Assert.True(
                TheThreeRemovals.Contains(removal.Kind),
                $"K-3: {removal.Handler} removes rows of {removal.Table} as {removal.Kind}, which is none of the three removals of replicated rows.");
            if (removal.Kind == RemovalKind.ActivityAuditRetention)
            {
                Assert.Equal("AuditEvent", removal.Table);
            }
        }
    }

    // A history at A and B with every removal phase 0 can make, then the record of removals at each
    // running instance: every entry is one of the three removals, a purge names an entity in the
    // purge set, and the relation rows whose members were removed are still there with their
    // removed values.
    [CaseFact("C-060", "R-3", "K-3")]
    public async Task C060_at_run_time_every_removal_of_a_replicated_row_is_a_purge_an_activity_audit_retention_or_a_derived_row_and_removed_relations_stay()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 200, 400, 20)))).Value;
        await w.ActAssertCommitted(new SetGlobalSetting(w.A, w.Admin, SettingKeys.ActiveChunkingConfigurationId, configuration.Id.ToString()));

        var (project, kept, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.ActAssertCommitted(new PublishGeneration(w.A, w.Jobs, first, kept, 1, 1, configuration, new ValueList<string>(["first chunk"])));
        var second = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, kept, first, "second"))).Value;
        await w.ActAssertCommitted(new PublishGeneration(w.A, w.Jobs, second, kept, 1, 1, configuration, new ValueList<string>(["second chunk"])));
        var middle = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, kept, second, "third"))).Value;
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, kept, "file.txt", "bytes"))).Value;
        var expunged = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Expunged", "Text"))).Value.Page;
        var retained = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Retained", "Text"))).Value.Page;

        var user = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("u")))).Value;
        var label = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "label"))).Value;
        var membership = (await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectMembership(project, user, ProjectRole.Editor)))).Value;
        var assignment = (await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.LabelAssignment(label, kept, true)))).Value;
        await w.Settle();
        await w.ActAssertCommitted(new SetMember(w.B, w.Admin, new Relation.ProjectMembership(project, user, ProjectRole.None)));
        await w.ActAssertCommitted(new SetMember(w.B, w.Admin, new Relation.LabelAssignment(label, kept, false)));

        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(expunged), "removed"));
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(middle, attachment), "removed"));
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, retained));
        await w.Settle();
        await w.Elapse(TimeSpan.FromDays(91));
        await w.Settle();

        Assert.Contains(retained, (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            await w.RunJob(site, SiteJob.ChunkCollection);
            await w.RunJob(site, SiteJob.EmbeddingReconciler);
            await w.RunJob(site, SiteJob.ChangeLogPruning);
        }

        await w.Settle();
        foreach (var site in await w.RunningInstances())
        {
            var registers = await w.Registers(site);
            var removals = await w.Removals(site);
            Assert.Contains(removals, r => r.Cause == RemovalKind.Purge);
            foreach (var removal in removals)
            {
                Assert.True(
                    TheThreeRemovals.Contains(removal.Cause),
                    $"K-3: {site} removed a row of {removal.Table} ({removal.Row}) as {removal.Cause}, which is none of the three removals of replicated rows.");
                if (removal.Cause == RemovalKind.Purge)
                {
                    Assert.True(
                        removal.PurgedEntity is { } purged && registers.PurgeSet.ContainsKey(purged.Id),
                        $"K-3: a removal of {removal.Table} by a purge at {site} names an entity in the purge set.");
                }
            }

            Assert.DoesNotContain(removals, r => r.Row == membership || r.Row == assignment);
            Assert.Equal(ProjectRole.None, registers.Relations[membership.Id].Role?.Value);
            Assert.False(registers.Relations[assignment.Id].Flag?.Value ?? true, $"R-3: the label assignment is kept at {site}, unassigned.");
        }

        await w.AssertFreshOk(w.A, w.B);
    }
}
