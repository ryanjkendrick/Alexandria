using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// The model's readings that seeds 1248, 1530, 1801, 1418, 1519, 1940 and 1543 of round eighteen showed and decision 78 settles (items M68 to M72), each with a plain case
// beside it where one shows the change is no wider than the sentence. These run on the model alone, whichever implementation the run selects.
public sealed class DecisionSeventyEightModelTests
{
    private static readonly TimeSpan NinetyOneDays = TimeSpan.FromSeconds(7862400);

    // ---- M68: G-7 (decision 78), the queue between two passes -----------------------------------------------------------------------------------

    // "What the reconciler has queued for local embedding is what its last pass decided and stays so until the next, with two exceptions that take an entry off at once:
    // the site's own publication of the vectors the entry asked for, which is the work done, and the purge of its source" (G-7). Seed 1248: A's site row does not serve the
    // space, so B's reconciler queues A's source at once; B then publishes its vectors. The entry leaves the queue with that publication. The model rebuilt its queue only
    // at the reconciler's pass, and went on showing the entry.
    [RuleFact("G-7")]
    public async Task M68_the_sites_own_publication_of_the_vectors_takes_the_entry_off_the_queue()
    {
        await using var w = await ModelWorld();
        var (space, _, page, generation) = await QueuedAtB(w);

        await EmbedAssertCommitted(w, w.B, page.Revision, page.Page, generation, space);

        Assert.Empty((await w.Derived(w.B)).DueForLocalEmbedding);
    }

    // "Vectors received from another site meanwhile leave the entry to the next pass, which finds them" (G-7). As above, but A takes the space and publishes the vectors,
    // and B receives them: the entry stays until B's next pass, which finds the vectors and queues nothing.
    [RuleFact("G-7")]
    public async Task M68_vectors_received_from_another_site_leave_the_entry_to_the_next_pass()
    {
        await using var w = await ModelWorld();
        var (space, profile, page, generation) = await QueuedAtB(w);
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        await EmbedAssertCommitted(w, w.A, page.Revision, page.Page, generation, space);

        await w.Settle();

        AssertSetup((await w.Derived(w.B)).Embeddings.Values.Any(e => e.Space == space), "B to hold A's vectors");
        Assert.Contains(new SourceInSpace(page.Revision, space), (await w.Derived(w.B)).DueForLocalEmbedding);
        var reconciled = await w.RunJob(w.B, SiteJob.EmbeddingReconciler);
        Assert.Empty(reconciled.QueuedForLocalEmbedding);
        Assert.Empty((await w.Derived(w.B)).DueForLocalEmbedding);
    }

    // ---- M69: G-7 (decision 78), the grace period counted once ---------------------------------------------------------------------------------

    // "The grace period is counted once, from when the site first held that generation: a source that stops being current or embeddable and is so again later does not start
    // it anew, and where it has run the site embeds locally at the reconciler's next pass" (G-7). Seed 1530: both sites serve the space; B first holds A's generation; B adds a
    // revision, so A's revision is not current; 91 days on, B expunges its revision and A's is current again; the sites settle, so A was reached just now. The grace period
    // ran from when B first held the generation, and B's next pass queues the source. The model counted from when it last noted the source as lacking vectors, the expunge.
    [RuleFact("G-7")]
    public async Task M69_the_grace_period_runs_from_first_held_and_does_not_start_anew()
    {
        await using var w = await ModelWorld();
        var (space, page) = await SourceCurrentAgainAtB(w, NinetyOneDays);

        var reconciled = await w.RunJob(w.B, SiteJob.EmbeddingReconciler);

        Assert.Contains(new SourceInSpace(page.Revision, space), reconciled.QueuedForLocalEmbedding);
    }

    // The plain case: the same history with no time passed. The grace period has not run since B first held the generation, A serves the space and was reached just now,
    // so B waits for A's vectors and queues nothing.
    [RuleFact("G-7")]
    public async Task M69_within_the_grace_period_from_first_held_the_site_waits()
    {
        await using var w = await ModelWorld();
        var (space, page) = await SourceCurrentAgainAtB(w, TimeSpan.Zero);

        var reconciled = await w.RunJob(w.B, SiteJob.EmbeddingReconciler);

        Assert.DoesNotContain(new SourceInSpace(page.Revision, space), reconciled.QueuedForLocalEmbedding);
    }

    // ---- M70: X-6, X-7 (decision 78), an attachment known only by its purge row -----------------------------------------------------------------

