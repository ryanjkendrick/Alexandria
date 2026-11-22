using Alexandria.Core;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.Support.Examples;

// One worked example per group of the specification tests, written as every test should be: a
// case attribute naming the case and the rules it exercises, a name saying what must hold in the
// words of the rule, the world from SpecWorld, the shorthand of the coverage through the support
// helpers, and assertions on observations. They are real tests of their cases and stay on the
// pending list until their cases pass. A group's author adds further tests to the same case.
// The examples of groups before P0-12 assert convergence on registers: projections and their
// recomputation arrive with P0-12.
//
// Cases: C-003 (T-5; group P0-8), C-013 (R-1, R-2; P0-9), C-004 (T-4, T-6; P0-10),
// C-012 (I-8; P0-11), C-029 (P-5; P0-12), C-043 (X-1; P0-13), C-092 (X-1, X-8; P0-14),
// C-038 (G-4; P0-15), C-077 (K-4, I-8; P0-16).
public sealed class ExampleCaseTests
{
    // ---- P0-8 --------------------------------------------------------------------------------

    [CaseFact("C-003", "T-5")]
    public async Task C003_a_wall_clock_that_jumps_thirty_days_ahead_while_running_refuses_the_write()
    {
        await using var w = await SpecWorld.TwoSites();
        var logBefore = await w.Log(w.A);
        var lastHlcBefore = (await w.Replication(w.A)).LastHlc;

        await w.Clock(w.A, new ClockStep.JumpWallClock(TimeSpan.FromDays(30)));
        var outcome = await w.Act(new CreateProject(w.A, w.Admin, "after", "After the jump"));

        outcome.AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockJumped);
        (await w.Report(w.A)).AssertAlertActive(AlertKind.ClockJumped);
        Assert.Equal(logBefore, await w.Log(w.A));
        Assert.Equal(lastHlcBefore, (await w.Replication(w.A)).LastHlc);
    }

    // ---- P0-9 --------------------------------------------------------------------------------

    [CaseTheory("C-013", "R-1", "R-2")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C013_each_field_keeps_the_write_with_the_higher_hlc_whichever_site_receives_first(bool aPullsFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.Cut(w.A, w.B);

        var a = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "a" });
        await w.Elapse(TimeSpan.FromSeconds(1));
        var b = await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Title = "b" });
        var x = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Position = "x" });
        await w.Heal(w.A, w.B);
        if (aPullsFirst)
        {
            await w.Pull(w.A, w.B);
            await w.Pull(w.B, w.A);
        }
        else
        {
            await w.Pull(w.B, w.A);
            await w.Pull(w.A, w.B);
        }

        foreach (var site in new[] { w.A, w.B })
        {
            var registers = (await w.Registers(site)).Pages[page.Id];
            Assert.Equal(new Register<string>("b", b.Hlc!.Value), registers.Title);
            Assert.Equal(new Register<string>("x", x.Hlc!.Value), registers.Position);
        }

        (await w.Disposition(w.B, a.Last())).AssertDisposition(ChangeDisposition.Superseded, "A's older title at B");
        (await w.Disposition(w.B, x.Last())).AssertDisposition(ChangeDisposition.Applied, "A's position at B");
        (await w.Disposition(w.A, b.Last())).AssertDisposition(ChangeDisposition.Applied, "B's title at A");
        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    // ---- P0-10 -------------------------------------------------------------------------------

    [CaseFact("C-004", "T-4", "T-6")]
    public async Task C004_the_override_applies_a_deferred_stream_unaltered_and_the_origin_then_accepts_the_receivers_writes()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();

        await w.Skew(w.A, TimeSpan.FromHours(1));
        var a = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "from the fast site" });
        (await w.Pull(w.B, w.A)).Got(a.Last()).AssertBuffered(BufferReason.ClockSkew, "A's write at B");

        await w.ActAssertCommitted(new AcceptSkew(w.B, w.Admin, w.A));

        (await w.Disposition(w.B, a.Last())).AssertDisposition(ChangeDisposition.Applied, "A's deferred write at B");
        Assert.Equal(new Register<string>("from the fast site", a.Hlc!.Value), (await w.Registers(w.B)).Pages[page.Id].Title);
        Assert.True((await w.Replication(w.B)).LastHlc >= a.Hlc, "T-6: the override advances the receiver's HLC to the changes it applies.");
        (await w.Report(w.B)).AssertAlertActive(AlertKind.SkewAccepted);
        Assert.Contains((await w.Registers(w.B)).AuditEvents.Values, e => e.Action == AuditActions.SkewAccepted);

        var b = await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Title = "from the receiver" });
        (await w.Pull(w.A, w.B)).Got(b.Last()).AssertDisposition(ChangeDisposition.Applied, "B's write at A");
        (await w.Replication(w.A)).AssertBufferEmpty();
    }

    // ---- P0-11 -------------------------------------------------------------------------------

    [CaseFact("C-012", "I-8")]
    public async Task C012_an_instance_that_learns_its_incarnation_is_retired_fences_itself_and_its_earlier_write_reaches_the_peer()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var backup = await w.TakeBackup(w.A);

        await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false });
        var x = await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "written before it learns" });
        var reports = await w.Settle();

        Assert.Contains(reports, r => r.ResponderFenced || r.PullerFenced);
        Assert.Equal(ReadOnlyReason.IncarnationRetired, (await w.Replication(w.A)).ReadOnly);
        (await w.Report(w.A)).AssertAlertActive(AlertKind.SelfFenced);
        (await w.Disposition(w.B, x.Last())).AssertDisposition(ChangeDisposition.Applied, "the stale instance's write at B");
        (await w.Act(new UpdatePage(w.A, w.Admin, page) { Title = "after it fenced itself" }))
            .AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.IncarnationRetired);
    }

    // ---- P0-12 -------------------------------------------------------------------------------

    [CaseFact("C-029", "P-5")]
    public async Task C029_a_reorder_concurrent_with_a_delete_leaves_the_page_deleted_at_both_sites()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.Cut(w.A, w.B);

        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var reorder = await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Position = "z" });
        await w.Heal(w.A, w.B);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.True((await w.Projections(site)).Content[page.Id].IsDeleted, $"P-5: metadata never affects liveness, so the page stays deleted at {site}.");
            Assert.Equal(new Register<string>("z", reorder.Hlc!.Value), (await w.Registers(site)).Pages[page.Id].Position);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- P0-13 -------------------------------------------------------------------------------

    [CaseFact("C-043", "X-1")]
    public async Task C043_a_page_purged_at_both_sites_ends_with_one_purge_row_with_the_lower_hlc_at_both()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.Cut(w.A, w.B);

        var a = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "shared by mistake"));
        var b = await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(page), "shared by mistake"));
        await w.Heal(w.A, w.B);
        await w.Settle();

        var purgeA = a.Changes[0];
        var purgeB = b.Changes[0];
        var lower = purgeA.Hlc < purgeB.Hlc ? purgeA : purgeB;
        var rowAtA = (await w.Registers(w.A)).PurgeSet[page.Id];
        Assert.Equal(rowAtA, (await w.Registers(w.B)).PurgeSet[page.Id]);
        Assert.Equal(lower.Hlc, rowAtA.PurgedHlc);
        Assert.Equal(lower.Coordinates, rowAtA.Origin);
        (await w.Disposition(w.A, purgeB)).AssertDisposition(ChangeDisposition.Merged, "B's purge at A");
        (await w.Disposition(w.B, purgeA)).AssertDisposition(ChangeDisposition.Merged, "A's purge at B");
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- P0-14 -------------------------------------------------------------------------------

    [CaseTheory("C-092", "X-1", "X-8")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task C092_an_owners_delete_and_an_expunge_of_one_conversation_end_as_one_expunged_row_with_the_lower_hlc(bool ownerFirst)
    {
        await using var w = await SpecWorld.TwoSites();
        var owner = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("Owner")))).Value;
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, owner, ConversationKind.Documents))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);

        ChangeRef ownerPurge;
        ChangeRef expungePurge;
        if (ownerFirst)
        {
            ownerPurge = (await w.ActAssertCommitted(new DeleteConversation(w.A, owner, conversation))).Changes[0];
            await w.Elapse(TimeSpan.FromSeconds(1));
            expungePurge = (await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(conversation), "reported"))).Changes[0];
        }
        else
        {
            expungePurge = (await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(conversation), "reported"))).Changes[0];
            await w.Elapse(TimeSpan.FromSeconds(1));
            ownerPurge = (await w.ActAssertCommitted(new DeleteConversation(w.A, owner, conversation))).Changes[0];
        }

        await w.Heal(w.A, w.B);
        await w.Settle();

        var row = (await w.Registers(w.A)).PurgeSet[conversation.Id];
        Assert.Equal(row, (await w.Registers(w.B)).PurgeSet[conversation.Id]);
        Assert.True(row.Expunged, "X-1: Expunged is set once any purge of the entity was an expunge.");
        Assert.Equal((ownerFirst ? ownerPurge : expungePurge).Hlc, row.PurgedHlc);
        Assert.Equal(ownerFirst ? PurgeReason.OwnerDelete : PurgeReason.Expunge, row.Reason);
        Assert.Equal(ownerFirst ? (EntityId?)null : w.Admin.Id, row.ActorId);
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- P0-15 -------------------------------------------------------------------------------

    [CaseTheory("C-038", "G-4")]
    [InlineData("A")]
    [InlineData("B")]
    public async Task C038_the_vectors_from_the_sources_origin_win_at_both_sites_whichever_site_has_the_lower_identifier(string lowerSite)
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier(lowerSite);
        var space = (await w.ActAssertCommitted(new CreateEmbeddingSpace(
            w.A, w.Admin, new EmbeddingSpaceSpec(ModelBackend.Builtin, "model-file-hash", "settings", 4)))).Value;
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(
            w.A, w.Admin, new ModelProfileSpec("Embedding", ModelRole.Embedding, ModelBackend.Builtin, "model-file-hash") { EmbeddingSpace = space }))).Value;
        var configuration = (await w.ActAssertCommitted(new CreateChunkingConfiguration(
            w.A, w.Admin, new ChunkingSettings("words", 200, 400, 20)))).Value;
        await w.ActAssertCommitted(new SetGlobalSetting(w.A, w.Admin, SettingKeys.ActiveChunkingConfigurationId, configuration.Id.ToString()));
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "docs", "Documentation"))).Value;
        var created = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"))).Value;
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var generation = (await w.ActAssertCommitted(new PublishGeneration(
            w.A, w.Jobs, created.Revision, created.Page, 1, 1, configuration, new ValueList<string>(["first", "second"])))).Value.Generation;
        await w.Settle();
        await w.Cut(w.A, w.B);

        var fromA = await w.ActAssertCommitted(new PublishEmbeddings(w.A, w.Jobs, created.Revision, created.Page, generation, space) { VectorSeed = 1 });
        var fromB = await w.ActAssertCommitted(new PublishEmbeddings(w.B, w.Jobs, created.Revision, created.Page, generation, space) { VectorSeed = 2 });
        await w.Heal(w.A, w.B);
        await w.Settle();

        var siteA = (await w.Replication(w.A)).Site;
        var vectorsAtA = (await w.Derived(w.A)).Embeddings.Values.Where(e => e.Space == space).ToList();
        var vectorsAtB = (await w.Derived(w.B)).Embeddings.Values.Where(e => e.Space == space).ToList();
        Assert.NotEmpty(vectorsAtA);
        Assert.All(vectorsAtA, e => Assert.Equal(siteA, e.OriginSiteId));
        Assert.All(vectorsAtA, e => Assert.Equal(fromA.Last().Coordinates, e.Origin));
        Assert.Equal(vectorsAtA, vectorsAtB);
        (await w.Disposition(w.B, fromA.Last())).AssertDisposition(ChangeDisposition.Applied, "A's set at B");
        (await w.Disposition(w.A, fromB.Last())).AssertDisposition(ChangeDisposition.Superseded, "B's set at A");
        await w.AssertFreshOk(w.A, w.B);
    }

    // ---- P0-16 -------------------------------------------------------------------------------

    [CaseFact("C-077", "K-4", "I-8")]
    public async Task C077_a_deregistered_peer_that_keeps_running_is_refused_fences_itself_and_alerts()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedDeregistered);

        Assert.Equal(ReadOnlyReason.DeregisteredByPeer, (await w.Replication(w.B)).ReadOnly);
        (await w.Report(w.B)).AssertAlertActive(AlertKind.DeregisteredByPeer);
        (await w.Act(new CreateProject(w.B, w.Admin, "late", "Late")))
            .AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.DeregisteredByPeer);
    }
}
