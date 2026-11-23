using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// The projections of P0-12 driven by a randomised history, for what the scripted histories of the
// specification tests cannot reach: a mixed history of creations, edits, re-parents, renames of
// keys, moves, attachments, deletes and restores, written at both sites during partitions so that
// they conflict, and delivered change by change across the streams in an order drawn from the
// seed, at both sites and then at a restored observer that replays both streams. After every write
// and every batch, at every running instance, the incremental projections must equal their full
// recomputation (P-1); after each settle the sites must agree.
public sealed class ProjectionTests
{
    private static readonly string[] Keys = ["ops", "dev", "ops-2", "web", "Ops"];

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public async Task A_random_history_delivered_change_by_change_keeps_the_incremental_projections_equal_to_their_recomputation_after_every_batch(int seed)
    {
        await using var w = await SpecWorld.Create(WorldSpec.TwoSites with { Seed = (ulong)seed });
        var random = new Random(seed);
        await w.Settle();
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"));
        await w.Settle();
        var backup = await w.TakeBackup(w.B);

        for (var round = 0; round < 4; round++)
        {
            await w.Cut(w.A, w.B);
            for (var step = 0; step < 12; step++)
            {
                await w.Elapse(TimeSpan.FromMilliseconds(100 + random.Next(1500)));
                await RandomWrite(w, random, random.Next(2) == 0 ? w.A : w.B);
                await AssertEveryRunningInstanceMatchesItsRecomputation(w);
            }

            await w.Heal(w.A, w.B);
            var (first, second) = random.Next(2) == 0 ? (w.A, w.B) : (w.B, w.A);
            await DeliverChangeByChange(w, random, first, second, all: random.Next(3) != 0);
            await DeliverChangeByChange(w, random, second, first, all: random.Next(3) != 0);
        }

        await w.AssertFreshOk(w.A, w.B);

        // A restored observer replays both streams, change by change, in an order drawn from the seed.
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(RestoreStep.Adopted, restored.Step);
        await DeliverChangeByChange(w, random, restored.Instance, w.A, all: true);
        await w.CompleteAssertOpen(restored.Instance, w.A);
        await w.AssertFreshOk(w.A, restored.Instance);
    }

    /// <summary>
    /// Pulls into <paramref name="puller"/> from <paramref name="responder"/> one change at a time,
    /// each time from a stream drawn at random among those with changes the puller has not received,
    /// asserting the projections after each batch; all of them, or a random part.
    /// </summary>
    private static async Task DeliverChangeByChange(SpecWorld w, Random random, SiteRef puller, SiteRef responder, bool all)
    {
        var own = await w.CurrentStream(puller);
        var log = await w.Log(responder);
        var replication = await w.Replication(puller);
        var pending = log.Changes
            .Where(c => c.Envelope.Coordinates.Stream != own)
            .Where(c => c.Envelope.Coordinates.Sequence > (replication.CursorOf(c.Envelope.Coordinates.Stream)?.Received ?? Sequence.Zero))
            .GroupBy(c => c.Envelope.Coordinates.Stream)
            .ToDictionary(g => g.Key, g => g.Count());
        var budget = all ? int.MaxValue : random.Next(1, Math.Max(2, pending.Values.Sum()));
        while (budget-- > 0 && pending.Count != 0)
        {
            var stream = pending.Keys.OrderBy(s => s).ElementAt(random.Next(pending.Count));
            await w.PullBatch(puller, responder, stream, 1);
            await AssertEveryRunningInstanceMatchesItsRecomputation(w);
            if (--pending[stream] == 0)
            {
                pending.Remove(stream);
            }
        }
    }

    private static async Task AssertEveryRunningInstanceMatchesItsRecomputation(SpecWorld w)
    {
        foreach (var instance in await w.RunningInstances())
        {
            await w.AssertProjectionsMatchRecomputation(instance);
        }
    }