    // "The purge row of an attachment does not name its page, as a revision's names what it belonged to, so a site that holds of an attachment only its purge row, as one
    // seeded after the purge, refuses another expunge of it in the same way" (X-6), as of something it never held. Seed 1801: B adds an attachment, A expunges it, A is seeded
    // again from B and expunges it again. The expunge is refused as invalid at its check and keeps nothing. The model took the attachment as its own root and threw.
    [RuleFact("X-6", "X-7")]
    public async Task M70_an_expunge_of_an_attachment_held_only_by_its_purge_row_is_refused()
    {
        await using var w = await ModelWorld();
        var (seeded, attachment, _) = await AttachmentPurgedThenSeeded(w);

        var outcome = await w.Act(new Expunge(seeded, w.Admin, ExpungeTarget.Of(attachment), "reason 157"));

        outcome.AssertRefused(RefusalKind.Invalid);
    }

    // An expunge "is checked as a whole before anything is written, so that an expunge naming something it cannot purge is refused with nothing kept" (X-7). The same
    // attachment named with a live page of the seeded site: the whole expunge is refused, and the page is still held.
    [RuleFact("X-6", "X-7")]
    public async Task M70_an_expunge_naming_such_an_attachment_with_a_page_is_refused_as_a_whole()
    {
        await using var w = await ModelWorld();
        var (seeded, attachment, project) = await AttachmentPurgedThenSeeded(w);
        var other = (await w.ActAssertCommitted(new CreatePage(seeded, w.Admin, project, "Other", "other"))).Value;

        var outcome = await w.Act(new Expunge(seeded, w.Admin, ExpungeTarget.Of(attachment, other.Page), "reason"));

        outcome.AssertRefused(RefusalKind.Invalid);
        Assert.True((await w.Registers(seeded)).Pages.ContainsKey(other.Page.Id));
    }

