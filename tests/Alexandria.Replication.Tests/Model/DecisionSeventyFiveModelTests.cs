using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the fuzzer's long-run seeds of round eighteen showed and decision 75 settles (items M57 to M59). One test or a small group for each
// item, written from the rule's sentence. These run on the model alone, whichever implementation the run selects.
public sealed class DecisionSeventyFiveModelTests
{
    private const string Reason = "removed";

    // ---- M57: D-7, R-1, the contract on DeliveredChange --------------------------------------------------------------------------------------

    // "Replayed when it is an update whose HLC a field it writes already holds, the same write arriving again (R-1, D-7)" (the contract on DeliveredChange). A writes a row
    // and B holds the write; B is then given a copy of it at other coordinates with the same HLC, which alters nothing. It is recorded as replayed. The model knew the HLCs
    // of some kinds of row and not of these: a project's model policy entry, a profile's access entry and a global setting, and recorded the copy as superseded.
    [RuleTheory("D-7", "R-1")]
    [InlineData("ProjectModelPolicyEntry")]
    [InlineData("ModelProfileAccessEntry")]
    [InlineData("Setting created")]
    [InlineData("Setting updated")]
    public async Task M57_a_copy_of_a_write_whose_hlc_the_row_holds_is_replayed(string kind)
    {
        await using var w = await ModelWorld();
        var write = await WriteAtA(w, kind);
        await w.Settle();
        AssertSetup((await w.Disposition(w.B, write)) is { Kind: DispositionKind.Applied }, "the write applied at B");

        var copy = Assert.Single((await w.DeliverForged(w.B, write, new Forgery.OtherCoordinates())).Delivered);

        Assert.Equal(DispositionKind.Replayed, copy.Disposition?.Kind);
    }

    // The same, for kinds of row the model already read rightly; kept beside the others so that the list of kinds is whole. These pass before the change too.
    [RuleTheory("D-7", "R-1")]
    [InlineData("ProjectMembership")]
    [InlineData("ProjectModelPolicy")]
    [InlineData("ModelProfileAccess")]
    [InlineData("Principal")]
    [InlineData("Page")]
    public async Task M57_a_copy_of_a_write_whose_hlc_the_row_holds_is_replayed_for_the_kinds_already_read(string kind)
    {
        await using var w = await ModelWorld();
        var write = await WriteAtA(w, kind);
        await w.Settle();
        AssertSetup((await w.Disposition(w.B, write)) is { Kind: DispositionKind.Applied }, "the write applied at B");

        var copy = Assert.Single((await w.DeliverForged(w.B, write, new Forgery.OtherCoordinates())).Delivered);

        Assert.Equal(DispositionKind.Replayed, copy.Disposition?.Kind);
    }

    // ---- M58: D-5 (decision 75) -------------------------------------------------------------------------------------------------------------------

