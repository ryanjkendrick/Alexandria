using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Simulation.Engine;
using Alexandria.Simulation.Reference;
using Alexandria.Testing;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Model;

// X-3 (decision 166): "Where several delete records of the entity share the highest HLC, which no origin writes (T-3), each of them is its latest". The second is a forged copy of a delete of A's, under
// another change identifier, at coordinates of A's stream above all that A has written. These tests run on the model alone, whichever implementation the run selects.
public sealed class EqualDeleteRecordsModelTests
{
    private static readonly TimeSpan PastTheAge = TimeSpan.FromDays(91);

    public enum Deleted
    {
        Page,
        Document,
        Project,
    }

    // "Every peer's applied watermark has to have passed each", and "no applied watermark passes a delete record whose coordinates are no part of their stream as this site holds it": A, which writes the
    // stream, or B, whose peer writes it and by K-1 acknowledges all of it. "The purge can still come from a site that does not hold the record." Which of the two came first says nothing.
    [RuleTheory("X-3", "K-1", "D-5")]
    [InlineData(Deleted.Page, true, false)]
    [InlineData(Deleted.Page, false, false)]
    [InlineData(Deleted.Page, false, true)]
    [InlineData(Deleted.Document, true, false)]
    [InlineData(Deleted.Document, false, false)]
    [InlineData(Deleted.Document, false, true)]
    [InlineData(Deleted.Project, true, false)]
    [InlineData(Deleted.Project, false, false)]
    [InlineData(Deleted.Project, false, true)]
    public async Task X3_a_site_that_holds_a_copy_of_the_latest_delete_record_waits_and_the_purge_comes_from_the_other(Deleted kind, bool writerHolds, bool copyCameFirst)
    {
        await using var w = await World();
        var (holder, other) = writerHolds ? (w.A, w.B) : (w.B, w.A);
        var (entity, _) = await Create(w, kind);
        await w.Settle();
        var delete = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, entity))).Changes[0];
        if (!copyCameFirst)
        {
            await w.Settle();
        }

        await Forge(w, holder, delete);
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();

        Assert.Empty((await w.RunJob(holder, SiteJob.Retention)).PurgesIssued);
        Assert.Equal([entity], (await w.RunJob(other, SiteJob.Retention)).PurgesIssued);

        Assert.True(await Holds(w, holder, entity));
        (await w.Pull(holder, other)).AssertExchange(ExchangeResult.Completed);
        Assert.False(await Holds(w, holder, entity));
    }

    // "This holds of a single record too." A is put back to before the delete, so that the copy is the only record of it, at A or at B. Nothing else counts the record otherwise than before: B prunes its
    // row, since A has acknowledged every change of its own current stream (K-1).
    [RuleTheory("X-3", "K-1", "D-5")]
    [InlineData(Deleted.Page, true)]
    [InlineData(Deleted.Page, false)]
    [InlineData(Deleted.Document, false)]
    [InlineData(Deleted.Project, false)]
    public async Task X3_a_single_delete_record_that_is_no_part_of_its_stream_is_passed_by_no_watermark(Deleted kind, bool writerHolds)
    {
        var hosts = new JudgingInPartsModelTests.WatchedHosts();
        await using var w = SpecWorld.ForSupportTests(await new SimulationEngine(hosts, new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
        var holder = writerHolds ? w.A : w.B;
        var (entity, _) = await Create(w, kind);
        await w.Settle();
        var before = await w.TakeBackup(w.A);
        var delete = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, entity))).Changes[0];
        var written = (await w.Log(w.A)).Changes.Single(c => c.Ref == delete).Envelope;
        await w.PutBack(before);
        var copy = Assert.Single((await hosts.HostOf(holder).ReceiveForged(written, new Forgery.OtherCoordinates())).Delivered).Change;
        await w.Settle();
        await w.Elapse(PastTheAge);
        await w.Settle();
        AssertSetup((await w.Log(holder)).Changes.Count(c => c.Envelope.Operation == OperationKind.Delete) == 1, "one record of the delete");

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Empty((await w.RunJob(site, SiteJob.Retention)).PurgesIssued);
        }

        if (!writerHolds)
        {
            Assert.Contains(copy, (await w.RunJob(w.B, SiteJob.ChangeLogPruning)).ChangesPruned);
            Assert.Empty((await w.RunJob(w.B, SiteJob.Retention)).PurgesIssued); // the record of the delete stays when its change is pruned (K-2).
        }

        // K-4: with no peer there is the age alone to wait for.
        await w.ActAssertCommitted(new ConfigurePeer(holder, w.Admin, writerHolds ? w.B : w.A, PeerAction.Deregister));
        Assert.Equal([entity], (await w.RunJob(holder, SiteJob.Retention)).PurgesIssued);
    }

    // "Retention there purges the entity only where it purges the project that holds it (X-4)": the conditions are asked of the project alone.
    [RuleTheory("X-3", "X-4")]
    [InlineData(Deleted.Page, true)]
    [InlineData(Deleted.Page, false)]
    [InlineData(Deleted.Document, true)]
    [InlineData(Deleted.Document, false)]
    public async Task X4_a_deleted_project_takes_the_content_that_holds_such_a_record_with_it(Deleted kind, bool writerHolds)
    {
        await using var w = await World();
        var holder = writerHolds ? w.A : w.B;
        var (entity, project) = await Create(w, kind);
        var delete = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, entity))).Changes[0];
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, project));
        await w.Settle();
        await Forge(w, holder, delete);
        await w.Elapse(PastTheAge);
        await w.Settle();

        Assert.Equal([entity, project], (await w.RunJob(holder, SiteJob.Retention)).PurgesIssued);
    }

    // "The minimum age has to have passed since each, by that record's own times": the site stores the second ten days after the first and then deregisters its peer, so that the age alone decides. It is
    // counted to its end for both, whichever of the two came second.
    [RuleTheory("X-3", "K-2", "K-4")]
    [InlineData(Deleted.Page, true, false)]
    [InlineData(Deleted.Page, false, false)]
    [InlineData(Deleted.Page, false, true)]
    [InlineData(Deleted.Document, true, false)]
    [InlineData(Deleted.Document, false, true)]
    [InlineData(Deleted.Project, true, false)]
    [InlineData(Deleted.Project, false, true)]
    public async Task X3_the_age_is_counted_to_its_end_for_each_of_the_records(Deleted kind, bool writerHolds, bool copyCameFirst)
    {
        await using var w = await World();
        var (holder, other) = writerHolds ? (w.A, w.B) : (w.B, w.A);
        var (entity, _) = await Create(w, kind);
        await w.Settle();
        var delete = (await w.ActAssertCommitted(new Delete(w.A, w.Admin, entity))).Changes[0];
        await Receive(copyCameFirst);
        await w.Elapse(TimeSpan.FromDays(10));
        await Receive(!copyCameFirst);
        await w.ActAssertCommitted(new ConfigurePeer(holder, w.Admin, other, PeerAction.Deregister));

        await w.Elapse(TimeSpan.FromDays(81));
        Assert.Empty((await w.RunJob(holder, SiteJob.Retention)).PurgesIssued);

        await w.Elapse(TimeSpan.FromDays(10));
        Assert.Equal([entity], (await w.RunJob(holder, SiteJob.Retention)).PurgesIssued);

        async Task Receive(bool copy)
        {
            if (copy)
            {
                await Forge(w, holder, delete);
            }
            else
            {
                await w.Settle();
            }
        }
    }

    /// <summary>An entity of the kind, written at A, and the project that holds it or that it is.</summary>
    private static async Task<(EntityRef Entity, EntityRef Project)> Create(SpecWorld w, Deleted kind)
    {
        var project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "holds", "Holds one thing, or nothing"))).Value;
        return kind switch
        {
            Deleted.Page => ((await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Page", "Text"))).Value.Page, project),
            Deleted.Document => ((await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, project, "Document", "document.txt", "Content"))).Value.Document, project),
            _ => (project, project),
        };
    }

    private static async Task<ChangeRef> Forge(SpecWorld w, SiteRef at, ChangeRef delete)
    {
        var copy = Assert.Single((await w.DeliverForged(at, delete, new Forgery.OtherCoordinates())).Delivered).Change;
        AssertSetup(copy.Coordinates.Stream == delete.Coordinates.Stream && copy.Coordinates.Sequence > delete.Coordinates.Sequence && copy.Id != delete.Id, "a copy above the delete in its stream");
        AssertSetup((await w.Log(at)).Changes.Any(c => c.Ref == copy) && !(await w.Replication(at)).Buffer.Any(), "the copy to be applied");
        return copy;
    }

    private static async Task<bool> Holds(SpecWorld w, SiteRef site, EntityRef entity)
    {
        var rows = await w.Registers(site);
        return rows.Pages.Keys.Concat(rows.Documents.Keys).Concat(rows.Projects.Keys).Contains(entity.Id);
    }

    private static async Task<SpecWorld> World() =>
        SpecWorld.ForSupportTests(await new SimulationEngine(new ReferenceProduct(), new ReferenceDatabaseProvider()).CreateAsync(WorldSpec.TwoSites, TestContext.Current.CancellationToken));
}
