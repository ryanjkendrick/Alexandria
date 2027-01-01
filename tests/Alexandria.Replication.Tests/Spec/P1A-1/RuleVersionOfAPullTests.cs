using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// X-3: a pull counts for retention "only if it was answered under the rule version that the site runs now", and P-9: "wherever that
// step runs, at a start on an earlier version and on a state that was put back as well, the last pull from each peer counts no
// more for retention from then on" (decision 163). It is the last sentence of C-075, which the two subjects below stand for.
//
// In every test but one A holds a page whose delete B has acknowledged and which is past the minimum age, and has just pulled from B, so
// that nothing but the rule versions stands between it and its purge. No time passes after that pull.
public sealed class RuleVersionOfAPullTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // ---- A start ---------------------------------------------------------------------------------------

    // B runs the one version and A the other, and A is started on B's: the version that B reported last is A's own from then on.
    // Catches: the purge issued at once, on a pull answered before the projections were computed anew; one version's direction
    // left out; the record of the pull cleared with it, which T-7, K-4 and G-7 read; a request of the peer, or an answer whose
    // heads are not applied yet, taken for the next pull.
    [SubjectTheory(Subjects.PullUnderAnotherRuleVersion, "X-3", "P-9", "163")]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    public async Task C075_a_site_started_on_another_rule_version_purges_nothing_by_retention_before_its_next_pull_has_completed(int from, int to)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.SetBuild(w.A, Builds.Rules(from, 1));
        await w.SetBuild(w.B, Builds.Rules(to, 1));
        var (page, _) = await AgedDelete(w);
        var siteB = (await w.Replication(w.B)).Site;
        var before = await AssertCounts(w, w.A, siteB, to);

        await w.SetBuild(w.A, Builds.Rules(to, 1));

        await AssertCountsNoMore(w, w.A, before);
        (await w.Pull(w.B, w.A)).AssertExchange(ExchangeResult.Completed);
        await AssertPurgesNothing(w, w.A);
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "new", "New"));
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        await AssertPurgesNothing(w, w.A);

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);

        Assert.True((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent);
        Assert.Equal([page], (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
        await w.AssertFreshOk(w.A, w.B);
    }

    // Decision 163: "This holds at every site, with the row of its peer's site and without." The row waits at A for clock skew when A
    // is started on the other version, and nothing that waits lets a peer be current (X-3). So what the start took back shows once the
    // operator's acceptance has applied the row, in no exchange: without the start the pull then counts, as KeptOfAnOlderInstanceTests has it.
    // Catches: the last pull taken back at the sites alone that hold the row, so that it counts once the row is there.
    [SubjectTheory(Subjects.PullUnderAnotherRuleVersion, "X-3", "P-9", "163")]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    public async Task A_site_without_the_peers_row_that_is_started_on_another_rule_version_has_no_pull_that_counts_either(int from, int to)
    {
        await using var w = await KeptOfAnOlderInstanceTests.RowWaitsForSkew();
        var siteB = (await w.Replication(w.B)).Site;
        await w.SetBuild(w.A, Builds.Rules(from, 1));
        await w.SetBuild(w.B, Builds.Rules(to, 1));
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        AssertSetup(!await WithoutThePeersRowTests.HoldsTheRow(w, w.A, siteB), "the row of B's site to wait for clock skew");
        var before = (await w.Replication(w.A)).PeerOf(siteB)!;

        await w.SetBuild(w.A, Builds.Rules(to, 1));

        await AssertCountsNoMore(w, w.A, before);
        await w.ActAssertCommitted(new AcceptSkew(w.A, w.Admin, w.B));
        AssertSetup(await WithoutThePeersRowTests.HoldsTheRow(w, w.A, siteB), "the override to apply the row");
        (await w.Replication(w.A)).AssertBufferEmpty();
        await AssertCountsNoMore(w, w.A, before);

        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);

        Assert.True((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent);
    }

    // The rule's own history: A runs version 2 and accepts nothing below it. It hears B's current instance, which runs version 2. An
    // older instance, of which A has not heard, asks under version 1 and is refused, and its version is the one recorded last.
    // Catches: the version of a refused message read beside a pull that another instance answered under another version.
    [SubjectFact(Subjects.PullUnderAnotherRuleVersion, "X-3", "P-9", "163")]
    public async Task A_site_started_on_the_version_that_it_refused_an_older_instance_for_purges_nothing_beside_the_current_ones_pull()
    {
        await using var w = await SpecWorld.TwoSites();

        await AssertNoPurgeOnTheVersionRefused(w, restored: false);
    }

    // K-4: a deregistration reports what the peer held and the site had not received, which it reads from the last pull's heads.
    // Catches: the heads cleared at the start, so that an operator is told that nothing is missing.
    [SubjectFact(Subjects.RuleVersionOfAPullHeld, "X-3", "K-4", "163")]
    public async Task After_such_a_start_a_deregistration_still_reports_what_the_site_has_not_received()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "missing", "Missing"));
        (await w.Handshake(w.A, w.B)).AssertExchange(ExchangeResult.Completed);

        await w.SetBuild(w.A, Builds.Rules(2, 1));

        Assert.Equal(1, (await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister))).Value.UnreceivedChanges);
    }

    // X-3: "from a start on a build of another one than its stored projections were computed under".
    // Catches: every change of build taken for one, so that an upgrade that changes no rule costs an exchange.
    [SubjectFact(Subjects.RuleVersionOfAPullHeld, "X-3", "P-9", "163")]
    public async Task A_start_on_another_build_of_the_same_rule_version_takes_nothing_back()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.SetBuild(w.A, Builds.Rules(2, 1));
        await w.SetBuild(w.B, Builds.Rules(2, 1));
        var (page, _) = await AgedDelete(w);
        var before = await AssertCounts(w, w.A, (await w.Replication(w.B)).Site, 2);

        await w.SetBuild(w.A, Builds.Rules(2, 2) with { UnknownChangeTypes = new ValueSet<ChangeType>([new ChangeType(EntityKind.Attachment, OperationKind.Create)]) });

        Assert.Equal(before, (await w.Replication(w.A)).PeerOf(before.Peer));
        Assert.Equal([page], (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
    }

    // P-9: "on a state that was put back as well". The state is of the one version, and the machine runs the other.
    // Catches: the pull of the rows that were put back, answered under their version, counted under the build's.
    [SubjectTheory(Subjects.PullUnderAnotherRuleVersion, "X-3", "P-9", "163")]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    public async Task A_state_put_back_under_another_rule_version_has_no_pull_that_counts(int from, int to)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.SetBuild(w.A, Builds.Rules(from, 1));
        await w.SetBuild(w.B, Builds.Rules(to, 1));
        var (page, _) = await AgedDelete(w);
        var siteB = (await w.Replication(w.B)).Site;
        var before = await AssertCounts(w, w.A, siteB, to);
        var backup = await w.TakeBackup(w.A);
        await w.SetBuild(w.A, Builds.Rules(to, 1));

        await w.PutBack(backup);

        await AssertCountsNoMore(w, w.A, before);
        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal([page], (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued);
    }

    // ---- A load ----------------------------------------------------------------------------------------

    /// <summary>What A is made from under the one version and loaded onto a build of the other.</summary>
    public enum Loaded
    {
        Backup,
        Seed,
    }

    // P-9: an instance "exchanges nothing, and opens to nobody, on projections computed under another version than its build's ...
    // the load of a backup or a seed does no later than its adoption". A backup or a seed made under the one version is loaded onto a
    // build of the other, the instance pulls from B, which runs that other one too, and both are started on the first again, B
    // telling A so by a request.
    // Catches: the stored version left as the load brought it, so that the start finds nothing to do, and the pull counts on.
    [SubjectTheory(Subjects.LoadedUnderAnotherRuleVersion, "P-9", "X-3", "163")]
    [InlineData(Loaded.Backup, 1, 2)]
    [InlineData(Loaded.Backup, 2, 1)]
    [InlineData(Loaded.Seed, 1, 2)]
    [InlineData(Loaded.Seed, 2, 1)]
    public async Task A_load_onto_another_rule_version_is_told_from_a_later_start_on_the_first(Loaded loaded, int from, int to)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.SetBuild(w.A, Builds.Rules(from, 1));
        await w.SetBuild(w.B, Builds.Rules(from, 1));
        var (page, _) = await AgedDelete(w);
        var siteB = (await w.Replication(w.B)).Site;
        var (backup, seed) = (await w.TakeBackup(w.A), await w.ExportSeed(w.B));
        await w.SetBuild(w.A, Builds.Rules(to, 1));
        await w.SetBuild(w.B, Builds.Rules(to, 1));
        var report = loaded == Loaded.Backup ? await w.Restore(new RestoreBackup(backup) { Rejoin = true }) : await w.SeedFrom(seed, w.A);
        AssertSetup(report.Step == RestoreStep.Open, $"the load to open ({report.Step})");
        var a2 = report.Instance;
        await w.Elapse(PastTheAge); // K-2: a seeded site measures the age of what it was given from its import.
        (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        await w.SetBuild(w.B, Builds.Rules(from, 1));
        (await w.Pull(w.B, a2)).AssertExchange(ExchangeResult.Completed);
        var before = await AssertCounts(w, a2, siteB, from);

        await w.SetBuild(a2, Builds.Rules(from, 1));

        await AssertCountsNoMore(w, a2, before);
        (await w.Pull(a2, w.B)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal([page], (await w.RunJob(a2, SiteJob.Retention)).PurgesIssued);
    }

    // Decision 163: "a backup taken under version 1 is restored onto a build of version 2, whose minimum is 2, and the stored version
    // still says 1. The site pulls from its peer's current instance, which runs version 2; an older instance of the peer sends a
    // request under version 1, which is refused, and its version is recorded. Within the freshness window the site is started on a
    // build of version 1".
    [SubjectFact(Subjects.LoadedUnderAnotherRuleVersion, "P-9", "X-3", "163")]
    public async Task A_backup_restored_onto_a_later_rule_version_and_started_on_its_own_purges_nothing_beside_the_current_instances_pull()
    {
        await using var w = await SpecWorld.TwoSites();

        await AssertNoPurgeOnTheVersionRefused(w, restored: true);
    }

    // ---- What the tests share --------------------------------------------------------------------------

    /// <summary>
    /// Two instances of B are made from one backup, and neither knows of the other: the first opens with A out of reach, and A never
    /// hears it; the second, later one is B's current instance and runs version 2. A comes to run version 2 with that as its minimum,
    /// by a start or as a restore of a backup taken under version 1, and both pull. The older one asks under version 1 and is
    /// refused. A is started on version 1.
    /// </summary>
    private static async Task AssertNoPurgeOnTheVersionRefused(SpecWorld w, bool restored)
    {
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Settle();
        var ofB = await w.TakeBackup(w.B);
        await w.Cut(w.A, w.B);
        var first = await w.Restore(new RestoreBackup(ofB) { Rejoin = true, ReplaceInstance = false, OpenDegradedIfUnreachable = true });
        AssertSetup(first.Step == RestoreStep.OpenDegraded, $"the older instance to open degraded ({first.Step})");
        var older = first.Instance;
        await w.Elapse(TimeSpan.FromMinutes(1)); // I-4: the second adopts a later incarnation, though it knows nothing of the first.
        await w.Heal(w.A, w.B);
        var second = await w.Restore(new RestoreBackup(ofB) { Rejoin = true, ReplaceInstance = false });
        AssertSetup(second.Step == RestoreStep.Open, $"the current instance to open ({second.Step})");
        var current = second.Instance;
        await w.StopInstance(w.B);
        await w.SetBuild(older, Builds.Rules(1, 1));
        await w.SetBuild(current, Builds.Rules(2, 1));
        await w.Elapse(PastTheAge);

        var a = w.A;
        if (restored)
        {
            await w.SetBuild(w.A, Builds.Rules(1, 1));
            (await w.Pull(w.A, current)).AssertExchange(ExchangeResult.Completed);
            var backup = await w.TakeBackup(w.A);
            await w.SetBuild(w.A, Builds.Rules(2, 2));
            var report = await w.Restore(new RestoreBackup(backup) { Rejoin = true });
            AssertSetup(report.Step == RestoreStep.Open, $"A#2 to open ({report.Step})");
            a = report.Instance;
        }
        else
        {
            await w.SetBuild(w.A, Builds.Rules(2, 2));
        }

        (await w.Pull(current, a)).AssertExchange(ExchangeResult.Completed);
        (await w.Pull(a, current)).AssertExchange(ExchangeResult.Completed);
        AssertSetup((await w.Replication(a)).IncarnationOf((await w.Replication(older)).CurrentIncarnation) is null, "A not to have heard of the older instance");
        await w.Heal(a, older);
        (await w.Pull(older, a)).AssertExchange(ExchangeResult.RefusedRuleVersion);
        var before = await AssertCounts(w, a, siteB, 1);

        await w.SetBuild(a, Builds.Rules(1, 1));

        await AssertCountsNoMore(w, a, before);
        (await w.Pull(a, current)).AssertExchange(ExchangeResult.Completed);
        await AssertPurgesNothing(w, a); // P-9: the peer runs version 2, and says so again.
        await w.SetBuild(current, Builds.Rules(1, 1));
        (await w.Pull(a, current)).AssertExchange(ExchangeResult.Completed);
        Assert.Equal([page], (await w.RunJob(a, SiteJob.Retention)).PurgesIssued);
    }

    /// <summary>A's page is deleted, B has acknowledged the delete, it is past the age, and each site has just pulled from the other.</summary>
    private static async Task<(EntityRef Page, ChangeRef Delete)> AgedDelete(SpecWorld w)
    {
        await w.Settle();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        var delete = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, page))).Last();
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        return (page, delete);
    }

    /// <summary>The site's last pull from the peer counts, and the version it heard last of the peer is the one given.</summary>
    private static async Task<PeerView> AssertCounts(SpecWorld w, SiteRef site, SiteId peer, int version)
    {
        var view = (await w.Replication(site)).PeerOf(peer)!;
        AssertSetup(view.IsCurrent, $"{site} to count its last pull");
        AssertSetup(view.ReportedRules?.Current == new RuleVersion(version), $"{site} to have heard version {version} last ({view.ReportedRules})");
        return view;
    }

    /// <summary>X-3: the last pull counts no more, and when it was and all that it reported stay.</summary>
    private static async Task AssertCountsNoMore(SpecWorld w, SiteRef site, PeerView before)
    {
        AssertSetup(before.LastSuccessAt is not null && before.ReportedHeads.Count != 0, "a pull to be recorded");
        Assert.Equal(before with { IsCurrent = false }, (await w.Replication(site)).PeerOf(before.Peer));
        await AssertPurgesNothing(w, site);
    }

    private static async Task AssertPurgesNothing(SpecWorld w, SiteRef site) =>
        Assert.Empty((await w.RunJob(site, SiteJob.Retention)).PurgesIssued);
}