    // "A write of the site's own judges nothing in the buffer. Where the site itself creates the row a buffered change waits for, as it can a row with a derived identifier
    // (N-2), the change goes on waiting, and shows as it did, until the next exchange judges the buffer (T-4)" (D-5, decision 75). B writes a membership and then updates it;
    // A is given the update (a copy at other coordinates) before it holds the row, and the update waits for the row. A then writes the same membership itself, creating the
    // row, and then writes something else: the update still waits, shown as waiting for the row. The next exchange, a handshake, judges it: A's own write is the later, so
    // the update is superseded. The model released the update in A's own write's transaction, with no disposition recorded.
    [RuleFact("D-5", "D-1", "N-2")]
    public async Task M58_a_waiting_update_whose_row_the_site_creates_itself_waits_until_the_next_exchange()
    {
        await using var w = await ModelWorld();
        var m = await UpdateWaitingAtA(w);

        await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectMembership(m.Project, m.Principal, ProjectRole.Contributor)));

        AssertSetup((await w.Registers(w.A)).Relations.ContainsKey(m.Row.Id), "A to hold the row it wrote");
        await AssertShownWaitingForRow(w, m);

        await w.ActAssertCommitted(new UpdatePrincipal(w.A, w.Admin, m.Principal) { DisplayName = "renamed" });

        await AssertShownWaitingForRow(w, m);

        await w.Handshake(w.A, w.B);

        Assert.Equal(DispositionKind.Superseded, (await w.Disposition(w.A, m.Update))?.Kind);
        Assert.DoesNotContain((await w.Replication(w.A)).Buffer, e => e.Change.Id == m.Update.Id);
    }

    // The same with A's build lowered, before A's own write, to one that cannot read the update. A's write judges nothing: the update still shows as waiting for the row, and
    // no alert of an unknown change is raised. The next exchange judges it under the build A runs then, which cannot read it: it waits as unknown from then. The model judged
    // it in A's own write's transaction, and showed it as unknown, with the alert, from then.
    [RuleFact("D-5", "D-9", "N-2")]
    public async Task M58_a_waiting_update_whose_row_the_site_creates_itself_under_a_lowered_build_is_judged_at_the_next_exchange()
    {
        await using var w = await ModelWorld();
        var m = await UpdateWaitingAtA(w);
        await w.SetBuild(w.A, Builds.Unknown(EntityKind.ProjectMembership, OperationKind.SetMember));

        await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectMembership(m.Project, m.Principal, ProjectRole.Contributor)));

        AssertSetup((await w.Registers(w.A)).Relations.ContainsKey(m.Row.Id), "A to hold the row it wrote");
        await AssertShownWaitingForRow(w, m);

        await w.Handshake(w.A, w.B);

        Assert.Null(await w.Disposition(w.A, m.Update));
        (await w.Replication(w.A)).AssertBufferHolds(m.Update, BufferReason.UnknownOperation);
        Assert.Contains((await w.Report(w.A)).AssertAlertActive(AlertKind.BufferedUnknown).SelectMany(a => a.Changes), c => c.Id == m.Update.Id);
    }

    // ---- M59: T-4 (decision 75) -----------------------------------------------------------------------------------------------------------------

    // "That is a consequence and not a second check: the skew check reads the change's own physical time and nothing of its stream, so a change that claims a later sequence
    // and an earlier time than one held for skew, which no origin writes, passes it and goes on to the checks that follow" (T-4, decision 75). B expunges a page; its clock
    // is then set an hour ahead and it creates a project. A is given a copy of the creation at other coordinates, which is deferred for skew, and then a copy of the purge at
    // a later sequence of B's stream, with its own earlier HLC and an extra dependency that never arrives. The purge's copy passes the skew check, moves A's clock (T-3), and
    // waits for its missing dependency; the alert of changes deferred for skew does not list it. The model deferred it for skew because an earlier change of its stream was
    // held, did not move the clock, and listed it in the alert.
    [RuleFact("T-4", "T-3", "D-7")]
    public async Task M59_a_change_at_a_later_sequence_than_one_held_for_skew_passes_the_check_on_its_own_time()
    {
        await using var w = await ModelWorld();
        var (_, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var purge = (await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page), Reason))).Changes[0];
        AssertSetup((await w.StoredChange(w.B, purge))?.Envelope.Operation == OperationKind.Purge, "the expunge's first change to be its purge");
        await w.Skew(w.B, TimeSpan.FromHours(1));
        var ahead = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ahead", "ahead"))).Changes[0];
        AssertSetup((await w.Replication(w.A)).LastHlc < purge.Hlc, "A's clock behind the purge");

        var held = Assert.Single((await w.DeliverForged(w.A, ahead, new Forgery.OtherCoordinates())).Delivered);
        held.AssertBuffered(BufferReason.ClockSkew, "the copy of B's write from an hour ahead");
        var never = new EntityRef(EntityKind.Page, new EntityId(Guid.Parse("0193a5c0-0000-7000-8000-000000000075")));
        var copy = Assert.Single((await w.DeliverForged(w.A, purge, new Forgery.ExtraDependency(never))).Delivered);
        AssertSetup(
            copy.Change.Coordinates.Stream == held.Change.Coordinates.Stream && copy.Change.Coordinates.Sequence > held.Change.Coordinates.Sequence && copy.Change.Hlc < held.Change.Hlc,
            "the purge's copy at a later sequence of the stream than the change held for skew, with an earlier time");

        Assert.Equal(BufferReason.MissingDependencies, copy.Buffered);
        Assert.True(copy.MovedClock, "T-3: a change that passed the skew check moves the clock");
        Assert.Equal(purge.Hlc, (await w.Replication(w.A)).LastHlc);
        var entry = (await w.Replication(w.A)).AssertBufferHolds(copy.Change, BufferReason.MissingDependencies);
        Assert.Contains(never, entry.MissingDependencies);
        var deferred = (await w.Report(w.A)).AssertAlertActive(AlertKind.ClockSkewDeferred).SelectMany(a => a.Changes).ToList();
        Assert.Contains(deferred, c => c.Id == held.Change.Id);
        Assert.DoesNotContain(deferred, c => c.Id == copy.Change.Id);
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------------------------------------------

    /// <summary>A write at A of one row of the named kind, and the change of that kind it logs.</summary>
    private static async Task<ChangeRef> WriteAtA(SpecWorld w, string kind)
    {
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(w.A, w.Admin, new ModelProfileSpec("Chat", ModelRole.Chat, ModelBackend.Builtin, "chat")))).Value;
        var principal = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("user")))).Value;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 200, 400, 20)))).Value;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "text"))).Value.Page;
        var (entityKind, written) = kind switch
        {
            "ProjectModelPolicyEntry" => (EntityKind.ProjectModelPolicyEntry, (await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectModelPolicyEntry(project, profile, true)))).Changes),
            "ModelProfileAccessEntry" => (EntityKind.ModelProfileAccessEntry, (await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ModelProfileAccessEntry(profile, principal, true)))).Changes),
            "ProjectMembership" => (EntityKind.ProjectMembership, (await w.ActAssertCommitted(new SetMember(w.A, w.Admin, new Relation.ProjectMembership(project, principal, ProjectRole.Viewer)))).Changes),
            "Setting created" => (EntityKind.Setting, await Setting(configuration)),
            "Setting updated" => (EntityKind.Setting, await SettingTwice(configuration)),
            "ProjectModelPolicy" => (EntityKind.ProjectModelPolicy, (await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = true }))).Changes),
            "ModelProfileAccess" => (EntityKind.ModelProfileAccess, (await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ModelProfileAccess(profile, true)))).Changes),
            "Principal" => (EntityKind.Principal, (await w.ActAssertCommitted(new UpdatePrincipal(w.A, w.Admin, principal) { DisplayName = "renamed" })).Changes),
            "Page" => (EntityKind.Page, (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "renamed" })).Changes),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
        return (await w.Log(w.A)).Changes.Last(c => c.Envelope.EntityType == entityKind && written.Any(o => o.Id == c.Envelope.Id)).Ref;

        async Task<ValueList<ChangeRef>> Setting(EntityRef value) =>
            (await w.ActAssertCommitted(new SetGlobalSetting(w.A, w.Admin, SettingKeys.ActiveChunkingConfigurationId, value.Id.Value.ToString("D")))).Changes;

        async Task<ValueList<ChangeRef>> SettingTwice(EntityRef value)
        {
            var other = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 300, 500, 30)))).Value;
            await Setting(other);
            return await Setting(value);
        }
    }

    /// <summary>
    /// A creates a project and a principal, which B takes. B writes their membership, and then updates it; A is given a copy of the update at other coordinates before it
    /// holds the row, and the copy waits for the row.
    /// </summary>
    private static async Task<WaitingUpdate> UpdateWaitingAtA(SpecWorld w)
    {
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var principal = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("user")))).Value;
        await w.Settle();
        var row = (await w.ActAssertCommitted(new SetMember(w.B, w.Admin, new Relation.ProjectMembership(project, principal, ProjectRole.Viewer)))).Value;
        var updated = await w.ActAssertCommitted(new SetMember(w.B, w.Admin, new Relation.ProjectMembership(project, principal, ProjectRole.Editor)));
        var update = (await w.Log(w.B)).Changes.Last(c => c.Envelope.EntityType == EntityKind.ProjectMembership && updated.Changes.Any(o => o.Id == c.Envelope.Id)).Ref;
        var waiting = Assert.Single((await w.DeliverForged(w.A, update, new Forgery.OtherCoordinates())).Delivered);
        waiting.AssertBuffered(BufferReason.MissingDependencies, "B's update of the membership at A, before the row");
        AssertSetup(!(await w.Registers(w.A)).Relations.ContainsKey(row.Id), "A to hold no row of the membership");
        return new WaitingUpdate(project, principal, row, waiting.Change);
    }

    /// <summary>The update still shows at A as waiting for the row, as it was last judged, and no alert of an unknown change stands for it.</summary>
    private static async Task AssertShownWaitingForRow(SpecWorld w, WaitingUpdate m)
    {
        Assert.Null(await w.Disposition(w.A, m.Update));
        var entry = (await w.Replication(w.A)).AssertBufferHolds(m.Update, BufferReason.MissingDependencies);
        Assert.Equal(m.Row, Assert.Single(entry.MissingDependencies));
        Assert.DoesNotContain((await w.Report(w.A)).Alerts, a => a.Kind == AlertKind.BufferedUnknown && a.IsActive);
    }

    private sealed record WaitingUpdate(EntityRef Project, EntityRef Principal, EntityRef Row, ChangeRef Update);

    /// <summary>Two sites on the model alone.</summary>
    private static async Task<SpecWorld> ModelWorld() =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
}
