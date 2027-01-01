using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// C-200: a restore whose rows hold the peer deregistered opens over whatever waits in its buffer (K-4, I-7, D-10; decision 157).
// The site restored is B, and its peer is A, which B can reach throughout and which holds what is missing.
public sealed class LeftWithNoPeerTests
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    private static readonly TimeSpan PastTheBound = TimeSpan.FromHours(25);
    internal static readonly EntityRef NeverArrives = new(EntityKind.Page, new EntityId(Guid.Parse("0190a000-0000-7000-8000-0000000c2001")));

    /// <summary>How the backup of a site that has deregistered its peer comes to be open.</summary>
    public enum OpenedBy
    {
        Rejoining,

        /// <summary>Stopped after its adoption, and completed.</summary>
        ACompletion,

        /// <summary>Restored isolated, and its replication enabled.</summary>
        AnEnabling,
    }

    // A#2 writes a page in a project of the stream of A#1, which B has not pulled: the page waits for its project.
    // Catches: a restore that waits for its own rows' marks with nobody to ask, and stays closed for good; one opened degraded; one
    // that asks the peer it has given up; a report that waits for the bound though nothing is going to arrive.
    [CaseTheory("C-200", "K-4", "I-7", "D-10", Phase = "1A")]
    [InlineData(OpenedBy.Rejoining)]
    [InlineData(OpenedBy.ACompletion)]
    [InlineData(OpenedBy.AnEnabling)]
    public async Task C200_a_restore_left_with_no_peer_opens_over_a_change_that_waits_for_a_missing_dependency_and_reports_it_at_once(OpenedBy by)
    {
        await using var w = await SpecWorld.TwoSites();
        var (a2, project) = await ProjectOfTheIncarnationBefore(w);
        var page = await w.ActAssertCommitted(new CreatePage(a2, w.Admin, project.Value, "Waits", "Text"));
        var waiting = page.Changes[0];
        (await w.PullThrough(w.B, a2, waiting)).AssertExchange(ExchangeResult.Completed);
        AssertWaitsFor(await w.Replication(w.B), waiting, project.Value);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.LostHistory);

        var b2 = await OpenedWithNoPeer(w, a2, by);

        AssertWaitsFor(await w.Replication(b2), waiting, project.Value);
        var lost = Assert.Single((await w.Report(b2)).AssertAlertActive(AlertKind.LostHistory));
        Assert.Equal(waiting.Coordinates.Stream.Site, lost.Origin);
        Assert.Equal([project.Value], lost.Subjects);
        Assert.Equal([waiting.Id], lost.Changes.Select(c => c.Id));
        Assert.Null((await w.Replication(a2)).IncarnationOf((await w.Replication(b2)).CurrentIncarnation)); // No exchange was made; a call would tell A#2 nothing.

        await w.ActAssertCommitted(new ConfigurePeer(b2, w.Admin, a2, PeerAction.Register));
        (await w.Pull(b2, a2)).AssertExchange(ExchangeResult.Completed); // D-5: what waited is judged in the batch that brings what it waited for.

        (await w.Replication(b2)).AssertBufferEmpty();
        (await w.Disposition(b2, project.Last())).AssertDisposition(ChangeDisposition.Applied, "the project, which was missing");
        (await w.Disposition(b2, waiting)).AssertDisposition(ChangeDisposition.Applied, "the page, which waited for it");
        (await w.Report(b2)).AssertNoActiveAlert(AlertKind.LostHistory);
        await w.Settle();
        await w.AssertFreshOk(a2, b2);
    }

    // The change that waits for skew is an hour ahead, and the one that waits as unknown is of a type that B's build does not know.
    // Time, and another build, judge nothing by themselves (T-4, D-9).
    // Catches: the restore opened over changes that wait for a missing dependency alone, as a seed is; what waits for something
    // else reported as lost; a change judged before an exchange, or left behind by the first one.
    [CaseTheory("C-200", "K-4", "I-7", "D-10", Phase = "1A")]
    [InlineData(BufferReason.ClockSkew, OpenedBy.Rejoining)]
    [InlineData(BufferReason.ClockSkew, OpenedBy.ACompletion)]
    [InlineData(BufferReason.ClockSkew, OpenedBy.AnEnabling)]
    [InlineData(BufferReason.UnknownOperation, OpenedBy.Rejoining)]
    [InlineData(BufferReason.UnknownOperation, OpenedBy.ACompletion)]
    [InlineData(BufferReason.UnknownOperation, OpenedBy.AnEnabling)]
    public async Task C200_it_opens_over_a_change_that_waits_for_skew_or_as_unknown_which_the_first_exchange_after_the_registration_judges(BufferReason reason, OpenedBy by)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        if (reason == BufferReason.ClockSkew)
        {
            await w.Skew(w.A, Hour);
        }
        else
        {
            await w.SetBuild(w.B, Builds.Unknown(EntityKind.Label, OperationKind.Create));
        }

        var waiting = (await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "waits"))).Last();
        (await w.Pull(w.B, w.A)).Got(waiting).AssertBuffered(reason);

        var b2 = await OpenedWithNoPeer(w, w.A, by);

        (await w.Replication(b2)).AssertBufferHolds(waiting, reason);
        var report = await w.Report(b2);
        var kind = reason == BufferReason.ClockSkew ? AlertKind.ClockSkewDeferred : AlertKind.BufferedUnknown;
        Assert.Contains(report.AssertAlertActive(kind).SelectMany(a => a.Changes), c => c.Id == waiting.Id);
        report.AssertNoActiveAlert(AlertKind.LostHistory);

        if (reason == BufferReason.ClockSkew)
        {
            await w.Elapse(Hour);
        }
        else
        {
            await w.SetBuild(b2, SiteBuild.Current);
        }

        (await w.Replication(b2)).AssertBufferHolds(waiting, reason);
        await w.ActAssertCommitted(new ConfigurePeer(b2, w.Admin, w.A, PeerAction.Register));
        (await w.Replication(b2)).AssertBufferHolds(waiting, reason);
        (await w.Pull(w.A, b2)).AssertExchange(ExchangeResult.Completed); // T-4: a site that is asked judges nothing.
        (await w.Replication(b2)).AssertBufferHolds(waiting, reason);

        var first = (await w.Handshake(b2, w.A)).AssertExchange(ExchangeResult.Completed);

        first.FromBufferOf(waiting).AssertDisposition(ChangeDisposition.Applied, "the change that waited");
        (await w.Report(b2)).AssertNoActiveAlert(kind);
        await w.Settle();
        await w.AssertFreshOk(w.A, b2);
    }

    // Row 157: what waits for an entity of a buffered purge is reported "with the purge that names what they wait for (D-10)", after
    // the bound, and the purges meant are "the ones that wait as unknown or for clock skew". r2 waits for r1, whose purge, of a
    // removal version that B does not implement, waits as unknown.
    // Catches: everything that waits for a missing dependency reported as lost at the opening.
    [CaseFact("C-200", "K-4", "I-7", "D-10", Phase = "1A")]
    public async Task C200_what_waits_for_an_entity_of_a_purge_buffered_as_unknown_is_reported_with_that_purge_after_the_bound_and_not_at_the_opening()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.SetBuild(w.A, Builds.Removal(EntityKind.PageRevision, 2));
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var r1 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "r1"))).Value;
        var purge = (await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(r1), "removed"))).Changes[0];
        var r2 = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, r1, "r2"))).Changes[0];
        var pull = await w.Pull(w.B, w.A);
        pull.Got(purge).AssertBuffered(BufferReason.UnknownOperation);
        pull.Got(r2).AssertBuffered(BufferReason.MissingDependencies);

        var b2 = await OpenedWithNoPeer(w, w.A, OpenedBy.Rejoining);

        var report = await w.Report(b2);
        report.AssertNoActiveAlert(AlertKind.LostHistory);
        Assert.Contains(report.AssertAlertActive(AlertKind.BufferedUnknown).SelectMany(a => a.Changes), c => c.Id == purge.Id);

        await w.Elapse(PastTheBound);
        report = await w.Report(b2);
        report.AssertNoActiveAlert(AlertKind.LostHistory);
        var waiting = report.AssertAlertActive(AlertKind.WaitingForUnknownPurge).SelectMany(a => a.Changes).Select(c => c.Id).ToHashSet();
        Assert.Equal([purge.Id, r2.Id], waiting);
    }

    // Row 157: "A purge that waits for a missing dependency is one that no origin writes (D-5). It accounts for nothing, and is itself
    // reported as lost history, and so is what waits for its entity." The purge of the page reaches B forged, depending on a page
    // that never arrives as well, and the page's second change waits for the page.
    // Catches: any buffered purge taken to account for what waits for its entity, which is then reported nowhere at the opening.
    [CaseFact("C-200", "K-4", "I-7", "D-10", Phase = "1A")]
    public async Task C200_a_purge_that_itself_waits_for_a_missing_dependency_accounts_for_nothing_and_both_are_reported_at_once()
    {
        await using var w = await SpecWorld.TwoSites();
        var (a2, page, renamed, purge) = await PurgeThatWaitsForAMissingDependencyAtB(w);

        var b2 = await OpenedWithNoPeer(w, a2, OpenedBy.Rejoining);

        AssertReportsBothAsLost(await w.Report(b2), page, renamed, purge);
    }

    /// <summary>
    /// B holds in its buffer, for a missing dependency each, a second change of a page that it lacks, and the page's purge, forged to
    /// depend on a page that never arrives as well. Gives the peer that wrote them, the page and the two.
    /// </summary>
    internal static async Task<(SiteRef Peer, EntityRef Page, ChangeRef Renamed, ChangeRef Purge)> PurgeThatWaitsForAMissingDependencyAtB(SpecWorld w)
    {
        await w.Settle();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "p", "P"))).Value;
        await w.Settle();
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Missing", "Text"))).Value.Page;
        var a2 = await Replaced(w);
        var renamed = (await w.ActAssertCommitted(new UpdatePage(a2, w.Admin, page) { Title = "Renamed" })).Last();
        (await w.PullThrough(w.B, a2, renamed)).AssertExchange(ExchangeResult.Completed);
        AssertWaitsFor(await w.Replication(w.B), renamed, page);
        var purge = (await w.ActAssertCommitted(new Expunge(a2, w.Admin, ExpungeTarget.Of(page), "removed"))).Changes[0];
        var forged = Assert.Single((await w.DeliverForged(w.B, purge, new Forgery.ExtraDependency(NeverArrives))).Delivered);
        forged.AssertBuffered(BufferReason.MissingDependencies, "the purge, also depending on a page that never arrives");
        return (a2, page, renamed, forged.Change);
    }

    /// <summary>One report of lost history names the page, the page that never arrives, and both changes, and no other report names any.</summary>
    internal static void AssertReportsBothAsLost(SiteReport report, EntityRef page, ChangeRef renamed, ChangeRef purge)
    {
        var lost = Assert.Single(report.AssertAlertActive(AlertKind.LostHistory));
        Assert.Equal(new HashSet<EntityRef> { page, NeverArrives }, lost.Subjects.ToHashSet());
        Assert.Equal(new HashSet<ChangeId> { renamed.Id, purge.Id }, lost.Changes.Select(c => c.Id).ToHashSet());
        report.AssertNoActiveAlert(AlertKind.WaitingForUnknownPurge);
        report.AssertNoActiveAlert(AlertKind.BufferedUnknown);
    }

    /// <summary>A creates a project that B does not pull, and is replaced by a restore: what it writes from then on is in another stream.</summary>
    private static async Task<(SiteRef Current, WriteOutcome<EntityRef> Project)> ProjectOfTheIncarnationBefore(SpecWorld w)
    {
        await w.Settle();
        var project = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "missing", "Missing"));
        return (await Replaced(w), project);
    }

    private static async Task<SiteRef> Replaced(SpecWorld w)
    {
        var restored = await w.Restore(new RestoreBackup(await w.TakeBackup(w.A)) { Rejoin = true });
        AssertSetup(restored.Step == RestoreStep.Open, $"A#2 to open ({restored.Step})");
        return restored.Instance;
    }

    private static void AssertWaitsFor(ReplicationState at, ChangeRef change, EntityRef missing) =>
        Assert.Equal([missing], at.AssertBufferHolds(change, BufferReason.MissingDependencies).MissingDependencies);

    /// <summary>B deregisters the peer, is backed up, and the backup is opened, not degraded.</summary>
    private static async Task<SiteRef> OpenedWithNoPeer(SpecWorld w, SiteRef peer, OpenedBy by)
    {
        await w.ActAssertCommitted(new ConfigurePeer(w.B, w.Admin, peer, PeerAction.Deregister));
        var backup = await w.TakeBackup(w.B);
        var report = await w.Restore(new RestoreBackup(backup) { Rejoin = by != OpenedBy.AnEnabling, StopBeforeReplay = by == OpenedBy.ACompletion });
        if (by == OpenedBy.AnEnabling)
        {
            AssertSetup(report.Step == RestoreStep.OpenIsolated, $"the restore to open isolated ({report.Step})");
            report = await w.Act(new EnableReplication(report.Instance));
        }
        else if (by == OpenedBy.ACompletion)
        {
            AssertSetup(report.Step == RestoreStep.Adopted, $"the restore to stop before its replay ({report.Step})");
            report = await w.Act(new CompleteRestore(report.Instance));
        }

        Assert.Equal((RestoreStep.Open, null), (report.Step, report.Refusal));
        Assert.Equal(SiteMode.Open, (await w.Replication(report.Instance)).Mode);
        return report.Instance;
    }
}
