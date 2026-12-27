using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that the thirteenth round of the fuzzer of P0-17 showed wrong, one test for each, through the contract. The histories are the fuzzer's own (reduced), step
// for step where the contract can express them, or the shapes it built; the seed and the set (c the current generator, l the gate's long run) are named at each test. Most run
// against whichever implementation the run selects. The one marked "the model only" builds its world on the reference model whatever the run selects: the contract cannot
// reach its state, which a hook of the reference model's provider sets.
public sealed class FuzzRoundThirteenModelTests
{
    private static readonly EntityRef NeverArrives = new(EntityKind.Page, new EntityId(Guid.Parse("0190a000-0000-7000-8000-0000000013d1")));

    // ---- M2, c49 and c101: I-6, I-7, K-4 ---------------------------------------------------------------------------

    // Seed c49, unregistered: A, which holds no row for B, is backed up and restored rejoining, stopped, replacing; its mark asks for B's stream as B then reported it. A seed is
    // exported at A#2 and B is rebuilt from it, so B's current instance holds none of B's old stream. A mark falls with the report of the peer's current incarnation on the path
    // with no peer row too (decision 59): the changes above it existed only at the peer's lost instance, and the restore opens and writes.
    [RuleFact("I-7", "I-6", "K-4")]
    public async Task Fc49_a_restore_with_no_peer_row_lets_its_mark_fall_with_the_report_of_the_peers_current_incarnation()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        var backup = await w.TakeBackup(w.A);
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;
        var oldB = await w.CurrentStream(w.B);
        AssertSetup((await w.Replication(a2)).HighWaterMark.TryGetValue(oldB, out var asked) && asked > Sequence.Zero, "A#2's mark to ask for B's old stream");
        var b2 = (await w.SeedFrom(a2, w.B)).Instance;

        (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed); // I-10 (decision 98): one exchange more once B#2's row has arrived.
        var completed = await w.Act(new CompleteRestore(a2));

