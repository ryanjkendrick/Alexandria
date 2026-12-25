using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the fourteenth round of the fuzzer of P0-17 showed wrong, one test for each, through the contract. The histories are the fuzzer's own (reduced) where
// the contract can express them, or a shorter way to the same state; the trace each stands for is named at each test. Most run against whichever implementation the run selects.
// The one marked "the model only" builds its world on the reference model whatever the run selects: the contract cannot reach its state, which a hook of the reference model's
// provider sets.
public sealed class FuzzRoundFourteenModelTests
{
    private static readonly TimeSpan Jump = TimeSpan.FromHours(1);

    // ---- M1, q14r1-75: the contract on WriteOutcome.Hlc, X-7 ----------------------------------------------------------------

    // An expunge of a project and its three pages at A races a jump of A's wall clock (T-5), which makes A refuse writes. An expunge stopped part-way is refused with the
    // refusal that stopped it and reports the purges it committed; as any refused write, its outcome shows no HLC, though each change it committed keeps its own on its
    // ChangeRef. The trace stopped the expunge by a fence learned in a pull (I-8); the jump stops it the same way and is shorter to set up.
    [RuleFact("X-7", "X-4", "T-5")]
    public async Task M1_an_expunge_that_stops_after_some_purges_shows_no_hlc()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var partial = 0;

        await w.Race<WriteOutcome<ExpungeResult>, Done>(
            "an expunge of a project and its pages at A against a jump of A's wall clock",
            async (world, repetition) =>
            {
                if (repetition > 0)
                {
                    await world.Clock(world.A, new ClockStep.JumpWallClock(-Jump));
                }

                var project = (await world.ActAssertCommitted(new CreateProject(world.A, world.Admin, $"race{repetition}", "Race"))).Value;
                for (var i = 0; i < 3; i++)
                {
                    await world.ActAssertCommitted(new CreatePage(world.A, world.Admin, project, $"Page {i}", "text"));
                }

                return new RacePair<WriteOutcome<ExpungeResult>, Done>(
                    new Expunge(world.A, world.Admin, ExpungeTarget.Of(project), "removed"),
                    new ChangeClock(world.A, new ClockStep.JumpWallClock(Jump)));
            },
            (_, run) =>
            {
                if (run.First.IsCommitted)
                {
                    Assert.NotNull(run.First.Hlc);
                    return Task.CompletedTask;
                }

                Assert.Equal(RefusalKind.ReadOnly, run.First.Refusal!.Kind);
                Assert.Null(run.First.Hlc);
                if (run.First.Changes.Count > 0)
                {
                    partial++;
                }

                return Task.CompletedTask;
            },
            repetitions: 24);

