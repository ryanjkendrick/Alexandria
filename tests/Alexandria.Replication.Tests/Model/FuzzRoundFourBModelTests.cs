using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the traces of round four settled, one test for each change, through the
// contract only. Numbers are those of the round-four report. Rule tests: none is attached to a case.
public sealed class FuzzRoundFourBModelTests
{
    // Identifiers that tell the two byte orders apart. As RFC 9562 byte strings (the order of the
    // canonical text) 00000001-... is lower than 00000100-...; read in .NET's in-memory layout, which
    // is little-endian in its first three groups, the first sorts higher than the second.
    private static readonly SiteId TextLower = new(Guid.Parse("00000001-0000-0000-0000-000000000000"));
    private static readonly SiteId TextHigher = new(Guid.Parse("00000100-0000-0000-0000-000000000000"));

    private static async Task<SpecWorld> WorldWhereAIs(bool higher) =>
        await SpecWorld.Create(WorldSpec.TwoSites with
        {
            Sites = new ValueList<SiteSpec>([new SiteSpec("A") { Id = higher ? TextHigher : TextLower }, new SiteSpec("B") { Id = higher ? TextLower : TextHigher }]),
        });

    // ---- 70: identifiers are ordered as RFC 9562 byte strings --------------------------------------

    // Two creations of one policy row carry HLCs equal in time and counter. The one from the site whose
    // identifier is higher in the canonical text is the higher HLC: B's reaches A first and is applied,
    // then A's, the higher, reaches B and is applied too, as it raises the HLC of a register.
    [RuleFact("T-3", "N-2")]
    public async Task F70_two_hlcs_equal_in_time_and_counter_are_ordered_by_the_canonical_text_of_their_site_identifiers()
    {
        await using var w = await WorldWhereAIs(higher: true);
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p", "P"))).Value;
        await w.Settle();
        var fromA = (await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = false }))).Last();
        var fromB = (await w.ActAssertCommitted(new SetPolicy(w.B, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = false }))).Last();
        AssertSetup(fromA.Hlc.PhysicalMilliseconds == fromB.Hlc.PhysicalMilliseconds && fromA.Hlc.Logical == fromB.Hlc.Logical, "the two HLCs to be equal in time and counter");
        Assert.True(fromA.Hlc > fromB.Hlc, "the higher site identifier in the canonical text is the higher HLC");
        (await w.Pull(w.A, w.B)).Got(fromB).AssertDisposition(ChangeDisposition.Applied, "B's creation at A");

        var pulled = await w.Pull(w.B, w.A);

        pulled.Got(fromA).AssertDisposition(ChangeDisposition.Applied, "A's higher creation at B");
    }

    // N-3: two sites create one derived row independently; both end with the coordinates of the lowest
    // site identifier, in the canonical text order.
    [RuleTheory("N-3", "N-2")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task F70_the_lowest_site_identifier_of_n3_is_the_lowest_in_the_canonical_text_order(bool aIsHigher)
    {
        await using var w = await WorldWhereAIs(aIsHigher);
        await w.Settle();
        var lowest = (await w.Replication(aIsHigher ? w.B : w.A)).Site;
        await w.Cut(w.A, w.B);
        var label = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "tag"))).Value;
        await w.ActAssertCommitted(new CreateLabel(w.B, w.Admin, "tag"));
        await w.Heal(w.A, w.B);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(lowest, (await w.Registers(site)).Labels[label.Id].Origin.Origin);
        }
    }

    // ---- 79: X-5, K-3 ----------------------------------------------------------------------------

    // A purge removes the embeddings of what it purges, and each removal is recorded under the purge.
    [RuleFact("X-5", "K-3")]
    public async Task F79_a_purge_removes_the_embedding_rows_of_what_it_purges_and_records_each_removal_under_the_purge()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A);
        var g = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first", "second"));
        await EmbedAssertCommitted(w, w.A, d.Revision, d.Page, g.Value.Generation, d.Space);
        AssertSetup((await w.Derived(w.A)).Embeddings.Count == 2, "two embedding rows before the purge");

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(d.Page), "removed"));

        Assert.Empty((await w.Derived(w.A)).Embeddings);
        var removals = await w.Removals(w.A);
        Assert.Equal(2, removals.Count(r => r.Cause == RemovalKind.Purge && r.PurgedEntity == d.Page && r.Row is { } row && row.Kind == EntityKind.Embedding));
    }

    // ---- 72: K-2 ---------------------------------------------------------------------------------

    // The counter is stored with every transaction the site commits and when its service stops. A
    // backup holds it as last stored: time run without committing anything is not counted after a
    // restore, and what a commit stored is.
    [RuleFact("K-2")]
    public async Task F72_a_backup_holds_the_running_time_counter_as_last_stored_by_a_commit_not_the_running_value()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "x", "X"));
        var stored = (await w.Replication(w.B)).Clocks.RunningTime;
        await w.Elapse(TimeSpan.FromHours(25));
        var running = (await w.Replication(w.B)).Clocks.RunningTime;
        AssertSetup(running - stored == TimeSpan.FromHours(25), "the counter to have run 25 hours since the last commit");
        var uncommitted = await w.TakeBackup(w.B);

        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "y", "Y"));
        var committed = await w.TakeBackup(w.B);

        var first = await w.Restore(new RestoreBackup(uncommitted) { StopBeforeReplay = true, ReplaceInstance = false });
        var second = await w.Restore(new RestoreBackup(committed) { StopBeforeReplay = true, ReplaceInstance = false });

        Assert.Equal(stored, (await w.Replication(first.Instance)).Clocks.RunningTime);
        Assert.True((await w.Replication(second.Instance)).Clocks.RunningTime >= running, "what the later commit stored is counted");
    }

    // ---- 71: the lag of a deregistered site's stream --------------------------------------------------

    [RuleFact("T-7", "K-4")]
    public async Task F71_no_lag_is_reported_for_a_stream_of_a_site_that_is_deregistered()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var streamB = await w.CurrentStream(w.B);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "later", "Later"));
        await w.Handshake(w.A, w.B);
        await w.Elapse(TimeSpan.FromSeconds(5));
        Assert.True((await w.Report(w.A)).Lag.ContainsKey(streamB), "setup: A lags B's stream");

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));

        Assert.DoesNotContain(streamB, (await w.Report(w.A)).Lag.Keys);
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}; the world did not reach the state the test arranged.");
}