    /// <summary>One write drawn at random, of what the site holds; a refusal is an outcome like any other.</summary>
    private static async Task RandomWrite(SpecWorld w, Random random, SiteRef site)
    {
        var registers = await w.Registers(site);
        var projections = await w.Projections(site);
        var projects = registers.Projects.Values.Select(p => p.Project).ToList();
        var pages = registers.Pages.Values.ToList();
        var documents = registers.Documents.Values.ToList();
        var attachments = registers.Attachments.Values.ToList();
        T Pick<T>(IReadOnlyList<T> items) => items[random.Next(items.Count)];

        switch (random.Next(16))
        {
            case 0:
            case 14:
                await w.Act(new CreateProject(site, w.Admin, Pick(Keys), "Project"));
                return;
            case 1:
            case 15:
                await w.Act(new UpdateProject(site, w.Admin, Pick(projects)) { RequestedKey = Pick(Keys) });
                return;
            case 2:
            case 3:
                {
                    var project = Pick(projects);
                    var siblings = pages.Where(p => p.ProjectId.Value == project).ToList();
                    var parent = siblings.Count != 0 && random.Next(2) == 0 ? Pick(siblings).Page : (EntityRef?)null;
                    await w.Act(new CreatePage(site, w.Admin, project, "Page", "Text") { RequestedParent = parent });
                    return;
                }

            case 4 when pages.Count != 0:
                {
                    var page = Pick(pages);
                    var siblings = pages.Where(p => p.ProjectId.Value == page.ProjectId.Value && p.Page != page.Page).ToList();
                    var parent = siblings.Count != 0 && random.Next(4) != 0 ? Pick(siblings).Page : (EntityRef?)null;
                    await w.Act(new UpdatePage(site, w.Admin, page.Page) { RequestedParent = parent });
                    return;
                }

            case 5 when pages.Count != 0:
                await w.Act(new UpdatePage(site, w.Admin, Pick(pages).Page) { Title = "Renamed", Position = "p" + random.Next(9) });
                return;
            case 6 when pages.Count != 0:
            case 7 when documents.Count != 0:
                {
                    var entity = documents.Count != 0 && (pages.Count == 0 || random.Next(3) == 0) ? Pick(documents).Document : Pick(pages).Page;
                    var revisions = registers.Revisions.Values.Where(r => r.Owner == entity).Select(r => r.Revision).ToList();
                    var heads = projections.Content.TryGetValue(entity.Id, out var content) ? content.EffectiveHeads : ValueSet<EntityId>.Empty;
                    if (revisions.Count == 0)
                    {
                        // Its first revision has not arrived yet: a batch can bring a page alone.
                        return;
                    }

                    var parent = Pick(revisions);
                    var merging = heads.Count > 1 && random.Next(2) == 0;
                    var write = new AddRevision(site, w.Admin, entity, merging ? new EntityRef(parent.Kind, heads.First()) : parent, "Edited")
                    {
                        MergedFrom = merging ? new ValueList<EntityRef>(heads.Skip(1).Select(h => new EntityRef(parent.Kind, h))) : ValueList<EntityRef>.Empty,
                        ThroughEditor = random.Next(2) == 0,
                        FileName = entity.Kind == EntityKind.Document ? "doc.txt" : null,
                    };
                    await w.Act(write);
                    return;
                }

            case 8:
                await w.Act(new CreateDocument(site, w.Admin, Pick(projects), "Document", "doc.txt", "v0"));
                return;
            case 9 when pages.Count != 0:
                await w.Act(new Move(site, w.Admin, Pick(pages).Page, Pick(projects)) { WithDescendants = random.Next(2) == 0 });
                return;
            case 10 when pages.Count != 0:
                await w.Act(new AddAttachment(site, w.Admin, Pick(pages).Page, "notes.txt", "Notes"));
                return;
            case 11:
            case 12:
                {
                    var targets = Targets(projects, pages, documents, attachments, random);
                    if (targets.Count != 0)
                    {
                        await w.Act(new Delete(site, w.Admin, Pick(targets)));
                    }

                    return;
                }

            case 13:
                {
                    var targets = Targets(projects, pages, documents, attachments, random);
                    if (targets.Count != 0)
                    {
                        await w.Act(new Restore(site, w.Admin, Pick(targets)));
                    }

                    return;
                }

            default:
                await w.Act(new CreatePage(site, w.Admin, Pick(projects), "Page", "Text"));
                return;
        }
    }

    /// <summary>What a delete or a restore may name; a project one time in three, so that writes meet deleted projects.</summary>
    private static List<EntityRef> Targets(
        List<EntityRef> projects, List<PageView> pages, List<DocumentView> documents, List<AttachmentView> attachments, Random random)
    {
        var targets = new List<EntityRef>();
        targets.AddRange(pages.Select(p => p.Page));
        targets.AddRange(documents.Select(d => d.Document));
        targets.AddRange(attachments.Select(a => a.Attachment));
        if (targets.Count == 0 || random.Next(3) == 0)
        {
            targets.AddRange(projects);
        }

        return targets;
    }
}
