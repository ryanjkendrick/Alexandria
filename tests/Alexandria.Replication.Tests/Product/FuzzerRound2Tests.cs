using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// The product's side of the fuzzer's second round of P0-17, by the numbers of its report and the
// lead's rulings (decision 48).
public sealed class FuzzerRound2Tests
{
    // 45 (decision 48): a local write that names an entity the site does not hold is refused as
    // invalid. A creates an embedding space, a project, a chunking configuration and a model profile;
    // before B has pulled them, each write at B that names one is refused: an embedding profile
    // naming the space, a conversation scoped to the project, the active configuration set to the
    // configuration, and a message naming the profile.
    [Theory]
    [InlineData("embedding profile")]
    [InlineData("conversation scope")]
    [InlineData("active configuration")]
    [InlineData("message's profile")]
    public async Task Finding_45_a_local_write_naming_an_entity_the_site_does_not_hold_is_refused(string write)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.B, w.Admin, ConversationKind.Documents))).Value;
        await w.Cut(w.A, w.B);
        var space = (await w.ActAssertCommitted(new CreateEmbeddingSpace(w.A, w.Admin, SpaceSpec))).Value;
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Settings))).Value;
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(w.A, w.Admin, new ModelProfileSpec("Chat", ModelRole.Chat, ModelBackend.Builtin, "chat-model")))).Value;

        var outcome = write switch
        {
            "embedding profile" => (await w.Act(new CreateModelProfile(w.B, w.Admin, new ModelProfileSpec("Embedding", ModelRole.Embedding, ModelBackend.Builtin, SpaceSpec.ModelIdentity) { EmbeddingSpace = space }))).Refusal,
            "conversation scope" => (await w.Act(new CreateConversation(w.B, w.Admin, ConversationKind.Documents) { ProjectScope = new ValueList<EntityRef>([project]) })).Refusal,
            "active configuration" => (await w.Act(new SetGlobalSetting(w.B, w.Admin, SettingKeys.ActiveChunkingConfigurationId, configuration.Id.ToString()))).Refusal,
            _ => (await w.Act(new AddMessage(w.B, w.Admin, conversation, MessageRole.Assistant, "answer") { ModelProfile = profile })).Refusal,
        };

        Assert.Equal(RefusalKind.Invalid, outcome?.Kind);
    }

    // 45 (D-1, decision 48): a message naming a prompt source, a citation, or the page or document one
    // belongs to, that this site neither holds nor has in its purge set is refused as invalid; its
    // twin naming one purged here is accepted, stored as X-5 and X-7 say. A shares a page and a
    // conversation with B and is cut off; B then adds a revision to the shared page and creates a
    // page of its own, which A does not hold, while A expunges a revision of the shared page and a
    // second page whole.
    [Theory]
    [InlineData("prompt source")]
    [InlineData("citation")]
    [InlineData("root")]
    public async Task Finding_45_a_message_naming_what_the_site_neither_holds_nor_has_purged_is_refused_and_its_purged_twin_accepted(string named)
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var shared = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Shared", "Text"))).Value;
        var expunged = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, shared.Page, shared.Revision, "second"))).Value;
        var gone = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Gone", "Text"))).Value;
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        var unheldRevision = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, shared.Page, shared.Revision, "at B"))).Value;
        var unheldPage = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "At B", "Text"))).Value.Page;
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(expunged), "removed"));
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(gone.Page), "removed"));

        var message = new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, "answer");
        var (unheld, purged) = named switch
        {
            "prompt source" => (message with { PromptSources = Drawn(unheldRevision, shared.Page) }, message with { PromptSources = Drawn(expunged, shared.Page) }),
            "citation" => (message with { Citations = Cited(unheldRevision, shared.Page) }, message with { Citations = Cited(expunged, shared.Page) }),

            // A revision this site holds, named as belonging to a page it does not hold; and a revision
            // whose page is purged, gone with it.
            _ => (message with { PromptSources = Drawn(shared.Revision, unheldPage) }, message with { PromptSources = Drawn(gone.Revision, gone.Page) }),
        };

        (await w.Act(unheld)).AssertRefused(RefusalKind.Invalid);
        (await w.Act(purged)).AssertCommitted($"the message naming the purged {named}");
    }

    private static ValueList<PromptSource> Drawn(EntityRef source, EntityRef root) => new([new PromptSource(source, root)]);

    private static ValueList<CitationSpec> Cited(EntityRef source, EntityRef root) =>
        new([new CitationSpec(source, root, new EntityRef(EntityKind.DerivationGeneration, source.Id), 0, "quoted")]);

    // 45 (decision 48, D-1): a replicated creation of an embedding profile that arrives before its
    // space still applies, its reference ineffective until the space arrives. A creates a space; B
    // creates a profile of it. A, restored from a backup taken before the space, replays B's stream
    // first: the profile is applied at A#2, which does not hold the space yet.
    [Fact]
    public async Task Finding_45_a_replicated_profile_arriving_before_its_space_applies()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var space = (await w.ActAssertCommitted(new CreateEmbeddingSpace(w.A, w.Admin, SpaceSpec))).Value;
        await w.Settle();
        var profile = await w.ActAssertCommitted(new CreateModelProfile(w.B, w.Admin, new ModelProfileSpec("Embedding", ModelRole.Embedding, ModelBackend.Builtin, SpaceSpec.ModelIdentity) { EmbeddingSpace = space }));
        await w.Settle();

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup(restored.Step == RestoreStep.Adopted, $"A#2 to stop before its replay ({restored.Step})");
        var a2 = restored.Instance;
        (await w.PullThrough(a2, w.B, profile.Last())).Got(profile.Last()).AssertDisposition(ChangeDisposition.Applied, "B's profile of A's space, at A#2");
        var registers = await w.Registers(a2);
        Assert.True(registers.ModelProfiles.ContainsKey(profile.Value.Id));
        Assert.False(registers.EmbeddingSpaces.ContainsKey(space.Id));
    }

    // 38 (decision 48): the age in OldestHeldBackByPeer is K-2's wall-clock age of the row, from the
    // latest of its creation time, its HLC's physical time and this site's storing. B's clock runs
    // 100 days ahead and A accepts its skew, so A's HLC runs ahead too; apart from B, A writes y.
    // Ten days on, B holds back A's rows stored ten days ago, whose HLCs are still ahead: their age
    // is nothing.
    [Fact]
    public async Task Finding_38_the_held_back_figure_takes_the_latest_of_creation_hlc_and_storing()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        await w.Skew(w.B, TimeSpan.FromDays(100));
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ahead", "Ahead"));
        await w.Pull(w.A, w.B);
        await w.ActAssertCommitted(new AcceptSkew(w.A, w.Admin, w.B));
        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "y", "Y"));
        await w.Elapse(w.A, TimeSpan.FromDays(10));

        var held = (await w.Report(w.A)).OldestHeldBackByPeer;
        Assert.True(held.TryGetValue(siteB, out var age) && age == TimeSpan.Zero, $"K-2: the rows B holds back have HLCs still ahead of A's wall clock, but the figure is {age}.");
    }

    // 34 (decision 48): the SkewAccepted alert names the origin in its Origin, and its Subjects hold
    // that origin's site.
    [Fact]
    public async Task Finding_34_the_skew_accepted_alert_holds_the_origins_site_among_its_subjects()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        await w.Skew(w.B, TimeSpan.FromDays(2));
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ahead", "Ahead"));
        await w.Pull(w.A, w.B);
        await w.ActAssertCommitted(new AcceptSkew(w.A, w.Admin, w.B));

        var alert = Assert.Single((await w.Report(w.A)).AssertAlertActive(AlertKind.SkewAccepted));
        Assert.Equal(siteB, alert.Origin);
        Assert.Contains(new EntityRef(EntityKind.Site, new EntityId(siteB.Value)), alert.Subjects);
    }

    // 33 (decision 48): the changes of a site's initialisation carry no actor, since no principal
    // exists before them. They are A's first transaction, all stamped with one HLC.
    [Fact]
    public async Task Finding_33_the_changes_of_a_sites_initialisation_carry_no_actor()
    {
        await using var w = await SpecWorld.TwoSites();
        var streamA = await w.CurrentStream(w.A);
        var ofA = (await w.Log(w.A)).Changes.Where(c => c.Ref.Coordinates.Stream == streamA).OrderBy(c => c.Ref.Coordinates.Sequence).ToList();
        var initialisation = ofA.Where(c => c.Ref.Hlc == ofA[0].Ref.Hlc).ToList();

        AssertSetup(initialisation.Count > 1, "the initialisation to have logged several changes");
        Assert.All(initialisation, c => Assert.Null(c.Envelope.ActorId));
    }

    // 44 (decision 48): a page orphaned by the purge of its project is still live (P-5) and loses
    // its visibility and its embeddability (X-2, G-5). Apart, A expunges a project while B creates a
    // page in it and publishes its text, embeddable at B while the project stands there; once they
    // settle the page is orphaned at both, its source live and embeddable in no space, while a page
    // in a project that stands is embeddable in the space both serve.
    [Fact]
    public async Task Finding_44_an_orphaned_pages_source_is_live_and_not_embeddable()
    {
        await using var w = await SpecWorld.TwoSites();
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var other = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "other", "Other"))).Value;
        await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("text"));
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(other), "removed"));
        var orphan = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, other, "Orphan", "Text"))).Value;
        await PublishAssertCommitted(w, w.B, orphan.Revision, orphan.Page, d.Configuration, Chunks("orphan text"));
        AssertSetup((await w.Projections(w.B)).Sources[orphan.Revision.Id].EmbeddableIn.Contains(d.Space), "the page to be embeddable at B before it is orphaned");
        await w.Heal(w.A, w.B);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            AssertSetup((await w.Report(site)).Orphaned.Contains(orphan.Page), $"the page to be orphaned at {site}");
            var sources = (await w.Projections(site)).Sources;
            var source = sources[orphan.Revision.Id];
            Assert.True(source.IsLive, $"P-5: the orphaned page's source is live at {site}.");
            Assert.Empty(source.EmbeddableIn);
            Assert.Contains(d.Space, sources[d.Revision.Id].EmbeddableIn);
        }
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
