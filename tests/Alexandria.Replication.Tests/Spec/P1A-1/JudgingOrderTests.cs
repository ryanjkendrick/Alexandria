using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.P0_15;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;
using static Alexandria.Replication.Tests.Spec.P1A_1.Forging;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// D-5: what is judged at the end of a transaction. C-181 (decision 141): the changes are taken in rounds. And what D-5
// says of it and no case does: an embedding set that waits for a generation comes after the last round (decision 141), and
// a purge is never judged there (decision 140).
public sealed class JudgingOrderTests
{
    // The observer is B restored from a backup. In A's stream, of the lower site, three changes wait: X, a page's first
    // new title, for another page, though that comes after it; Y, that other page's creation, for a document; W, the first
    // page's second new title, for the document too. The document's creation Z is of the instance of B that was replaced,
    // so its turn comes after all three, and it waits as unknown until the build is upgraded. At one handshake Z is
    // applied, then the two that waited for it, Y and W, and then X, which waited for Y and by now has lost to W.
    // Catches: the lowest change that is ready taken each time, and the buffer looked through again from its start: X is
    // then judged as soon as Y is, before W, and is applied.
    [CaseFact("C-181", "D-5", "D-7", Phase = "1A")]
    public async Task C181_what_waited_for_a_change_of_one_round_is_judged_after_all_of_that_round()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("A");
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var document = await w.ActAssertCommitted(new CreateDocument(w.B, w.Admin, project, "Guide", "guide.txt", "one"));
        var z = await ChangeAbout(w, w.B, document.Changes, document.Value.Document);
        await w.Pull(w.A, w.B);
        var titled = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "First" })).Last();
        var created = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Another", "Text"));
        var titledAgain = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "Second" })).Last();

        var observer = await RestoredAssertDegraded(w, backup, Builds.Unknown(EntityKind.Document, OperationKind.Create));
        await w.PullThrough(observer, w.A, z);
        var x = await Waiting(titled, created.Value.Page);
        var y = await Waiting(await ChangeAbout(w, w.A, created.Changes, created.Value.Page), document.Value.Document);
        var again = await Waiting(titledAgain, document.Value.Document);
        (await w.Replication(observer)).AssertBufferHolds(z, BufferReason.UnknownOperation);
        AssertSetup(x.Coordinates.CompareTo(y.Coordinates) < 0 && y.Coordinates.CompareTo(again.Coordinates) < 0, "the three to stand in A's stream in this order");
        AssertSetup(again.Coordinates.CompareTo(z.Coordinates) < 0, "the document's creation to have its turn after them");
        await w.SetBuild(observer, SiteBuild.Current);

        var report = (await w.Handshake(observer, w.A)).AssertExchange(ExchangeResult.Completed);

        report.FromBufferOf(z).AssertDisposition(ChangeDisposition.Applied, "Z, the document's creation");
        report.FromBufferOf(y).AssertDisposition(ChangeDisposition.Applied, "Y, the other page's creation, in the first round");
        report.FromBufferOf(again).AssertDisposition(ChangeDisposition.Applied, "W, the second title, in the first round");
        report.FromBufferOf(x).AssertDisposition(ChangeDisposition.Superseded, "X, the first title, in the round after");
        Assert.Equal("Second", (await w.Registers(observer)).Pages[page.Id].Title.Value);

        async Task<ChangeRef> Waiting(ChangeRef original, EntityRef dependency)
        {
            var delivered = Assert.Single((await w.DeliverForged(observer, original, new Forgery.ExtraDependency(dependency))).Delivered);
            return delivered.AssertBuffered(BufferReason.MissingDependencies, $"a change that waits for {dependency}").Change;
        }
    }

    // The same as origins write it. After B's backup its lost instance creates a project, Z. In A's stream Y creates a page
    // there, X moves a page that both sites hold into the project and beneath that one, and W moves it into the project once
    // more, with no parent. All three wait for the project, and X for Y's page too. Y's page has its first revision with
    // it, which waits for the page as X does.
    // Catches: X judged in the pass that applied Y, since it comes after Y in the order, and so before W.
    [CaseFact("C-181", "D-5", "D-7", Phase = "1A")]
    public async Task C181_a_page_moved_beneath_a_new_one_in_a_project_that_waited_and_moved_again_keeps_the_second_move_alone()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("A");
        var (_, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        await w.Settle();
        var backup = await w.TakeBackup(w.B);
        var created = await w.ActAssertCommitted(new CreateProject(w.B, w.Admin, "late", "Late"));
        var (project, z) = (created.Value, created.Last());
        await w.Pull(w.A, w.B);
        var parent = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Parent", "Text"));
        var y = await ChangeAbout(w, w.A, parent.Changes, parent.Value.Page);
        var x = (await w.ActAssertCommitted(new Move(w.A, w.Admin, page, project) { RequestedParent = parent.Value.Page })).Last();
        var again = (await w.ActAssertCommitted(new Move(w.A, w.Admin, page, project))).Last();
        var observer = await RestoredAssertDegraded(w, backup, Builds.Unknown(EntityKind.Project, OperationKind.Create));
        await w.Pull(observer, w.A);
        var before = await w.Replication(observer);
        before.AssertBufferHolds(z, BufferReason.UnknownOperation);
        Assert.All(new[] { x, y, again }, c => before.AssertBufferHolds(c, BufferReason.MissingDependencies));
        AssertSetup(y.Coordinates.CompareTo(x.Coordinates) < 0 && x.Coordinates.CompareTo(again.Coordinates) < 0, "Y, X and W to stand in this order");
        AssertSetup(again.Coordinates.CompareTo(z.Coordinates) < 0, "the project's creation to have its turn after them");
        await w.SetBuild(observer, SiteBuild.Current);

        var report = (await w.Handshake(observer, w.A)).AssertExchange(ExchangeResult.Completed);

        report.FromBufferOf(z).AssertDisposition(ChangeDisposition.Applied, "Z, the project's creation");
        report.FromBufferOf(y).AssertDisposition(ChangeDisposition.Applied, "Y, the new page, in the first round");
        report.FromBufferOf(again).AssertDisposition(ChangeDisposition.Applied, "W, the second move, in the first round");
        report.FromBufferOf(x).AssertDisposition(ChangeDisposition.Superseded, "X, the first move, in the round after");
        (await w.Replication(observer)).AssertBufferEmpty();
        var moved = (await w.Registers(observer)).Pages[page.Id];
        Assert.Equal((project, null), (moved.ProjectId.Value, moved.RequestedParent.Value));
        await w.Settle();
        await w.AssertRegistersEqual(w.A, observer);
    }

    // A page has two heads, R of A's and the later one of B's, which is current. A publishes a generation of the current one,
    // embeds it, and merges the two heads. After B's backup its lost instance creates a label, which waits as unknown at the
    // restored B. The publication and R are forged to wait for it, since no origin gives them such a dependency; the merge
    // waits for R, and the set for the generation. One handshake releases them all: the label; the publication and R;
    // the merge, which ends the set's source; and then the set.
    // Catches: the set taken in the round after its publication, with the merge, which it comes before in the order: it is
    // applied, and its vectors are stored for a source that is superseded in the same transaction.
    [SubjectFact(Subjects.JudgingOrder, "D-5", "D-4", "141")]
    public async Task An_embedding_set_that_waits_for_its_generation_is_judged_after_the_last_round()
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier("A");
        var d = await CreateAssertCommitted(w, w.A, w.B);
        var ofA = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, d.Revision, "of A"));
        await w.Elapse(TimeSpan.FromSeconds(1));
        var source = (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, d.Page, d.Revision, "of B"))).Value;
        var backup = await w.TakeBackup(w.B);
        var made = await w.ActAssertCommitted(new CreateLabel(w.B, w.Admin, "of the lost instance"));
        await w.Pull(w.A, w.B);
        AssertSetup((await w.Projections(w.A)).Content[d.Page.Id].CurrentRevision == source, "B's revision to be the current one");
        var published = await DerivedSetup.PublishAssertCommitted(w, w.A, source, d.Page, d.Configuration, Chunks("of B"));
        var embedded = await EmbedAssertCommitted(w, w.A, source, d.Page, published.Value.Generation, d.Space);
        var merged = await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, d.Page, source, "merged") { MergedFrom = new ValueList<EntityRef>([ofA.Value]) });

        var observer = await RestoredAssertDegraded(w, backup, Builds.Unknown(EntityKind.Label, OperationKind.Create));
        await w.PullThrough(observer, w.A, made.Last());
        var publication = await Waiting(published.Last(), new Forgery.ExtraDependency(made.Value), BufferReason.MissingDependencies);
        var set = await Waiting(embedded.Last(), new Forgery.OtherCoordinates(), BufferReason.AwaitingGeneration);
        var head = await Waiting(ofA.Last(), new Forgery.ExtraDependency(made.Value), BufferReason.MissingDependencies);
        var merge = await Waiting(merged.Last(), new Forgery.OtherCoordinates(), BufferReason.MissingDependencies);
        AssertSetup(set.Coordinates.CompareTo(merge.Coordinates) < 0, "the set to come before the merge in the order");
        await w.SetBuild(observer, SiteBuild.Current);

        var report = (await w.Handshake(observer, w.A)).AssertExchange(ExchangeResult.Completed);

        report.FromBufferOf(publication).AssertDisposition(ChangeDisposition.Applied, "the publication");
        report.FromBufferOf(head).AssertDisposition(ChangeDisposition.Applied, "A's revision");
        report.FromBufferOf(merge).AssertDisposition(ChangeDisposition.Applied, "the merge");
        Assert.Equal(DispositionKind.Discarded, report.FromBufferOf(set)?.Disposition?.Kind);
        Assert.Empty(await VectorsOf(w, observer, d.Space, published.Value.OutputHash));
        (await w.Replication(observer)).AssertBufferEmpty();

        async Task<ChangeRef> Waiting(ChangeRef original, Forgery forgery, BufferReason reason) =>
            Assert.Single((await w.DeliverForged(observer, original, forgery)).Delivered).AssertBuffered(reason, "a change that waits").Change;
    }

    // No origin gives a purge a dependency, so this one is forged: the purge of a page that B holds, which waits for another
    // page. That page arrives in a batch, or it waited itself, in the purge's own stream and after it, and a handshake
    // releases it. A change that waits for the same page is judged at the end of that transaction.
    // Catches: the purge judged at the end with the others, in a transaction it shares; the purge that is never judged again.
    [SubjectTheory(Subjects.JudgingOrder, "D-5", "X-4", "140")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_purge_whose_turn_went_by_while_it_waited_is_judged_at_the_next_exchange_and_not_at_the_end_of_a_transaction(bool fromTheBuffer)
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var renamed = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, page) { Title = "Renamed" })).Last();
        await w.Settle();
        var other = await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Another", "Text"));
        var creation = await ChangeAbout(w, w.A, other.Changes, other.Value.Page);
        var expunged = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed at once"));
        var purge = await Waiting(await ChangeAbout(w, w.A, expunged.Changes, page));
        var beside = await Waiting(renamed);
        if (fromTheBuffer)
        {
            await w.SetBuild(w.B, Builds.Unknown(EntityKind.Page, OperationKind.Create));
            var held = Assert.Single((await w.DeliverForged(w.B, creation, new Forgery.OtherCoordinates())).Delivered)
                .AssertBuffered(BufferReason.UnknownOperation, "the page they wait for").Change;
            AssertSetup(purge.Coordinates.CompareTo(held.Coordinates) < 0, "the purge to have its turn before the page's creation");
            await w.SetBuild(w.B, SiteBuild.Current);
        }

        var report = fromTheBuffer ? await w.Handshake(w.B, w.A) : await w.PullThrough(w.B, w.A, creation);

        report.FromBufferOf(beside).AssertDisposition(ChangeDisposition.Replayed, "the other change that waited for the page");
        Assert.Null(report.FromBufferOf(purge));
        Assert.NotNull((await w.Replication(w.B)).BufferEntryOf(purge));
        Assert.True((await w.Registers(w.B)).Pages.ContainsKey(page.Id));

        (await w.Handshake(w.B, w.A)).FromBufferOf(purge).AssertDisposition(ChangeDisposition.Applied, "the purge, at its turn in the next exchange");
        (await w.Replication(w.B)).AssertBufferEmpty();
        Assert.False((await w.Registers(w.B)).Pages.ContainsKey(page.Id));

        async Task<ChangeRef> Waiting(ChangeRef original) =>
            Assert.Single((await w.DeliverForged(w.B, original, new Forgery.ExtraDependency(other.Value.Page))).Delivered)
                .AssertBuffered(BufferReason.MissingDependencies, "a change that waits for the other page").Change;
    }

    /// <summary>
    /// B restored from the backup on a build that does not know something, while A was out of reach, and able to reach it
    /// again: A has every change of the instance that was replaced.
    /// </summary>
    private static async Task<SiteRef> RestoredAssertDegraded(SpecWorld w, BackupRef backup, SiteBuild build)
    {
        await w.SetBuild(w.B, build);
        await w.Cut(w.A, w.B);
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, OpenDegradedIfUnreachable = true });
        AssertSetup(restored.Step == RestoreStep.OpenDegraded, "B restored to open degraded");
        await w.Heal(w.A, restored.Instance);
        return restored.Instance;
    }
}
