using System.Text;
using System.Text.Json.Nodes;
using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P1A_1;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.RefusedCompletionTests;
using static Alexandria.Replication.Tests.Spec.P1A_1.WithoutThePeersRowTests;

namespace Alexandria.Replication.Tests.Model;

// K-1, K-4, I-5, I-7 (decisions 122, 148, 150, 161): a site that holds no `Site` row of its peer's site. What the contract cannot drive of cases C-159 to C-162 is held here on the model's own
// hosts, and each clause once more in its shortest history. A is the site that lacks the row, and B#1 and B#2 are instances of its peer, of which B#2 is the current one. "Registered" is of the
// other row, the site-local one. These tests run on the model alone, whichever implementation the run selects.
public sealed class WithoutTheSiteRowModelTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // ---- I-5: every report is kept, in its order ---------------------------------------------------------------------------------------------------

    // B#2 asks A, and says that B#1 is retired at a fence; the old B#1 runs on, and A pulls from it. What B#1 says of itself, as the current one, does not take the place of what B#2 said of it: the
    // fence is no lower than the one reported, though A has received one change of that stream.
    [RuleFact("I-5", "I-3")]
    public async Task I5_an_older_instances_report_takes_no_earlier_ones_place_and_the_fence_reported_is_merged()
    {
        var (w, _) = await World();
        await using var _w = w;
        var (siteB, b2) = await CurrentInstanceKnownByItsRequest(w);
        var old = (await w.Replication(w.B)).CurrentIncarnation;
        var fence = (await w.Replication(b2)).IncarnationOf(old)!.Fence!.Value;
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        AssertSetup(!await HoldsTheRow(w, w.A, siteB), "A to hold no row of B's site");

        (await w.PullThrough(w.A, w.B, await CreationOfTheRow(w, w.B, siteB))).AssertExchange(ExchangeResult.Completed);

        var after = await w.Replication(w.A);
        AssertSetup(after.CursorOf(new OriginStream(siteB, old))!.Received < fence, "A to have received less of B#1's stream than the fence");
        Assert.True(after.IncarnationOf((await w.Replication(b2)).CurrentIncarnation)?.IsCurrent);
        Assert.Equal(fence, after.IncarnationOf(old)?.Fence);
    }

    // "Merged in that order". Honest reports come to the same in any order (decision 161), so two of B#2's are altered on their way: the first does not say that B#1 is retired, and the second says that
    // B#2 is. In their order B#2 wins over B#1, which is retired, and is retired then: none is current. In another order, or with the last word for each incarnation alone, B#1 would be.
    [RuleFact("I-5")]
    public async Task I5_what_was_kept_is_merged_in_the_order_it_came()
    {
        var (w, hosts) = await World();
        await using var _ = w;
        var (siteB, b2) = await CurrentInstance(w);
        var (old, newer) = ((await w.Replication(w.B)).CurrentIncarnation, (await w.Replication(b2)).CurrentIncarnation);
        var siteA = (await w.Replication(w.A)).Site;
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        foreach (var retired in new[] { false, true })
        {
            var link = new Altering(new JudgingInPartsModelTests.Channel(hosts.HostOf(b2), siteA, b2), answer =>
            {
                var told = ((JsonArray)answer["Incs"]!).Select(n => (JsonObject)n!).ToList();
                ((JsonArray)answer["Incs"]!).Remove(told.Single(e => Guid.Parse((string)e["I"]!) == old.Value));
                if (retired)
                {
                    var own = told.Single(e => Guid.Parse((string)e["I"]!) == newer.Value);
                    own["C"] = false;
                    own.Remove("Hlc");
                    own["Fence"] = (long)own["Head"]!;
                }

                return answer;
            });
            Assert.Equal(ExchangeResult.Completed, (await hosts.HostOf(w.A).OpenPull(link)).Result);
        }

        (await w.PullThrough(w.A, w.B, await CreationOfTheRow(w, w.B, siteB))).AssertExchange(ExchangeResult.Completed);

        var known = (await w.Replication(w.A)).Incarnations.Where(i => i.Site == siteB).ToList();
        Assert.Equal(new HashSet<IncarnationId> { old, newer }, known.Select(i => i.Incarnation).ToHashSet());
        Assert.All(known, i => Assert.False(i.IsCurrent));
    }

    // ---- K-1, K-4: what the row's transaction does -------------------------------------------------------------------------------------------------

    /// <summary>What A has been refused as, and who answers the pull that brings the row.</summary>
    public enum Brings
    {
        /// <summary>Fenced, not having registered B, by the instance that refused it and has registered it again since.</summary>
        TheCurrentOneAfterAFence,

        /// <summary>Fenced by B#2, and B#1 answers.</summary>
        TheOlderOneAfterAFence,

        /// <summary>Refused as not registered by B#2, which has registered it since and answers.</summary>
        TheCurrentOneAfterAnAlert,

        /// <summary>Refused as not registered by B#2, and B#1 answers.</summary>
        TheOlderOneAfterAnAlert,
    }

    // What the pull commits is looked at before every one of its transactions, and after the last. The row, the merge of what was kept, the end of the fence or the alert, the registration and what
    // the answer reported are one: nobody finds the one without the others. And nothing is lifted or ended and set again where an older instance answers.
    [RuleTheory("K-1", "K-4", "I-5")]
    [InlineData(Brings.TheCurrentOneAfterAFence)]
    [InlineData(Brings.TheOlderOneAfterAFence)]
    [InlineData(Brings.TheCurrentOneAfterAnAlert)]
    [InlineData(Brings.TheOlderOneAfterAnAlert)]
    public async Task K1_the_transaction_that_applies_the_row_merges_judges_lifts_registers_and_records_at_once(Brings brings)
    {
        var fence = brings is Brings.TheCurrentOneAfterAFence or Brings.TheOlderOneAfterAFence;
        var (w, hosts) = await World(spec => spec with { RegisterPeers = brings != Brings.TheCurrentOneAfterAFence, SecondSiteInitialised = !fence });
        await using var _ = w;
        var (a, answers, siteB) = (w.A, w.B, (await w.Replication(w.B)).Site);
        switch (brings)
        {
            case Brings.TheCurrentOneAfterAFence:
                var backup = await w.TakeBackup(w.A);
                await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
                a = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true })).Instance;
                await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
                break;
            case Brings.TheOlderOneAfterAFence:
                var b2 = (await CurrentInstanceKnownByItsRequest(w)).Current;
                await w.ActAssertCommitted(new ConfigurePeer(b2, w.Admin, w.A, PeerAction.Deregister));
                (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.RefusedDeregistered);
                break;
            default:
                var refuses = await RefusedAsNotRegisteredByTheCurrentInstance(w);
                if (brings == Brings.TheCurrentOneAfterAnAlert)
                {
                    await w.Clock(refuses, new ClockStep.JumpWallClock(-s_jump));
                    await w.ActAssertCommitted(new ConfigurePeer(refuses, w.AdminOf(refuses), w.A, PeerAction.Register));
                    answers = refuses;
                }

                break;
        }

        (await w.Handshake(a, answers)).AssertExchange(ExchangeResult.Completed);
        var host = hosts.HostOf(a);
        var seen = new List<Shown>();
        void Look() => seen.Add(Shown.Of(host.Replication().Result, host.Report().Result, siteB));
        for (var i = 1; i <= 40; i++)
        {
            hosts.Of(a).At(i, Look);
        }

        (await w.Pull(a, answers)).AssertExchange(ExchangeResult.Completed);
        AssertSetup(seen.Count is > 2 and < 40, $"each transaction to be looked at ({seen.Count})");
        hosts.Of(a).StopsNowhere();
        Look();

        var registered = brings == Brings.TheCurrentOneAfterAFence ? default(PeerStatus?) : PeerStatus.Enabled;
        var before = new Shown(false, 0, fence, !fence, registered, registered is not null);
        var after = brings switch
        {
            Brings.TheCurrentOneAfterAFence => new Shown(true, 1, false, false, PeerStatus.Enabled, true),
            Brings.TheOlderOneAfterAFence => new Shown(true, 2, true, false, PeerStatus.Enabled, false), // K-1: what the older one reported, kept until then, is dropped.
            Brings.TheCurrentOneAfterAnAlert => new Shown(true, 2, false, false, PeerStatus.Enabled, true),
            _ => new Shown(true, 2, false, true, PeerStatus.Enabled, false),
        };
        Assert.Equal([before, after], seen.Distinct());
        Assert.Equal(seen.Count(s => s == before), seen.TakeWhile(s => s == before).Count());
    }

    /// <summary>What A shows of B: whether it holds the row, how many incarnations it knows, the fence, the alert of a refusal as not registered, the registration, and whether an answer is recorded.</summary>
    private sealed record Shown(bool Row, int Incarnations, bool Fenced, bool NotRegistered, PeerStatus? Registered, bool Answered)
    {
        public static Shown Of(ReplicationState state, SiteReport report, SiteId siteB) => new(
            state.Incarnations.Any(i => i.Site == siteB),
            state.Incarnations.Count(i => i.Site == siteB),
            state.ReadOnly == ReadOnlyReason.DeregisteredByPeer,
            report.Alerts.Any(a => a.Kind == AlertKind.PeerNotRegistered && a.IsActive),
            state.PeerOf(siteB)?.Status,
            state.PeerOf(siteB)?.LastSuccessAt is not null);
    }

    // The row may also be released from the buffer in an exchange (T-4): the handshake that releases it is then the exchange whose answer is judged. B was initialised with its clock five minutes ahead, so
    // its row waits at A for clock skew, until time has passed and a handshake judges the buffer again.
    [RuleTheory("K-1", "K-4", "T-4")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task K1_the_handshake_that_releases_the_row_from_the_buffer_has_its_own_answer_judged(bool currentAnswers)
    {
        var (w, _) = await World(spec => spec with
        {
            SecondSiteInitialised = true,
            Sites = new ValueList<SiteSpec>([spec.Sites[0], spec.Sites[1] with { WallClockOffset = TimeSpan.FromMinutes(5) }]),
        });
        await using var _w = w;
        var siteB = (await w.Replication(w.B)).Site;
        var b2 = await RefusedAsNotRegisteredByTheCurrentInstance(w);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        AssertSetup(!await HoldsTheRow(w, w.A, siteB) && (await w.Replication(w.A)).Buffer.Any(), "the row of B's site to wait for clock skew");
        await w.Clock(b2, new ClockStep.JumpWallClock(-s_jump));
        await w.ActAssertCommitted(new ConfigurePeer(b2, w.AdminOf(b2), w.A, PeerAction.Register));
        await w.Elapse(TimeSpan.FromMinutes(10));
        Assert.False(await HoldsTheRow(w, w.A, siteB));
        (await w.Report(w.A)).AssertAlertActive(AlertKind.PeerNotRegistered);

        (await w.Handshake(w.A, currentAnswers ? b2 : w.B)).AssertExchange(ExchangeResult.Completed);

        Assert.True(await HoldsTheRow(w, w.A, siteB));
        Assert.Equal(!currentAnswers, (await w.Report(w.A)).Alerts.Any(a => a.Kind == AlertKind.PeerNotRegistered && a.IsActive));
    }

    // "The answer of the exchange it belongs to is judged as K-4 judges one at a site that held the row when the exchange began": such a site had taken that answer before the refusal came. B registers A
    // again and answers a handshake; it serves the row, deregisters A, and refuses another pull, all before A has applied the row.
    [RuleFact("K-1", "K-4")]
    public async Task K1_the_answer_that_brought_the_row_does_not_lift_the_fence_of_a_refusal_that_came_after_it()
    {
        var (w, hosts) = await World();
        await using var _ = w;
        var (siteA, siteB) = ((await w.Replication(w.A)).Site, (await w.Replication(w.B)).Site);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedDeregistered);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
        var host = hosts.HostOf(w.A);
        Assert.Equal(ExchangeResult.Completed, (await host.OpenPull(new JudgingInPartsModelTests.Channel(hosts.HostOf(w.B), siteA, w.B))).Result);
        var row = await CreationOfTheRow(w, w.B, siteB);
        var link = new JudgingInPartsModelTests.Channel(hosts.HostOf(w.B), siteA, w.B)
        {
            Meanwhile = async () =>
            {
                await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
                (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.RefusedDeregistered);
            },
        };

        Assert.Equal(ExchangeResult.Completed, (await host.PullChanges(link, new StreamFetch(row.Coordinates.Stream, row.Coordinates.Sequence))).Result);

        Assert.True(await HoldsTheRow(w, w.A, siteB));
        Assert.Equal((true, true), await HeldOfTheLastAnswer(w, w.A, w.B));
    }

    /// <summary>What comes between the handshake of the exchange that brings the row and the row.</summary>
    public enum Since
    {
        Nothing,

        /// <summary>A completion's call, which B answers.</summary>
        AnAnswerToACall,

        /// <summary>Another exchange, which B answers after it has pruned the whole of its stream.</summary>
        AnotherAnswer,

        /// <summary>Another exchange that B answers before the first has asked for the row.</summary>
        AnotherAnswerBeforeTheRequest,

        /// <summary>Another exchange, whose answer A refuses for its rule version.</summary>
        AnAnswerThatThisSiteRefuses,
    }

    // "Where another exchange has been answered since, whoever answered it, the transaction writes nothing of its own answer: not its pull, its heads or its rule versions. Where it registers the peer
    // it then moves the answer that was kept, and the peer is not current until the next exchange." One that A refused for its rule version counts; the answer to a call does not. A is a restore under
    // the fence of a refusal as deregistered, whose first exchange since B registered it again brings the row.
    [RuleTheory("K-1", "K-4", "X-3")]
    [InlineData(Since.Nothing)]
    [InlineData(Since.AnAnswerToACall)]
    [InlineData(Since.AnotherAnswer)]
    [InlineData(Since.AnotherAnswerBeforeTheRequest)]
    [InlineData(Since.AnAnswerThatThisSiteRefuses)]
    public async Task K1_the_answer_that_brings_the_row_writes_nothing_of_its_own_where_another_exchange_was_answered_since(Since since)
    {
        var refusesIt = since == Since.AnAnswerThatThisSiteRefuses;
        var (w, hosts) = await World(spec => spec with
        {
            RegisterPeers = false,
            Sites = refusesIt ? new ValueList<SiteSpec>([spec.Sites[0] with { Build = Builds.Rules(2, 2) }, spec.Sites[1] with { Build = Builds.Rules(2, 1) }]) : spec.Sites,
        });
        await using var _ = w;
        var (siteA, siteB) = ((await w.Replication(w.A)).Site, (await w.Replication(w.B)).Site);
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Deregister));
        var a = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = since == Since.AnAnswerToACall, OpenDegradedIfUnreachable = true })).Instance;
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, w.A, PeerAction.Register));
        AssertSetup(await HeldOfTheLastAnswer(w, a, w.B) == (true, true) && (await w.Replication(a)).PeerOf(siteB) is null, "A to be fenced and to have registered nobody");
        var row = await CreationOfTheRow(w, w.B, siteB);
        var host = hosts.HostOf(a);
        var opened = false;
        var beside = since switch
        {
            Since.AnAnswerToACall => async () =>
            {
                AssertSetup((await w.Replication(a)).HighWaterMark.Count == 0, "the mark to be pending");
                await host.CompleteRestore();
                AssertSetup((await w.Replication(a)).HighWaterMark.Count != 0, "B to answer the call, and to give the mark");
            }
            ,
            Since.AnotherAnswer => async () =>
            {
                await PrunesAllOfItsStream(w, w.B);
                (await w.Handshake(a, w.B)).AssertExchange(ExchangeResult.Completed);
            }
            ,
            Since.AnAnswerThatThisSiteRefuses => async () =>
            {
                await w.SetBuild(w.B, Builds.Rules(1, 1));
                (await w.Handshake(a, w.B)).AssertExchange(ExchangeResult.RefusedRuleVersion);
            }
            ,
            _ => default(Func<Task>),
        };
        var link = new JudgingInPartsModelTests.Channel(hosts.HostOf(w.B), siteA, w.B)
        {
            Meanwhile = async () =>
            {
                if (opened)
                {
                    opened = false; // a completion's call goes over this link as well: the site follows the instance that answered its handshake.
                    await (beside?.Invoke() ?? Task.CompletedTask);
                }
            },
        };
        Assert.Equal(ExchangeResult.Completed, (await host.OpenPull(link)).Result);
        if (since == Since.AnotherAnswerBeforeTheRequest)
        {
            (await w.Handshake(a, w.B)).AssertExchange(ExchangeResult.Completed);
        }

        opened = true;

        Assert.Equal(ExchangeResult.Completed, (await host.PullChanges(link, new StreamFetch(row.Coordinates.Stream, row.Coordinates.Sequence))).Result);

        Assert.True(await HoldsTheRow(w, a, siteB));
        var after = await w.Replication(a);
        var peer = after.PeerOf(siteB);
        Assert.NotEqual(ReadOnlyReason.DeregisteredByPeer, after.ReadOnly);
        Assert.Equal(PeerStatus.Enabled, peer?.Status);
        var writes = since is Since.Nothing or Since.AnAnswerToACall;
        Assert.Equal((writes, writes, writes), (peer!.LastSuccessAt is not null, peer.ReportedHeads.Count != 0, peer.ReportedRules is not null));
        Assert.False(!writes && peer.IsCurrent);
        Assert.Equal(since == Since.AnotherAnswer ? [siteB] : [], (await w.Report(a)).Alerts.Where(x => x.Kind == AlertKind.PrunedHistory && x.IsActive).Select(x => x.Origin!.Value));
        if (refusesIt)
        {
            await w.SetBuild(w.B, Builds.Rules(2, 1));
        }

        (await w.Handshake(a, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.NotNull((await w.Replication(a)).PeerOf(siteB)!.LastSuccessAt);
    }

    // "Whoever answered it": the later answer is an older instance's, and goes as the row is applied. The earlier one, of the current instance, "is not brought back in its place".
    [RuleFact("K-1", "K-4")]
    public async Task K1_an_earlier_answer_is_not_brought_back_where_an_older_instance_answered_later()
    {
        var (w, hosts) = await World();
        await using var _ = w;
        var (siteB, b2) = await CurrentInstanceKnownByItsRequest(w);
        var siteA = (await w.Replication(w.A)).Site;
        var row = await CreationOfTheRow(w, b2, siteB);
        var host = hosts.HostOf(w.A);
        var opened = false;
        var link = new JudgingInPartsModelTests.Channel(hosts.HostOf(b2), siteA, b2)
        {
            Meanwhile = async () =>
            {
                if (opened)
                {
                    (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
                    AssertSetup((await w.Replication(w.A)).PeerOf(siteB)!.LastSuccessAt is not null, "what B#1 answered to be kept");
                }
            },
        };
        Assert.Equal(ExchangeResult.Completed, (await host.OpenPull(link)).Result);
        opened = true;

        Assert.Equal(ExchangeResult.Completed, (await host.PullChanges(link, new StreamFetch(row.Coordinates.Stream, row.Coordinates.Sequence))).Result);

        Assert.True(await HoldsTheRow(w, w.A, siteB));
        var peer = (await w.Replication(w.A)).PeerOf(siteB)!;
        Assert.Null(peer.LastSuccessAt);
        Assert.Empty(peer.ReportedHeads);
        Assert.False(peer.IsCurrent);
    }

    // "It lifts and ends nothing that was recorded since": the alert of a refusal as not registered, as the fence above. B answers a handshake and serves its row, is put back to before it registered A,
    // and refuses another pull, all before A has applied the row.
    [RuleFact("K-1", "K-4")]
    public async Task K1_the_answer_that_brought_the_row_does_not_end_the_alert_of_a_refusal_as_not_registered_that_came_after_it()
    {
        var (w, hosts) = await World(spec => spec with { RegisterPeers = false, SecondSiteInitialised = true });
        await using var _ = w;
        var (siteA, siteB) = ((await w.Replication(w.A)).Site, (await w.Replication(w.B)).Site);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        var before = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.AdminOf(w.B), w.A, PeerAction.Register));
        var row = await CreationOfTheRow(w, w.B, siteB);
        var host = hosts.HostOf(w.A);
        var opened = false;
        var link = new JudgingInPartsModelTests.Channel(hosts.HostOf(w.B), siteA, w.B)
        {
            Meanwhile = async () =>
            {
                if (opened)
                {
                    await w.PutBack(before);
                    (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.NotRegistered);
                }
            },
        };
        Assert.Equal(ExchangeResult.Completed, (await host.OpenPull(link)).Result);
        opened = true;

        Assert.Equal(ExchangeResult.Completed, (await host.PullChanges(link, new StreamFetch(row.Coordinates.Stream, row.Coordinates.Sequence))).Result);

        Assert.True(await HoldsTheRow(w, w.A, siteB));
        (await w.Report(w.A)).AssertAlertActive(AlertKind.PeerNotRegistered);
    }

    // "Where the acknowledgement kept is an older instance's, the last pull counts no more for X-3, whoever answered it ... When it was and the heads it reported stay", and "the rule versions last
    // heard stay, whoever gave them". The history of the decisions log: A holds an aged delete of B#2's own stream and lacks the row, which B#2 has pruned. Two pulls are under way: B#1 answers, then
    // B#2, which gives the pull that is recorded; then B#1 asks, and with it come its acknowledgement and its versions; then the batch of B#1 brings the row. And where B#1 has not asked there is no
    // acknowledgement, and the pull of B#2 "goes on counting".
    [RuleTheory("K-1", "X-3", "P-9")]
    [InlineData(true, 2)]
    [InlineData(true, 1)]
    [InlineData(false, 1)]
    public async Task K1_the_last_pull_counts_no_more_for_retention_where_the_acknowledgement_kept_was_an_older_instances(bool theOlderAsks, int versionOfTheCurrent)
    {
        var (w, hosts) = await World();
        await using var _ = w;
        await w.Elapse(PastTheAge);
        var last = (await w.ActAssertCommitted(new CreateLabel(w.B, w.Admin, "stores the running time"))).Last();
        var (siteB, b2) = await CurrentInstance(w);
        await w.SetBuild(b2, Builds.Rules(versionOfTheCurrent, 1));
        var row = await CreationOfTheRow(w, w.B, siteB);
        await w.ActAssertCommitted(new ConfigurePeer(b2, w.Admin, w.A, PeerAction.Deregister));
        AssertSetup((await w.RunJob(b2, SiteJob.ChangeLogPruning)).ChangesPruned.Contains(row), "B#2 to prune the creation of the row");
        var registers = new ConfigurePeer(b2, w.Admin, w.A, PeerAction.Register);
        await w.ActAssertCommitted(registers with { AcknowledgedPrunedChanges = (await w.Act(registers)).AssertRefused(RefusalKind.Unacknowledged).PrunedChanges });
        var page = (await w.CreateProjectWithPageAssertCommitted(b2)).Page;
        await w.ActAssertCommitted(new Delete(b2, w.Admin, page));
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        AssertSetup(!await HoldsTheRow(w, w.A, siteB) && (await w.Registers(w.A)).Pages.ContainsKey(page.Id), "A to hold what B#2 wrote, and no row of B's site");
        await w.Elapse(PastTheAge);

        var (siteA, host, opened) = ((await w.Replication(w.A)).Site, hosts.HostOf(w.A), false);
        var link = new JudgingInPartsModelTests.Channel(hosts.HostOf(w.B), siteA, w.B)
        {
            Meanwhile = async () =>
            {
                if (opened)
                {
                    (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
                    if (theOlderAsks)
                    {
                        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
                    }
                }
            },
        };
        Assert.Equal(ExchangeResult.Completed, (await host.OpenPull(link)).Result);
        opened = true;
        Assert.Equal(ExchangeResult.Completed, (await host.PullChanges(link, new StreamFetch(last.Coordinates.Stream, last.Coordinates.Sequence))).Result);

        Assert.True(await HoldsTheRow(w, w.A, siteB));
        var peer = (await w.Replication(w.A)).PeerOf(siteB)!;
        Assert.NotNull(peer.LastSuccessAt);
        Assert.NotEmpty(peer.ReportedHeads);
        Assert.Equal(RuleVersion.One, peer.ReportedRules?.Current);
        Assert.Empty(peer.AcknowledgedWatermarks);
        Assert.Equal(!theOlderAsks, peer.IsCurrent);
        Assert.Equal(theOlderAsks ? [] : [page], (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);

        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        Assert.True((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent);
        Assert.Equal(theOlderAsks && versionOfTheCurrent == 1 ? [page] : [], (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
    }

    // "An answer to a completion's call that finds a mark standing never puts a restore's peer out of reach, whoever gave it. At a restore without the row of the peer's site ... one from an instance not
    // known so is the last answer as any other is, and the peer is in reach." While a completion's call is under way another completion takes the mark from B#2, and B#1, which A knows as an older one,
    // is the last to answer an exchange: on the operator's acknowledgement the restore would open degraded.
    [RuleTheory("I-6", "I-10")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task I6_without_the_row_an_answer_that_finds_a_mark_standing_puts_the_peer_in_reach_but_for_an_older_instances(bool currentAnswers)
    {
        var asked = new Asked();
        var (w, hosts) = await World(null, asked.On);
        await using var _ = w;
        var (siteB, b2) = await CurrentInstanceKnownByItsRequest(w);
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, currentAnswers ? w.B : b2); // the load, and the completion's call, go to the other.
        asked.IsAnswered = false;
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, OpenDegradedIfUnreachable = true })).Instance;
        asked.IsAnswered = true;
        await w.Heal(a2, currentAnswers ? w.B : b2);
        AssertSetup((await w.Replication(a2)).HighWaterMark.Count == 0, "the mark to be pending");
        var host = hosts.HostOf(a2);
        var asks = asked.Asks;
        asked.Before = async () =>
        {
            (await w.Handshake(a2, b2)).AssertExchange(ExchangeResult.Completed);
            Assert.Equal(RestoreStep.Replaying, (await host.CompleteRestore()).Step);
            AssertSetup((await w.Replication(a2)).HighWaterMark.Count != 0, "B#2 to give the mark");
            (await w.Handshake(a2, w.B)).AssertExchange(ExchangeResult.Completed);
            AssertSetup(!await HoldsTheRow(w, a2, siteB), "A#2 to hold no row of B's site");
        };

        var completed = await host.CompleteRestore();

        AssertSetup(asked.Asks > asks, "the completion to ask");
        Assert.Equal((currentAnswers ? RestoreStep.Replaying : RestoreStep.OpenDegraded, null), (completed.Step, completed.Refusal));
    }

    // "A report kept from an instance that the row shows to be an older one is dropped." B#1 is the last to answer, and what it said of its heads is kept until its pull brings the row.
    [RuleFact("K-1", "I-5")]
    public async Task K1_what_an_older_instance_reported_is_dropped_with_the_row_and_what_the_current_one_reported_stays()
    {
        var (w, _) = await World();
        await using var _w = w;
        var (siteB, b2) = await CurrentInstanceKnownByItsRequest(w);
        var acknowledged = (await w.Replication(w.A)).PeerOf(siteB)!.AcknowledgedWatermarks;
        Assert.NotEmpty(acknowledged);
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        var kept = (await w.Replication(w.A)).PeerOf(siteB)!;
        Assert.NotNull(kept.LastSuccessAt);
        Assert.NotEmpty(kept.ReportedHeads);

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);

        var after = (await w.Replication(w.A)).PeerOf(siteB)!;
        Assert.Null(after.LastSuccessAt);
        Assert.Empty(after.ReportedHeads);
        Assert.Equal(acknowledged, after.AcknowledgedWatermarks);
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        Assert.NotNull((await w.Replication(w.A)).PeerOf(siteB)!.LastSuccessAt);
    }

    // ---- K-1, K-4: the alert of a refusal as not registered ----------------------------------------------------------------------------------------

    /// <summary>What A meets while it holds no row of B's site and shows the alert.</summary>
    public enum Met
    {
        AnswersAHandshake,
        AnswersALoad,
        AnswersACompletion,
        IsRefusedByTheSiteForItsVersion,
        RefusesForTheVersion,
        RefusesAsDeregistered,
        ShowsThatTheSiteHasGoneBack,
    }

    // "None ends the alert of a refusal as not registered, but for one that shows that the site has gone back and one that the site refuses for a rule version (K-4)." A refusal by the peer is no answer,
    // and "an exchange refused in another way, as deregistered or for a rule version", ends it too.
    [RuleTheory("K-1", "K-4", "P-9", "I-10")]
    [InlineData(Met.AnswersAHandshake, true)]
    [InlineData(Met.AnswersALoad, true)]
    [InlineData(Met.AnswersACompletion, true)]
    [InlineData(Met.IsRefusedByTheSiteForItsVersion, false)]
    [InlineData(Met.RefusesForTheVersion, false)]
    [InlineData(Met.RefusesAsDeregistered, false)]
    [InlineData(Met.ShowsThatTheSiteHasGoneBack, false)]
    public async Task K1_without_the_row_no_answer_ends_the_alert_of_a_refusal_as_not_registered_but_for_two(Met met, bool stands)
    {
        var (w, _) = await World(spec => spec with { SecondSiteInitialised = true });
        await using var _w = w;
        var siteB = (await w.Replication(w.B)).Site;
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.NotRegistered);
        var backup = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.AdminOf(w.B), w.A, PeerAction.Register));
        var a = w.A;
        switch (met)
        {
            case Met.AnswersAHandshake:
                (await w.Handshake(a, w.B)).AssertExchange(ExchangeResult.Completed);
                break;
            case Met.AnswersALoad:
                a = await Adopted(w, backup, acknowledged: false);
                AssertSetup((await w.Replication(a)).HighWaterMark.Count != 0, "B to answer the load");
                break;
            case Met.AnswersACompletion:
                await w.Cut(w.A, w.B);
                a = await Adopted(w, backup, acknowledged: false);
                await w.Heal(a, w.B);
                Assert.Equal(RestoreStep.Replaying, (await w.Act(new CompleteRestore(a))).Step);
                AssertSetup((await w.Replication(a)).HighWaterMark.Count != 0, "B to answer the completion");
                break;
            case Met.IsRefusedByTheSiteForItsVersion:
                await w.SetBuild(a, Builds.Rules(2, 2));
                (await w.Pull(a, w.B)).AssertExchange(ExchangeResult.RefusedRuleVersion);
                break;
            case Met.RefusesForTheVersion:
                await w.SetBuild(w.B, Builds.Rules(2, 2));
                (await w.Pull(a, w.B)).AssertExchange(ExchangeResult.RefusedRuleVersion);
                break;
            case Met.RefusesAsDeregistered:
                await w.ActAssertCommitted(new ConfigurePeer(w.B, w.AdminOf(w.B), w.A, PeerAction.Deregister));
                (await w.Pull(a, w.B)).AssertExchange(ExchangeResult.RefusedDeregistered);
                break;
            default:
                await w.ActAssertCommitted(new CreateProject(a, w.Admin, "lost", "Lost"));
                (await w.Pull(w.B, a)).AssertExchange(ExchangeResult.Completed);
                await w.PutBack(backup);
                (await w.Pull(a, w.B)).AssertExchange(ExchangeResult.GoneBack);
                break;
        }

        Assert.False(await HoldsTheRow(w, a, siteB));
        Assert.Equal(stands, (await w.Report(a)).Alerts.Any(x => x.Kind == AlertKind.PeerNotRegistered && x.IsActive));
    }

    // ---- K-1, I-7: pruned history ------------------------------------------------------------------------------------------------------------------

    // "That alert names the peer that answered, also at a site that has not registered it." B has pruned its own row. Registering B moves what it said to B's row: the alert needs no further exchange.
    [RuleFact("K-1", "K-4", "I-7")]
    public async Task K1_the_alert_of_pruned_history_rests_on_the_last_answer_of_a_peer_that_is_not_registered_and_goes_over_to_its_row()
    {
        var (w, _) = await World(spec => spec with { RegisterPeers = false });
        await using var _w = w;
        var siteB = (await w.Replication(w.B)).Site;
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PrunedHistory);
        await PrunesAllOfItsStream(w, w.B);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);

        Assert.Null((await w.Replication(w.A)).PeerOf(siteB));
        Assert.False(await HoldsTheRow(w, w.A, siteB));
        Assert.Equal(siteB, Assert.Single((await w.Report(w.A)).AssertAlertActive(AlertKind.PrunedHistory)).Origin);

        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        Assert.Equal(siteB, Assert.Single((await w.Report(w.A)).AssertAlertActive(AlertKind.PrunedHistory)).Origin);
    }

    // "The restore stops at the handshake or the answer that shows it, not when it is next completed" (I-7). The backup holds B's word that it had pruned its stream, kept as the last report or, after a
    // registration again, as what K-4 keeps of it, which "is no report for anything else". B is put back to before it pruned and answers the load: it serves all of its stream, and stops nothing.
    [RuleTheory("I-7", "K-4")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task I7_what_the_loaded_rows_keep_of_an_earlier_report_stops_no_restore_at_its_completion(bool registeredAgain)
    {
        var (w, _) = await World();
        await using var _w = w;
        var siteB = (await w.Replication(w.B)).Site;
        var beforePruning = await w.TakeBackup(w.B);
        await PrunesAllOfItsStream(w, w.B);
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Report(w.A)).AssertAlertActive(AlertKind.PrunedHistory);
        if (registeredAgain)
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
            await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        }

        (await w.Report(w.A)).AssertAlertActive(AlertKind.PrunedHistory);
        var backup = await w.TakeBackup(w.A);
        await w.PutBack(beforePruning);
        var a2 = await Adopted(w, backup, acknowledged: false);
        AssertSetup((await w.Replication(a2)).HighWaterMark.Count != 0 && !await HoldsTheRow(w, a2, siteB), "B to give the mark, and A#2 to hold no row of B's site");

        Assert.Equal(RestoreStep.Replaying, (await w.Act(new CompleteRestore(a2))).Step);

        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);
        (await w.Report(a2)).AssertNoActiveAlert(AlertKind.PrunedHistory);
    }

    // And where the word is that of B's current instance, B#2, and B#1, an older one, gives the mark: without the row no instance is known for an older one where a mark is taken. B#2 has pruned what A lacks of
    // B#1's stream, which lies below that mark; the completion asks nobody and does not stop, since what the site keeps of an earlier report "stops no restore".
    [RuleFact("I-7", "I-6")]
    public async Task I7_without_the_row_the_kept_word_of_the_current_instance_stops_no_restore_whose_mark_an_older_one_gave()
    {
        var (w, _) = await World();
        await using var _w = w;
        var ofB1 = await w.CurrentStream(w.B);
        var (_, b2) = await CurrentInstance(w);
        await w.ActAssertCommitted(new ConfigurePeer(b2, w.Admin, w.A, PeerAction.Deregister));
        await w.Elapse(PastTheAge);
        await w.RunJob(b2, SiteJob.ChangeLogPruning);
        var asked = (await w.Act(new ConfigurePeer(b2, w.Admin, w.A, PeerAction.Register))).AssertRefused(RefusalKind.Unacknowledged).PrunedChanges;
        await w.ActAssertCommitted(new ConfigurePeer(b2, w.Admin, w.A, PeerAction.Register) { AcknowledgedPrunedChanges = asked });
        AssertSetup((await w.Replication(b2)).LogStarts.ContainsKey(ofB1), "B#2 to have pruned of B#1's stream");
        (await w.Handshake(w.A, b2)).AssertExchange(ExchangeResult.Completed);
        (await w.Report(w.A)).AssertAlertActive(AlertKind.PrunedHistory);
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, b2);
        var a2 = await Adopted(w, backup, acknowledged: false);
        AssertSetup((await w.Replication(a2)).HighWaterMark.TryGetValue(ofB1, out var mark) && mark.Value > 0, "B#1 to give a mark for its stream");

        Assert.Equal(RestoreStep.Replaying, (await w.Act(new CompleteRestore(a2))).Step);

        (await w.Report(a2)).AssertAlertActive(AlertKind.PrunedHistory);
    }

    // Decision 148 (1), at a completion that asks nobody: A had heard from B#2, and then from B#1, that B#1 has pruned its stream. The backup holds both. B#2 answers the load, which takes its mark
    // from it; the completion finds the mark standing. "They show its incarnation retired or another that wins over it": it is B#1's word, and stops nothing.
    [RuleFact("I-7", "I-5")]
    public async Task I7_without_the_row_what_an_older_instance_had_said_it_pruned_stops_no_restore_at_a_completion_that_asks_nobody()
    {
        var (w, _) = await World();
        await using var _w = w;
        var (siteB, b2) = await CurrentInstanceKnownByItsRequest(w);
        await PrunesAllOfItsStream(w, w.B);
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        (await w.Report(w.A)).AssertAlertActive(AlertKind.PrunedHistory);
        var backup = await w.TakeBackup(w.A);
        await w.Cut(w.A, w.B);
        var a2 = await Adopted(w, backup, acknowledged: false);
        var mark = (await w.Replication(a2)).HighWaterMark;
        AssertSetup(mark.Count != 0 && !await HoldsTheRow(w, a2, siteB), "B#2 to give the mark, and A#2 to hold no row of B's site");

        Assert.Equal(RestoreStep.Replaying, (await w.Act(new CompleteRestore(a2))).Step);

        (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal(RestoreStep.Open, (await w.Act(new CompleteRestore(a2))).Step);
    }

    // Decision 148 (1): "Where neither the answer nor what was kept shows a newer instance, the one that answers is all that the site knows of the peer, and the restore stops".
    [RuleFact("I-7", "I-5")]
    public async Task I7_without_the_row_an_instance_that_nothing_shows_to_be_an_older_one_stops_the_restore_by_what_it_has_pruned()
    {
        var (w, _) = await World();
        await using var _w = w;
        var (_, b2) = await CurrentInstance(w);
        var backup = await w.TakeBackup(w.A);
        await PrunesAllOfItsStream(w, w.B);
        await w.Cut(w.A, b2);

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });

        Assert.Equal(RestoreStep.PrunedHistory, restored.Step);
    }

    // Decision 150 (2): "a restore without the row of its peer's site, whose mark stands, and an older instance that has pruned a change below the mark and answers the second completion. It does not
    // stop the restore, once where the site has kept a report of the current instance, and once where only that answer says that its sender is retired." B#1 gives the mark, and prunes then.
    [RuleTheory("I-7", "I-5", "I-6")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task I7_without_the_row_what_an_older_instance_has_pruned_below_a_standing_mark_does_not_stop_the_restore(bool knownByAKeptReport)
    {
        var asked = new Asked();
        var (w, hosts) = await World(null, asked.On);
        await using var _ = w;
        var (siteB, b2) = knownByAKeptReport ? await CurrentInstanceKnownByItsRequest(w) : await CurrentInstance(w);
        var backup = await w.TakeBackup(w.A);
        for (var i = 0; i < 2; i++)
        {
            (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed); // A#1 receives B#1's stream, and then acknowledges it.
        }

        await w.Elapse(PastTheAge);
        await w.Cut(w.A, b2);
        asked.IsAnswered = false; // the load asks B#1, which its completions ask as well, and nothing comes back.
        var a2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = false })).Instance;
        AssertSetup((await w.Replication(a2)).HighWaterMark.Count == 0, "the mark to be pending");
        asked.IsAnswered = true;
        await w.Cut(w.A, w.B);
        var host = hosts.HostOf(a2);
        var stream = await w.CurrentStream(w.B);
        var (before, asks) = (default(ReplicationState), asked.Asks);
        asked.Before = async () =>
        {
            Assert.Equal(RestoreStep.Replaying, (await host.CompleteRestore()).Step);
            before = await w.Replication(a2);
            AssertSetup(before.HighWaterMark.TryGetValue(stream, out var given) && given > Sequence.Zero, "the first answer to give the mark");
            if (!knownByAKeptReport)
            {
                // B#1 learns from A#1 that it is retired, and says so at the second answer.
                await w.Heal(w.A, b2);
                (await w.Handshake(w.A, b2)).AssertExchange(ExchangeResult.Completed);
                await w.Heal(w.A, w.B);
                (await w.Handshake(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
                AssertSetup((await w.Replication(w.B)).ReadOnly == ReadOnlyReason.IncarnationRetired, "B#1 to know that it is retired");
            }

            AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Any(c => c.Coordinates.Stream == stream), "B#1 to prune its stream");
        };

        var completed = await host.CompleteRestore();

        Assert.Equal(asks + 2, asked.Asks);
        Assert.Equal((RestoreStep.Replaying, null), (completed.Step, completed.Refusal));
        var after = await w.Replication(a2);
        Assert.Equal((SiteMode.Maintenance, before!.HighWaterMark), (after.Mode, after.HighWaterMark));
        Assert.False(await HoldsTheRow(w, a2, siteB));
        await w.Heal(a2, b2);
        for (var i = 0; i < 2; i++)
        {
            (await w.Pull(a2, b2)).AssertExchange(ExchangeResult.Completed);
        }

        Assert.NotEqual(RestoreStep.PrunedHistory, (await w.Act(new CompleteRestore(a2))).Step);
    }

    // Decision 122 (2): "none lowers a mark", nor does the transaction that brings the row. B#2 gives the mark, and B#1, which has received less, answers a handshake and the pull that brings the row.
    [RuleFact("I-7", "K-1")]
    public async Task I7_without_the_row_an_older_instance_lowers_no_mark()
    {
        var (w, _) = await World();
        await using var _w = w;
        var (siteB, b2) = await CurrentInstanceKnownByItsRequest(w);
        var backup = await w.TakeBackup(w.A);
        var written = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "written", "Written after the backup"))).Last();
        (await w.Pull(b2, w.A)).AssertExchange(ExchangeResult.Completed);
        var a2 = await Adopted(w, backup, acknowledged: false);
        AssertSetup((await w.Replication(a2)).HighWaterMark[written.Coordinates.Stream] == written.Coordinates.Sequence, "B#2 to give the mark");

        (await w.Handshake(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.False(await HoldsTheRow(w, a2, siteB));
        Assert.Equal(written.Coordinates.Sequence, (await w.Replication(a2)).HighWaterMark[written.Coordinates.Stream]);

        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.True(await HoldsTheRow(w, a2, siteB));
        Assert.Equal(written.Coordinates.Sequence, (await w.Replication(a2)).HighWaterMark[written.Coordinates.Stream]);
    }

    // ---- Helpers -----------------------------------------------------------------------------------------------------------------------------------

    private static readonly TimeSpan s_jump = TimeSpan.FromHours(1);

    private static async Task<(SpecWorld World, JudgingInPartsModelTests.WatchedHosts Hosts)> World(Func<WorldSpec, WorldSpec>? configure = null, Func<IPeerChannel, IPeerChannel>? ofALoad = null)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts { OnTheLinkOfALoad = ofALoad };
        return (SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider())
            .CreateAsync(configure?.Invoke(WorldSpec.TwoSites) ?? WorldSpec.TwoSites, TestContext.Current.CancellationToken)), hosts);
    }

    /// <summary>B#2 is restored beside B#1 while A is out of reach, and A has not been told of it.</summary>
    private static async Task<(SiteId SiteB, SiteRef Current)> CurrentInstance(SpecWorld w)
    {
        var siteB = (await w.Replication(w.B)).Site;
        var backup = await w.TakeBackup(w.B);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded && !await HoldsTheRow(w, w.A, siteB), $"B#2 to open degraded, and A to hold no row of B's site ({restored.Step})");
        await w.Heal(w.A, w.B);
        await w.Heal(w.A, restored.Instance);
        return (siteB, restored.Instance);
    }

    /// <summary>As <see cref="CurrentInstance"/>, and B#2 has asked A, which keeps its report.</summary>
    private static async Task<(SiteId SiteB, SiteRef Current)> CurrentInstanceKnownByItsRequest(SpecWorld w)
    {
        var found = await CurrentInstance(w);
        (await w.Pull(found.Current, w.A)).AssertExchange(ExchangeResult.Completed);
        return found;
    }

    /// <summary>
    /// In a world of two sites initialised apart: B#2, B's current instance, has asked A and may not write, so that it has registered nobody; it refuses A's pull. B#1 has registered A.
    /// </summary>
    private static async Task<SiteRef> RefusedAsNotRegisteredByTheCurrentInstance(SpecWorld w)
    {
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        var backup = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.AdminOf(w.B), w.A, PeerAction.Register));
        await w.Cut(w.A, w.B);
        var b2 = (await w.Restore(new RestoreBackup(backup) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true })).Instance;
        await w.Clock(b2, new ClockStep.JumpWallClock(s_jump));
        await w.Heal(w.A, b2);
        (await w.Pull(b2, w.A)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.NotRegistered);
        await w.Heal(w.A, w.B);
        return b2;
    }

    /// <summary>The instance deregisters A, prunes the whole of the stream it writes under, the creation of its row with it, and registers A again.</summary>
    private static async Task PrunesAllOfItsStream(SpecWorld w, SiteRef instance)
    {
        var head = (await w.ActAssertCommitted(new ConfigurePeer(instance, w.Admin, w.A, PeerAction.Deregister))).Last();
        await w.Elapse(PastTheAge);
        AssertSetup((await w.RunJob(instance, SiteJob.ChangeLogPruning)).ChangesPruned.Contains(head), $"{instance} to prune its stream to its head");
        await w.ActAssertCommitted(new ConfigurePeer(instance, w.Admin, w.A, PeerAction.Register) { AcknowledgedPrunedChanges = head.Coordinates.Sequence.Value });
    }

    private static async Task<SiteRef> Adopted(SpecWorld w, BackupRef backup, bool acknowledged)
    {
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true, OpenDegradedIfUnreachable = acknowledged });
        AssertSetup(restored is { Step: RestoreStep.Adopted, Refusal: null }, $"the restore to adopt ({restored.Step})");
        return restored.Instance;
    }

    private static async Task<ChangeRef> CreationOfTheRow(SpecWorld w, SiteRef at, SiteId site) =>
        (await w.Log(at)).Changes.Single(c => c.Envelope.EntityType == EntityKind.Site && c.Envelope.Operation == OperationKind.Create && c.Envelope.EntityId == new EntityId(site.Value)).Ref;

    /// <summary>What every restore of the world asks over the link of its load, and what goes on beside before the next request is answered.</summary>
    private sealed class Asked
    {
        public Func<Task>? Before { get; set; }

        public bool IsAnswered { get; set; } = true;

        public int Asks { get; private set; }

        public IPeerChannel On(IPeerChannel link) => new Channel(this, link);

        private sealed class Channel(Asked asked, IPeerChannel link) : IPeerChannel
        {
            public SiteRef Peer => link.Peer;

            public async Task<ExchangeMessage?> Send(ExchangeMessage request)
            {
                asked.Asks++;
                var before = asked.Before;
                asked.Before = null;
                await (before?.Invoke() ?? Task.CompletedTask);
                return asked.IsAnswered ? await link.Send(request) : null;
            }
        }
    }

    /// <summary>A link that alters an answer on its way.</summary>
    private sealed class Altering(IPeerChannel link, Func<JsonObject, JsonObject> answer) : IPeerChannel
    {
        public SiteRef Peer => link.Peer;

        public async Task<ExchangeMessage?> Send(ExchangeMessage message) =>
            new ExchangeMessage(Encoding.UTF8.GetBytes(answer((JsonObject)JsonNode.Parse(Encoding.UTF8.GetString((await link.Send(message))!.Content.Span))!).ToJsonString()));
    }
}
