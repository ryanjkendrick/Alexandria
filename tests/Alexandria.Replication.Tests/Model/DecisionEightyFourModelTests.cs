using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the seventh hosted survey showed and decision 84 settles (items M88, M89, M90 and M91), each with a control where one keeps the change no
// wider than the sentence. These run on the model alone, whichever implementation the run selects.
public sealed class DecisionEightyFourModelTests
{
    private static readonly TimeSpan NinetyOneDays = TimeSpan.FromSeconds(7862400);

    // ---- M88: the contract on MovedClock (decision 84), a set released after waiting for a generation within the transaction that passed it ------------

    // The contract on DeliveredChange.MovedClock: "A change that passes the skew check in a transaction says so in the one entry that transaction gives it, whatever
    // became of it there". B has the lower identifier, so B's streams are judged before A's. Both sites serve a space and A holds a page; B is restored beside its
    // running instance (B#2). A and B#2 run an hour ahead: A publishes a generation of its revision, B#2 takes it and publishes the embeddings of it, and A takes those.
    // The old instance B pulls A and defers both for skew. Once its clock has caught up, one handshake judges its buffer again: B#2's set passes the skew check and waits
    // for its generation (D-4 step 9); A's generation passes and is applied; and the set is then applied, all in that transaction. Its one entry says it moved the clock.
    // The model's retry of the sets that wait for a generation built that entry without the flag.
    [RuleFact("T-3", "T-4", "D-4", "D-5")]
    public async Task M88_a_set_released_from_skew_that_waits_for_a_generation_released_in_the_same_transaction_says_it_moved_the_clock()
    {
        await using var w = await ModelWorld(LowerB());
        var (set, generation) = await SetAndGenerationDeferredAtTheOldInstance(w, bothAtOnce: true);
        await w.Elapse(w.B, TimeSpan.FromSeconds(3700));

        var released = await w.Handshake(w.B, w.A);

        AssertSetup(released.FromBufferOf(generation)?.Disposition?.Kind == DispositionKind.Applied, "the generation to be released and applied in the handshake");
        var entry = released.FromBufferOf(set);
        Assert.NotNull(entry?.Disposition);
        Assert.True(entry!.MovedClock, "the entry of a set that passed the skew check in this transaction and waited in it for its generation");
    }

    // The control, the contract's last sentence: "A change that passed the skew check in an earlier transaction, and was given no entry there because it went on waiting,
    // leaves the buffer with the flag false." The old instance takes B#2's set alone and defers it; a handshake releases it, and it waits for its generation, with no
    // entry; a later pull brings the generation, and the set leaves the buffer in that pull's transaction, with the flag false. This passed before the change too.
    [RuleFact("T-3", "T-4", "D-4", "D-5")]
    public async Task M88_control_a_set_that_passed_the_skew_check_in_an_earlier_transaction_leaves_the_buffer_with_moved_clock_false()
    {
        await using var w = await ModelWorld(LowerB());
        var (set, _) = await SetAndGenerationDeferredAtTheOldInstance(w, bothAtOnce: false);
        await w.Elapse(w.B, TimeSpan.FromSeconds(3700));
        var handshake = await w.Handshake(w.B, w.A);
        AssertSetup(handshake.FromBufferOf(set) is null, "the handshake to release the set and give it no entry: it waits for its generation");
        AssertSetup((await w.Replication(w.B)).Buffer.Any(b => b.Change.Id == set.Id && b.Reason == BufferReason.AwaitingGeneration), "the set to wait for its generation");

        var pulled = await w.Pull(w.B, w.A);

        var entry = pulled.FromBufferOf(set);
        Assert.NotNull(entry?.Disposition);
        Assert.False(entry!.MovedClock, "the entry of a set that passed the skew check in an earlier transaction");
    }

    // ---- M89: T-5, I-6 (decision 84), what a load's last HLC is --------------------------------------------------------------------------------

