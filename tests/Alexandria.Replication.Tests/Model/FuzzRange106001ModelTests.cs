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

    // ---- K-1, X-3: a report from an instance of the peer that is not its current one --------------------------------------------------------------

    // K-1: "A site keeps for each peer the last report made by the incarnation it knows as that peer's current one, once it has merged what the request says of incarnations:
    // a report from any other instance is not kept and replaces nothing", and X-3 says the same "for the rule version in a pull request". B is backed up before it has
    // heard anything of A's versions; A is restored beside itself (A#2), of which B learns, and then A#1 from B. B is put back, and A#1 pulls again: its own request says that
    // A#2 is the current instance. The model stored the versions before it merged that.
    [RuleFact("K-1", "X-3")]
    public async Task K1_the_rule_version_in_the_request_that_shows_its_sender_to_be_an_older_instance_is_not_kept()
    {
        await using var w = await ModelWorld();
        var siteA = (await w.Replication(w.A)).Site;
        var ofB = await w.TakeBackup(w.B);
        await w.Settle();
        var a2 = await RestoredBeside(w, w.A);
        await LearnOf(w, a2);
        await w.PutBack(ofB);
        AssertSetup((await w.Replication(w.B)).PeerOf(siteA)!.ReportedRules is null, "B, put back, to have heard nothing of A's versions");

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);

        Assert.Null((await w.Replication(w.B)).PeerOf(siteA)!.ReportedRules);

        // The current instance's own request is a report.
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(SiteBuild.Current.Rules, (await w.Replication(w.B)).PeerOf(siteA)!.ReportedRules);
    }

    // The same where B holds a report: the older instance's "replaces nothing". A#1 runs a later rule version when it pulls B again.
    [RuleFact("K-1", "X-3")]
    public async Task K1_the_rule_version_of_an_older_instance_replaces_nothing()
    {
        await using var w = await ModelWorld();
        var siteA = (await w.Replication(w.A)).Site;
        await w.Settle();
        var ofB = await w.TakeBackup(w.B);
        var a2 = await RestoredBeside(w, w.A);
        await LearnOf(w, a2);
        await w.PutBack(ofB);
        AssertSetup((await w.Replication(w.B)).PeerOf(siteA)!.ReportedRules == SiteBuild.Current.Rules, "B, put back, to hold A's versions as they were");
        await w.SetBuild(w.A, Builds.Rules(2, 1));

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);

        Assert.Equal(SiteBuild.Current.Rules, (await w.Replication(w.B)).PeerOf(siteA)!.ReportedRules);
    }

    // P-9: "A request or an answer refused for the rule version records the peer's rule versions, so that this alert can stand ... A request from an old instance of the peer
    // is refused the same and records none (K-2)." B's build no longer takes A's version. A, its site's only instance, is refused and its versions are recorded.
    [RuleFact("P-9", "K-1")]
    public async Task P9_a_request_refused_for_its_rule_version_records_the_versions_of_the_current_instance()
    {
        await using var w = await ModelWorld();
        var siteA = (await w.Replication(w.A)).Site;
        AssertSetup((await w.Replication(w.B)).PeerOf(siteA)!.ReportedRules is null, "B to have heard nothing of A's versions");
        await w.SetBuild(w.B, Builds.Rules(2, 2));

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedRuleVersion);

        Assert.Equal(SiteBuild.Current.Rules, (await w.Replication(w.B)).PeerOf(siteA)!.ReportedRules);
        Assert.Contains((await w.Report(w.B)).AssertAlertActive(AlertKind.PeerBelowMinimumRuleVersion), a => a.Origin == siteA);
    }

    // The other half of the sentence: B knows A#2 as A's current instance and holds its report; A#1's request is refused the same, and its versions are not recorded.
    [RuleFact("P-9", "K-1", "K-2")]
    public async Task P9_a_refused_request_of_an_instance_known_as_older_records_no_versions()
    {
        await using var w = await ModelWorld();
        var siteA = (await w.Replication(w.A)).Site;
        await w.Settle();
        var a2 = await RestoredBeside(w, w.A);
        await w.SetBuild(a2, Builds.Rules(3, 1));
        await w.Pull(a2, w.B);
        AssertSetup((await w.Replication(w.B)).PeerOf(siteA)!.ReportedRules == Builds.Rules(3, 1).Rules, "B to hold A#2's versions");
        await w.SetBuild(w.B, Builds.Rules(3, 3));

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedRuleVersion);

        Assert.Equal(Builds.Rules(3, 1).Rules, (await w.Replication(w.B)).PeerOf(siteA)!.ReportedRules);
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

    /// <summary>The site of <paramref name="instance"/> restored from a backup taken now, beside that instance, which goes on: the new instance.</summary>
    private static async Task<SiteRef> RestoredBeside(SpecWorld w, SiteRef instance)
    {
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(instance)) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(restored.Step == RestoreStep.Open, "the second instance to open");
        return restored.Instance;
    }

    /// <summary>B learns of <paramref name="current"/> as A's current instance, and A#1 learns it from B.</summary>
    private static async Task LearnOf(SpecWorld w, SiteRef current)
    {
        var incarnation = (await w.CurrentStream(current)).Incarnation;
        await w.Pull(w.B, current);
        await w.Pull(w.A, w.B);
        AssertSetup((await w.Replication(w.A)).Incarnations.Any(i => i.Incarnation == incarnation), "A#1 to know of A#2");
    }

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
