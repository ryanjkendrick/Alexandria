using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// The product's side of the fuzzer's disagreements of P0-17, each by the number of the table
// "Disagreements found" in docs/implementation/fuzzer.md and the lead's ruling on it (decision 47).
public sealed class FuzzerFindingTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    // 18 (X-3): after a pull that was answered and of which nothing was applied, the peer is not
    // current. At the world's start B's stream holds its adoption and its registration of A, which A
    // has not pulled: a handshake, the first batch of one row, or a whole pull stopped before it
    // applies anything tells A of B's heads and leaves B not current. After a settle, which applies
    // B's heads, B is current; once B has written again, a handshake whose heads A has not applied
    // leaves it not current (11).
    [Theory]
    [InlineData("handshake at the start", false)]
    [InlineData("one row at the start", false)]
    [InlineData("a pull stopped before applying, at the start", false)]
    [InlineData("handshake after a settle", true)]
    [InlineData("handshake after B wrote again", false)]
    public async Task Finding_18_a_pull_of_which_the_reported_heads_are_not_applied_leaves_the_peer_not_current(string setting, bool current)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Elapse(TimeSpan.FromSeconds(1));
        var streamB = await w.CurrentStream(w.B);
        switch (setting)
        {
            case "handshake at the start":
                await w.Handshake(w.A, w.B);
                break;
            case "one row at the start":
                await w.PullBatch(w.A, w.B, streamB, 1);
                break;
            case "a pull stopped before applying, at the start":
                await w.Pull(w.A, w.B, new PullSelection.Everything(), p => p with { StopAfterApplying = 0 });
                await w.StartInstance(w.A);
                break;
            default:
                await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"));
                await w.Settle();
                if (setting == "handshake after B wrote again")
                {
                    await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "dev", "Dev"));
                }

                await w.Handshake(w.A, w.B);
                break;
        }

        var siteB = (await w.Replication(w.B)).Site;
        Assert.Equal(current, (await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent);
    }

    // 11 (X-3, decision 47): what a site records as its last success is the last exchange the peer's
    // current incarnation answered, with the heads it reported then; whether the pull has completed
    // is judged when a decision reads it. A pull that completed inside the window made B current; a
    // later handshake whose heads A has not applied makes it not current, though that pull is still
    // inside the window; once A has applied them, B is current again.
    [Fact]
    public async Task Finding_11_a_later_answer_whose_heads_are_not_applied_makes_the_peer_not_current()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        AssertSetup((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent, "B to be current at A after a settle");

        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "dev", "Dev"));
        await w.Elapse(TimeSpan.FromMinutes(1));
        await w.Handshake(w.A, w.B);
        Assert.False((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent);

        await w.Pull(w.A, w.B);
        Assert.True((await w.Replication(w.A)).PeerOf(siteB)!.IsCurrent);
    }

    // 20 (decision 47): an update that sets no field changes nothing and writes nothing; it
    // succeeds with no change, as re-creating a directory principal under the same name does. Each
    // update a write can leave empty: of a project, a page, a document, a principal, a local
    // credential, a model profile and a project's model policy.
    [Theory]
    [InlineData("project")]
    [InlineData("page")]
    [InlineData("document")]
    [InlineData("principal")]
    [InlineData("credential")]
    [InlineData("profile")]
    [InlineData("policy")]
    public async Task Finding_20_an_update_that_sets_no_field_succeeds_and_writes_nothing(string target)
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Doc", "f.txt", "bytes"))).Value.Document;
        var profile = (await w.ActAssertCommitted(new CreateModelProfile(w.A, w.Admin, new ModelProfileSpec("Chat", ModelRole.Chat, ModelBackend.Builtin, "chat-model")))).Value;
        await w.ActAssertCommitted(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project) { IsRestricted = true }));
        var before = (await w.Log(w.A)).Changes.Count;
        var registers = await w.Registers(w.A);

        var outcome = target switch
        {
            "project" => await w.Act(new UpdateProject(w.A, w.Admin, project)),
            "page" => await w.Act(new UpdatePage(w.A, w.Admin, page)),
            "document" => await w.Act(new UpdateDocument(w.A, w.Admin, document)),
            "principal" => await w.Act(new UpdatePrincipal(w.A, w.Admin, w.Admin)),
            "credential" => await w.Act(new SetCredential(w.A, w.Admin, w.Admin)),
            "profile" => await w.Act(new UpdateModelProfile(w.A, w.Admin, profile)),
            _ => await w.Act(new SetPolicy(w.A, w.Admin, new Policy.ProjectModelPolicy(project))),
        };

        Assert.True(outcome.IsCommitted, $"decision 47: the empty update succeeds ({outcome.Refusal?.Kind}).");
        Assert.Empty(outcome.Changes);
        Assert.Equal(before, (await w.Log(w.A)).Changes.Count);
        Assert.Equal(registers, await w.Registers(w.A));
    }

    // 21 (K-4): unlike a peer under I-8, the deregistering site pulls nothing more from the peer it
    // deregistered: A deregisters B, which has written since; A's pull of B is a peer out of reach,
    // and A takes nothing of B's.
    [Fact]
    public async Task Finding_21_the_deregistering_site_pulls_nothing_more_from_the_peer()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var later = (await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "later", "Later"))).Value;
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));

        (await w.Pull(w.A, w.B)).AssertExchange(ExchangeResult.Unreachable);
        Assert.False((await w.Registers(w.A)).Projects.ContainsKey(later.Id));
    }

    // 22, first half (I-5): the responder merges what the request says of the puller's incarnations
    // whatever streams and batches the pull then asks for. B is restored, so that its current
    // incarnation is new, and opens degraded; its first exchange with A is a pull of the kind named,
    // and in each A, the responder, holds B#2 as B's current incarnation and B#1 as retired.
    [Theory]
    [InlineData("everything")]
    [InlineData("random order in batches of 3")]
    [InlineData("one batch of A's stream")]
    [InlineData("handshake only")]
    public async Task Finding_22_the_responder_merges_the_pullers_incarnations_whatever_the_pull_asks_for(string selection)
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        var b1 = (await w.Replication(w.B)).CurrentIncarnation;
        var backup = await w.TakeBackup(w.B);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, $"B#2 to open degraded ({restored.Step})");
        var b2 = restored.Instance;
        var b2Incarnation = (await w.Replication(b2)).CurrentIncarnation;
        await w.Heal(w.A, b2);

        _ = selection switch
        {
            "everything" => await w.Pull(b2, w.A),
            "random order in batches of 3" => await w.Pull(b2, w.A, new PullSelection.RandomOrder(7), p => p with { BatchSize = 3 }),
            "one batch of A's stream" => await w.PullBatch(b2, w.A, await w.CurrentStream(w.A), 1),
            _ => await w.Handshake(b2, w.A),
        };

        var atA = (await w.Replication(w.A)).Incarnations.Where(i => i.Site == siteB).ToList();
        Assert.Contains(atA, i => i.Incarnation == b2Incarnation && i.IsCurrent);
        Assert.Contains(atA, i => i.Incarnation == b1 && !i.IsCurrent);
    }

    // 23 and 12 (T-6, decision 47): the SkewAccepted alert names the origin whose deferred changes
    // were accepted, and stands until the site's wall clock has passed the HLC of the override's
    // audit event, stamped after everything the override accepted; it does not depend on the change
    // log. B's clock runs 100 days ahead; A defers B's change and accepts the skew. 91 days on, with
    // A's log pruned, the alert stands; at the millisecond of the audit event's HLC it still stands,
    // and a millisecond later it is gone.
    [Fact]
    public async Task Finding_23_the_skew_accepted_alert_stands_until_the_wall_clock_has_passed_the_overrides_audit_event()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteB = (await w.Replication(w.B)).Site;
        await w.Skew(w.B, TimeSpan.FromDays(100));
        await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "ahead", "Ahead"));
        await w.Pull(w.A, w.B);
        await w.ActAssertCommitted(new AcceptSkew(w.A, w.Admin, w.B));
        Assert.Equal(siteB, Assert.Single((await w.Report(w.A)).AssertAlertActive(AlertKind.SkewAccepted)).Origin);

        await w.Elapse(w.A, PastTheAge);
        await w.RunJob(w.A, SiteJob.ChangeLogPruning);
        var report = await w.Report(w.A);
        report.AssertAlertActive(AlertKind.SkewAccepted);

        // Nothing was stamped at A after the override's audit event: how far A's HLC is ahead of
        // its wall clock is how far the audit event's is.
        var ahead = report.HlcAheadOfWallClock!.Value;
        await w.Elapse(w.A, ahead);
        Assert.Equal(TimeSpan.Zero, (await w.Report(w.A)).HlcAheadOfWallClock);
        (await w.Report(w.A)).AssertAlertActive(AlertKind.SkewAccepted);
        await w.Elapse(w.A, TimeSpan.FromMilliseconds(1));
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.SkewAccepted);
    }

    // 6 and 31 (D-1, decision 47): the entity a change updates is required without being listed;
    // an update that arrives before the creation of its row is buffered with the row named as
    // missing. A is backed up; A creates p and B renames it. A is restored and replays B's stream
    // first: B's update of p arrives before A#1's creation of p, and waits for p.
    [Fact]
    public async Task Finding_6_an_update_arriving_before_the_creation_of_its_row_waits_for_the_row()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var backup = await w.TakeBackup(w.A);
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        var rename = (await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Title = "renamed at B" })).Last();
        await w.Settle();

        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        AssertSetup(restored.Step == RestoreStep.Adopted, $"A#2 to stop before its replay ({restored.Step})");
        var a2 = restored.Instance;
        (await w.PullThrough(a2, w.B, rename)).Got(rename).AssertBuffered(BufferReason.MissingDependencies, "B's rename of p, before p's creation");
        var waiting = Assert.Single((await w.Replication(a2)).Buffer, b => b.Change.Id == rename.Id);
        Assert.Contains(page, waiting.MissingDependencies);
    }

    // 9 (X-3, decision 47): a stopped instance takes part in no exchange and counts no peer as
    // current.
    [Fact]
    public async Task Finding_9_a_stopped_instance_counts_no_peer_as_current()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var siteA = (await w.Replication(w.A)).Site;
        AssertSetup((await w.Replication(w.B)).PeerOf(siteA)!.IsCurrent, "A to be current at B after a settle");
        await w.StopInstance(w.B);
        Assert.False((await w.Replication(w.B)).PeerOf(siteA)!.IsCurrent);
    }

    // 26 (P-9, decision 47): the alert that a peer is below this site's minimum rule version stands
    // as soon as the site runs a build whose minimum is above the peer's last report; the refusal is
    // made in the handshake.
    [Fact]
    public async Task Finding_26_the_alert_of_a_peer_below_the_minimum_stands_as_soon_as_the_site_is_upgraded()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        (await w.Report(w.A)).AssertNoActiveAlert(AlertKind.PeerBelowMinimumRuleVersion);
        await w.SetBuild(w.A, Builds.Rules(2, 2));
        var siteB = (await w.Replication(w.B)).Site;
        Assert.Equal(siteB, Assert.Single((await w.Report(w.A)).AssertAlertActive(AlertKind.PeerBelowMinimumRuleVersion)).Origin);
    }

    // 5 (decision 47): a document version's view carries no content in phase 0; its bytes belong to
    // the blob store of phase 1A.
    [Fact]
    public async Task Finding_5_a_document_versions_view_carries_no_content()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var created = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Doc", "f.txt", "bytes"))).Value;
        var version = (await w.Registers(w.A)).Revisions[created.Version.Id];
        Assert.Null(version.Content);
        Assert.Equal("f.txt", version.FileName);
    }

    // 17 (decision 47): the ChangeRejected alert names the origin and the entity of the rejected
    // change. A's creation of a project, forged at other coordinates of A's stream, creates its
    // random-identifier row again: a fault, rejected at B (D-7).
    [Fact]
    public async Task Finding_17_the_rejection_alert_names_the_origin_and_the_entity()
    {
        await using var w = await SpecWorld.TwoSites();
        await w.Settle();
        var created = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"));
        await w.Settle();
        var forged = Assert.Single((await w.DeliverForged(w.B, created.Last(), new Forgery.OtherCoordinates())).Delivered);
        forged.AssertDisposition(ChangeDisposition.Rejected(RejectionReason.Fault), "the project created again at other coordinates, at B");

        var siteA = (await w.Replication(w.A)).Site;
        var alert = Assert.Single((await w.Report(w.B)).AssertAlertActive(AlertKind.ChangeRejected));
        Assert.Equal(siteA, alert.Origin);
        Assert.Contains(created.Value, alert.Subjects);
    }

    private static void AssertSetup(bool holds, string what) => Assert.True(holds, $"Setup: expected {what}.");
}
