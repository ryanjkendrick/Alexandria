using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_9;

// Rule D-7 (apply is idempotent and ordered per origin): admission (already seen, coordinates
// reused), the order of judgement as far as it needs no later package, which changes move the
// clock, and the kinds of a creation of a row already present (an independent creation of a
// derived-identifier row, and a fault). The replay of a creation at a seeded site is C-109's.
// Cases: C-054 (D-7).
public sealed class ApplyTests
{
    private static readonly EntityRef NeverArrives =
        new(EntityKind.Page, new EntityId(Guid.Parse("0190a000-0000-7000-8000-00000000beef")));

    // ---- C-054 -----------------------------------------------------------------------------------

    [CaseFact("C-054", "D-7")]
    public async Task C054_a_batch_delivered_twice_applies_every_change_once()
    {
        await using var w = await SpecWorld.TwoSites();
        var written = await WriteThirtyChanges(w);

        var report = await w.Pull(w.B, w.A, new PullSelection.Everything(), p => p with { BatchSize = 10, DeliverTwice = true });

        foreach (var change in written)
        {
            var deliveries = report.Delivered.Where(d => d.Change.Id == change.Id).ToList();
            Assert.Equal(2, deliveries.Count);
            deliveries[0].AssertDisposition(ChangeDisposition.Applied, $"the first delivery of {deliveries[0].Type}");
            deliveries[1].AssertDisposition(ChangeDisposition.Replayed, $"the second delivery of {deliveries[1].Type}")
                .AssertMovedClock(false, $"the second delivery of {deliveries[1].Type}");
        }

        await AssertEachStoredOnce(w, w.B, written);
        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    [CaseFact("C-054", "D-7")]
    public async Task C054_a_crash_in_the_middle_of_a_batch_followed_by_a_replay_applies_every_change_once()
    {
        await using var w = await SpecWorld.TwoSites();
        var written = await WriteThirtyChanges(w);

        (await w.Pull(w.B, w.A, new PullSelection.Everything(), p => p with { BatchSize = 10, StopAfterApplying = 5 }))
            .AssertExchange(ExchangeResult.PullerStopped);
        await w.StartInstance(w.B);
        await w.Pull(w.B, w.A);

        foreach (var change in written)
        {
            (await w.Disposition(w.B, change)).AssertDisposition(ChangeDisposition.Applied, $"{change.Coordinates} after the replay");
        }

        await AssertEachStoredOnce(w, w.B, written);
        var cursor = Assert.IsType<StreamCursor>((await w.Replication(w.B)).CursorOf(await w.CurrentStream(w.A)));
        Assert.Equal(written[^1].Coordinates.Sequence, cursor.Received);
        Assert.Equal(written[^1].Coordinates.Sequence, cursor.Applied);
        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    // ---- C-054: rule tests of D-7 ----------------------------------------------------------------

    [CaseFact("C-054", "D-7")]
    public async Task C054_a_change_already_seen_is_skipped_even_while_it_waits_in_the_buffer()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        await w.Settle();
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Attachment, OperationKind.Create));
        var attachment = (await w.ActAssertCommitted(new AddAttachment(w.A, w.Admin, page, "file.txt", "content"))).Last();

        var report = await w.Pull(w.B, w.A, new PullSelection.Everything(), p => p with { DeliverTwice = true });