    // The plain case beside it: a revision's purge row names what it belonged to and carries its stub, so a site seeded after the revision's expunge and its page's still
    // names what another purge of it carries, and the expunge is committed; the purge merges (X-1, X-7).
    [RuleFact("X-6", "X-7")]
    public async Task M70_a_revision_held_only_by_its_purge_row_may_still_be_expunged_again()
    {
        await using var w = await ModelWorld();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        await w.Settle();
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page", "purged"))).Value;
        var revision = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page.Page, page.Revision, "second"))).Value;
        await w.Settle();
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(revision), "first"));
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page.Page), "page"));
        await w.Settle();
        var seeded = (await w.SeedFrom(await w.ExportSeed(w.B), w.A)).Instance;
        AssertSetup(!(await w.Registers(seeded)).Revisions.ContainsKey(revision.Id), "the seeded site to hold no row of the revision");

        await w.ActAssertCommitted(new Expunge(seeded, w.Admin, ExpungeTarget.Of(revision), "again"));
    }

    // ---- M71: D-1 (decision 78), a requested parent in another project -------------------------------------------------------------------------

    // "So is a write that names, as a page's requested parent, a page the site holds in another project than the page's own, or for a move than the project moved to ... The
    // check is the writer's, at a creation, an update and a move alike" (D-1). Seeds 1418, 1519 and 1940 show the creation; the update and the move are from the sentence.
    // Each is refused as invalid and keeps nothing. The model refused only a parent it did not hold, and committed the page displaced.
    [RuleTheory("D-1", "P-2")]
    [InlineData("creation")]
    [InlineData("update")]
    [InlineData("move")]
    public async Task M71_a_requested_parent_in_another_project_is_refused(string write)
    {
        await using var w = await ModelWorld();
        var (first, second) = await TwoProjects(w);
        var inSecond = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, second, "In second", "text"))).Value.Page;
        var inFirst = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, first, "In first", "text"))).Value.Page;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, first, "Page", "text"))).Value.Page;
        var pagesBefore = (await w.Registers(w.A)).Pages.Count;

        var outcome = write switch
        {
            "creation" => (await w.Act(new CreatePage(w.A, w.Admin, first, "Child", "text") { RequestedParent = inSecond })).AssertRefused(RefusalKind.Invalid),
            "update" => (await w.Act(new UpdatePage(w.A, w.Admin, page) { RequestedParent = inSecond })).AssertRefused(RefusalKind.Invalid),
            _ => (await w.Act(new Move(w.A, w.Admin, page, second) { RequestedParent = inFirst })).AssertRefused(RefusalKind.Invalid),
        };

        Assert.NotNull(outcome);
        var registers = await w.Registers(w.A);
        Assert.Equal(pagesBefore, registers.Pages.Count);
        Assert.Equal(first, registers.Pages[page.Id].ProjectId.Value);
        Assert.Null(registers.Pages[page.Id].RequestedParent.Value);
    }

    // The plain cases: a parent in the page's project, or in the project moved to, is committed and effective; one in the project that is deleted is committed too (the
    // sentence is not about it), and P-2 places the page at the root and flags it.
    [RuleTheory("D-1", "P-2")]
    [InlineData("creation")]
    [InlineData("update")]
    [InlineData("move")]
    [InlineData("deleted parent")]
    public async Task M71_a_requested_parent_in_the_pages_project_is_committed(string write)
    {
        await using var w = await ModelWorld();
        var (first, second) = await TwoProjects(w);
        var inSecond = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, second, "In second", "text"))).Value.Page;
        var inFirst = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, first, "In first", "text"))).Value.Page;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, first, "Page", "text"))).Value.Page;

        EntityRef child = page, parent = inFirst;
        var displaced = false;
        switch (write)
        {
            case "creation":
                child = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, first, "Child", "text") { RequestedParent = inFirst })).Value.Page;
                break;
            case "update":
                await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { RequestedParent = inFirst });
                break;
            case "move":
                await w.ActAssertCommitted(new Move(w.A, w.Admin, page, second) { RequestedParent = inSecond });
                parent = inSecond;
                break;
            default:
                await w.ActAssertCommitted(new Delete(w.A, w.Admin, inFirst));
                child = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, first, "Child", "text") { RequestedParent = inFirst })).Value.Page;
                displaced = true;
                break;
        }

        var tree = (await w.Projections(w.A)).Tree[child.Id];
        Assert.Equal(displaced, tree.IsDisplaced);
        Assert.Equal(displaced ? null : parent, tree.Parent);
        Assert.Equal(parent, (await w.Registers(w.A)).Pages[child.Id].RequestedParent.Value);
    }

    // "A received change is applied as it is, and P-2 decides" (D-1). B creates a child under a page of the project, which is valid where B writes it; A meanwhile moves
    // the parent to another project. Both sites apply both changes, and P-2 places the child at its project's root, flagged.
    [RuleFact("D-1", "P-2")]
    public async Task M71_a_received_change_is_applied_as_it_is_and_P2_decides()
    {
        await using var w = await ModelWorld();
        var (first, second) = await TwoProjects(w);
        var parent = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, first, "Parent", "text"))).Value.Page;
        await w.Settle();
        var child = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, first, "Child", "text") { RequestedParent = parent })).Value.Page;
        await w.ActAssertCommitted(new Move(w.A, w.Admin, parent, second));

        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.True((await w.Registers(site)).Pages.ContainsKey(child.Id));
            var tree = (await w.Projections(site)).Tree[child.Id];
            Assert.True(tree.IsDisplaced);
            Assert.Null(tree.Parent);
        }
    }

    // ---- M72: X-3 (decision 78), the order of a retention run ----------------------------------------------------------------------------------

    // "A run of the retention job issues its purges in a fixed order: deleted pages, then deleted documents, then deleted projects, each kind in ascending order of
    // identifier" (X-3). Seed 1543 purged three pages in one run. Here four deleted pages are created by the two sites in turn, so that the order of their creations'
    // coordinates, by site, is not the order of their identifiers: the run purges them in ascending order of identifier. The model ordered them by their creations.
    [RuleFact("X-3")]
    public async Task M72_a_retention_run_purges_deleted_pages_in_ascending_order_of_identifier()
    {
        await using var w = await ModelWorld();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        await w.Settle();
        var pages = new List<EntityRef>();
        foreach (var site in new[] { w.A, w.B, w.A, w.B })
        {
            var page = (await w.ActAssertCommitted(new CreatePage(site, w.Admin, project, "Page", "text"))).Value.Page;
            await w.ActAssertCommitted(new Delete(site, w.Admin, page));
            pages.Add(page);
            await w.Settle();
        }

        var expected = ByIdentifier(pages);
        AssertSetup(!expected.SequenceEqual([pages[0], pages[2], pages[1], pages[3]]) && !expected.SequenceEqual([pages[1], pages[3], pages[0], pages[2]]), "the identifiers to interleave the two sites' creations");

        var issued = await RetentionAfterTheAge(w);

        Assert.Equal(expected, issued);
    }

    // "... then deleted projects, ... and a project as X-4 says, its pages and documents before itself. The job looks again after each purge" (X-3). A deleted page and a
    // deleted document of one project, and a deleted project holding a page of its own: the page, then the document, then the project's page and the project.
    [RuleFact("X-3", "X-4")]
    public async Task M72_a_retention_run_purges_pages_then_documents_then_projects()
    {
        await using var w = await ModelWorld();
        var kept = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "kept", "kept"))).Value;
        var deleted = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "gone", "gone"))).Value;
        var inDeleted = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, deleted, "In the project", "text"))).Value.Page;
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, kept, "Document", "file.txt", "bytes"))).Value.Document;
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, kept, "Page", "text"))).Value.Page;
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, deleted));
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, document));
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, page));
        await w.Settle();

        var issued = await RetentionAfterTheAge(w);

        Assert.Equal([page, document, inDeleted, deleted], issued);
    }

    // ---- M73: X-3, K-1, I-7, an old instance's answer says nothing of the peer's pruning ----------------------------------------------------------

    // X-3: "an answer from any other instance of the peer ... still delivers its changes and records nothing of the peer"; what a site holds of its peer's pruned history
    // is the peer's own report, which K-1 and I-7 take from the peer's current incarnation. Seed 1900: A is restored beside its running instance (A#2), pulls from B,
    // and prunes 91 days on; A#2 is restored in place (A#3), and B learns from A#3's request that A#2's stream is served only from above what B holds: the alert of pruned
    // history stands at B (the sites start unregistered, as in the seed, and A's instances register B before that pull). B then pulls from A#1, an old instance of A whose incarnation B holds as retired. That answer records nothing of A, and the alert stays. The
    // model cleared what it had noted at every answer, whoever gave it. K-4 (decision 91): a restore that rejoins registers the peer it was pointed at, and its retention
    // then waits for that peer; since decision 98 an isolated restore pointed at a peer its rows hold no row for waits for it too. So A registers B and deregisters it
    // before it is backed up, and A#2 is restored isolated from that backup, a site with no peer that prunes by age alone, as A#2 did in the seed; A#2 then registers
    // B again before its own backup, so that A#3 rejoins B as in the seed.
    [RuleFact("X-3", "K-1", "I-7")]
    public async Task M73_an_old_instances_answer_leaves_what_the_site_noted_of_the_peers_pruned_history()
    {
        await using var w = await ModelWorld(WorldSpec.TwoSites with { RegisterPeers = false });
        var siteA = (await w.Replication(w.A)).Site;
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Deregister));
        var first = await w.TakeBackup(w.A);
        var a2 = (await w.Restore(new RestoreBackup(first) { Rejoin = false, ReplaceInstance = false })).Instance;
        AssertSetup((await w.Replication(a2)).Peers.All(p => p.Status == PeerStatus.Deregistered), "A#2 to hold no registered peer");
        await w.Elapse(NinetyOneDays);
        await w.RunJob(a2, SiteJob.ChangeLogPruning);
        await w.RunJob(w.B, SiteJob.ChangeLogPruning);

        // K-4: B has acknowledged nothing: of A#1's stream the six changes of the first start, the registration and the deregistration, and the two of A#2's adoption.
        await w.ActAssertCommitted(new ConfigurePeer(a2, w.Admin, w.B, PeerAction.Register) { AcknowledgedPrunedChanges = 10 });
        var second = await w.TakeBackup(a2);
        var a3 = (await w.Restore(new RestoreBackup(second) { Rejoin = true, StopBeforeReplay = true, ReplaceInstance = true })).Instance;
        await w.ActAssertCommitted(new ConfigurePeer(w.A, w.Admin, w.B, PeerAction.Register));
        await w.Act(new ConfigurePeer(a3, w.Admin, w.B, PeerAction.Register)); // refused while A#3 is in maintenance, as in the seed.
        await w.Pull(a3, w.B);
        AssertSetup((await w.Report(w.B)).Alerts.Any(a => a.Kind == AlertKind.PrunedHistory && a.IsActive && a.Origin == siteA), "B to show the alert of A's pruned history");

        var answered = await w.Pull(w.B, w.A);

        AssertSetup(answered.Result == ExchangeResult.Completed, "A#1 to answer B's pull");
        Assert.Contains((await w.Report(w.B)).AssertAlertActive(AlertKind.PrunedHistory), a => a.Origin == siteA);
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Seed 1248's history: A creates a project, a configuration, a space and its profile, and the sites settle; B takes the space; A writes a page and publishes a generation
    /// of it, and the sites settle; B's reconciler runs. A's site row does not serve the space, so B queues the source at once.
    /// </summary>
    private static async Task<(EntityRef Space, EntityRef Profile, PageCreated Page, EntityRef Generation)> QueuedAtB(SpecWorld w)
    {
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.A);
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "embedder");
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g38", "shape 38"))).Value;
        var generation = (await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk one", "chunk three"), 2, 1)).Value.Generation;
        await w.Settle();
        var reconciled = await w.RunJob(w.B, SiteJob.EmbeddingReconciler);
        AssertSetup(reconciled.QueuedForLocalEmbedding.Contains(new SourceInSpace(page.Revision, space)), "B's reconciler to queue A's source");
        return (space, profile, page, generation);
    }

    /// <summary>
    /// Seed 1530's history: both sites serve a space; A writes a page and publishes a generation of it, and the sites settle, so B first holds the generation; B adds a
    /// revision; <paramref name="elapsed"/> passes; B expunges its revision, so A's is current again; the sites settle.
    /// </summary>
    private static async Task<(EntityRef Space, PageCreated Page)> SourceCurrentAgainAtB(SpecWorld w, TimeSpan elapsed)
    {
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var configuration = await CreateActiveConfigurationAssertCommitted(w, w.A);
        var (space, profile) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "embedder");
        await w.ActAssertCommitted(new SetEmbeddingRole(w.A, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        await w.Settle();
        await w.ActAssertCommitted(new SetEmbeddingRole(w.B, w.Admin, space, profile, EmbeddingSpaceRole.Active));
        var page = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page g111", "shape 111"))).Value;
        await PublishAssertCommitted(w, w.A, page.Revision, page.Page, configuration, Chunks("chunk ex"));
        await w.Settle();
        var later = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page.Page, page.Revision, "at the other 118"))).Value;
        if (elapsed > TimeSpan.Zero)
        {
            await w.Elapse(elapsed);
        }

        await w.ActAssertCommitted(new Expunge(w.B, w.Admin, ExpungeTarget.Of(later), "reason 124"));
        await w.Settle();
        AssertSetup((await w.Projections(w.B)).Sources[page.Revision.Id].EmbeddableIn.Contains(space), "A's revision embeddable again at B");
        return (space, page);
    }

    /// <summary>
    /// Seed 1801's history: A creates a project and the sites settle; B writes a page with an attachment and the sites settle; A expunges the attachment and the sites
    /// settle; A is seeded again from B. The seeded instance holds of the attachment only its purge row.
    /// </summary>
    private static async Task<(SiteRef Seeded, EntityRef Attachment, EntityRef Project)> AttachmentPurgedThenSeeded(SpecWorld w)
    {
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        await w.Settle();
        var page = (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Page g119", "purged 119"))).Value;
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.B, w.Admin, page.Page, "t120.bin", "file"))).Value;
        await w.Settle();
        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(attachment), "reason 123"));
        await w.Settle();
        var seeded = (await w.SeedFrom(await w.ExportSeed(w.B), w.A)).Instance;
        var registers = await w.Registers(seeded);
        AssertSetup(!registers.Attachments.ContainsKey(attachment.Id) && registers.PurgeSet.ContainsKey(attachment.Id), "the seeded instance to hold only the attachment's purge row");
        return (seeded, attachment, project);
    }

    private static async Task<(EntityRef First, EntityRef Second)> TwoProjects(SpecWorld w)
    {
        var first = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "ops"))).Value;
        var second = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops-2", "ops-2"))).Value;
        await w.Settle();
        return (first, second);
    }

    /// <summary>91 days on every clock, the sites settle so that each peer is current, and A's retention runs: the purges it issued, in order.</summary>
    private static async Task<List<EntityRef>> RetentionAfterTheAge(SpecWorld w)
    {
        await w.Elapse(NinetyOneDays);
        await w.Settle();
        return [.. (await w.RunJob(w.A, SiteJob.Retention)).PurgesIssued];
    }

    /// <summary>X-3, X-4: ascending order of identifier, the identifiers' canonical text compared as bytes (decision 50).</summary>
    private static List<EntityRef> ByIdentifier(IEnumerable<EntityRef> entities) =>
        [.. entities.OrderBy(e => e.Id.Value.ToString("D", System.Globalization.CultureInfo.InvariantCulture), StringComparer.Ordinal)];

    /// <summary>Two sites on the model alone, registered with each other unless <paramref name="spec"/> says otherwise.</summary>
    private static async Task<SpecWorld> ModelWorld(WorldSpec? spec = null) =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(spec ?? WorldSpec.TwoSites, TestContext.Current.CancellationToken));
}
