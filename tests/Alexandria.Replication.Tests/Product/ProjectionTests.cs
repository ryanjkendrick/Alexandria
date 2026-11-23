using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// The projections of P0-12 driven by a randomised history, for what the scripted histories of the
// specification tests cannot reach: a mixed history of creations, edits, re-parents, renames of
// keys, moves of pages (with and without their descendants) and of documents, attachments,
// deletes and restores, written at both sites during partitions so that they conflict: content
// moved out of a project the other site deleted, parents that make a cycle across the partition
// and are then requested again, both made likelier by what a partition may begin with. It is
// delivered in batches of one to three changes, from streams drawn from the seed, some batches
// delivered twice; one site is re-seeded part way; and at the end a restored observer replays
// both streams. After every write and every batch, at every
// running instance, the incremental projections must equal their full recomputation (P-1); at the
// end the sites must agree.
public sealed class ProjectionTests
{
    private const int Rounds = 4;
    private const int StepsPerRound = 16;

    private static readonly string[] Keys = ["ops", "dev", "ops-2", "web", "Ops"];

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(14)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(18)]
    [InlineData(19)]
    [InlineData(20)]
    [InlineData(21)]
    [InlineData(22)]
    [InlineData(23)]
    [InlineData(24)]
    public async Task A_random_history_delivered_in_small_batches_keeps_the_incremental_projections_equal_to_their_recomputation_after_every_batch(int seed)
    {
        await using var w = await SpecWorld.Create(WorldSpec.TwoSites with { Seed = (ulong)seed });
        var history = new History(w, new Random(seed));
        await w.Settle();
        await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "ops", "Ops"));
        await w.Settle();
        var backup = await w.TakeBackup(history.B);
        var reseedAfter = history.Random.Next(Rounds - 1);

        for (var round = 0; round < Rounds; round++)
        {
            await w.Cut(w.A, history.B);
            await history.Prologue();
            for (var step = 0; step < StepsPerRound; step++)
            {
                await w.Elapse(TimeSpan.FromMilliseconds(100 + history.Random.Next(1500)));
                await history.RandomWrite(history.Random.Next(2) == 0 ? w.A : history.B);
                await AssertEveryRunningInstanceMatchesItsRecomputation(w);
            }

            await w.Heal(w.A, history.B);
            var (first, second) = history.Random.Next(2) == 0 ? (w.A, history.B) : (history.B, w.A);
            await history.Deliver(first, second, all: history.Random.Next(3) != 0);
            await history.Deliver(second, first, all: history.Random.Next(3) != 0);

            if (round == reseedAfter)
            {
                // B is rebuilt from a seed of A: what A has not pulled of B is lost, and the seeded
                // site projects what it loaded from scratch.
                var seeded = await w.SeedFrom(w.A, history.B);
                if (seeded.Step != RestoreStep.Open)
                {
                    await w.CompleteAssertOpen(seeded.Instance, w.A);
                }

                history.B = seeded.Instance;
                await AssertEveryRunningInstanceMatchesItsRecomputation(w);
                backup = await w.TakeBackup(history.B);
            }
        }

        await w.AssertFreshOk(w.A, history.B);

        // A restored observer replays both streams, batch by batch, in an order drawn from the seed.
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(RestoreStep.Adopted, restored.Step);
        await history.Deliver(restored.Instance, w.A, all: true);
        await w.CompleteAssertOpen(restored.Instance, w.A);
        await w.AssertFreshOk(w.A, restored.Instance);
    }

    // P-1: no rule reads a projected value. Every projected column the model declares is absent from
    // the row record of its table, which is all a rule reads; and the context a rule is given offers
    // rows only, nothing through which a projection could be read.
    [Fact]
    public void No_row_record_a_rule_reads_has_a_projected_member_and_the_rule_context_offers_rows_only()
    {
        var tables = Alexandria.Infrastructure.Persistence.SiteModel.Describe().Where(t => t.IsReplicated).ToList();
        var projected = tables.SelectMany(t => t.Columns.Where(c => c.Role == Alexandria.Core.Storage.ColumnRole.Projection).Select(c => (t.Name, c.Name))).ToList();
        Assert.Contains(("Page", "IsDeleted"), projected);
        Assert.Contains(("Project", "Key"), projected);
        foreach (var (table, column) in projected)
        {
            var row = typeof(Alexandria.Core.Storage.ReplicatedRow).Assembly.GetType($"Alexandria.Core.Storage.{table}Row")
                ?? throw new InvalidOperationException($"No row record for the table {table}.");
            Assert.True(row.GetProperty(column) is null, $"P-1: {row.Name} has the projected column {column} as a member, which a rule could read.");
        }

        var offered = typeof(Alexandria.Replication.Apply.IRuleContext).GetMembers()
            .Select(m => m switch
            {
                System.Reflection.PropertyInfo p => p.PropertyType,
                System.Reflection.MethodInfo method => method.ReturnType,
                _ => typeof(void),
            })
            .ToList();
        Assert.DoesNotContain(offered, t => typeof(Alexandria.Core.Storage.ISiteReader).IsAssignableFrom(t));
    }

    private static async Task AssertEveryRunningInstanceMatchesItsRecomputation(SpecWorld w)
    {
        foreach (var instance in await w.RunningInstances())
        {
            await w.AssertProjectionsMatchRecomputation(instance);
        }
    }

    /// <summary>One random history: the world, its chance, and the instance that is site B now.</summary>
    private sealed class History(SpecWorld w, Random random)
    {
        public Random Random { get; } = random;

        /// <summary>Site B's current instance: the first, or the one a re-seed made.</summary>
        public SiteRef B { get; set; } = w.B;

        /// <summary>
        /// Pulls into <paramref name="puller"/> from <paramref name="responder"/> in batches of one to
        /// three changes, each from a stream drawn at random among those with changes the puller has
        /// not received, some delivered twice, asserting the projections after each batch; all of
        /// them, or a random part.
        /// </summary>
        public async Task Deliver(SiteRef puller, SiteRef responder, bool all)
        {
            var own = await w.CurrentStream(puller);
            var log = await w.Log(responder);
            var replication = await w.Replication(puller);
            var pending = log.Changes
                .Where(c => c.Envelope.Coordinates.Stream != own)
                .Where(c => c.Envelope.Coordinates.Sequence > (replication.CursorOf(c.Envelope.Coordinates.Stream)?.Received ?? Sequence.Zero))
                .GroupBy(c => c.Envelope.Coordinates.Stream)
                .ToDictionary(g => g.Key, g => g.Count());
            var budget = all ? int.MaxValue : Random.Next(1, Math.Max(2, pending.Values.Sum()));
            while (budget > 0 && pending.Count != 0)
            {
                var stream = pending.Keys.Order().ElementAt(Random.Next(pending.Count));
                var count = Math.Min(Random.Next(1, 4), pending[stream]);
                var twice = Random.Next(4) == 0;
                await w.Pull(puller, responder, new PullSelection.Batch(stream, count), twice ? pull => pull with { DeliverTwice = true } : null);
                await AssertEveryRunningInstanceMatchesItsRecomputation(w);
                budget -= count;
                pending[stream] -= count;
                if (pending[stream] == 0)
                {
                    pending.Remove(stream);
                }
            }
        }

        /// <summary>
        /// What a partition may begin with, each by chance: the two first pages of a project put each
        /// under the other at the two sites, which makes a cycle once both halves meet; and a
        /// project deleted at one site, into which the other then writes and from which it moves
        /// what it wrote, unseen by the delete.
        /// </summary>
        public async Task Prologue()
        {
            if (Random.Next(2) == 0)
            {
                var pages = (await w.Registers(w.A)).Pages.Values.ToList();
                if (pages.Count != 0)
                {
                    var project = pages[Random.Next(pages.Count)].ProjectId.Value;
                    var pair = pages.Where(p => p.ProjectId.Value == project).OrderBy(p => p.Page).Take(2).ToList();
                    if (pair.Count == 2)
                    {
                        await w.Act(new UpdatePage(w.A, w.Admin, pair[0].Page) { RequestedParent = pair[1].Page });
                        await w.Elapse(TimeSpan.FromMilliseconds(100 + Random.Next(1500)));
                        await w.Act(new UpdatePage(B, w.Admin, pair[1].Page) { RequestedParent = pair[0].Page });
                        await AssertEveryRunningInstanceMatchesItsRecomputation(w);
                    }
                }
            }

            if (Random.Next(2) == 0)
            {
                var site = Random.Next(2) == 0 ? w.A : B;
                var projects = (await w.Registers(site)).Projects.Values.Select(p => p.Project).ToList();
                await w.Act(new Delete(site, w.Admin, projects[Random.Next(projects.Count)]));
                await AssertEveryRunningInstanceMatchesItsRecomputation(w);
            }
        }

        /// <summary>One write drawn at random, of what the site holds; a refusal is an outcome like any other.</summary>
        public async Task RandomWrite(SiteRef site)
        {
            var registers = await w.Registers(site);
            var projections = await w.Projections(site);
            var projects = registers.Projects.Values.Select(p => p.Project).ToList();
            var pages = registers.Pages.Values.ToList();
            var documents = registers.Documents.Values.ToList();
            var attachments = registers.Attachments.Values.ToList();
            T Pick<T>(IReadOnlyList<T> items) => items[Random.Next(items.Count)];

            switch (Random.Next(26))
            {
                case 22:
                case 23:
                    {
                        // The newest page or document, which this site may just have written into
                        // a project the other site is deleting, moved to another project.
                        var content = pages.Select(p => (Entity: p.Page, Project: p.ProjectId.Value))
                            .Concat(documents.Select(d => (Entity: d.Document, Project: d.ProjectId.Value)))
                            .OrderByDescending(c => c.Entity.Id)
                            .Take(2)
                            .ToList();
                        var elsewhere = content.Count == 0 ? [] : projects.Where(p => p != content[0].Project).ToList();
                        if (content.Count != 0 && elsewhere.Count != 0)
                        {
                            var moved = Pick(content);
                            var to = Pick(elsewhere);
                            await w.Act(new Move(site, w.Admin, moved.Entity, to) { WithDescendants = moved.Entity.Kind == EntityKind.Page && Random.Next(2) == 0 });
                        }

                        return;
                    }

                case 24:
                    await w.Act(new Delete(site, w.Admin, Pick(projects)));
                    return;
                case 25:
                    await w.Act(new Restore(site, w.Admin, Pick(projects)));
                    return;
                case 0:
                case 1:
                    await w.Act(new CreateProject(site, w.Admin, Pick(Keys), "Project"));
                    return;
                case 2:
                case 3:
                    await w.Act(new UpdateProject(site, w.Admin, Pick(projects)) { RequestedKey = Pick(Keys) });
                    return;
                case 7 when pages.Count != 0:
                    {
                        var page = Pick(pages);
                        var siblings = pages.Where(p => p.ProjectId.Value == page.ProjectId.Value && p.Page != page.Page).ToList();
                        var parent = siblings.Count != 0 && Random.Next(4) != 0 ? Pick(siblings).Page : (EntityRef?)null;
                        await w.Act(new UpdatePage(site, w.Admin, page.Page) { RequestedParent = parent });
                        return;
                    }

                case 8 when pages.Count != 0:
                    {
                        // The two first pages of a project, each under the other depending on the
                        // site: written at both sites during a partition, a cycle.
                        var project = Pick(pages).ProjectId.Value;
                        var inProject = pages.Where(p => p.ProjectId.Value == project).OrderBy(p => p.Page).Take(2).ToList();
                        if (inProject.Count == 2)
                        {
                            var (child, parent) = site.Name == "A" ? (inProject[0], inProject[1]) : (inProject[1], inProject[0]);
                            await w.Act(new UpdatePage(site, w.Admin, child.Page) { RequestedParent = parent.Page });
                        }

                        return;
                    }

                case 9:
                    {
                        // The parent a page requests already, requested again, mostly of the two first
                        // pages of a project, which case 8 puts in a cycle: only the register's HLC
                        // moves, and with it, perhaps, the cycle's break.
                        var requesting = pages.Where(p => p.RequestedParent.Value is not null).ToList();
                        var paired = requesting.Where(p => pages.Where(q => q.ProjectId.Value == p.ProjectId.Value).OrderBy(q => q.Page).Take(2).Contains(p)).ToList();
                        var from = paired.Count != 0 && Random.Next(4) != 0 ? paired : requesting;
                        if (from.Count != 0)
                        {
                            var page = Pick(from);
                            await w.Act(new UpdatePage(site, w.Admin, page.Page) { RequestedParent = page.RequestedParent.Value });
                        }

                        return;
                    }

                case 10 when pages.Count != 0:
                    await w.Act(new UpdatePage(site, w.Admin, Pick(pages).Page) { Title = "Renamed", Position = "p" + Random.Next(9) });
                    return;
                case 11 when pages.Count != 0:
                case 12 when documents.Count != 0:
                    {
                        var entity = documents.Count != 0 && (pages.Count == 0 || Random.Next(3) == 0) ? Pick(documents).Document : Pick(pages).Page;
                        var revisions = registers.Revisions.Values.Where(r => r.Owner == entity).Select(r => r.Revision).ToList();
                        var heads = projections.Content.TryGetValue(entity.Id, out var content) ? content.EffectiveHeads : ValueSet<EntityId>.Empty;
                        if (revisions.Count == 0)
                        {
                            // Its first revision has not arrived yet: a batch can bring a page alone.
                            return;
                        }

                        var parent = Pick(revisions);
                        var merging = heads.Count > 1 && Random.Next(2) == 0;
                        await w.Act(new AddRevision(site, w.Admin, entity, merging ? new EntityRef(parent.Kind, heads.First()) : parent, "Edited")
                        {
                            MergedFrom = merging ? new ValueList<EntityRef>(heads.Skip(1).Select(h => new EntityRef(parent.Kind, h))) : ValueList<EntityRef>.Empty,
                            ThroughEditor = Random.Next(2) == 0,
                            FileName = entity.Kind == EntityKind.Document ? "doc.txt" : null,
                        });
                        return;
                    }

                case 13:
                    await w.Act(new CreateDocument(site, w.Admin, Pick(projects), "Document", "doc.txt", "v0"));
                    return;
                case 14 when pages.Count != 0:
                case 15 when pages.Count != 0:
                    await w.Act(new Move(site, w.Admin, Pick(pages).Page, Pick(projects)) { WithDescendants = Random.Next(2) == 0 });
                    return;
                case 16 when documents.Count != 0:
                    await w.Act(new Move(site, w.Admin, Pick(documents).Document, Pick(projects)));
                    return;
                case 17 when pages.Count != 0:
                    await w.Act(new AddAttachment(site, w.Admin, Pick(pages).Page, "notes.txt", "Notes"));
                    return;
                case 18:
                case 19:
                    {
                        var targets = Targets(projects, pages, documents, attachments);
                        if (targets.Count != 0)
                        {
                            await w.Act(new Delete(site, w.Admin, Pick(targets)));
                        }

                        return;
                    }

                case 20:
                    {
                        var targets = Targets(projects, pages, documents, attachments);
                        if (targets.Count != 0)
                        {
                            await w.Act(new Restore(site, w.Admin, Pick(targets)));
                        }

                        return;
                    }

                default:
                    {
                        var project = Pick(projects);
                        var siblings = pages.Where(p => p.ProjectId.Value == project).ToList();
                        var parent = siblings.Count != 0 && Random.Next(2) == 0 ? Pick(siblings).Page : (EntityRef?)null;
                        await w.Act(new CreatePage(site, w.Admin, project, "Page", "Text") { RequestedParent = parent });
                        return;
                    }
            }
        }

        /// <summary>What a delete or a restore may name; a project one time in three, so that writes meet deleted projects.</summary>
        private List<EntityRef> Targets(List<EntityRef> projects, List<PageView> pages, List<DocumentView> documents, List<AttachmentView> attachments)
        {
            var targets = new List<EntityRef>();
            targets.AddRange(pages.Select(p => p.Page));
            targets.AddRange(documents.Select(d => d.Document));
            targets.AddRange(attachments.Select(a => a.Attachment));
            if (targets.Count == 0 || Random.Next(3) == 0)
            {
                targets.AddRange(projects);
            }

            return targets;
        }
    }
}