    // T-5: "That is the last HLC of the instance the rows were taken from, which a backup and a seed carry with them, and the adoption is stamped above it. ... The HLC of
    // a stub does not [raise it]". A's wall clock is put 300 s ahead and A adds a revision to a page B holds; B pulls and defers the revision for skew, so its own last HLC
    // stays near the present. B expunges the revision, which it holds only in its buffer: B's rows keep a stub row in its place, with the revision's HLC. A is seeded from
    // B, on a machine at world time, stopped before its catch-up: it adopts above B's last HLC and below the stub's. The model took every HLC of every row of the seed as
    // the last HLC, the stub's included, and adopted 300 s ahead.
    [RuleFact("T-5", "T-3", "I-6")]
    public async Task M89_a_seed_adopts_above_the_exporters_last_hlc_and_not_above_a_stubs()
    {
        await using var w = await ModelWorld();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        await w.Skew(w.A, TimeSpan.FromSeconds(300));
        var added = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "ahead"));
        (await w.Pull(w.B, w.A)).Got(added.Changes[0]).AssertBuffered(BufferReason.ClockSkew, "A's revision, 300 s ahead, at B");
        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(added.Value), "reason 89"));
        var stub = (await w.Registers(w.B)).Revisions[added.Value.Id];
        var exporterLast = (await w.Replication(w.B)).LastHlc!.Value;
        AssertSetup(stub.IsStub && stub.Hlc > exporterLast, "B to hold a stub row of the revision whose HLC is above B's last HLC");
        var seed = await w.ExportSeed(w.B);

        var seeded = await w.Act(new SeedSite(seed, w.A) { StopBeforeReplay = true, WallClockOffset = TimeSpan.Zero });

        AssertSetup(seeded.Incarnation is not null, $"A to adopt: {seeded.Step} {seeded.Refusal}");
        var adoption = AdoptionHlc(await w.Replication(seeded.Instance), seeded.Incarnation!.Value);
        Assert.True(adoption > exporterLast, "the adoption is stamped above the exporter's last HLC");
        Assert.True(adoption.PhysicalMilliseconds < stub.Hlc.PhysicalMilliseconds, "the adoption is not stamped above the stub's HLC");
        Assert.DoesNotContain((await w.Report(seeded.Instance)).Alerts, a => a.Kind == AlertKind.HlcAheadOfWallClock && a.IsActive); // T-8 reads the same HLC.
    }

    // I-6: "A load does the same with its own rows: the adoption HLC they give for an incarnation of the loading site is merged whether or not anyone answers". B is
    // restored beside its running instance on a machine an hour ahead (B#2); A pulls B#2, defers its changes and learns its incarnation (I-5); the old instance B pulls A
    // and learns it too, so B's rows give B#2's adoption HLC, an hour above B's own last HLC. B is backed up then, and the backup restored isolated with A out of reach,
    // on a machine at world time: the restore adopts above B#2's adoption HLC. The model judged a restore against the backup's last HLC alone.
    [RuleFact("I-6", "T-5", "I-5")]
    public async Task M89_a_restore_adopts_above_the_adoption_hlc_its_rows_give_for_its_own_site_with_no_peer_answering()
    {
        await using var w = await ModelWorld();
        await w.Settle();
        var ahead = await ALaterIncarnationOfBAnHourAhead(w);
        await w.Pull(w.B, w.A);
        var old = await w.Replication(w.B);
        AssertSetup(old.LastHlc < ahead.Hlc, "B's last HLC to be below B#2's adoption HLC");
        AssertSetup(old.Incarnations.Any(i => i.Incarnation == ahead.Incarnation && i.IsCurrent), "B to have learned B#2's incarnation");
        var backup = await w.TakeBackup(w.B);
        await w.Cut(w.A, w.B);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = false, ReplaceInstance = false, WallClockOffset = TimeSpan.Zero });

        AssertSetup(restored.Incarnation is not null, $"the restore to adopt: {restored.Step} {restored.Refusal}");
        Assert.True(AdoptionHlc(await w.Replication(restored.Instance), restored.Incarnation!.Value) > ahead.Hlc, "the restore adopts above B#2's adoption HLC");
        // T-8: the highest HLC loaded, ahead of the wall clock at the load, is B#2's adoption HLC, written in B: the site is named.
        Assert.Contains((await w.Report(restored.Instance)).AssertAlertActive(AlertKind.HlcAheadOfWallClock), a => a.Origin == old.Site);
    }

    // The control M79 kept: a seed whose rows hold the seeded site's own incarnation with an adoption HLC above the exporter's last HLC, learned by the exporter from a
    // report, still adopts above that adoption HLC, whether or not the exporter answers the incarnation call. B#2, as above, is learned by A; A's last HLC stays below
    // B#2's adoption HLC; B#2 is rebuilt from A's seed, with the link to A up or down. This passed before the change too.
    [RuleTheory("I-6", "T-5", "I-5")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task M89_control_a_seed_adopts_above_the_adoption_hlc_its_rows_give_for_the_seeded_site(bool exporterAnswers)
    {
        await using var w = await ModelWorld();
        await w.Settle();
        var ahead = await ALaterIncarnationOfBAnHourAhead(w);
        AssertSetup((await w.Replication(w.A)).LastHlc < ahead.Hlc, "A's last HLC to be below B#2's adoption HLC");
        var seed = await w.ExportSeed(w.A);
        if (!exporterAnswers)
        {
            await w.Cut(w.A, ahead.Instance);
        }

        var seeded = await w.Act(new SeedSite(seed, ahead.Instance) { StopBeforeReplay = true, WallClockOffset = TimeSpan.Zero });

        AssertSetup(seeded.Incarnation is not null, $"B to adopt: {seeded.Step} {seeded.Refusal}");
        Assert.True(AdoptionHlc(await w.Replication(seeded.Instance), seeded.Incarnation!.Value) > ahead.Hlc, "the seed adopts above B#2's adoption HLC");
    }

    // ---- M90: T-5 (decision 84), an enable while a time awaits corroboration --------------------------------------------------------------------

    // T-5: "Where such an instance has restarted since, and its time still awaits corroboration, the answer to the call its enable makes (I-6) shows it its peer's clock
    // as an exchange does: where that agrees within the bound, the bound included, the time is accepted on it, and the adoption is then judged as a write of a running
    // site is". B is restored isolated beside its running instance (B#2). 91 days later B is restored rejoining (B#3) and makes itself known to A. B#2 is stopped and
    // rebooted with the flag off: its wall clock is 91 days past its last HLC, so its time awaits corroboration. Replication is enabled at B#2: A's clock agrees, and A
    // reports B#3 with a later adoption HLC. The time is accepted on A's clock, with no audit event, and B#2 adopts afresh above B#3; once A has it, B#3 learns it and is
    // retired. The model judged the adoption on its running path, looked at the flag alone and refused it as uncorroborated.
    [RuleFact("T-5", "I-6", "I-8")]
    public async Task M90_an_enable_whose_time_awaits_takes_its_peers_clock_from_the_answer_and_adopts()
    {
        await using var w = await ModelWorld();
        var (b2, b3) = await IsolatedInstanceRebootedAfterALaterIncarnation(w, reboot: true);
        var b3Hlc = AdoptionHlc(await w.Replication(b3.Instance), b3.Incarnation!.Value);
        var auditBefore = (await w.Registers(b2.Instance)).AuditEvents.Count;

        var enabled = await w.Act(new EnableReplication(b2.Instance));

        Assert.Null(enabled.Refusal);
        Assert.NotNull(enabled.Incarnation);
        Assert.NotEqual(b2.Incarnation, enabled.Incarnation);
        Assert.True(AdoptionHlc(await w.Replication(b2.Instance), enabled.Incarnation!.Value) > b3Hlc, "B#2 adopts afresh above B#3");
        var site = (await w.Replication(b2.Instance)).Site;
        Assert.DoesNotContain((await w.Registers(b2.Instance)).AuditEvents.Values, e => e.Action == AuditActions.ClockAcceptedWithoutPeer && e.Site == site);
        Assert.True((await w.Registers(b2.Instance)).AuditEvents.Count > auditBefore, "the adoption's own event is written");
        (await w.Handshake(b3.Instance, w.A)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(ReadOnlyReason.IncarnationRetired, (await w.Replication(b3.Instance)).ReadOnly);
    }

    // The control: "where it does not agree the time goes on awaiting, and the adoption is judged as any write is while it does." The same history with A's clock an hour
    // ahead: the enable is refused as uncorroborated and changes nothing (decision 64, the contract on EnableReplication): B#2 stays opened isolated under the incarnation
    // it adopted, and its time still awaits. This passed before the change too.
    [RuleFact("T-5", "I-6")]
    public async Task M90_control_an_enable_whose_time_awaits_and_whose_peers_clock_disagrees_is_refused_as_uncorroborated()
    {
        await using var w = await ModelWorld();
        var (b2, _) = await IsolatedInstanceRebootedAfterALaterIncarnation(w, reboot: true);
        await w.Skew(w.A, TimeSpan.FromHours(1));

        var enabled = await w.Act(new EnableReplication(b2.Instance));

        Assert.Equal(ReadOnlyReason.ClockUncorroborated, enabled.Refusal?.ReadOnlyReason);
        Assert.Equal(RestoreStep.OpenIsolated, enabled.Step);
        Assert.Equal(b2.Incarnation, enabled.Incarnation);
        var state = await w.Replication(b2.Instance);
        Assert.Equal(SiteMode.OpenIsolated, state.Mode);
        Assert.Equal(b2.Incarnation, state.CurrentIncarnation);
        (await w.Act(new CreateProject(b2.Instance, w.Admin, "p90", "Isolated"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.ClockUncorroborated);
    }

    // The control: an instance that has not restarted is judged as before (decision 64). B#2 is not rebooted; A's clock is an hour ahead, so its answer disagrees: the
    // fresh adoption is judged by the guard as a write of a running site is, and goes ahead. This passed before the change too.
    [RuleFact("T-5", "I-6")]
    public async Task M90_control_an_enable_at_an_instance_that_has_not_restarted_adopts_whatever_the_peers_clock()
    {
        await using var w = await ModelWorld();
        var (b2, _) = await IsolatedInstanceRebootedAfterALaterIncarnation(w, reboot: false);
        await w.Skew(w.A, TimeSpan.FromHours(1));

        var enabled = await w.Act(new EnableReplication(b2.Instance));

        Assert.Null(enabled.Refusal);
        Assert.NotEqual(b2.Incarnation, enabled.Incarnation);
    }

    // The control: a clock the guard calls jumped is still refused as jumped. B#2 is not rebooted and its wall clock jumps an hour ahead; A's clock is an hour ahead too,
    // so A's answer agrees with B#2's jumped clock. Nothing awaits corroboration, the answer accepts nothing, and the guard refuses the adoption as the clock jumped. This
    // passed before the change too.
    [RuleFact("T-5", "I-6")]
    public async Task M90_control_an_enable_whose_clock_jumped_is_refused_as_jumped_though_the_peers_clock_agrees()
    {
        await using var w = await ModelWorld();
        var (b2, _) = await IsolatedInstanceRebootedAfterALaterIncarnation(w, reboot: false);
        await w.Skew(w.A, TimeSpan.FromHours(1));
        await w.Clock(b2.Instance, new ClockStep.JumpWallClock(TimeSpan.FromHours(1)));

        var enabled = await w.Act(new EnableReplication(b2.Instance));

        Assert.Equal(ReadOnlyReason.ClockJumped, enabled.Refusal?.ReadOnlyReason);
        Assert.Equal(RestoreStep.OpenIsolated, enabled.Step);
        Assert.Equal(b2.Incarnation, enabled.Incarnation);
    }

    // The case where no fresh adoption is called for: "the answer to the call its enable makes (I-6) shows it its peer's clock as an exchange does", whether or not the
    // enable adopts. B is restored isolated in place (B#2); A holds no later incarnation of B. 91 days later B#2 is stopped and rebooted with the flag off, and its time
    // awaits. Replication is enabled, stopped before the replay: A's clock agrees, and the time is accepted on it (a corroboration, with no event). The restore is
    // completed and opens, and B#2 writes. The model accepted nothing at the enable, and the write was refused as uncorroborated.
    [RuleFact("T-5", "I-6")]
    public async Task M90_an_enable_with_no_fresh_adoption_accepts_an_awaiting_time_on_the_peers_clock()
    {
        await using var w = await ModelWorld();
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"));
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var b2 = await w.Restore(new RestoreBackup(backup) { Rejoin = false, ReplaceInstance = true });
        AssertSetup(b2.Step == RestoreStep.OpenIsolated && b2.Incarnation is not null, "B#2 to open isolated");
        await w.Elapse(NinetyOneDays);
        await StopAndRebootUnsynchronised(w, b2.Instance);

        var enabled = await w.Act(new EnableReplication(b2.Instance) { StopBeforeReplay = true });

        Assert.Null(enabled.Refusal);
        Assert.Equal(b2.Incarnation, enabled.Incarnation);
        var clocks = (await w.Replication(b2.Instance)).Clocks;
        Assert.Equal(clocks.WallClock, clocks.LastCorroboratedWallClock);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(b2.Instance))).Step);
        var written = await w.ActAssertCommitted(new CreateProject(b2.Instance, w.Admin, "p90", "Enabled"));
        var site = (await w.Replication(b2.Instance)).Site;
        Assert.DoesNotContain((await w.Registers(b2.Instance)).AuditEvents.Values, e => e.Action == AuditActions.ClockAcceptedWithoutPeer && e.Site == site);
        Assert.NotEmpty(written.Changes);
    }

    // ---- M91: the contract on PublishGeneration (decision 84), a generation's root is its source's page or document -----------------------------------

    // The contract: the root "is the page or document the source belongs to: a call that names another is refused as invalid (decision 84)". B creates a page with an
    // attachment; A creates another page, which B does not hold, or B creates another page, or B creates two documents. B publishes a generation of the attachment, or of
    // the first document's version, naming the other page or document as its root: the write is refused as invalid and changes nothing. The model never compared the root
    // with the page or document the source's row gives, and published.
    [RuleTheory("G-1", "X-2")]
    [InlineData("a page the site does not hold")]
    [InlineData("another page the site holds")]
    [InlineData("another document")]
    public async Task M91_a_generation_whose_root_is_not_its_sources_page_or_document_is_refused_as_invalid(string root)
    {
        await using var w = await ModelWorld();
        await w.Settle();
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.B);
        var (project, p1, _) = await w.CreateProjectWithPageAssertCommitted(w.B, "p91");
        EntityRef source;
        EntityRef named;
        switch (root)
        {
            case "a page the site does not hold":
                source = (await w.ActAssertCommitted(new AddAttachment(w.B, w.Admin, p1, "a.txt", "bytes"))).Value;
                named = (await w.CreateProjectWithPageAssertCommitted(w.A, "p92")).Page;
                AssertSetup(!(await w.Registers(w.B)).Pages.ContainsKey(named.Id), "B not to hold A's page");
                break;
            case "another page the site holds":
                source = (await w.ActAssertCommitted(new AddAttachment(w.B, w.Admin, p1, "a.txt", "bytes"))).Value;
                named = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Other", "other"))).Value.Page;
                break;
            default:
                source = (await w.ActAssertCommitted(new CreateDocument(w.B, w.Admin, project, "First", "first.txt", "first"))).Value.Version;
                named = (await w.ActAssertCommitted(new CreateDocument(w.B, w.Admin, project, "Second", "second.txt", "second"))).Value.Document;
                break;
        }

        var logged = (await w.Log(w.B)).Changes.Count;

        var outcome = await w.Act(new PublishGeneration(w.B, w.Jobs, source, named, 1, 1, configuration, Chunks("first", "second")));

        outcome.AssertRefused(RefusalKind.Invalid);
        Assert.Equal(logged, (await w.Log(w.B)).Changes.Count);
        Assert.DoesNotContain((await w.Registers(w.B)).Generations.Values, g => g.Source == source);
    }

    // The controls: the source's own page or document as root publishes, and a root named that is purged is refused as purged, in the place that refusal has (X-2),
    // whether or not it is the source's own. These passed before the change too.
    [RuleTheory("G-1", "X-2")]
    [InlineData("the attachment's own page")]
    [InlineData("the version's own document")]
    [InlineData("another page, purged")]
    public async Task M91_control_the_sources_own_root_publishes_and_a_purged_root_is_refused_as_purged(string root)
    {
        await using var w = await ModelWorld();
        await w.Settle();
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.B);
        var (project, p1, _) = await w.CreateProjectWithPageAssertCommitted(w.B, "p91");
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.B, w.Admin, p1, "a.txt", "bytes"))).Value;
        switch (root)
        {
            case "the attachment's own page":
                Assert.NotEmpty((await PublishAssertCommitted(w, w.B, attachment, p1, configuration, Chunks("first"))).Changes);
                break;
            case "the version's own document":
                var document = (await w.ActAssertCommitted(new CreateDocument(w.B, w.Admin, project, "First", "first.txt", "first"))).Value;
                Assert.NotEmpty((await PublishAssertCommitted(w, w.B, document.Version, document.Document, configuration, Chunks("first"))).Changes);
                break;
            default:
                var other = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Other", "other"))).Value.Page;
                await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(other), "reason 91"));
                var refusal = (await w.Act(new PublishGeneration(w.B, w.Jobs, attachment, other, 1, 1, configuration, Chunks("first")))).AssertRefused(RefusalKind.Purged);
                Assert.Equal(other, refusal.Entity);
                break;
        }
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// M88's history: both sites serve a space and A holds a page (A is the origin of its revision); B is backed up and restored beside its running instance, rejoining
    /// (B#2), and A and B#2 are put an hour ahead. A publishes a generation of the revision; B#2 pulls it and publishes the embeddings of it; A pulls B#2's set. The old
    /// instance B then pulls A: with <paramref name="bothAtOnce"/> it takes both, each deferred for skew; without, it takes the set alone. Returns the set and the generation.
    /// </summary>
    private static async Task<(ChangeRef Set, ChangeRef Generation)> SetAndGenerationDeferredAtTheOldInstance(SpecWorld w, bool bothAtOnce)
    {
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var backup = await w.TakeBackup(w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(restored.Step == RestoreStep.Open, $"B#2 to open: {restored.Step}");
        var b2 = restored.Instance;
        await w.Skew(w.A, TimeSpan.FromHours(1));
        await w.Skew(b2, TimeSpan.FromHours(1));
        var published = await PublishAssertCommitted(w, w.A, d.Revision, d.Page, d.Configuration, Chunks("first", "second"));
        var generation = published.Changes[0];
        (await w.Pull(b2, w.A)).AssertExchange(ExchangeResult.Completed);
        var set = (await EmbedAssertCommitted(w, b2, d.Revision, d.Page, published.Value.Generation, d.Space)).Last();
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        if (bothAtOnce)
        {
            var pulled = await w.Pull(w.B, w.A);
            pulled.Got(set).AssertBuffered(BufferReason.ClockSkew, "B#2's set, an hour ahead, at the old instance");
            pulled.Got(generation).AssertBuffered(BufferReason.ClockSkew, "A's generation, an hour ahead, at the old instance");
        }
        else
        {
            (await w.PullInOrder(w.B, w.A, set)).Got(set).AssertBuffered(BufferReason.ClockSkew, "B#2's set, an hour ahead, at the old instance");
            AssertSetup((await w.StoredChange(w.B, generation)) is null, "the old instance not to hold the generation");
        }

        return (set, generation);
    }

    /// <summary>
    /// M89's later incarnation of B: B is backed up and restored beside its running instance, rejoining, on a machine an hour ahead (B#2), so B#2's adoption HLC is an hour
    /// above the other clocks; A pulls B#2, defers its changes for skew and learns its incarnation (I-5). Returns B#2, its incarnation and its adoption HLC.
    /// </summary>
    private static async Task<(SiteRef Instance, IncarnationId Incarnation, Hlc Hlc)> ALaterIncarnationOfBAnHourAhead(SpecWorld w)
    {
        var backup = await w.TakeBackup(w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true, WallClockOffset = TimeSpan.FromHours(1) });
        AssertSetup(restored.Incarnation is not null, $"B#2 to adopt: {restored.Step} {restored.Refusal}");
        var hlc = AdoptionHlc(await w.Replication(restored.Instance), restored.Incarnation!.Value);
        await w.Pull(w.A, restored.Instance);
        AssertSetup((await w.Replication(w.A)).Incarnations.Any(i => i.Incarnation == restored.Incarnation && i.IsCurrent), "A to have learned B#2's incarnation");
        return (restored.Instance, restored.Incarnation!.Value, hlc);
    }

    /// <summary>
    /// M90's history: a project at A and the sites settle; B is backed up and restored isolated beside its running instance (B#2); 91 days pass; the backup is restored
    /// rejoining beside it (B#3), which makes itself known to A in a handshake, so A holds an incarnation of B adopted later than B#2's. With <paramref name="reboot"/>, B#2
    /// is stopped and rebooted with the flag off, and its time awaits corroboration. Returns B#2's and B#3's restores.
    /// </summary>
    private static async Task<(RestoreReport B2, RestoreReport B3)> IsolatedInstanceRebootedAfterALaterIncarnation(SpecWorld w, bool reboot)
    {
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"));
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var b2 = await w.Restore(new RestoreBackup(backup) { Rejoin = false, ReplaceInstance = false });
        AssertSetup(b2.Step == RestoreStep.OpenIsolated && b2.Incarnation is not null, "B#2 to open isolated");
        await w.Elapse(NinetyOneDays);
        var b3 = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(b3.Incarnation is not null, $"B#3 to adopt: {b3.Step} {b3.Refusal}");
        (await w.Handshake(b3.Instance, w.A)).AssertExchange(ExchangeResult.Completed);
        if (reboot)
        {
            await StopAndRebootUnsynchronised(w, b2.Instance);
        }

        return (b2, b3);
    }

    /// <summary>The instance is stopped and its machine rebooted with no downtime and the operating system's flag off; its time then awaits corroboration.</summary>
    private static async Task StopAndRebootUnsynchronised(SpecWorld w, SiteRef instance)
    {
        await w.StopInstance(instance);
        await w.Clock(instance, new ClockStep.Reboot(TimeSpan.Zero, OperatingSystemSynchronised: false));
        AssertSetup((await w.Replication(instance)).ReadOnly == ReadOnlyReason.ClockUncorroborated, "the rebooted instance's time to await corroboration");
    }

    private static Hlc AdoptionHlc(ReplicationState state, IncarnationId incarnation) =>
        state.Incarnations.Single(i => i.Incarnation == incarnation && i.IsCurrent).AdoptionHlc!.Value;

    private static WorldSpec LowerB() => WorldSpec.TwoSites with
    {
        Sites = new ValueList<SiteSpec>([new SiteSpec("A") { Id = SpecWorld.HighSiteId }, new SiteSpec("B") { Id = SpecWorld.LowSiteId }]),
    };

    private static async Task<SpecWorld> ModelWorld(WorldSpec? spec = null) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(
            spec ?? WorldSpec.TwoSites, TestContext.Current.CancellationToken));
}