        Assert.Equal(RestoreStep.Open, completed.Step);
        (await w.Act(new CreateProject(a2, w.Admin, "p9", "after"))).AssertCommitted("a write at A#2 once it opens");
    }

    // ---- M1's sentence on the fall of a mark: I-7 ------------------------------------------------------------------------

    // The fall of a mark is of the peer's part alone: a mark never falls below what the site itself has received of the stream, the loaded rows and what it has received since
    // (decision 61, and the lead's addendum on which floor). B#2, B's current instance, was restored from a backup short of what B#1 wrote last, and has pulled the rest of B#1's
    // stream from A. A is restored stopped, from a backup as short, and its mark of that stream is B#2's; it receives one more change of it. B#2 is then put back to before it pulled
    // the rest, so that it reports less of the stream than A#2 holds. The mark falls to what A#2 holds, not to what B#2 now reports.
    // Decision 146 (1) changed the set-up: B was rebuilt from a seed instead, and a mark whose giver has become an older instance of the peer does not fall but is pending again.
    [RuleFact("I-7", "I-6")]
    public async Task M1_a_mark_that_falls_with_the_peers_report_never_falls_below_what_the_site_has_received()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var oldB = await w.CurrentStream(w.B);
        var backupA = await w.TakeBackup(w.A);
        var backupB = await w.TakeBackup(w.B);
        var project = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "p4", "at B"))).Value;
        await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g5", "at B 5"));
        await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g6", "at B 6"));
        var (b2, reportsLess) = await RestoredShortOfItsOldStream(w, backupB);
        await w.Settle();
        var a2 = (await w.Restore(new RestoreBackup(backupA) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;
        var loaded = (await w.Replication(a2)).Cursors[oldB].Received;
        (await w.PullBatch(a2, b2, oldB, 1)).AssertExchange(ExchangeResult.Completed);
        (await w.PullBatch(a2, b2, await w.CurrentStream(b2), 100)).AssertExchange(ExchangeResult.Completed);
        var received = (await w.Replication(a2)).Cursors[oldB].Received;
        AssertSetup(received == new Sequence(loaded.Value + 1) && (await w.Replication(a2)).HighWaterMark[oldB] > received, "A#2 to hold one change of B's old stream more than its backup, below its mark");
        await w.PutBack(reportsLess);
        AssertSetup((await w.Replication(b2)).Cursors[oldB].Received < received, "B#2 to report less of its old stream than A#2 holds");

        (await w.Handshake(a2, b2)).AssertExchange(ExchangeResult.Completed);

        Assert.Equal(received, (await w.Replication(a2)).HighWaterMark[oldB]);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);
    }

    // The other way round (decision 101, seed 101,502): a fall never raises a mark. B writes ahead of A's clock, so that what A#2 receives of B's old stream waits in its buffer
    // and the mark stays unreached. B#2 holds one change of that stream more than its backup when it gives A#2 the mark, and then takes the rest from A, which A#2 receives from it,
    // past its mark. B#2 is then put back to before it held any of it, and reports less of the stream than the mark. The mark stays where it is.
    // Decision 146 (1) changed the set-up, as at M1 above.
    [RuleFact("I-7", "I-6")]
    public async Task S101502_a_mark_whose_site_has_received_more_than_it_asks_for_is_not_raised_when_the_peer_reports_less()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var oldB = await w.CurrentStream(w.B);
        var backupA = await w.TakeBackup(w.A);
        var backupB = await w.TakeBackup(w.B);
        await w.Skew(w.B, TimeSpan.FromHours(1));
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "p4", "at B, an hour ahead"));
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "p5", "at B, above the mark"));
        var (b2, reportsLess) = await RestoredShortOfItsOldStream(w, backupB);
        (await w.PullBatch(b2, w.A, oldB, 1)).AssertExchange(ExchangeResult.Completed);
        var a2 = (await w.Restore(new RestoreBackup(backupA) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false })).Instance;
        var asked = (await w.Replication(a2)).HighWaterMark[oldB];
        (await w.PullBatch(b2, w.A, oldB, 10)).AssertExchange(ExchangeResult.Completed);
        (await w.PullBatch(a2, b2, oldB, 10)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Replication(a2)).Cursors[oldB].Received > asked, "A#2 to have received more of B's old stream than its mark asks for");
        AssertSetup((await w.Replication(a2)).Buffer.Any(e => e.Reason == BufferReason.ClockSkew), "what A#2 received to wait in its buffer, its mark unreached");
        await w.PutBack(reportsLess);
        AssertSetup((await w.Replication(b2)).Cursors[oldB].Received < asked, "B#2 to report less of its old stream than the mark asks for");

        (await w.Handshake(a2, b2)).AssertExchange(ExchangeResult.Completed);

        Assert.Equal(asked, (await w.Replication(a2)).HighWaterMark[oldB]);
    }

    /// <summary>
    /// A pulls from B#1, which <paramref name="backup"/> replaces while A is out of reach: B#2 opens degraded, lacking what B#1 wrote last and A holds. The two then exchange
    /// handshakes, so that each knows how far the other holds B#1's stream; the backup returned is of B#2 as it stands then.
    /// </summary>
    private static async Task<(SiteRef B, BackupRef ReportsLess)> RestoredShortOfItsOldStream(SpecWorld w, BackupRef backup)
    {
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, "B#2 to open degraded");
        await w.Heal(w.A, restored.Instance);
        (await w.Handshake(restored.Instance, w.A)).AssertExchange(ExchangeResult.Completed);
        (await w.Handshake(w.A, restored.Instance)).AssertExchange(ExchangeResult.Completed);
        return (restored.Instance, await w.TakeBackup(restored.Instance));
    }

    // ---- M3, c19: T-5, R-7 ---------------------------------------------------------------------------------------------

    // Seed c19, as C-119 builds it: A, a site with no peer, reboots with its clock two hours ahead and accepts the time with an audit event (T-5). The event names the site and
    // carries no actor: the site accepts by rule, and no principal acts (decision 61).
    [RuleFact("T-5", "R-7")]
    public async Task Fc19_the_audit_event_of_a_time_accepted_without_a_peer_carries_no_actor()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        await w.Clock(w.A, new ClockStep.Reboot(TimeSpan.FromHours(2), OperatingSystemSynchronised: false));
        (await w.Act(new CreateProject(w.A, w.Admin, "after", "After the reboot"))).AssertCommitted();
        var siteA = (await w.Replication(w.A)).Site;
        var audit = (await w.Registers(w.A)).AuditEvents.Values.Single(e => e.Action == AuditActions.ClockAcceptedWithoutPeer);

        var change = (await w.Log(w.A)).Changes.Single(c => c.Envelope.EntityId == audit.AuditEvent.Id);

        Assert.Equal(siteA, audit.Site);
        Assert.Equal<EntityRef?>(new EntityRef(EntityKind.Site, new EntityId(siteA.Value)), audit.Target);
        Assert.Null(change.Envelope.ActorId);
    }

    // ---- The shape fence-isolated: K-4 ---------------------------------------------------------------------------------

    // The fuzzer's shape "fence-isolated", with the link down when B is restored, so that the restore takes no answer from its peer: A deregisters B, B's pull is refused and B
    // is backed up fenced; A registers B again and B's next pull lifts the fence. B restored isolated from the fenced backup keeps what its loaded rows hold of the peer's last
    // answer, the fence and the alert alike, until an answer changes them (decision 61). Where the link is up the model's isolated restore makes the incarnation call (step 1 of
    // Semantics.cs), and its answer, of another kind, ends the alert: that case the round left to the lead (the modeller's report).
    [RuleFact("K-4", "I-6")]
    public async Task Fshape_fence_isolated_a_restore_that_takes_no_answer_keeps_the_fence_and_the_alert_its_rows_hold()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"));
        await w.Settle();
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.RefusedDeregistered);
        var backup = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "p9", "web"));
        await w.Cut(w.A, w.B);

        var b2 = await w.Restore(new RestoreBackup(backup) { Rejoin = false, ReplaceInstance = true });

        Assert.Equal(RestoreStep.OpenIsolated, b2.Step);
        (await w.Act(new CreateProject(b2.Instance, w.Admin, "p11", "docs"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.DeregisteredByPeer);
        (await w.Report(b2.Instance)).AssertAlertActive(AlertKind.DeregisteredByPeer);
    }

    // ---- The shapes link-reg and link-reg-stopstart: I-6, K-4 ------------------------------------------------------------

    // The fuzzer's shapes "link-reg" and "link-reg-stopstart", registered: A is restored rejoining, replacing, while the link is down, so its mark is pending; in the second, A#2
    // is stopped and started. The link comes up. The peer answers at a completion or in an exchange, whichever comes first, whether or not the restore holds a row for it
    // (decision 61): the first completion after the link comes up takes the mark, and A#2, which holds everything B reports, opens there.
    [RuleTheory("I-6", "K-4", "I-7")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Fshape_link_reg_a_registered_restore_takes_its_mark_at_the_first_completion_after_its_peer_answers(bool stopAndStart)
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("A");
        await w.Elapse(TimeSpan.FromSeconds(1));
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"));
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = false, ReplaceInstance = true });
        AssertSetup(restored.Step == RestoreStep.Replaying && (await w.Replication(restored.Instance)).HighWaterMark.Count == 0, "the mark to be pending with the link down");
        if (stopAndStart)
        {
            await w.StopInstance(restored.Instance);
            await w.StartInstance(restored.Instance);
        }

        await w.Heal(restored.Instance, w.B);
        var completed = await w.Act(new CompleteRestore(restored.Instance));

        Assert.Equal(RestoreStep.Open, completed.Step);
        Assert.NotEmpty((await w.Replication(restored.Instance)).HighWaterMark);
    }

    // ---- l39: X-8 ------------------------------------------------------------------------------------------------------

    // Seed l39: a conversation at A with no message; the sites settle; at B an expunge of that principal's conversations limited to a period that holds the conversation's
    // creation. A conversation falls within a period when one of its messages was written in it; one with no message falls within no period, so the request purges nothing and
    // flags nothing; a request with no period purges it (decision 61).
    [RuleFact("X-8", "X-7")]
    public async Task Fl39_a_conversation_with_no_message_falls_within_no_period()
    {
        await using var w = await SpecWorld.TwoSites();
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.General))).Value;
        await w.Settle();
        var now = (await w.Replication(w.B)).Clocks.WallClock;
        var period = new ExpungeTarget.ConversationsOf(w.Admin) { ActiveFrom = now - TimeSpan.FromDays(1), ActiveTo = now + TimeSpan.FromDays(400) };

        var limited = (await w.ActAssertCommitted(new Expunge(w.B, w.Admin, period, "reason 99"))).Value;

        Assert.Empty(limited.Purged);
        Assert.True((await w.Registers(w.B)).Conversations.ContainsKey(conversation.Id));
        Assert.DoesNotContain((await w.Report(w.B)).ConversationsFlaggedForFurtherRequest, f => f.Conversation == conversation);

        var whole = (await w.ActAssertCommitted(new Expunge(w.B, w.Admin, new ExpungeTarget.ConversationsOf(w.Admin), "reason 100"))).Value;

        Assert.Equal(conversation, Assert.Single(whole.Purged));
    }

    // ---- l62: T-5, I-9 (the model only) ---------------------------------------------------------------------------------

    // Seed l62: a page at A; B pulls it (here everything A holds, so that the restore has nothing to replay); a change forged at the largest logical counter reaches B; B is backed up and restored rejoining, stopped, degraded, beside. The contract
    // on this branch has no forgery at that counter, and no step of it stamps so many times in one millisecond, so the backup's last HLC is set to the largest counter of B's
    // millisecond through a hook of the reference model's provider: the state the forgery leaves. The adoption cannot stamp: it is refused as a write is (decision 61), in the
    // shape of an adoption refused as uncorroborated: the replay, no incarnation, read-only LogicalCounterExhausted, nothing replicated written, no alert of the guard, writes
    // refused as not adopted. Completed again in the same millisecond it is refused again; one millisecond later it stamps at counter 0 and goes on as any restore does: with
    // the peer in reach it takes its mark and opens; out of reach, its mark is pending and it opens degraded on the operator's acknowledgement. The lead's second addenda
    // (decision 61): refused, the instance is read-only in maintenance, shows no mark and reports no incarnation, and each completion asks the peer again, so whether the
    // peer is in reach is judged at the completion that adopts, not at the load.
    [RuleTheory("T-5", "I-9", "I-6")]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Fl62_an_adoption_whose_stamp_would_overflow_the_logical_counter_is_refused_and_attempted_again(bool atLoad, bool atCompletion)
    {
        var databases = new BackupKeepingProvider();
        await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), databases).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"))).Value;
        await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g82", "shape 82"));
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        var backup = await w.TakeBackup(w.B);
        var wall = (await w.Replication(w.B)).Clocks.WallClock;
        ReferenceDatabaseProvider.SetLastHlcAtLargestCounter(databases.LastBackup!, wall);
        if (!atLoad)
        {
            await w.Cut(w.A, w.B);
        }

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });

        Assert.Equal(RestoreStep.Replaying, restored.Step);
        Assert.Null(restored.Incarnation);
        Assert.Equal(new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.LogicalCounterExhausted }, restored.Refusal);
        var b2 = restored.Instance;
        var replication = await w.Replication(b2);
        Assert.Equal(SiteMode.Maintenance, replication.Mode);
        Assert.Equal(ReadOnlyReason.Maintenance, replication.ReadOnly);
        Assert.Empty(replication.HighWaterMark);
        Assert.True(replication.LastHlc is { IsLogicalCounterExhausted: true } last && last.PhysicalMilliseconds == wall.ToUnixTimeMilliseconds(), "the last HLC is still the loaded one");
        Assert.Equal((await w.Log(w.B)).Changes.Count, (await w.Log(b2)).Changes.Count);
        (await w.Report(b2)).AssertNoActiveAlert(AlertKind.LogicalCounterExhausted);
        (await w.Act(new CreateProject(b2, w.Admin, "p9", "web"))).AssertRefused(RefusalKind.NotAdopted);

        var again = await w.Act(new CompleteRestore(b2));

        Assert.Equal(RestoreStep.Replaying, again.Step);
        Assert.Equal(ReadOnlyReason.LogicalCounterExhausted, again.Refusal?.ReadOnlyReason);
        Assert.Null(again.Incarnation);
        Assert.Equal(ReadOnlyReason.Maintenance, (await w.Replication(b2)).ReadOnly);
        Assert.Empty((await w.Replication(b2)).HighWaterMark);

        if (atLoad != atCompletion)
        {
            await (atCompletion ? w.Heal(w.A, b2) : w.Cut(w.A, b2));
        }

        await w.Elapse(b2, TimeSpan.FromMilliseconds(1));
        var adopted = await w.Act(new CompleteRestore(b2));

        Assert.Equal(atCompletion ? RestoreStep.Open : RestoreStep.OpenDegraded, adopted.Step);
        var stamped = (await w.Log(b2)).Changes.Where(c => c.Envelope.Coordinates.Stream == new OriginStream(replication.Site, adopted.Incarnation!.Value)).Select(c => c.Envelope.Hlc).Min();
        Assert.Equal(wall.ToUnixTimeMilliseconds() + 1, stamped.PhysicalMilliseconds);
        Assert.Equal(0u, stamped.Logical);
    }

    // ---- An adoption refused after a load, as uncorroborated: T-5, I-6, I-9 (the lead's second addenda) -----------------------

    // A seed loaded two hours after its export, its exporter out of reach and the operating system's flag off, is refused as uncorroborated. The instance is read-only in
    // maintenance, shows no mark (a mark is captured at an adoption) and reports no incarnation, at the load and at a completion that is refused again. The link then
    // comes up: each completion asks the peer again (decision 61), and the exporter's clock, which agrees, corroborates the time: it adopts and opens.
    [RuleFact("T-5", "I-6", "I-9")]
    public async Task An_adoption_refused_as_uncorroborated_shows_maintenance_no_mark_no_incarnation_and_asks_its_peer_again_at_each_completion()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { Sites = new ValueList<SiteSpec>([new SiteSpec("A"), new SiteSpec("B") { OperatingSystemSynchronised = false }]) });
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"));
        var export = await w.ExportSeed(w.A);
        await w.Elapse(TimeSpan.FromHours(2));
        await w.Cut(w.A, w.B);
        var uncorroborated = new Refusal(RefusalKind.ReadOnly) { ReadOnlyReason = ReadOnlyReason.ClockUncorroborated };

        var seeded = await w.Act(new SeedSite(export, w.B) { StopBeforeReplay = true });

        Assert.Equal(uncorroborated, seeded.Refusal);
        Assert.Null(seeded.Incarnation);
        var replication = await w.Replication(seeded.Instance);
        Assert.Equal(SiteMode.Maintenance, replication.Mode);
        Assert.Equal(ReadOnlyReason.Maintenance, replication.ReadOnly);
        Assert.Empty(replication.HighWaterMark);
        var again = await w.Act(new CompleteRestore(seeded.Instance));
        Assert.Equal(uncorroborated, again.Refusal);
        Assert.Null(again.Incarnation);
        Assert.Equal(ReadOnlyReason.Maintenance, (await w.Replication(seeded.Instance)).ReadOnly);
        Assert.Empty((await w.Replication(seeded.Instance)).HighWaterMark);

        await w.Heal(w.A, seeded.Instance);
        var completed = await w.Act(new CompleteRestore(seeded.Instance));

        Assert.Null(completed.Refusal);
        Assert.Equal(RestoreStep.Open, completed.Step);
        Assert.NotNull(completed.Incarnation);
    }

    // ---- A refused adoption whose call met the refusal as deregistered: K-4, T-5, I-6 -----------------------------------------

    // A deregisters B; two hours later B, whose operating system's flag is off, is restored rejoining with the operator's acknowledgement. Its incarnation call meets the
    // refusal as deregistered, and with no answer to corroborate it the adoption is refused as uncorroborated. Then the flag comes on and the restore is completed: its call
    // is refused again ("refused"), or the link is down ("unreachable"); the completion adopts, and K-4 fences the instance by the refusal from the moment it opens, the load's
    // refusal included, with the alert. Or A registers B again ("answered"): the completion's call is answered, A's clock corroborates the time and it adopts; an answer of
    // another kind ends the alert, and the instance replays what A wrote since. The product dropped the load's refusal in the "unreachable" case until round thirteen;
    // every case runs on the configured provider.
    [RuleTheory("K-4", "T-5", "I-6")]
    [InlineData("refused")]
    [InlineData("unreachable")]
    [InlineData("answered")]
    public async Task A_load_whose_call_was_refused_as_deregistered_is_fenced_when_a_later_attempt_adopts(string atCompletion)
    {
        var spec = WorldSpec.TwoSites with { Sites = new ValueList<SiteSpec>([new SiteSpec("A"), new SiteSpec("B") { OperatingSystemSynchronised = false }]) };
        await using var w = await SpecWorld.TwoSites(_ => spec);
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p2", "ops"));
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        await w.Elapse(TimeSpan.FromHours(2));
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Refusal?.ReadOnlyReason == ReadOnlyReason.ClockUncorroborated, "the adoption to be refused as uncorroborated");
        var b2 = restored.Instance;
        if (atCompletion == "answered")
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        }
        else
        {
            await w.Clock(b2, new ClockStep.SetOperatingSystemSynchronised(true));
            if (atCompletion == "unreachable")
            {
                await w.Cut(w.A, b2);
            }
        }

        var completed = await w.Act(new CompleteRestore(b2));

        Assert.Null(completed.Refusal);
        Assert.NotNull(completed.Incarnation);
        if (atCompletion == "answered")
        {
            Assert.Equal(RestoreStep.Replaying, completed.Step);
            (await w.Report(b2)).AssertNoActiveAlert(AlertKind.DeregisteredByPeer);
        }
        else
        {
            Assert.Equal(RestoreStep.OpenDegraded, completed.Step);
            (await w.Act(new CreateProject(b2, w.Admin, "p9", "web"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.DeregisteredByPeer);
            (await w.Report(b2)).AssertAlertActive(AlertKind.DeregisteredByPeer);
        }
    }

    // ---- The lead's addenda ------------------------------------------------------------------------------------------

    // l59, the restore's call: unregistered, B deregisters A; A, which holds no row for B, is restored rejoining with the operator's acknowledgement, and its read-only
    // incarnation call meets the refusal as deregistered. K-4: the load treats the peer as one it cannot reach and is fenced by the refusal from the moment it opens; the alert
    // stands.
    [RuleFact("K-4", "I-6")]
    public async Task Fl59_a_restore_with_no_peer_row_whose_call_is_refused_as_deregistered_opens_fenced()
    {
        await using var w = await SpecWorld.TwoSites(spec => spec with { RegisterPeers = false });
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        var backup = await w.TakeBackup(w.A);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = true, OpenDegradedIfUnreachable = true });

        Assert.Equal(RestoreStep.OpenDegraded, restored.Step);
        (await w.Act(new CreateProject(restored.Instance, w.Admin, "p9", "web"))).AssertRefused(RefusalKind.ReadOnly, ReadOnlyReason.DeregisteredByPeer);
        (await w.Report(restored.Instance)).AssertAlertActive(AlertKind.DeregisteredByPeer);
    }

    // ---- The time a buffered change shows: D-10 (the lead's second addenda) ----------------------------------------------

    // A change of A, forged to depend also on a page that never arrives, reaches B while A runs an hour ahead (held for skew) or while B's build cannot read the operation
    // (held as unknown). Two hours later the change passes that check in an exchange and waits for the missing page. ReceivedAt and ReceivedRunTime are the time D-10's
    // bound runs from: for a change that first waited as unknown or for skew, the moment it began to wait for a missing dependency.
    [RuleTheory("D-10", "T-4", "D-9")]
    [InlineData("skew")]
    [InlineData("unknown")]
    public async Task A_change_that_first_waited_for_skew_or_as_unknown_shows_the_moment_it_began_to_wait_for_a_missing_dependency(string first)
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        if (first == "skew")
        {
            await w.Skew(w.A, TimeSpan.FromHours(1));
        }
        else
        {
            await w.SetBuild(w.B, Builds.Unknown(EntityKind.Page, OperationKind.Update));
        }

        var x = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "x" })).Last();
        var forged = Assert.Single((await w.DeliverForged(w.B, x, new Forgery.ExtraDependency(NeverArrives))).Delivered);
        forged.AssertBuffered(first == "skew" ? BufferReason.ClockSkew : BufferReason.UnknownOperation, "x again, also depending on a page that never arrives");
        var receipt = (await w.Replication(w.B)).Clocks;
        await w.Elapse(TimeSpan.FromHours(2));
        if (first == "unknown")
        {
            await w.SetBuild(w.B, SiteBuild.Current);
        }

        await w.Handshake(w.B, w.A);

        var state = await w.Replication(w.B);
        var entry = state.AssertBufferHolds(forged.Change, BufferReason.MissingDependencies);
        AssertSetup(state.Clocks.RunningTime > receipt.RunningTime, "B's running time to have moved since the receipt");
        Assert.Equal(state.Clocks.WallClock, entry.ReceivedAt);
        Assert.Equal(state.Clocks.RunningTime, entry.ReceivedRunTime);
    }

    // A's update reaches B while A runs an hour ahead and B's build cannot read the operation: held for skew. Two hours later it passes the skew check in an exchange and waits
    // on as unknown. A change that passes from one of those two reasons to the other has no bound to restart: it shows its receipt (finding M4, l20).
    [RuleFact("D-10", "T-4", "D-9")]
    public async Task A_change_that_waited_for_skew_and_then_waits_as_unknown_shows_its_receipt()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.Skew(w.A, TimeSpan.FromHours(1));
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Page, OperationKind.Update));
        var x = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "x" })).Last();
        (await w.Pull(w.B, w.A)).Got(x).AssertBuffered(BufferReason.ClockSkew, "A's update at B, an hour ahead");
        var receipt = (await w.Replication(w.B)).Clocks;
        await w.Elapse(TimeSpan.FromHours(2));

        await w.Handshake(w.B, w.A);

        var entry = (await w.Replication(w.B)).AssertBufferHolds(x, BufferReason.UnknownOperation);
        Assert.Equal(receipt.WallClock, entry.ReceivedAt);
        Assert.Equal(receipt.RunningTime, entry.ReceivedRunTime);
    }

    private static void AssertSetup(bool holds, string what) =>
        Assert.True(holds, $"Setup: expected {what}; the world did not reach the state the test arranged.");

    /// <summary>The reference model's provider, keeping the last backup it took, so that a test can reach it (l62).</summary>
    private sealed class BackupKeepingProvider : ISiteDatabaseProvider
    {
        private readonly ReferenceDatabaseProvider _inner = new();

        public DatabaseSnapshot? LastBackup { get; private set; }

        public string Name => _inner.Name;

        public bool RunsWritersConcurrently => _inner.RunsWritersConcurrently;

        public Task<SiteDatabase> Create() => _inner.Create();

        public async Task<DatabaseSnapshot> Snapshot(SiteDatabase database)
        {
            LastBackup = await _inner.Snapshot(database);
            return LastBackup;
        }

        public Task<SiteDatabase> Restore(DatabaseSnapshot snapshot) => _inner.Restore(snapshot);
    }
}
