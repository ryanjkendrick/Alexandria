using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that seeds 2490, 2268, 2466 and 2076 of round eighteen showed and decision 79 settles (items M74 to M76), each with a plain case beside it where one
// shows the change is no wider than the ruling. These run on the model alone, whichever implementation the run selects.
public sealed class DecisionSeventyNineModelTests
{
    private static readonly TimeSpan NinetyOneDays = TimeSpan.FromSeconds(7862400);

    private static readonly TimeSpan ThirtyOneDays = TimeSpan.FromSeconds(2678400);

    // ---- M74: the contract's Pull.StopAfterApplying (decision 79) -------------------------------------------------------------------------------

    // "The puller's instance stops after applying this many changes of a batch, before the transaction that applied the last of them commits, as a crash does" (the
    // contract); where the batch holds fewer changes than the count, the stop falls after all of them, before the last transaction commits, a purge's own included
    // (decision 79). Seed 2490: B creates a project and expunges it, the sites settle, and A expunges it again; B pulls from A one change at a time and is told to stop
    // after two. The batch is A's purge alone: B stops before its transaction commits, so the purge is not stored and B's cursor of A's stream does not move. The model
    // committed the purge as a transaction of its own and only then looked for the end of the batch.
    [RuleFact("X-4", "D-7")]
    public async Task M74_a_stopped_pull_whose_batch_is_a_purge_alone_keeps_nothing_of_it()
    {
        await using var w = await ModelWorld();
        var project = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "p14", "OPS"))).Value;
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(project), "reason 21"));
        await w.Settle();
        var again = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(project), "reason 23"));
        var purge = again.Changes[0]; // the project's purge; the expunge's audit event follows it.
        var cursorBefore = (await w.Replication(w.B)).Cursors[purge.Coordinates.Stream];

        var pulled = await w.Pull(w.B, w.A, new PullSelection.Everything(), p => p with { BatchSize = 1, StopAfterApplying = 2 });

        pulled.AssertExchange(ExchangeResult.PullerStopped);
        await w.StartInstance(w.B);
        Assert.Null(await w.StoredChange(w.B, purge));
        Assert.Equal(cursorBefore, (await w.Replication(w.B)).Cursors[purge.Coordinates.Stream]);
    }

    // The plain case: a batch whose purge is followed by another change of the stream, the expunge's audit event, with the count at two. The stop falls after the audit
    // event, before its transaction commits; the purge was committed on its own before it (X-4, decision 59): the purge is kept and the audit event is not.
    [RuleFact("X-4", "D-7")]
    public async Task M74_a_purge_with_more_of_the_batch_after_it_is_committed_before_the_stop()
    {
        await using var w = await ModelWorld();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p14", "OPS"))).Value;
        await w.Settle();
        var expunge = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(project), "reason"));
        AssertSetup(expunge.Changes.Count == 2, "the expunge to log its purge and then its audit event");
        var (purge, audit) = (expunge.Changes[0], expunge.Changes[1]);

        (await w.Pull(w.B, w.A, new PullSelection.Everything(), p => p with { StopAfterApplying = 2 })).AssertExchange(ExchangeResult.PullerStopped);
        await w.StartInstance(w.B);

        Assert.NotNull(await w.StoredChange(w.B, purge));
        Assert.Null(await w.StoredChange(w.B, audit));
    }

    // ---- M75: N-2 (decision 79), the kind of a directory principal created at both sites ---------------------------------------------------------

    // N-2: "When two sites create one such row, a field that is a register merges as a register (R-1), and every other field of the creation follows the creation from
    // the lowest site id". Seed 2466: one directory principal (one external identifier) is created at A as a user and then at B, the lower site, as a group; the sites
    // settle. Both keep B's kind, and A's creation, received at B, alters nothing there and is superseded. The model folded the creations in HLC order and kept the
    // first one's kind, A's.
    [RuleFact("N-2", "N-3", "D-7")]
    public async Task M75_the_kind_of_a_directory_principal_created_at_both_sites_follows_the_lowest_site()
    {
        await using var w = await ModelWorld(lowerSite: "B");
        var atA = await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.DirectoryUser("idp", "realm", "ext0", "Sam")));
        var atB = await w.ActAssertCommitted(new CreatePrincipal(w.B, w.Admin, new PrincipalSpec.DirectoryGroup("idp", "realm", "ext0", "Sam")));
        AssertSetup(atA.Value == atB.Value, "one row for the one external identifier");

        var settled = await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(PrincipalKind.Group, (await w.Registers(site)).Principals[atA.Value.Id].Kind);
        }

        var creationAtA = Assert.Single(atA.Changes);
        var received = settled.Where(r => r.Puller == w.B).SelectMany(r => r.Delivered).Single(d => d.Change.Id == creationAtA.Id);
        Assert.Equal(DispositionKind.Superseded, received.Disposition?.Kind);
    }

    // The plain case, the other way round: the lower site, A, creates the user first. Both keep A's kind, as they did before the change.
    [RuleFact("N-2", "N-3")]
    public async Task M75_the_lower_sites_kind_stands_when_its_creation_comes_first_too()
    {
        await using var w = await ModelWorld(lowerSite: "A");
        var atA = await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.DirectoryUser("idp", "realm", "ext0", "Sam")));
        await w.ActAssertCommitted(new CreatePrincipal(w.B, w.Admin, new PrincipalSpec.DirectoryGroup("idp", "realm", "ext0", "Sam")));

        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(PrincipalKind.User, (await w.Registers(site)).Principals[atA.Value.Id].Kind);
        }
    }

    // ---- M76: K-2 (decision 79), completing a restore at an open instance --------------------------------------------------------------------

    // K-2, decision 79: "Nor does the completion of a restore at an instance that is already open: it has nothing to complete, answers that the instance is open, and
    // records nothing." Seed 2076: B, never restored, writes a page; 31 days pass and B is completed; then B is backed up and restored. The completion answers Open with
    // no refusal and stores nothing, so the restored instance starts from the counter B's page stored. The model committed the completion and stored the counter, 31
    // days on.
    [RuleFact("K-2")]
    public async Task M76_completing_an_open_instance_stores_nothing()
    {
        await using var w = await ModelWorld();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        await w.Settle();
        await w.Elapse(NinetyOneDays);
        await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g83", "shape 83"));
        var stored = (await w.Replication(w.B)).Clocks.RunningTime;
        await w.Elapse(ThirtyOneDays);

        var completed = await w.Act(new CompleteRestore(w.B));

        Assert.Equal(RestoreStep.Open, completed.Step);
        Assert.Null(completed.Refusal);
        var backup = await w.TakeBackup(w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true });
        Assert.Equal(TimeSpan.Zero, (await w.Replication(restored.Instance)).Clocks.RunningTime - stored);
    }

    // The plain case: a write 31 days on stores the counter, and the restored instance starts from it.
    [RuleFact("K-2")]
    public async Task M76_a_write_at_an_open_instance_stores_the_counter()
    {
        await using var w = await ModelWorld();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        await w.Settle();
        await w.Elapse(ThirtyOneDays);
        await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page", "text"));
        var stored = (await w.Replication(w.B)).Clocks.RunningTime;

        var backup = await w.TakeBackup(w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true });

        Assert.Equal(TimeSpan.Zero, (await w.Replication(restored.Instance)).Clocks.RunningTime - stored);
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------------------------------------------

    /// <summary>Two sites on the model alone; with <paramref name="lowerSite"/>, that site has the lower site identifier.</summary>
    private static async Task<SpecWorld> ModelWorld(string? lowerSite = null)
    {
        var spec = WorldSpec.TwoSites;
        if (lowerSite is not null)
        {
            spec = spec with
            {
                Sites = new ValueList<SiteSpec>([
                    new SiteSpec("A") { Id = lowerSite == "A" ? SpecWorld.LowSiteId : SpecWorld.HighSiteId },
                    new SiteSpec("B") { Id = lowerSite == "B" ? SpecWorld.LowSiteId : SpecWorld.HighSiteId },
                ]),
            };
        }

        return SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(spec, TestContext.Current.CancellationToken));
    }
}
