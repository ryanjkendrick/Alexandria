using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P1A_1;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// I-9, I-10: what an instance does in an exchange once it takes part in none. These tests run on the model alone.
public sealed class OutOfExchangeModelTests
{
    // I-10: an instance that has gone back "applies and records nothing of one that was under way when it stopped, a refusal included"; K-2: "the puller that is refused records the
    // refusal and stores the counter, unless it has gone back meanwhile". The answer to B's handshake is on its way when another exchange shows B that it has gone back. One answer is no
    // refusal: that of an instance of A that lacks what B lost, and so does not show it. Another shows it again, and is dropped whole all the same: the peer is out of reach, and the
    // exchange has not found the instance gone back (decision 146 (6), which added the row). The control goes on as before, and takes the refusal. A has no row for B until it registers it.
    [RuleTheory("I-10", "K-2", "K-4", "P-9")]
    [InlineData("deregistered", true)]
    [InlineData("not registered", true)]
    [InlineData("rule version", true)]
    [InlineData("answered", true)]
    [InlineData("answered, and shows it", true)]
    [InlineData("deregistered", false)]
    [InlineData("not registered", false)]
    [InlineData("rule version", false)]
    [InlineData("answered", false)]
    public async Task I10_an_answer_to_the_handshake_of_an_instance_that_has_gone_back_meanwhile_is_not_recorded(string answer, bool goesBack)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts, registered: false);
        if (answer != "not registered")
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        }

        await w.Pull(w.A, w.B);
        var backup = await w.TakeBackup(w.B);
        var ofA = await w.TakeBackup(w.A);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "lost", "Lost"));
        await w.Pull(w.A, w.B);
        if (goesBack)
        {
            await w.PutBack(backup);
        }

        var responder = w.A;
        switch (answer)
        {
            case "deregistered":
                await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
                break;
            case "rule version":
                await w.SetBuild(w.A, Builds.Rules(2, 2));
                break;
            case "answered":
                await w.Cut(w.B, w.A);
                responder = (await w.Restore(new RestoreBackup(ofA) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true })).Instance;
                await w.Heal(w.B, w.A);
                break;
        }

        var stored = TimeSpan.Zero;
        var before = await w.Replication(w.B);
        var channel = new JudgingInPartsModelTests.Channel(hosts.HostOf(responder), before.Site, responder)
        {
            Meanwhile = async () =>
            {
                if (goesBack)
                {
                    // A answers B again, and shows it.
                    if (answer is "deregistered" or "not registered")
                    {
                        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
                    }
                    else if (answer == "rule version")
                    {
                        await w.SetBuild(w.A, SiteBuild.Current);
                    }

                    (await w.Handshake(w.B, w.A)).AssertExchange(ExchangeResult.GoneBack);
                }

                stored = await StoppedRestoreTests.Stored(w, w.B);
                await w.Elapse(TimeSpan.FromMinutes(10));
                before = await w.Replication(w.B);
            },
        };

        var handshake = await hosts.HostOf(w.B).OpenPull(channel);

        var refusal = answer switch
        {
            "deregistered" => ExchangeResult.RefusedDeregistered,
            "not registered" => ExchangeResult.NotRegistered,
            "rule version" => ExchangeResult.RefusedRuleVersion,
            _ => ExchangeResult.Completed,
        };
        Assert.Equal(goesBack ? ExchangeResult.Unreachable : refusal, handshake.Result);
        Assert.Equal(goesBack ? TimeSpan.Zero : TimeSpan.FromMinutes(10), await StoppedRestoreTests.Stored(w, w.B) - stored);
        var report = await w.Report(w.B);
        var alerts = report.Alerts.Where(a => a.IsActive).Select(a => a.Kind).ToList();
        Assert.Equal(goesBack, alerts.Contains(AlertKind.GoneBack));
        Assert.Equal(!goesBack && answer == "deregistered", alerts.Contains(AlertKind.DeregisteredByPeer));
        Assert.Equal(!goesBack && answer == "not registered", alerts.Contains(AlertKind.PeerNotRegistered));
        if (goesBack)
        {
            Assert.Equal(before, await w.Replication(w.B));
        }
    }

    // An instance that the handshake of a pull has stopped at pruned history, or that has gone back since, sends no request for the stream that the handshake selected. The control is
    // a restore in its replay.
    [RuleTheory("I-9", "I-10", "I-7")]
    [InlineData("pruned history")]
    [InlineData("gone back")]
    [InlineData("takes part")]
    public async Task I9_an_instance_that_has_stopped_asks_for_no_changes(string how)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = await World(hosts, registered: true);
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var needed = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "needed", "Needed"))).Last();
        await w.Settle();
        if (how == "pruned history")
        {
            await w.Elapse(TimeSpan.FromDays(91));
            await w.Settle();
            AssertSetup((await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned.Contains(needed), "B to prune the project");
        }

        var later = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "later", "Later"))).Last();
        var a = w.A;
        if (how == "gone back")
        {
            await w.PutBack(backup);
        }
        else
        {
            await w.Cut(w.A, w.B);
            a = (await w.Restore(new RestoreBackup(backup) { Rejoin = true })).Instance;
            await w.Heal(a, w.B);
        }

        var requests = 0;
        var channel = new JudgingInPartsModelTests.Channel(hosts.HostOf(w.B), (await w.Replication(a)).Site, w.B)
        {
            Meanwhile = () =>
            {
                requests++;
                return Task.CompletedTask;
            },
        };
        var handshake = await hosts.HostOf(a).OpenPull(channel);
        var state = await w.Replication(a);
        AssertSetup(how switch
        {
            "gone back" => state.Mode == SiteMode.GoneBack,
            "pruned history" => state.RestoreStep == RestoreStep.PrunedHistory && handshake.Streams.Any(s => s.Stream == later.Coordinates.Stream),
            _ => handshake.Result == ExchangeResult.Completed && state.RestoreStep != RestoreStep.PrunedHistory,
        }, "the handshake to leave the instance as asked");
        requests = 0;

        var batch = await hosts.HostOf(a).PullChanges(channel, new StreamFetch(later.Coordinates.Stream, later.Coordinates.Sequence));

        var takesPart = how == "takes part";
        Assert.Equal((takesPart ? 1 : 0, takesPart ? ExchangeResult.Completed : ExchangeResult.Unreachable), (requests, batch.Result));
        Assert.Equal(takesPart, batch.Delivered.Any(d => d.Change == later));
        Assert.Equal(takesPart, (await w.Registers(a)).Projects.Values.Any(p => p.Origin == later.Coordinates));
    }

    private static async Task<SpecWorld> World(JudgingInPartsModelTests.WatchedHosts hosts, bool registered) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider())
            .CreateAsync(WorldSpec.TwoSites with { RegisterPeers = registered }, TestContext.Current.CancellationToken));
}
