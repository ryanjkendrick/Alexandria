using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// T-4: "The buffer is judged again in every exchange in which the site pulls, one that is only a handshake included ... A site that
// is asked judges nothing in its buffer ... Nor does one whose pull is refused, by the peer or by the site itself for the rule
// version (P-9)" (decision 164, point 1). In every test a label of B's, or B's row, waits at A, for clock skew or as unknown, until nothing
// but a judging is missing for it to be applied: time has passed, or A runs a build that knows it.
public sealed class JudgedAtTheSitesOwnPullTests
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    // B asks A, for a handshake alone and for everything, and is served the change that waits nowhere but at A.
    // Catches: the buffer judged wherever a site takes part in an exchange, so that a request of the peer makes it apply what
    // waits; or judged at a pull with changes alone, so that A's handshake leaves it.
    [SubjectTheory(Subjects.JudgedAtTheSitesOwnPullHeld, "T-4", "D-9", "164")]
    [InlineData(BufferReason.ClockSkew)]
    [InlineData(BufferReason.UnknownOperation)]
    public async Task What_waits_in_the_buffer_of_a_site_that_is_asked_waits_on_until_the_site_itself_pulls(BufferReason reason)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var waiting = await WaitsForAJudgingAlone(w, reason);
        var before = await w.Replication(w.A);

        (await w.Handshake(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await AssertWaitsOn(w, waiting, reason, before);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await AssertWaitsOn(w, waiting, reason, before);

        await AssertAppliedAtTheSitesHandshake(w, waiting);
    }

    // The same of a row: B's clock is five minutes ahead from its first start, so that the creation of its `Site` row waits at A with all
    // that B has written. B then asks A, which has it registered, and says what it knows of B's incarnations.
    // Catches: the row applied at the peer's request, in an exchange that brings the site nothing and credits nobody to it, and what the
    // request says of incarnations merged into it.
    [SubjectFact(Subjects.JudgedAtTheSitesOwnPullHeld, "T-4", "K-1", "I-5", "164")]
    public async Task The_row_of_the_peers_site_waits_on_while_only_the_peer_pulls()
    {
        await using var w = await KeptOfAnOlderInstanceTests.RowWaitsForSkew();
        var ofB = (await w.Replication(w.B)).Site;
        var row = (await w.Log(w.B)).Changes.Single(c => c.Envelope.Type == new ChangeType(EntityKind.Site, OperationKind.Create) && c.Ref.Coordinates.Stream.Site == ofB).Ref;
        (await w.Pull(w.A, w.B)).Got(row).AssertBuffered(BufferReason.ClockSkew);
        await w.Elapse(Hour);
        var before = await w.Replication(w.A);

        (await w.Handshake(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await AssertWaitsOn(w, row, BufferReason.ClockSkew, before);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await AssertWaitsOn(w, row, BufferReason.ClockSkew, before);
        Assert.False(await WithoutThePeersRowTests.HoldsTheRow(w, w.A, ofB));

        await AssertAppliedAtTheSitesHandshake(w, row);
        Assert.True((await w.Replication(w.A)).IncarnationOf((await w.Replication(w.B)).CurrentIncarnation)?.IsCurrent);
    }

    /// <summary>Who refuses A's pull, and for what.</summary>
    public enum Refused
    {
        AsDeregistered,
        AsNotRegistered,
        ByThePeerForTheRuleVersion,
        ByTheSiteForTheRuleVersion,
    }

    // A later instance of B's, restored from before B had registered A, is the one that refuses A as not registered. Afterwards B
    // answers A again, and the next handshake applies what waited.
    // Catches: the buffer judged as a pull begins, before the site knows whether it has an answer; or after any pull, whatever
    // came of it.
    [SubjectTheory(Subjects.JudgedAtTheSitesOwnPullHeld, "T-4", "K-4", "P-9", "164")]
    [InlineData(Refused.AsDeregistered, BufferReason.ClockSkew)]
    [InlineData(Refused.AsDeregistered, BufferReason.UnknownOperation)]
    [InlineData(Refused.AsNotRegistered, BufferReason.ClockSkew)]
    [InlineData(Refused.AsNotRegistered, BufferReason.UnknownOperation)]
    [InlineData(Refused.ByThePeerForTheRuleVersion, BufferReason.ClockSkew)]
    [InlineData(Refused.ByThePeerForTheRuleVersion, BufferReason.UnknownOperation)]
    [InlineData(Refused.ByTheSiteForTheRuleVersion, BufferReason.ClockSkew)]
    [InlineData(Refused.ByTheSiteForTheRuleVersion, BufferReason.UnknownOperation)]
    public async Task A_pull_that_is_refused_judges_nothing_in_the_buffer(Refused refused, BufferReason reason)
    {
        await using var w = await SpecWorld.TwoSitesApart();
        var adminB = w.AdminOf(w.B);
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        var beforeRegistering = await w.TakeBackup(w.B);
        await w.ActAssertCommitted(new ConfigurePeer(w.B, adminB, w.A, PeerAction.Register));
        await w.Settle();
        var waiting = await WaitsForAJudgingAlone(w, reason);
        var (answers, expected) = (w.B, ExchangeResult.RefusedRuleVersion);
        switch (refused)
        {
            case Refused.AsDeregistered:
                await w.ActAssertCommitted(new ConfigurePeer(w.B, adminB, w.A, PeerAction.Deregister));
                expected = ExchangeResult.RefusedDeregistered;
                break;
            case Refused.AsNotRegistered:
                await w.Cut(w.A, w.B);
                var restored = await w.Restore(new RestoreBackup(beforeRegistering) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
                AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"B#2 to open degraded ({restored.Step})");
                answers = restored.Instance;
                await w.Heal(w.A, answers);
                await w.Heal(w.A, w.B);
                expected = ExchangeResult.NotRegistered;
                break;
            case Refused.ByThePeerForTheRuleVersion:
                await w.SetBuild(w.B, Builds.Rules(2, 2));
                break;
            default:
                await w.SetBuild(w.A, Builds.Rules(2, 2));
                break;
        }

        var before = await w.Replication(w.A);

        (await w.Handshake(w.A, answers)).AssertExchange(expected);
        await AssertWaitsOn(w, waiting, reason, before);
        (await w.Pull(w.A, answers)).AssertExchange(expected);
        await AssertWaitsOn(w, waiting, reason, before);

        if (refused == Refused.AsDeregistered)
        {
            await w.ActAssertCommitted(new ConfigurePeer(w.B, adminB, w.A, PeerAction.Register));
        }

        await w.SetBuild(w.A, SiteBuild.Current);
        await w.SetBuild(w.B, SiteBuild.Current);
        await AssertWaitsOn(w, waiting, reason, before);
        await AssertAppliedAtTheSitesHandshake(w, waiting);
    }

    /// <summary>A has received a label of B's that it could not apply then, and could apply now.</summary>
    private static async Task<ChangeRef> WaitsForAJudgingAlone(SpecWorld w, BufferReason reason)
    {
        if (reason == BufferReason.ClockSkew)
        {
            await w.Skew(w.B, Hour);
        }
        else
        {
            await w.SetBuild(w.A, Builds.Unknown(EntityKind.Label, OperationKind.Create));
        }

        var waiting = (await w.ActAssertCommitted(new CreateLabel(w.B, w.AdminOf(w.B), "waits"))).Last();
        (await w.Pull(w.A, w.B)).Got(waiting).AssertBuffered(reason);
        if (reason == BufferReason.ClockSkew)
        {
            await w.Elapse(Hour);
        }
        else
        {
            await w.SetBuild(w.A, SiteBuild.Current);
        }

        return waiting;
    }

    private static async Task AssertWaitsOn(SpecWorld w, ChangeRef waiting, BufferReason reason, ReplicationState before)
    {
        var now = await w.Replication(w.A);
        now.AssertBufferHolds(waiting, reason);
        Assert.Equal(before.Buffer, now.Buffer);
        Assert.Equal(before.CursorOf(waiting.Coordinates.Stream), now.CursorOf(waiting.Coordinates.Stream));
        var kind = reason == BufferReason.ClockSkew ? AlertKind.ClockSkewDeferred : AlertKind.BufferedUnknown;
        Assert.Contains((await w.Report(w.A)).AssertAlertActive(kind).SelectMany(a => a.Changes), c => c.Id == waiting.Id);
    }

    private static async Task AssertAppliedAtTheSitesHandshake(SpecWorld w, ChangeRef waiting)
    {
        var own = (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);

        own.FromBufferOf(waiting).AssertDisposition(ChangeDisposition.Applied, "what waited, at the site's own answered pull");
        (await w.Replication(w.A)).AssertBufferEmpty();
    }
}