        var deliveries = report.Delivered.Where(d => d.Change.Id == attachment.Id).ToList();
        Assert.Equal(2, deliveries.Count);
        deliveries[0].AssertBuffered(BufferReason.UnknownOperation, "the first delivery of the attachment");
        deliveries[1].AssertDisposition(ChangeDisposition.Replayed, "the second delivery of the buffered attachment").AssertMovedClock(false);
        var replication = await w.Replication(w.B);
        Assert.Single(replication.Buffer, e => e.Change.Id == attachment.Id);
        Assert.Single((await w.Log(w.B)).Changes, c => c.Ref.Id == attachment.Id);
    }

    [CaseFact("C-054", "D-7")]
    public async Task C054_a_change_at_coordinates_the_log_holds_under_another_identifier_is_rejected_and_reported_before_it_is_judged()
    {
        await using var w = await SpecWorld.TwoSites();
        var page = (await w.CreateProjectWithPageAssertCommitted(w.A)).Page;
        var update = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "original" })).Last();
        await w.Settle();
        await w.SetBuild(w.B, Builds.Unknown(EntityKind.Page, OperationKind.Update));
        var before = await w.Registers(w.B);

        var report = await w.DeliverForged(w.B, update, new Forgery.ReusedCoordinates());

        var forged = Assert.Single(report.Delivered);
        forged.AssertDisposition(
                ChangeDisposition.Rejected(RejectionReason.CoordinatesReused),
                "a forgery at coordinates B holds, which would otherwise be buffered as unknown")
            .AssertMovedClock(false, "a change turned away at admission");
        Assert.NotEqual(update.Id, forged.Change.Id);
        Assert.Contains((await w.Report(w.B)).AssertAlertActive(AlertKind.ChangeRejected), a => a.Changes.Contains(forged.Change));
        Assert.DoesNotContain((await w.Log(w.B)).Changes, c => c.Ref.Id == forged.Change.Id);
        (await w.Replication(w.B)).AssertBufferEmpty();
        Assert.Equal(before, await w.Registers(w.B));
    }

    [CaseTheory("C-054", "D-7")]
    [InlineData("project")]
    [InlineData("page")]
    [InlineData("revision")]
    [InlineData("message")]
    public async Task C054_a_row_with_a_random_identifier_created_again_under_other_coordinates_is_a_fault_rejected_and_reported(string row)
    {
        await using var w = await SpecWorld.TwoSites();
        var project = await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"));
        var page = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project.Value, "Page", "Text"));
        var projectCreation = project.Changes[0];
        var pageCreation = page.Changes[0];
        var revisionCreation = page.Changes[1];
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        var message = (await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.User, "question"))).Last();
        await w.Settle();
        var creation = row switch
        {
            "project" => projectCreation,
            "page" => pageCreation,
            "revision" => revisionCreation,
            _ => message,
        };
        var before = await w.Registers(w.B);

        var report = await w.DeliverForged(w.B, creation, new Forgery.OtherCoordinates());

        var forged = Assert.Single(report.Delivered);
        forged.AssertDisposition(ChangeDisposition.Rejected(RejectionReason.Fault), $"the {row} created again under other coordinates")
            .AssertMovedClock(true, "a change rejected by its own rule, after the skew check");
        Assert.Contains((await w.Report(w.B)).AssertAlertActive(AlertKind.ChangeRejected), a => a.Changes.Contains(forged.Change));
        Assert.Equal(before, await w.Registers(w.B));
    }

    [CaseTheory("C-054", "D-7")]
    [InlineData("A")]
    [InlineData("B")]
    public async Task C054_an_independent_creation_of_a_derived_identifier_row_is_never_rejected_and_both_sites_take_the_lowest_site_ids_coordinates(
        string lowerSite)
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier(lowerSite);
        await w.Settle();
        await w.Cut(w.A, w.B);

        var atA = await w.ActAssertCommitted(new CreateLabel(w.A, w.Admin, "release"));
        var atB = await w.ActAssertCommitted(new CreateLabel(w.B, w.Admin, "release"));
        await w.Heal(w.A, w.B);
        await w.Settle();

        Assert.Equal(atA.Value, atB.Value);
        var (lower, lowerChange, higher, higherChange) = lowerSite == "A"
            ? (w.A, atA.Last(), w.B, atB.Last())
            : (w.B, atB.Last(), w.A, atA.Last());
        foreach (var site in new[] { w.A, w.B })
        {
            var label = (await w.Registers(site)).Labels[atA.Value.Id];
            Assert.Equal(lowerChange.Coordinates, label.Origin);
            (await w.Report(site)).AssertNoActiveAlert(AlertKind.ChangeRejected);
        }

        (await w.Disposition(lower, higherChange)).AssertDisposition(
            ChangeDisposition.Superseded, "the higher site's creation at the lower site, where the content and coordinates stay");
        (await w.Disposition(higher, lowerChange)).AssertDisposition(
            ChangeDisposition.Applied, "the lower site's creation at the higher site, whose coordinates it takes");
        await w.Settle();
        await w.AssertRegistersEqual(w.A, w.B);
    }

    [CaseFact("C-054", "D-7")]
    public async Task C054_dependencies_are_judged_before_the_rows_own_rule_so_a_creation_already_present_that_needs_an_absent_entity_waits_and_is_no_fault()
    {
        await using var w = await SpecWorld.TwoSites();
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"))).Value;
        var page = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"));
        await w.Settle();
        var before = await w.Registers(w.B);

        var report = await w.DeliverForged(w.B, page.Changes[0], new Forgery.ExtraDependency(NeverArrives));

        var forged = Assert.Single(report.Delivered);
        forged.AssertBuffered(BufferReason.MissingDependencies, "the page created again under other coordinates and needing an absent page")
            .AssertMovedClock(true, "a change buffered for a dependency, after the skew check");
        Assert.Contains(NeverArrives, (await w.Replication(w.B)).AssertBufferHolds(forged.Change, BufferReason.MissingDependencies).MissingDependencies);
        (await w.Report(w.B)).AssertNoActiveAlert(AlertKind.ChangeRejected);
        Assert.Equal(before, await w.Registers(w.B));
    }

    [CaseFact("C-054", "D-7")]
    public async Task C054_a_superseded_change_and_a_rejected_second_write_have_passed_the_skew_check_and_move_the_clock()
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var revision = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "second text"));
        await w.Settle();
        await w.Cut(w.A, w.B);
        var older = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "older" })).Last();
        await w.Elapse(TimeSpan.FromSeconds(1));
        await w.ActAssertCommitted(new UpdatePage(w.B, w.Admin, page) { Title = "newer" });
        await w.Heal(w.A, w.B);

        (await w.Pull(w.B, w.A)).Got(older).AssertDisposition(ChangeDisposition.Superseded, "A's older title at B")
            .AssertMovedClock(true, "a superseded change");
        Assert.Single((await w.DeliverForged(w.B, revision.Last(), new Forgery.SecondWrite())).Delivered)
            .AssertDisposition(ChangeDisposition.Rejected(RejectionReason.SecondWrite), "a second write to the revision")
            .AssertMovedClock(true, "a change rejected by its own rule");
    }

    /// <summary>Thirty changes at A: revisions, messages, audit events, updates and a document with versions.</summary>
    private static async Task<List<ChangeRef>> WriteThirtyChanges(SpecWorld w)
    {
        var changes = new List<ChangeRef>();
        async Task<T> Write<T>(SiteWrite<T> write)
        {
            var outcome = await w.ActAssertCommitted(write);
            changes.AddRange(outcome.Changes);
            return outcome.Value;
        }

        var project = await Write(new CreateProject(w.A, w.Admin, "ops", "Ops"));
        var created = await Write(new CreatePage(w.A, w.Admin, project, "Page", "text 0"));
        var parent = created.Revision;
        for (var i = 1; i <= 6; i++)
        {
            parent = await Write(new AddRevision(w.A, w.Admin, created.Page, parent, $"text {i}"));
        }

        var conversation = await Write(new CreateConversation(w.A, w.Admin, ConversationKind.Documents));
        for (var i = 1; i <= 3; i++)
        {
            var question = await Write(new AddMessage(w.A, w.Admin, conversation, MessageRole.User, $"question {i}"));
            await Write(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, $"answer {i}") { InReplyTo = question });
        }

        for (var i = 1; i <= 6; i++)
        {
            await Write(new WriteAuditEvent(w.A, w.Admin, AuditClass.Activity, "viewed") { Target = created.Page });
        }

        for (var i = 1; i <= 4; i++)
        {
            await Write(new UpdatePage(w.A, w.Admin, created.Page) { Title = $"title {i}" });
        }

        var document = await Write(new CreateDocument(w.A, w.Admin, project, "Doc", "doc.txt", "v0"));
        var version = document.Version;
        for (var i = 1; i <= 2; i++)
        {
            version = await Write(new AddRevision(w.A, w.Admin, document.Document, version, $"v{i}") { FileName = "doc.txt" });
        }

        Assert.Equal(30, changes.Count);
        return changes;
    }

    private static async Task AssertEachStoredOnce(SpecWorld w, SiteRef site, IEnumerable<ChangeRef> changes)
    {
        var log = (await w.Log(site)).Changes;
        foreach (var change in changes)
        {
            Assert.Single(log, c => c.Ref.Id == change.Id);
        }
    }
}
