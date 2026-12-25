using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// Three places where the model departed from the rules, found by the survey of a fresh range of seeds with the generator that varies the fields of P1A-1. Each history is
// made smaller, with a plain case beside it that shows the change is no wider than the rule. These run on the model alone, whichever implementation the run selects.
public sealed class FuzzRange106001ModelTests
{
    // ---- D-7: a creation that arrives again over its own row ------------------------------------------------------------------------------------

    // D-7: "A replay. The row is present with the same origin coordinates: skipped. Only the coordinates are compared. A seed taken while an earlier change in a stream was
    // buffered holds rows that catch-up then replays, and a seeded site has no log to recognise them by." A creates a row keyed by what it belongs to and then writes every
    // register of it again; B holds an earlier label of A's in its buffer. A is seeded from B, and the catch-up brings A's creation again. The row it finds holds no HLC of
    // the creation any more, and the model recorded it as superseded.
    [RuleTheory("D-7", "N-3")]
    [InlineData("LocalCredential")]
    [InlineData("ModelProfileAccess")]
    [InlineData("Setting")]
    [InlineData("ProjectModelPolicy")]
    public async Task D7_a_creation_that_arrives_again_over_its_own_row_is_replayed_though_every_register_was_written_since(string kind)
    {
        await using var w = await ModelWorld();
        var row = await KeyedRow.Create(w, kind);
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Label, OperationKind.Create));
        var label = await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "waits"));
        var creation = await row.Write(w.A, first: true);
        var update = await row.Write(w.A, first: false);
        AssertSetup(creation.Operation == OperationKind.Create && update.Operation == OperationKind.Update, "a creation and then an update of the row");
        await w.Settle();
        (await w.Replication(w.B)).AssertBufferHolds(label.Changes[0], BufferReason.UnknownOperation);
        var seed = await w.ExportSeed(w.B);
        var before = await w.Registers(w.B);

        var a2 = (await w.SeedFrom(seed, w.A)).Instance;
        await w.Pull(a2, w.B);

        Assert.Equal(DispositionKind.Replayed, (await w.Disposition(a2, RefOf(creation)))?.Kind);
        Assert.Equal(DispositionKind.Replayed, (await w.Disposition(a2, RefOf(update)))?.Kind);
        row.AssertSame(before, await w.Registers(a2));
    }

    // D-7, N-2: "An independent creation of a row with a derived identifier ... is not an error and is never rejected: the row's own rule decides"; and "a received creation
    // that changes [the recorded coordinates] and nothing else has altered the row, and is recorded as applied". A and then B create the same row, apart. B's creation,
    // the later, writes the registers at A. A's writes none at B: it is applied where A has the lower identifier, since it then moves the recorded coordinates, and is
    // superseded where it has not. It is a replay at neither.
    [RuleTheory("D-7", "N-2", "N-3")]
    [InlineData("LocalCredential", "A")]
    [InlineData("LocalCredential", "B")]
    [InlineData("ModelProfileAccess", "A")]
    [InlineData("ModelProfileAccess", "B")]
    [InlineData("Setting", "A")]
    [InlineData("Setting", "B")]
    [InlineData("ProjectModelPolicy", "A")]
    [InlineData("ProjectModelPolicy", "B")]
    public async Task D7_a_creation_of_the_same_row_by_the_other_site_is_no_replay_and_no_fault(string kind, string lowerSite)
    {
        await using var w = await ModelWorld(lowerSite);
        var row = await KeyedRow.Create(w, kind);
        var atA = await row.Write(w.A, first: true);
        await w.Elapse(TimeSpan.FromSeconds(1));
        var atB = await row.Write(w.B, first: false);
        AssertSetup(atA.Operation == OperationKind.Create && atB.Operation == OperationKind.Create && atA.Hlc < atB.Hlc, "two creations of the row, B's the later");

        await w.Settle();

        Assert.Equal(DispositionKind.Applied, (await w.Disposition(w.A, RefOf(atB)))?.Kind);
        Assert.Equal(lowerSite == "A" ? DispositionKind.Applied : DispositionKind.Superseded, (await w.Disposition(w.B, RefOf(atA)))?.Kind);
        row.AssertSame(await w.Registers(w.A), await w.Registers(w.B));
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------------------------------------------

    /// <summary>One row of a kind that is keyed by what it belongs to, or by its name (N-2), and two writes that each write every register of it.</summary>
    private sealed record KeyedRow(SpecWorld World, string Kind, EntityRef User, EntityRef Profile, EntityRef Project, EntityRef First, EntityRef Second)
    {
        public static async Task<KeyedRow> Create(SpecWorld w, string kind)
        {
            var user = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("user")))).Value;
            var profile = (await w.ActAssertCommitted(new CreateModelProfile(w.A, w.Admin, new ModelProfileSpec("Chat", ModelRole.Chat, ModelBackend.Builtin, "chat")))).Value;
            var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p", "Project"))).Value;
            var one = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 200, 400, 20)))).Value;
            var two = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 300, 500, 30)))).Value;
            await w.Settle();
            return new KeyedRow(w, kind, user, profile, project, one, two);
        }

        /// <summary>Writes every register of the row at <paramref name="site"/>, to one of two sets of values; the change of the row itself.</summary>
        public async Task<ChangeEnvelope> Write(SiteRef site, bool first)
        {
            var written = Kind switch
            {
                "LocalCredential" => (await World.ActAssertCommitted(new SetCredential(site, World.Admin, User)
                {
                    Password = first ? "a-first-test-value" : "a-second-test-value",
                    IsEnabled = first,
                    IsBreakGlass = !first,
                    MustChangePassword = first,
                    SignInName = first ? "reader" : "writer",
                })).Changes,
                "ModelProfileAccess" => (await World.ActAssertCommitted(new SetPolicy(site, World.Admin, new Policy.ModelProfileAccess(Profile, first)))).Changes,
                "Setting" => (await World.ActAssertCommitted(new SetGlobalSetting(site, World.Admin, SettingKeys.ActiveChunkingConfigurationId, (first ? First : Second).Id.Value.ToString("D")))).Changes,
                "ProjectModelPolicy" => (await World.ActAssertCommitted(new SetPolicy(site, World.Admin, new Policy.ProjectModelPolicy(Project)
                {
                    IsRestricted = first,
                    DefaultProfile = first ? Profile : (EntityRef?)null,
                }))).Changes,
                _ => throw new InvalidOperationException(Kind),
            };
            return (await World.Log(site)).Changes.Single(c => c.Envelope.EntityType.Name == Kind && written.Any(o => o.Id == c.Envelope.Id)).Envelope;
        }

        public void AssertSame(RegisterState expected, RegisterState actual)
        {
            switch (Kind)
            {
                case "LocalCredential":
                    Assert.Equal(expected.Credentials[User.Id], actual.Credentials[User.Id]);
                    break;
                case "ModelProfileAccess":
                    Assert.Equal(expected.ModelProfileAccess[Profile.Id], actual.ModelProfileAccess[Profile.Id]);
                    break;
                case "Setting":
                    Assert.Equal(expected.Settings[SettingKeys.ActiveChunkingConfigurationId], actual.Settings[SettingKeys.ActiveChunkingConfigurationId]);
                    break;
                default:
                    Assert.Equal(expected.ProjectModelPolicies[Project.Id], actual.ProjectModelPolicies[Project.Id]);
                    break;
            }
        }
    }

    private static ChangeRef RefOf(ChangeEnvelope change) => new(change.Id, change.Coordinates, change.Hlc);

    private static async Task<SpecWorld> ModelWorld(string? lowerSite = null)
    {
        var spec = WorldSpec.TwoSites;
        if (lowerSite is not null)
        {
            spec = spec with
            {
                Sites = new ValueList<SiteSpec>([.. spec.Sites.Select(s => s with { Id = s.Name == lowerSite ? SpecWorld.LowSiteId : SpecWorld.HighSiteId })]),
            };
        }

        return SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(spec, TestContext.Current.CancellationToken));
    }
}