        Assert.True(partial > 0, "The race stopped no expunge part-way, so this run did not exercise the rule.");
    }

    // ---- M2, q14r1-77: X-7 ---------------------------------------------------------------------------------------------------------

    // An expunge of one page at A races a jump of A's wall clock. The audit event is a write of its own after the purges (X-7), so the site can begin to refuse writes between
    // the purge and it: the expunge then stops with that refusal, reports the purge it committed, and writes no audit event. The model wrote the audit event there whatever the
    // site then accepted, so with one target it never stopped after its purge; this race shows the outcome can now be produced.
    [RuleFact("X-7", "X-4", "T-5")]
    public async Task M2_an_expunge_can_stop_between_its_last_purge_and_its_audit_event_and_writes_none()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var prepared = new Dictionary<int, EntityRef>();
        var stoppedBeforeAudit = 0;

        await w.Race<WriteOutcome<ExpungeResult>, Done>(
            "an expunge of one page at A against a jump of A's wall clock",
            async (world, repetition) =>
            {
                if (repetition > 0)
                {
                    await world.Clock(world.A, new ClockStep.JumpWallClock(-Jump));
                }

                var (_, page, _) = await world.CreateProjectWithPageAssertCommitted(world.A, $"race{repetition}");
                prepared[repetition] = page;
                return new RacePair<WriteOutcome<ExpungeResult>, Done>(
                    new Expunge(world.A, world.Admin, ExpungeTarget.Of(page), "removed"),
                    new ChangeClock(world.A, new ClockStep.JumpWallClock(Jump)));
            },
            async (world, run) =>
            {
                var page = prepared[run.Repetition];
                var audited = (await world.Registers(world.A)).AuditEvents.Values.Any(e => e.Action == AuditActions.Expunge && e.Target == page);
                if (run.First.IsCommitted)
                {
                    Assert.True(audited, "a committed expunge is audited");
                    return;
                }

                Assert.Equal(RefusalKind.ReadOnly, run.First.Refusal!.Kind);
                Assert.Null(run.First.Hlc);
                Assert.False(audited, "an expunge refused, before or after its purge, writes no audit event");
                if (run.First.Result?.Purged is { Count: 1 } purged)
                {
                    Assert.Equal(page, purged[0]);
                    Assert.Single(run.First.Changes);
                    stoppedBeforeAudit++;
                }
            },
            repetitions: 24);

        Assert.True(stoppedBeforeAudit > 0, "The race never stopped the expunge between its purge and its audit event, so this run did not exercise the rule.");
    }

    // ---- M3, q14r5-93: D-1 ------------------------------------------------------------------------------------------------------

    // A global setting is created at A and updated at B. A, restored from a backup taken before the creation, pulls B's stream up to the update before it holds the creation
    // (in the trace, the update was in a newer incarnation's stream, earlier in identifier order). The row an update writes is required without being listed (D-1): the update
    // waits for the setting, named missing, and is applied when the creation arrives. The model applied it at once, and the creation was then superseded; the same gap held for
    // a project's model policy and a profile's access row, and for no other entity type.
    [RuleFact("D-1", "D-5", "D-7")]
    public async Task M3_an_update_of_a_setting_received_before_its_creation_waits_for_the_row()
    {
        await using var w = await SpecWorld.TwoSites();
        var first = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 200, 400, 20)))).Value;
        var second = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 300, 500, 30)))).Value;
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var created = (await w.ActAssertCommitted(new SetGlobalSetting(w.A, w.Admin, SettingKeys.ActiveChunkingConfigurationId, first.Id.Value.ToString("D")))).Changes.Single();
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        var updated = (await w.ActAssertCommitted(new SetGlobalSetting(w.B, w.Admin, SettingKeys.ActiveChunkingConfigurationId, second.Id.Value.ToString("D")))).Changes.Single();
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;
        AssertSetup(!(await w.Registers(a2)).Settings.ContainsKey(SettingKeys.ActiveChunkingConfigurationId), "A#2 to hold no setting row");

        (await w.PullInOrder(a2, w.B, updated)).Got(updated).AssertBuffered(BufferReason.MissingDependencies, "B's update of the setting");

        var entry = (await w.Replication(a2)).AssertBufferHolds(updated, BufferReason.MissingDependencies);
        Assert.Contains(entry.MissingDependencies, d => d.Kind == EntityKind.Setting);

        var pulled = await w.Pull(a2, w.B);

        Assert.Equal(DispositionKind.Applied, pulled.Got(created)?.Disposition?.Kind);
        Assert.Equal(DispositionKind.Applied, pulled.FromBufferOf(updated)?.Disposition?.Kind);
        Assert.Equal(second.Id.Value.ToString("D"), (await w.Registers(a2)).Settings[SettingKeys.ActiveChunkingConfigurationId].Value);
    }

    // l37 (round fourteen, second set) is M3's shape for a profile's access row. A has the lower identifier. B creates the access row of A's profile and A, having pulled
    // it, updates it. B, restored from a backup taken before the creation, pulls A's update before the creation, which its old incarnation's stream brings later: the update
    // waits for the row (D-1), the creation is applied, and the update leaves the buffer applied. Before M3 the update applied at once and the creation was superseded.
    [RuleFact("D-1", "D-5", "D-7")]
    public async Task L37_an_update_of_a_profiles_access_row_received_before_its_creation_waits_for_the_row()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("A");
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(w.A, w.Admin, new ModelProfileSpec("Chat", ModelRole.Chat, ModelBackend.Builtin, "chat")))).Value;
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new SetPolicy(w.B, w.Admin, new Policy.ModelProfileAccess(profile, true)));
        var created = (await w.Log(w.B)).Changes.Last(c => c.Envelope.EntityType == EntityKind.ModelProfileAccess && c.Envelope.Operation == OperationKind.Create).Ref;
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ModelProfileAccess(profile, false)));
        var updated = (await w.Log(w.A)).Changes.Last(c => c.Envelope.EntityType == EntityKind.ModelProfileAccess && c.Envelope.Operation == OperationKind.Update).Ref;
        var b2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;
        AssertSetup(!(await w.Registers(b2)).ModelProfileAccess.ContainsKey(profile.Id), "B#2 to hold no access row");

        (await w.PullInOrder(b2, w.A, updated)).Got(updated).AssertBuffered(BufferReason.MissingDependencies, "A's update of the access row");

        var pulled = await w.Pull(b2, w.A);

        Assert.Equal(DispositionKind.Applied, pulled.Got(created)?.Disposition?.Kind);
        Assert.Equal(DispositionKind.Applied, pulled.FromBufferOf(updated)?.Disposition?.Kind);
        Assert.False((await w.Registers(b2)).ModelProfileAccess[profile.Id].IsRestricted.Value);
    }

    // ---- M4, F-91d: T-5, T-6 (the model only) -----------------------------------------------------------------------------------

    // A runs an hour ahead; B holds A's update deferred for skew (T-4). The override of T-6 advances B's HLC to every change it passes and stamps its audit event after them. A
    // change at the largest logical counter of its millisecond leaves no stamp above it in that millisecond: the override is refused read-only (T-5), passes nothing, and the
    // change stays deferred. The model threw while stamping. The contract has no forgery at that counter, so the deferred change's HLC is set to it through a hook of the
    // reference model's provider. Once B's wall clock has passed that millisecond the override commits.
    [RuleFact("T-5", "T-6", "T-4")]
    public async Task M4_a_skew_override_that_cannot_stamp_is_refused_read_only_and_passes_nothing()
    {
        var databases = new DatabaseKeepingProvider();
        await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), databases).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.Skew(w.A, Jump);
        var x = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "x" })).Changes.Last();
        (await w.Pull(w.B, w.A)).Got(x).AssertBuffered(BufferReason.ClockSkew, "A's update at B, an hour ahead");
        AssertSetup(databases.Databases.Sum(ReferenceDatabaseProvider.SetDeferredAtLargestCounter) == 1, "one change deferred for skew, set at the largest logical counter");

        (await w.Act(new AcceptSkew(w.B, w.Admin, w.A))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.LogicalCounterExhausted);

        (await w.Replication(w.B)).AssertBufferHolds(x, BufferReason.ClockSkew);
        Assert.Null((await w.Registers(w.B)).AuditEvents.Values.FirstOrDefault(e => e.Action == AuditActions.SkewAccepted));

        await w.Elapse(w.B, Jump + TimeSpan.FromSeconds(1));

        Assert.NotEmpty((await w.ActAssertCommitted(new AcceptSkew(w.B, w.Admin, w.A))).Changes);
        Assert.Null((await w.Replication(w.B)).BufferEntryOf(x));
    }

    // ---- M5, q14c-36: X-8, K-1 --------------------------------------------------------------------------------------------------

    // A conversation of the administrator at B; the sites settle; at A an expunge of the administrator's conversations limited to a period from now purges nothing. Half a year
    // later, the sites settled, A prunes its change log (K-1), the request's audit event among what it prunes. A message is written at A in the conversation, within the
    // period: after the pruning (the trace), or before it, so that its change is pruned too. A flag is computed from the rows and audit events the site holds (X-8): the
    // conversation is flagged for the request at A, and at a site seeded from A afterwards, which holds those rows and no change that wrote them. The model read the request,
    // and the times of the messages, from its log, so pruning, or a seed, took the flag away.
    [RuleTheory("X-8", "K-1")]
    [InlineData("message after the pruning")]
    [InlineData("message pruned with the request")]
    [InlineData("seeded from A after the pruning")]
    public async Task M5_a_flag_for_a_further_request_is_read_from_the_rows_held_after_pruning_and_in_a_seed(string variant)
    {
        await using var w = await SpecWorld.TwoSites();
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.B, w.Admin, ConversationKind.General))).Value;
        await w.Settle();
        var now = (await w.Replication(w.A)).Clocks.WallClock;
        var expunge = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, new ExpungeTarget.ConversationsOf(w.Admin) { ActiveFrom = now }, "reason 36"));
        AssertSetup(expunge.Value.Purged.Count == 0, "the request to purge nothing");
        var request = (await w.Registers(w.A)).AuditEvents.Values.Single(e => e.Action == AuditActions.ConversationsOfExpunged).AuditEvent;
        var messageAfter = variant == "message after the pruning";
        var message = messageAfter ? null : await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.User, "within the period"));
        for (var i = 0; i < 2; i++)
        {
            await w.Elapse(TimeSpan.FromDays(91));
            await w.Settle();
        }

        var pruned = (await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned;
        AssertSetup(expunge.Changes.All(c => pruned.Any(p => p.Id == c.Id)), "A to prune the request's change");
        AssertSetup(message is null || message.Changes.All(c => pruned.Any(p => p.Id == c.Id)), "A to prune the message's change");

        if (messageAfter)
        {
            await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.User, "within the period"));
        }

        var site = w.A;
        if (variant == "seeded from A after the pruning")
        {
            site = (await w.SeedFrom(w.A, w.B)).Instance;
        }

        Assert.Contains(new FlaggedConversation(conversation, request), (await w.Report(site)).ConversationsFlaggedForFurtherRequest);
    }

    // Found while looking, under M5, for what else the model read from its log that it holds in its rows. An attachment's purge scope is the attachment and its page (X-9),
    // so a delete or restore of an attachment whose page is purged is refused as purged and names the page (X-2, case C-094). The model read the page from the change that
    // created the attachment; once pruning (K-1) had taken that change, the stub the page's purge left of it, the write was refused as invalid instead. What the site
    // recorded when the page's purge removed the attachment's row (X-6) names the page.
    [RuleTheory("X-9", "X-2", "K-1")]
    [InlineData("delete")]
    [InlineData("restore")]
    public async Task M5_a_write_to_an_attachment_whose_page_is_purged_names_the_page_after_pruning(string write)
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var added = await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "Bytes"));
        var attachment = added.Value;
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed at A"));
        for (var i = 0; i < 2; i++)
        {
            await w.Elapse(TimeSpan.FromDays(91));
            await w.Settle();
        }

        var pruned = (await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned;
        AssertSetup(added.Changes.All(c => pruned.Any(p => p.Id == c.Id)), "A to prune the attachment's creation");

        var outcome = write == "delete" ? await w.Act(new Delete(w.A, w.Admin, attachment)) : await w.Act(new Restore(w.A, w.Admin, attachment));

        Assert.Equal(page, outcome.AssertRefused(RefusalKind.Purged).Entity);
    }

    // ---- M6, l62 and the shapes s5 and s6: the contract on RestoreStep ----------------------------------------------------------

    // A load whose adoption was refused (here as uncorroborated: two hours after the backup or the export, the peer out of reach and the operating system's flag off) shows
    // Replaying in its state, as its report does, at the load and after a completion refused again, until an adoption succeeds; then the state shows the step the completion
    // reports. The model showed no step.
    [RuleTheory("T-5", "I-9", "I-6")]
    [InlineData("restore")]
    [InlineData("seed")]
    public async Task M6_a_load_whose_adoption_was_refused_shows_replaying_until_an_adoption_succeeds(string load)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { Sites = new ValueList<SiteSpec>([new SiteSpec("A"), new SiteSpec("B") { OperatingSystemSynchronised = false }]) });
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"));
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var export = await w.ExportSeed(w.A);
        await w.Elapse(TimeSpan.FromHours(2));
        await w.Cut(w.A, w.B);

        var loaded = load == "seed"
            ? await w.Act(new SeedSite(export, w.B) { StopBeforeReplay = true })
            : await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true, OpenDegradedIfUnreachable = true });
        AssertSetup(loaded.Refusal?.ReadOnlyReason == ReadOnlyReason.ClockUncorroborated && loaded.Step == RestoreStep.Replaying, "the adoption to be refused as uncorroborated");
        var instance = loaded.Instance;

        Assert.Equal(RestoreStep.Replaying, (await w.Replication(instance)).RestoreStep);

        var again = await w.Act(new CompleteRestore(instance));
        AssertSetup(again.Refusal?.ReadOnlyReason == ReadOnlyReason.ClockUncorroborated, "the completion to be refused again");

        Assert.Equal(RestoreStep.Replaying, (await w.Replication(instance)).RestoreStep);

        await w.Heal(w.A, instance);
        var adopted = await w.Act(new CompleteRestore(instance));

        Assert.Null(adopted.Refusal);
        Assert.Equal(adopted.Step, (await w.Replication(instance)).RestoreStep);
    }

    // ---- M7, l59 and c101: K-4 -------------------------------------------------------------------------------------------------------

    // In a world where A holds no row for B (B, seeded from A, holds one for A), B deregisters A; A pulls and is refused as deregistered, fences itself and raises the alert (K-4,
    // "a running site that holds no row for the peer that refuses it fences itself ... as any site does"). B registers A again and A's next pull completes: the fence lifts by
    // the same sentence as at any site, and A writes again. The same after a restore of A pointed at B (c101), completed once the pull has replayed. The model ended the
    // alert and kept the fence where the site held no peer row, so A stayed read-only.
    [RuleTheory("K-4")]
    [InlineData("running")]
    [InlineData("restored")]
    public async Task M7_the_fence_of_a_refusal_as_deregistered_lifts_at_a_site_that_holds_no_row_for_the_peer(string site)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var a = w.A;
        if (site == "restored")
        {
            var backup = await w.TakeBackup(w.A);
            a = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;
        }

        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        (await w.Pull(a, w.B)).AssertExchange(ExchangeResult.RefusedDeregistered);
        if (site == "running")
        {
            AssertSetup((await w.Replication(a)).ReadOnly == ReadOnlyReason.DeregisteredByPeer, "A to be fenced by the refusal");
        }

        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
        (await w.Pull(a, w.B)).AssertExchange(ExchangeResult.Completed);
        if (site == "restored")
        {
            (await w.Pull(a, w.B)).AssertExchange(ExchangeResult.Completed); // I-10 (decision 98): one exchange more once B's row has arrived.
            AssertSetup((await w.Act(new CompleteRestore(a))).Step == RestoreStep.Open, "A#2 to open once its replay has reached its mark");
        }

        Assert.Null((await w.Replication(a)).ReadOnly);
        await w.ActAssertCommitted(new CreateProject(a, w.Admin, "p7", "After"));
    }

    // ---- M8, c37: N-2, N-3, D-7 -----------------------------------------------------------------------------------------------------

    // A has the lower identifier. A and then B, a second later and before either has received the other's, create one row that is one row wherever it is created: a
    // profile's access row with the same value, or a principal's credential. At B, A's creation alters no field the view shows (B's later HLCs hold every register), but
    // it moves the origin the row records to A's coordinates (N-3), which is part of the row (D-7): it has altered the row and is applied. The model recorded it
    // superseded: the views of these rows carry no origin.
    [RuleTheory("N-3", "D-7", "N-2")]
    [InlineData("profile access")]
    [InlineData("credential")]
    public async Task M8_a_received_creation_that_moves_the_origin_of_a_row_whose_view_shows_none_is_applied(string row)
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("A");
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(w.A, w.Admin, new ModelProfileSpec("Chat", ModelRole.Chat, ModelBackend.Builtin, "chat")))).Value;
        var principal = (await w.ActAssertCommitted(new CreatePrincipal(w.A, w.Admin, new PrincipalSpec.LocalUser("User")))).Value;
        await w.Settle();
        SiteWrite<Done> Create(SiteRef site) => row == "profile access"
            ? new SetPolicy(site, w.Admin, new Policy.ModelProfileAccess(profile, true))
            : new SetCredential(site, w.Admin, principal) { Password = $"secret at {site}" };

        var kind = row == "profile access" ? EntityKind.ModelProfileAccess : EntityKind.LocalCredential;
        async Task<ChangeRef> CreatedAt(SiteRef site)
        {
            await w.ActAssertCommitted(Create(site));
            return (await w.Log(site)).Changes.Last(c => c.Envelope.EntityType == kind && c.Envelope.Operation == OperationKind.Create).Ref;
        }

        var atA = await CreatedAt(w.A);
        await w.Elapse(TimeSpan.FromSeconds(1));
        var atB = await CreatedAt(w.B);
        AssertSetup(atA.Hlc < atB.Hlc, "A's creation to be the earlier");

        var pulled = await w.Pull(w.B, w.A);

        pulled.Got(atA).AssertDisposition(ChangeDisposition.Applied, "A's creation, which moves the row's origin at B");
    }

    // The site's own row: A exports a seed before it has received B's row, then pulls it from B. B, seeded from that export, writes its row again in its new incarnation's
    // stream, and then receives the creation its old incarnation wrote, of the same site and with the lower HLC: that creation moves the origin the row records (N-3) and is
    // applied (D-7). The model read the row's origin from what the view shows, which carries none.
    [RuleFact("N-3", "D-7", "I-1")]
    public async Task M8_a_sites_own_row_created_in_an_older_incarnation_received_after_a_seed_moves_the_origin_and_is_applied()
    {
        await using var w = await SpecWorld.TwoSites();
        var first = await w.CurrentStream(w.B);
        var export = await w.ExportSeed(w.A);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        var created = (await w.Log(w.A)).Changes.Single(c => c.Envelope.EntityType == EntityKind.Site && c.Envelope.Operation == OperationKind.Create && c.Envelope.Coordinates.Stream == first).Ref;
        var b2 = (await w.SeedFrom(export, w.B, stop: true)).Instance;
        var second = await w.CurrentStream(b2);
        AssertSetup((await w.Log(b2)).Changes.Any(c => c.Envelope.EntityType == EntityKind.Site && c.Envelope.Operation == OperationKind.Create && c.Envelope.Coordinates.Stream == second), "B#2 to write its row's creation");

        var pulled = await w.Pull(b2, w.A);

        pulled.Got(created).AssertDisposition(ChangeDisposition.Applied, "B#1's creation of its own row, at B#2");
    }

    // ---- M12 (addenda of round fourteen): N-4, D-7, N-3 ------------------------------------------------------------------------------

    private static readonly TimeSpan NinetyOneDays = TimeSpan.FromSeconds(7862400);

    // B archives a project; a second later A archives it too, before it has received B's. B receives A's; ninety-one days pass and A prunes its own. A then receives B's,
    // with the lower HLC: A's row holds the archived register at A's HLC, which B's does not win, and it is superseded. The model read the register from A's change log,
    // which the pruning had emptied, and recorded it applied.
    [RuleFact("N-4", "D-7", "R-1", "K-1")]
    public async Task M12_a_projects_archived_register_is_read_from_the_row_after_pruning()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        await w.Settle();
        var atB = (await w.ActAssertCommitted(new UpdateProject(w.B, w.Admin, project) { IsArchived = true })).Changes.Single();
        await w.Elapse(TimeSpan.FromSeconds(1));
        var atA = (await w.ActAssertCommitted(new UpdateProject(w.A, w.Admin, project) { IsArchived = true })).Changes.Single();
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await w.Elapse(NinetyOneDays);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.RunJob(w.A, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == atA.Id), "A to prune its own archive");

        var pulled = await w.Pull(w.A, w.B);

        pulled.Got(atB).AssertDisposition(ChangeDisposition.Superseded, "B's earlier archive, at A after A pruned its own");
    }

    // A has the lower identifier. A creates a global setting; a second later B creates it too, before it has received A's. A receives B's; ninety-one days pass and B
    // prunes its own creation. B then receives A's, which comes first (N-3): it moves the origin B's row records and is applied. The model read the creations from B's
    // change log, found none, and recorded it superseded.
    [RuleFact("N-4", "N-3", "D-7", "K-1")]
    public async Task M12_a_settings_origin_is_read_from_the_row_after_pruning()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("A");
        var first = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 200, 400, 20)))).Value;
        var second = (await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, new ChunkingSettings("words", 300, 500, 30)))).Value;
        await w.Settle();
        var atA = (await w.ActAssertCommitted(new SetGlobalSetting(w.A, w.Admin, SettingKeys.ActiveChunkingConfigurationId, first.Id.Value.ToString("D")))).Changes.Single();
        await w.Elapse(TimeSpan.FromSeconds(1));
        var atB = (await w.ActAssertCommitted(new SetGlobalSetting(w.B, w.Admin, SettingKeys.ActiveChunkingConfigurationId, second.Id.Value.ToString("D")))).Changes.Single();
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await w.Elapse(NinetyOneDays);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == atB.Id), "B to prune its own creation");

        var pulled = await w.Pull(w.B, w.A);

        pulled.Got(atA).AssertDisposition(ChangeDisposition.Applied, "A's creation, which comes first, at B after B pruned its own");
        Assert.Equal(second.Id.Value.ToString("D"), (await w.Registers(w.B)).Settings[SettingKeys.ActiveChunkingConfigurationId].Value);
    }

    // A creates a model profile and B receives it. Then B prunes it, or a new instance of B is seeded from A. A forged copy of the creation at other coordinates is a
    // fault (D-7): the row records the creation's coordinates. The model read them from the change log, found none, and took the forged copy for a replay.
    [RuleTheory("N-4", "D-7", "K-1")]
    [InlineData("pruned")]
    [InlineData("seeded")]
    public async Task M12_a_model_profiles_origin_is_read_from_the_row_after_pruning_and_in_a_seed(string variant)
    {
        await using var w = await SpecWorld.TwoSites();
        var creation = (await w.ActAssertCommitted(new CreateModelProfile(w.A, w.Admin, new ModelProfileSpec("Chat", ModelRole.Chat, ModelBackend.Builtin, "chat")))).Changes.Single();
        await w.Settle();
        var site = w.B;
        if (variant == "pruned")
        {
            await w.Elapse(NinetyOneDays);
            await w.Settle();
            AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Id == creation.Id), "B to prune the creation");
        }
        else
        {
            site = (await w.SeedFrom(await w.ExportSeed(w.A), w.B)).Instance;
        }

        var forged = Assert.Single((await w.DeliverForged(site, creation, new Forgery.OtherCoordinates())).Delivered);

        Assert.Equal(ChangeDisposition.Rejected(RejectionReason.Fault), forged.Disposition);
    }

    // ---- M9, l20: X-7, X-4, the contract on Expunge ------------------------------------------------------------------------------------

    // An expunge names a project, one of its pages twice and that page's revision. Its purges are issued in three classes (X-7): the revision, then the page, then the
    // project with its remaining content first in X-4 order; the page named twice is purged once, as named, and not again as the project's content. B pulls through the
    // purge of the page and stops there: the project and its other page stand at B. The model issued the purges in the order named, the project's content first.
    [RuleFact("X-7", "X-4", "X-6")]
    public async Task M9_an_expunge_issues_its_purges_in_three_classes_each_in_the_order_named_and_an_entity_named_twice_once()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var g = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g", "text g"))).Value;
        var h = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page h", "text h"))).Value;
        await w.Settle();

        var expunge = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(project, g.Page, g.Revision, g.Page), "reason 20"));

        Assert.Equal([g.Revision, g.Page, h.Page, project], expunge.Value.Purged);
        await w.PullThrough(w.B, w.A, expunge.Changes[1]);
        var atB = await w.Registers(w.B);
        Assert.False(atB.Pages.ContainsKey(g.Page.Id), "B holds the page purged as named");
        Assert.True(atB.Pages.ContainsKey(h.Page.Id), "B holds the project's other page, purged after the pages named");
        Assert.True(atB.Projects.ContainsKey(project.Id), "B holds the project, purged last");
    }

    // ---- M11, n61: D-5, T-4, D-7 -----------------------------------------------------------------------------------------------------

    // B has the lower identifier. B is restored keeping its old instance; A and B#2 run an hour ahead. A creates a page, B#2 retitles it, and A retitles it a second
    // later. The old instance B defers all three for skew; once its clock catches up, one exchange releases them, B#2's stream first (the lower site) and then A's. B#2's
    // change passes the skew check and waits for A's creation, still in the buffer: it is judged again at the end of that transaction, after every change the judging
    // released (D-5), so after A's later title, and it is superseded. The model judged it as soon as the creation had joined, before A's title, and recorded it applied.
    [RuleFact("D-5", "T-4", "D-7")]
    public async Task M11_a_change_released_from_the_skew_buffer_that_waits_is_judged_after_every_change_the_judging_released()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("B");
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var b2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = false })).Instance;
        await w.Skew(w.A, TimeSpan.FromHours(1));
        await w.Skew(b2, TimeSpan.FromHours(1));
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g", "text g"))).Value.Page;
        (await w.Pull(b2, w.A)).AssertExchange(ExchangeResult.Completed);
        var atB2 = (await w.ActAssertCommitted(new UpdatePage(b2, w.Admin, page) { Title = "from B#2" })).Last();
        await w.Elapse(TimeSpan.FromSeconds(1));
        var atA = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "from A" })).Last();
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        AssertSetup(atB2.Hlc < atA.Hlc, "B#2's title to be the earlier");
        (await w.Pull(w.B, w.A)).Got(atB2).AssertBuffered(BufferReason.ClockSkew, "B#2's title, an hour ahead, at the old instance");
        await w.Elapse(w.B, TimeSpan.FromSeconds(3700));

        (await w.Handshake(w.B, w.A)).AssertExchange(ExchangeResult.Completed);

        (await w.Disposition(w.B, atA)).AssertDisposition(ChangeDisposition.Applied, "A's title, released by the judging");
        (await w.Disposition(w.B, atB2)).AssertDisposition(ChangeDisposition.Superseded, "B#2's title, which waited and was judged after every change released");
        Assert.Equal(new Register<string>("from A", atA.Hlc), (await w.Registers(w.B)).Pages[page.Id].Title);
    }

    // ---- M13 (addenda of the second set): K-4, I-6 --------------------------------------------------------------------------------------

    // In a world where A holds no row for B, A registers B, B pulls and is refused as deregistered, and B is backed up holding that refusal. A is then restored from a
    // backup taken before it registered B: A#2 never registered B and refuses it as not registered (K-4). B#2 is loaded and stopped before its replay: restored from B's
    // backup, whose incarnation call A#2 refuses as not registered, or seeded from A#2, whose answer to the load is the same refusal. B#2's pull is refused the same way.
    // At an instance whose load is not yet open that refusal is no answer (K-4, I-6): no alert, and what the loaded rows hold of the peer's last answer stands (the
    // restore's rows hold the refusal as deregistered; a seed carries none). Opened with no other answer, the restored B#2 shows the fence and the alert of the loaded
    // refusal as deregistered. Open, it is a running site: its next pull so refused raises the alert of "not registered" and, an answer of another kind, ends the alert of
    // the refusal as deregistered; it lifts no fence. The model took the refusal at the loading instance as an answer: it ended the loaded alert and recorded the refusal,
    // whose alert then stood from the moment the instance opened.
    [RuleTheory("K-4", "I-6")]
    [InlineData("restore")]
    [InlineData("seed")]
    public async Task M13_a_refusal_as_not_registered_is_no_answer_at_an_instance_whose_load_is_not_yet_open(string load)
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var beforeRegistration = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedDeregistered);
        var refused = await w.TakeBackup(w.B);
        // K-4 (decisions 91 and 95): a restore that rejoins, an enabling included, registers the peer it was pointed at when that peer answers, so A#2 is restored with
        // B out of reach and opens degraded; it pulls nothing from B, and B's requests are not B answering it.
        await w.Cut(w.A, w.B);
        var a2 = (await w.Restore(new RestoreBackup(beforeRegistration) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = true, OpenDegradedIfUnreachable = true })).Instance;
        await w.Heal(a2, w.B);
        AssertSetup((await w.Replication(a2)).Mode == SiteMode.OpenDegraded && (await w.Replication(a2)).Peers.Count == 0, "A#2 to open degraded with no peer row");
        var loading = load == "restore"
            ? (await w.Restore(new RestoreBackup(refused) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true, OpenDegradedIfUnreachable = true })).Instance
            : (await w.SeedFrom(await w.ExportSeed(a2), w.B, stop: true)).Instance;
        AssertSetup((await w.Replication(loading)).Mode == SiteMode.Maintenance, "B#2's load not to be open");
        var fenced = load == "restore";

        (await w.Pull(loading, a2)).AssertExchange(ExchangeResult.NotRegistered);

        Assert.DoesNotContain((await w.Report(loading)).Alerts, a => a.Kind == AlertKind.PeerNotRegistered && a.IsActive);
        var opened = await w.Act(new CompleteRestore(loading));
        AssertSetup(opened.Step is RestoreStep.Open or RestoreStep.OpenDegraded, "B#2 to open with no answer from A");
        var atOpening = await w.Report(loading);
        Assert.DoesNotContain(atOpening.Alerts, a => a.Kind == AlertKind.PeerNotRegistered && a.IsActive);
        Assert.Equal(fenced, atOpening.Alerts.Any(a => a.Kind == AlertKind.DeregisteredByPeer && a.IsActive));
        Assert.Equal(fenced ? ReadOnlyReason.DeregisteredByPeer : null, (await w.Replication(loading)).ReadOnly);

        (await w.Pull(loading, a2)).AssertExchange(ExchangeResult.NotRegistered);

        var running = await w.Report(loading);
        running.AssertAlertActive(AlertKind.PeerNotRegistered);
        Assert.DoesNotContain(running.Alerts, a => a.Kind == AlertKind.DeregisteredByPeer && a.IsActive);
        Assert.Equal(fenced ? ReadOnlyReason.DeregisteredByPeer : null, (await w.Replication(loading)).ReadOnly);
    }

    // ---- M14 (addenda of the second set): the contract on DeliveredChange.MovedClock, T-4, D-5 ---------------------------------------

    // B has the lower identifier. B is restored keeping its old instance; B#2 runs an hour ahead and retitles a page A created. The old instance B receives B#2's title
    // alone and defers it for skew; once its clock catches up, a handshake releases it and it waits for the page, which A's stream brings: in a batch of the same
    // exchange (a), or of a later exchange (b). Its entry comes from the batch's transaction, in which it did not pass the skew check: MovedClock is false (the contract).
    [RuleTheory("T-4", "D-5", "T-3")]
    [InlineData("same exchange")]
    [InlineData("later exchange")]
    public async Task M14_a_change_released_from_skew_in_an_earlier_transaction_leaves_the_buffer_with_moved_clock_false(string when)
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("B");
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var b2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = false })).Instance;
        await w.Skew(b2, TimeSpan.FromHours(1));
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g", "text g"))).Value.Page;
        (await w.Pull(b2, w.A)).AssertExchange(ExchangeResult.Completed);
        var retitled = (await w.ActAssertCommitted(new UpdatePage(b2, w.Admin, page) { Title = "from B#2" })).Last();
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        (await w.PullInOrder(w.B, w.A, retitled)).Got(retitled).AssertBuffered(BufferReason.ClockSkew, "B#2's title, an hour ahead, at the old instance");
        await w.Elapse(w.B, TimeSpan.FromSeconds(3700));
        if (when == "later exchange")
        {
            var released = await w.Handshake(w.B, w.A);
            AssertSetup(released.FromBufferOf(retitled) is null, "the handshake to release B#2's title and give it no entry: it waits for the page");
        }

        var pulled = await w.Pull(w.B, w.A);

        var entry = pulled.FromBufferOf(retitled);
        Assert.Equal(DispositionKind.Applied, entry?.Disposition?.Kind);
        Assert.False(entry!.MovedClock, "the entry of a change that passed the skew check in an earlier transaction");
    }

    // (c) The same old instance B receives B#2's title of A's page, and then A's expunge of the page, all deferred for skew. One handshake releases them: B#2's title,
    // B's stream first, passes the skew check and waits for the page; A's creation of the page is applied, and the title at the end of that transaction, before A's purge has
    // its own (X-4, decision 139; the model once made it a no-op, in one transaction with the purge). The title passed the skew check in the transaction that applied it: its
    // one entry says so (the contract). The purge then removes the page. It runs on the model alone, whichever implementation the run selects.
    [RuleFact("T-4", "X-5", "D-5", "T-3")]
    public async Task M14_a_change_released_from_skew_that_waits_and_is_applied_in_the_same_transaction_says_it_moved_the_clock()
    {
        await using var w = await ModelWorld(WorldSpec.TwoSites with
        {
            Sites = new ValueList<SiteSpec>([new SiteSpec("A") { Id = SpecWorld.HighSiteId }, new SiteSpec("B") { Id = SpecWorld.LowSiteId }]),
        });
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var b2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = false })).Instance;
        await w.Skew(w.A, TimeSpan.FromHours(1));
        await w.Skew(b2, TimeSpan.FromHours(1));
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g", "text g"))).Value.Page;
        (await w.Pull(b2, w.A)).AssertExchange(ExchangeResult.Completed);
        var retitled = (await w.ActAssertCommitted(new UpdatePage(b2, w.Admin, page) { Title = "from B#2" })).Last();
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.B, w.A)).Got(retitled).AssertBuffered(BufferReason.ClockSkew, "B#2's title, an hour ahead, at the old instance");
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "reason 14"));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await w.Elapse(w.B, TimeSpan.FromSeconds(3700));

        var released = await w.Handshake(w.B, w.A);

        var entry = released.FromBufferOf(retitled);
        Assert.Equal(ChangeDisposition.Applied, entry?.Disposition);
        Assert.True(entry!.MovedClock, "the entry of a change that passed the skew check in this transaction and was applied in it");
        Assert.False((await w.Registers(w.B)).Pages.ContainsKey(page.Id), "the purge, in the next, removes the page");
    }

    // ---- M10, l46: I-7, the contract on HighWaterMark ---------------------------------------------------------------------------------

    // B is restored (B#2) and opens; A learns B#2's incarnation in a handshake and receives nothing of its stream. B is then seeded from A with A out of reach, stopped
    // before its replay: B#3 keeps a cursor for B#2's retired stream at the sequence the seed holds of it, zero (I-7). A captured mark names every stream the site then
    // keeps a cursor for, a stream of which nothing was received at zero (the contract): a stream left out reads as one nobody knew of. The model left out the streams of
    // which the loaded rows held nothing.
    [RuleFact("I-7", "I-6")]
    public async Task M10_a_captured_mark_names_a_stream_of_which_nothing_was_received_at_zero()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var b2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;
        await w.CompleteAssertOpen(b2, w.A);
        var second = await w.CurrentStream(b2);
        (await w.Handshake(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        var atA = await w.Replication(w.A);
        AssertSetup(atA.Incarnations.Any(i => i.Incarnation == second.Incarnation && i.IsCurrent) && !atA.Cursors.ContainsKey(second), "A to know B#2's incarnation and to hold nothing of it");
        var export = await w.ExportSeed(w.A);
        await w.Cut(w.A, w.B);

        var b3 = (await w.SeedFrom(export, w.B, stop: true)).Instance;

        var seeded = await w.Replication(b3);
        AssertSetup(seeded.Cursors.TryGetValue(second, out var cursor) && cursor.Received == Sequence.Zero, "B#3 to keep a cursor for B#2's stream at zero");
        Assert.True(seeded.HighWaterMark.TryGetValue(second, out var mark), "the mark names B#2's stream");
        Assert.Equal(Sequence.Zero, mark);
    }

    /// <summary>Two sites on the model alone, whichever implementation the run selects.</summary>
    private static async Task<SpecWorld> ModelWorld(WorldSpec? spec = null) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(spec ?? WorldSpec.TwoSites, TestContext.Current.CancellationToken));

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}; the world did not reach the state the test arranged.");

    /// <summary>The reference model's provider, keeping every database it creates or restores, so that a test can reach a site's store (M4).</summary>
    private sealed class DatabaseKeepingProvider : ISiteDatabaseProvider
    {
        private readonly ReferenceDatabaseProvider _inner = new();
        private readonly List<SiteDatabase> _databases = [];

        public IReadOnlyList<SiteDatabase> Databases => _databases;

        public string Name => _inner.Name;

        public bool RunsWritersConcurrently => _inner.RunsWritersConcurrently;

        public async Task<SiteDatabase> Create()
        {
            var database = await _inner.Create();
            _databases.Add(database);
            return database;
        }

        public Task<DatabaseSnapshot> Snapshot(SiteDatabase database) => _inner.Snapshot(database);

        public async Task<SiteDatabase> Restore(DatabaseSnapshot snapshot)
        {
            var database = await _inner.Restore(snapshot);
            _databases.Add(database);
            return database;
        }
    }
}
