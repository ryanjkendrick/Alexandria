using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;

namespace Alexandria.Replication.Tests.Product;

// The purge of P0-13 driven by a randomised history, for what the scripted histories of the
// specification tests cannot reach: the history of the projections' random test (creations, edits,
// re-parents and cycles, renames of keys, moves, attachments, deletes and restores, written at both
// sites during partitions) mixed with expunges of every kind (projects, pages, documents, single
// revisions and versions, attachments) at either site, and with messages whose citations quote the
// content. Every text a write stores is a marker of its own, recorded with the purge scope of the
// change that carries it. The history is delivered in batches of one to three changes from streams
// drawn from the seed, some delivered twice; site B is re-seeded part way, so that it goes on as a
// seeded observer; and at the end a restored observer replays both streams batch by batch. After
// every write and every batch, at every running instance: the incremental projections equal their
// recomputation (P-1); no purged entity has a row, a purged revision's being its stub while its page
// stands (X-5, X-6); no change of a purged entity is stored whole (X-5); and no marker of purged
// content is held in a row or a change. After every round the database itself is searched for each
// such marker (FindText). At the end the sites agree.
public sealed class PurgeTests
{
    private const int Rounds = 4;
    private const int StepsPerRound = 14;

    private static readonly string[] Keys = ["ops", "dev", "ops-2", "web"];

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
    public async Task A_random_history_with_purges_of_every_kind_leaves_no_row_whole_change_or_text_of_purged_content_and_keeps_the_projections_equal_to_their_recomputation(int seed)
    {
        await using var w = await SpecWorld.Create(WorldSpec.TwoSites with { Seed = (ulong)seed });
        var history = new History(w, new Random(seed), seed);
        await w.Settle();
        await history.CreateProject(w.A, "ops");
        history.Conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        await w.Settle();
        var backup = await w.TakeBackup(history.B);
        var reseedAfter = history.Random.Next(Rounds - 1);

        for (var round = 0; round < Rounds; round++)
        {
            await w.Cut(w.A, history.B);
            for (var step = 0; step < StepsPerRound; step++)
            {
                await w.Elapse(TimeSpan.FromMilliseconds(100 + history.Random.Next(1500)));
                await history.RandomWrite(history.Random.Next(2) == 0 ? w.A : history.B);
                await history.AssertInvariants();
            }

            await w.Heal(w.A, history.B);
            var (first, second) = history.Random.Next(2) == 0 ? (w.A, history.B) : (history.B, w.A);
            await history.Deliver(first, second, all: history.Random.Next(3) != 0);
            await history.Deliver(second, first, all: history.Random.Next(3) != 0);
            await history.AssertNoMarkerOfPurgedContentInAnyDatabase();

            if (round == reseedAfter)
            {
                // B is rebuilt from a seed of A and goes on as a seeded observer: what A has not
                // pulled of B is lost, and the seed carries the purge set and the stub rows.
                var seeded = await w.SeedFrom(w.A, history.B);
                if (seeded.Step != RestoreStep.Open)
                {
                    await w.CompleteAssertOpen(seeded.Instance, w.A);
                }

                history.B = seeded.Instance;
                await history.AssertInvariants();
                backup = await w.TakeBackup(history.B);
            }
        }

        await w.AssertFreshOk(w.A, history.B);
        await history.AssertInvariants();

        // A restored observer replays both streams, batch by batch, in an order drawn from the seed:
        // purges reach it before and after the changes of what they purge.
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(RestoreStep.Adopted, restored.Step);
        await history.Deliver(restored.Instance, w.A, all: true);
        await w.CompleteAssertOpen(restored.Instance, w.A);
        await w.AssertFreshOk(w.A, restored.Instance);
        await history.AssertInvariants();
        await history.AssertNoMarkerOfPurgedContentInAnyDatabase();

        // The history purged something of several kinds, so that the checks above had content to check.
        var purgeSet = (await w.Registers(w.A)).PurgeSet.Values;
        Assert.True(purgeSet.Select(p => p.Entity.Kind).Distinct().Count() >= 2, $"Setup: the history purged entities of several kinds, but purged {string.Join(", ", purgeSet.Select(p => p.Entity))}.");
        Assert.True(await history.PurgedMarkers(w.A) > 0, "Setup: some marker of the history belongs to purged content.");
    }

    // X-4 and the replication document (step 4): the applier commits what came before a purge and
    // starts again after it, so a purge is applied in a transaction of its own. B pulls a batch of
    // three changes, an edit, a purge and the expunge's audit event, and stops after applying the
    // third: the transaction of the third rolls back, and the edit and the purge before it stay
    // applied. An applier that took the batch in one transaction would keep none of the three.
    [Fact]
    public async Task A_purge_in_a_batch_is_applied_in_a_transaction_of_its_own_so_a_stop_after_it_keeps_it()
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, _) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var other = (await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, project, "Other", "Text"))).Value.Page;
        await w.Settle();
        var before = (await w.ActAssertCommitted(new UpdatePage(w.A, w.Admin, other) { Title = "before" })).Last();
        var expunge = await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(page), "removed"));
        var (purge, after) = (expunge.Changes[0], expunge.Changes[1]);
        var stream = await w.CurrentStream(w.A);
        Assert.Equal(before.Coordinates.Sequence.Value + 1, purge.Coordinates.Sequence.Value);

        var stopped = await w.Pull(w.B, w.A, new PullSelection.Batch(stream, 3), pull => pull with { StopAfterApplying = 3 });

        Assert.Equal(ExchangeResult.PullerStopped, stopped.Result);
        (await w.Disposition(w.B, before)).AssertDisposition(ChangeDisposition.Applied, "the edit before the purge, committed before it");
        (await w.Disposition(w.B, purge)).AssertDisposition(ChangeDisposition.Applied, "the purge, committed in a transaction of its own");
        Assert.Null(await w.StoredChange(w.B, after));
        Assert.False((await w.Registers(w.B)).Pages.ContainsKey(page.Id));
        await w.StartInstance(w.B);
        await w.AssertFreshOk(w.A, w.B);
    }

    // A removed row reaches the incremental projections as a written one does (P-1): content that
    // made a deleted project's content unseen (P-6), and that is then purged, no longer does. B
    // writes into P, which A has deleted meanwhile: an attachment on its page, a page, a document
    // moved in, or a revision of its page. Once settled, P has unseen content at both sites; A then
    // expunges what B wrote, and P's flag clears at both, as its recomputation says. An incremental
    // path that ignored the removal would keep the flag; and a purged revision's stub row, which
    // keeps the graph connected, is no content of the project (X-6), so its purge clears it too.
    [Theory]
    [InlineData("revision")]
    [InlineData("attachment")]
    [InlineData("page")]
    [InlineData("document")]
    public async Task Content_that_made_a_deleted_projects_content_unseen_no_longer_does_once_it_is_purged(string kind)
    {
        await using var w = await SpecWorld.TwoSites();
        var (project, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var elsewhere = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "other", "Other"))).Value;
        var document = (await w.ActAssertCommitted(new CreateDocument(w.A, w.Admin, elsewhere, "Document", "file.txt", "Content"))).Value.Document;
        await w.Settle();
        await w.Cut(w.A, w.B);
        await w.ActAssertCommitted(new Delete(w.A, w.Admin, project));
        var unseen = kind switch
        {
            "attachment" => (await w.ActAssertCommitted(new AddAttachment(w.B, w.Admin, page, "file.txt", "Bytes"))).Value,
            "page" => (await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, project, "Unseen", "Text"))).Value.Page,
            "revision" => (await w.ActAssertCommitted(new AddRevision(w.B, w.Admin, page, first, "Unseen"))).Value,
            _ => await MoveIn(w, document, project),
        };
        await w.Heal(w.A, w.B);
        await w.Settle();
        foreach (var site in new[] { w.A, w.B })
        {
            Assert.True((await w.Projections(site)).Projects[project.Id].HasUnseenContent, $"Setup: P has unseen content at {site}.");
        }

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(unseen), "removed"));
        await w.AssertProjectionsMatchRecomputation(w.A);
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            Assert.Equal(new ProjectProjection("ops", false, true, false), (await w.Projections(site)).Projects[project.Id]);
        }

        await w.AssertFreshOk(w.A, w.B);

        static async Task<EntityRef> MoveIn(SpecWorld w, EntityRef document, EntityRef project)
        {
            await w.ActAssertCommitted(new Move(w.B, w.Admin, document, project));
            return document;
        }
    }

    // X-5, "whenever the citation arrives": a citation's quoted text is blank at a site exactly when
    // its source, or the page the source belongs to, is in the purge set there, in the message's row
    // and in its change's payload. During a partition A expunges page p (or its revision r alone)
    // while B writes a message citing r; at A the message arrives after the purge, at B the purge
    // after the message. Then A writes a message citing r itself. Every copy of the quoted text is
    // blank at both sites, each message is otherwise as written, and each change is stored with its
    // quoted text blanked.
    [Theory]
    [InlineData("page")]
    [InlineData("revision")]
    public async Task A_citation_of_a_purged_source_has_blank_quoted_text_whenever_it_arrives_and_whoever_writes_it(string purged)
    {
        await using var w = await SpecWorld.TwoSites();
        var (_, page, first) = await w.CreateProjectWithPageAssertCommitted(w.A);
        var r = (await w.ActAssertCommitted(new AddRevision(w.A, w.Admin, page, first, "cited text"))).Value;
        var conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
        await w.Settle();
        await w.Cut(w.A, w.B);
        var (remoteQuote, localQuote) = (Marker.Of("cite-remote-" + purged), Marker.Of("cite-local-" + purged));
        var generation = new EntityRef(EntityKind.DerivationGeneration, r.Id);

        await w.ActAssertCommitted(new Expunge(w.A, w.Admin, ExpungeTarget.Of(purged == "page" ? page : r), "removed"));
        var remote = await w.ActAssertCommitted(new AddMessage(w.B, w.Admin, conversation, MessageRole.Assistant, "answer at B")
        {
            Citations = new ValueList<CitationSpec>([new CitationSpec(r, page, generation, 0, remoteQuote)]),
        });
        Assert.Equal(remoteQuote, (await w.Registers(w.B)).Messages[remote.Value.Id].Citations[0].QuotedText);
        await w.Heal(w.A, w.B);
        await w.Settle();
        var local = await w.ActAssertCommitted(new AddMessage(w.A, w.Admin, conversation, MessageRole.Assistant, "answer at A")
        {
            Citations = new ValueList<CitationSpec>([new CitationSpec(r, page, generation, 0, localQuote)]),
        });
        await w.Settle();

        foreach (var site in new[] { w.A, w.B })
        {
            var messages = (await w.Registers(site)).Messages;
            foreach (var (message, content) in new[] { (remote, "answer at B"), (local, "answer at A") })
            {
                var view = messages[message.Value.Id];
                Assert.Equal(content, view.Content);
                Assert.Equal(string.Empty, Assert.Single(view.Citations).QuotedText);
                Assert.Equal((r, page), (view.Citations[0].Source, view.Citations[0].Root));
                Assert.Equal(StoredForm.QuotedTextBlanked, (await w.StoredChange(site, message.Changes[0]))?.Form);
            }
        }

        await w.AssertNoTextAnywhere(remoteQuote);
        await w.AssertNoTextAnywhere(localQuote);
        await w.AssertFreshOk(w.A, w.B);
    }

    /// <summary>One random history: the world, its chance, the markers written, and the instance that is site B now.</summary>
    private sealed class History(SpecWorld w, Random random, int seed)
    {
        private readonly List<(string Marker, ValueSet<EntityRef> Scope)> _markers = [];
        private int _next;

        public Random Random { get; } = random;

        /// <summary>Site B's current instance: the first, or the one a re-seed made.</summary>
        public SiteRef B { get; set; } = w.B;

        public EntityRef Conversation { get; set; }

        public string NewMarker() => Marker.Of($"purge-{seed}-{++_next}");

        /// <summary>Creates a project whose name is a marker of the project's scope.</summary>
        public async Task CreateProject(SiteRef site, string key)
        {
            var name = NewMarker();
            var outcome = await w.Act(new CreateProject(site, w.Admin, key, name));
            if (outcome.IsCommitted)
            {
                _markers.Add((name, Of(outcome.Value)));
            }
        }

        /// <summary>
        /// At every running instance: projections equal to their recomputation; no row of a purged
        /// entity but the stub of a purged revision whose owner stands; no change of a purged entity
        /// stored whole; no marker of purged content in a row or a change.
        /// </summary>
        public async Task AssertInvariants()
        {
            foreach (var instance in await w.RunningInstances())
            {
                await w.AssertProjectionsMatchRecomputation(instance);
                var registers = await w.Registers(instance);
                var purged = registers.PurgeSet.Keys.ToHashSet();
                Assert.DoesNotContain(registers.Projects.Keys, purged.Contains);
                Assert.DoesNotContain(registers.Pages.Keys, purged.Contains);
                Assert.DoesNotContain(registers.Documents.Keys, purged.Contains);
                Assert.DoesNotContain(registers.Attachments.Values, a => purged.Contains(a.Attachment.Id) || purged.Contains(a.Page.Id));
                Assert.DoesNotContain(registers.ProjectModelPolicies.Keys, purged.Contains);
                Assert.DoesNotContain(registers.Relations.Values, r => purged.Contains(r.Subject.Id) || (r.Object is { } o && purged.Contains(o.Id)));
                foreach (var revision in registers.Revisions.Values)
                {
                    Assert.False(purged.Contains(revision.Owner.Id), $"X-5, X-6: {revision.Revision} of the purged {revision.Owner} has a row at {instance}.");
                    Assert.True(
                        !purged.Contains(revision.Revision.Id) || (revision.IsStub && revision.Content is null && revision.FileName is null && revision.Author is null),
                        $"X-6: the purged {revision.Revision} is held whole at {instance}.");
                }

                var log = await w.Log(instance);
                foreach (var change in log.Changes)
                {
                    Assert.True(
                        change.Form == StoredForm.Stub || !change.Envelope.PurgeScope.Entities.Any(e => purged.Contains(e.Id)),
                        $"X-5: the {change.Envelope.Type} at {change.Envelope.Coordinates}, whose scope holds a purged entity, is stored {change.Form} at {instance}.");
                }

                var held = Texts(registers, log);
                foreach (var (marker, scope) in _markers.Where(m => m.Scope.Any(e => purged.Contains(e.Id))))
                {
                    Assert.False(held.Any(t => t.Contains(marker, StringComparison.Ordinal)), $"X-5: {marker} of purged content is held at {instance}.");
                }
            }
        }

        /// <summary>How many of the markers written belong to content purged at the instance.</summary>
        public async Task<int> PurgedMarkers(SiteRef instance)
        {
            var purged = (await w.Registers(instance)).PurgeSet.Keys.ToHashSet();
            return _markers.Count(m => m.Scope.Any(e => purged.Contains(e.Id)));
        }

        /// <summary>The database of every running instance holds no marker of content purged there (FindText).</summary>
        public async Task AssertNoMarkerOfPurgedContentInAnyDatabase()
        {
            foreach (var instance in await w.RunningInstances())
            {
                var purged = (await w.Registers(instance)).PurgeSet.Keys.ToHashSet();
                foreach (var (marker, _) in _markers.Where(m => m.Scope.Any(e => purged.Contains(e.Id))))
                {
                    await w.AssertNoText(instance, marker);
                }
            }
        }

        /// <summary>
        /// Pulls into <paramref name="puller"/> from <paramref name="responder"/> in batches of one to
        /// three changes, each from a stream drawn at random among those with changes the puller has
        /// not received, some delivered twice, asserting the invariants after each batch; all of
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
                await AssertInvariants();
                budget -= count;
                pending[stream] -= count;
                if (pending[stream] == 0)
                {
                    pending.Remove(stream);
                }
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
            var revisions = registers.Revisions.Values.Where(r => !r.IsStub).ToList();
            T Pick<T>(IReadOnlyList<T> items) => items[Random.Next(items.Count)];

            switch (Random.Next(30))
            {
                case 0:
                    await CreateProject(site, Pick(Keys));
                    return;

                case 1 when projects.Count != 0:
                    await w.Act(new UpdateProject(site, w.Admin, Pick(projects)) { RequestedKey = Pick(Keys) });
                    return;
                case 2 when projects.Count != 0:
                case 3 when projects.Count != 0:
                    {
                        var project = Pick(projects);
                        var siblings = pages.Where(p => p.ProjectId.Value == project).ToList();
                        var parent = siblings.Count != 0 && Random.Next(2) == 0 ? Pick(siblings).Page : (EntityRef?)null;
                        var (title, text) = (NewMarker(), NewMarker());
                        var created = await w.Act(new CreatePage(site, w.Admin, project, title, text) { RequestedParent = parent });
                        if (created.IsCommitted)
                        {
                            _markers.Add((title, Of(created.Value.Page)));
                            _markers.Add((text, Of(created.Value.Revision, created.Value.Page)));
                        }

                        return;
                    }

                case 4 when pages.Count != 0:
                    {
                        var page = Pick(pages);
                        var siblings = pages.Where(p => p.ProjectId.Value == page.ProjectId.Value && p.Page != page.Page).ToList();
                        var parent = siblings.Count != 0 && Random.Next(4) != 0 ? Pick(siblings).Page : (EntityRef?)null;
                        await w.Act(new UpdatePage(site, w.Admin, page.Page) { RequestedParent = parent });
                        return;
                    }

                case 5 when pages.Count != 0:
                    {
                        var page = Pick(pages).Page;
                        var title = NewMarker();
                        if ((await w.Act(new UpdatePage(site, w.Admin, page) { Title = title })).IsCommitted)
                        {
                            _markers.Add((title, Of(page)));
                        }

                        return;
                    }

                case 6 when pages.Count != 0:
                case 7 when documents.Count != 0:
                case 8 when pages.Count != 0:
                    {
                        var entity = documents.Count != 0 && (pages.Count == 0 || Random.Next(3) == 0) ? Pick(documents).Document : Pick(pages).Page;
                        var graph = registers.Revisions.Values.Where(r => r.Owner == entity).Select(r => r.Revision).ToList();
                        var heads = projections.Content.TryGetValue(entity.Id, out var content) ? content.EffectiveHeads : ValueSet<EntityId>.Empty;
                        if (graph.Count == 0)
                        {
                            return;
                        }

                        var parent = Pick(graph);
                        var merging = heads.Count > 1 && Random.Next(2) == 0;
                        var text = NewMarker();
                        var document = entity.Kind == EntityKind.Document;
                        var added = await w.Act(new AddRevision(site, w.Admin, entity, merging ? new EntityRef(parent.Kind, heads.First()) : parent, document ? "bytes" : text)
                        {
                            MergedFrom = merging ? new ValueList<EntityRef>(heads.Skip(1).Select(h => new EntityRef(parent.Kind, h))) : ValueList<EntityRef>.Empty,
                            ThroughEditor = Random.Next(2) == 0,
                            FileName = document ? text + ".txt" : null,
                        });
                        if (added.IsCommitted)
                        {
                            _markers.Add((text, Of(added.Value, entity)));
                        }

                        return;
                    }

                case 9 when projects.Count != 0:
                    {
                        var (title, file) = (NewMarker(), NewMarker());
                        var created = await w.Act(new CreateDocument(site, w.Admin, Pick(projects), title, file + ".txt", "v0"));
                        if (created.IsCommitted)
                        {
                            _markers.Add((title, Of(created.Value.Document)));
                            _markers.Add((file, Of(created.Value.Version, created.Value.Document)));
                        }

                        return;
                    }

                case 10 when pages.Count != 0 && projects.Count != 0:
                    await w.Act(new Move(site, w.Admin, Pick(pages).Page, Pick(projects)) { WithDescendants = Random.Next(2) == 0 });
                    return;
                case 11 when documents.Count != 0 && projects.Count != 0:
                    await w.Act(new Move(site, w.Admin, Pick(documents).Document, Pick(projects)));
                    return;
                case 12 when pages.Count != 0:
                    {
                        var page = Pick(pages).Page;
                        var file = NewMarker();
                        var added = await w.Act(new AddAttachment(site, w.Admin, page, file + ".txt", "Notes"));
                        if (added.IsCommitted)
                        {
                            _markers.Add((file, Of(added.Value, page)));
                        }

                        return;
                    }

                case 13:
                case 14:
                    {
                        var targets = Targets(projects, pages, documents, attachments);
                        if (targets.Count != 0)
                        {
                            await w.Act(new Delete(site, w.Admin, Pick(targets)));
                        }

                        return;
                    }

                case 15:
                    {
                        var targets = Targets(projects, pages, documents, attachments);
                        if (targets.Count != 0)
                        {
                            await w.Act(new Restore(site, w.Admin, Pick(targets)));
                        }

                        return;
                    }

                case 16 when revisions.Count != 0:
                case 17 when revisions.Count != 0:
                    {
                        // A message whose citation quotes a revision: its quoted text is a marker of
                        // the revision and its page (X-5).
                        var source = Pick(revisions);
                        var quote = NewMarker();
                        var generation = new EntityRef(EntityKind.DerivationGeneration, source.Revision.Id);
                        var added = await w.Act(new AddMessage(site, w.Admin, Conversation, MessageRole.Assistant, "answer")
                        {
                            Citations = new ValueList<CitationSpec>([new CitationSpec(source.Revision, source.Owner, generation, 0, quote)]),
                        });
                        if (added.IsCommitted)
                        {
                            _markers.Add((quote, Of(source.Revision, source.Owner)));
                        }

                        return;
                    }

                case 18 when pages.Count != 0:
                case 19 when pages.Count != 0:
                    await w.Act(new Expunge(site, w.Admin, ExpungeTarget.Of(Pick(pages).Page), "random page expunge"));
                    return;
                case 20 when documents.Count != 0:
                    await w.Act(new Expunge(site, w.Admin, ExpungeTarget.Of(Pick(documents).Document), "random document expunge"));
                    return;
                case 21 when revisions.Count != 0:
                case 22 when revisions.Count != 0:
                    await w.Act(new Expunge(site, w.Admin, ExpungeTarget.Of(Pick(revisions).Revision), "random revision expunge"));
                    return;
                case 23 when attachments.Count != 0:
                    await w.Act(new Expunge(site, w.Admin, ExpungeTarget.Of(Pick(attachments).Attachment), "random attachment expunge"));
                    return;
                case 24 when projects.Count > 1:
                    await w.Act(new Expunge(site, w.Admin, ExpungeTarget.Of(Pick(projects)), "random project expunge"));
                    return;
                case 25 when projects.Count != 0:
                    {
                        var member = (await w.Act(new CreatePrincipal(site, w.Admin, new PrincipalSpec.LocalUser("Member")))).Result;
                        if (member is { } principal)
                        {
                            await w.Act(new SetMember(site, w.Admin, new Relation.ProjectMembership(Pick(projects), principal, ProjectRole.Editor)));
                        }

                        return;
                    }

                case 26 when pages.Count != 0 || documents.Count != 0:
                    {
                        var label = (await w.Act(new CreateLabel(site, w.Admin, "reviewed"))).Result;
                        var target = documents.Count != 0 && (pages.Count == 0 || Random.Next(2) == 0) ? Pick(documents).Document : Pick(pages).Page;
                        if (label is { } l)
                        {
                            await w.Act(new SetMember(site, w.Admin, new Relation.LabelAssignment(l, target, Random.Next(3) != 0)));
                        }

                        return;
                    }

                case 27 when projects.Count != 0:
                    await w.Act(new SetPolicy(site, w.Admin, new Policy.ProjectModelPolicy(Pick(projects)) { IsRestricted = Random.Next(2) == 0 }));
                    return;
                default:
                    {
                        if (projects.Count == 0)
                        {
                            return;
                        }

                        var project = Pick(projects);
                        var (title, text) = (NewMarker(), NewMarker());
                        var created = await w.Act(new CreatePage(site, w.Admin, project, title, text));
                        if (created.IsCommitted)
                        {
                            _markers.Add((title, Of(created.Value.Page)));
                            _markers.Add((text, Of(created.Value.Revision, created.Value.Page)));
                        }

                        return;
                    }
            }
        }

        private static ValueSet<EntityRef> Of(params EntityRef[] scope) => new(scope);

        /// <summary>Every text a site holds in its rows and its change log, as the observations show them.</summary>
        private static List<string> Texts(RegisterState registers, ChangeLogState log)
        {
            var texts = new List<string>();
            texts.AddRange(registers.Projects.Values.Select(p => p.Name.Value));
            texts.AddRange(registers.Pages.Values.Select(p => p.Title.Value));
            texts.AddRange(registers.Documents.Values.Select(d => d.Title.Value));
            texts.AddRange(registers.Revisions.Values.Select(r => (r.Content ?? string.Empty) + "|" + (r.FileName ?? string.Empty)));
            texts.AddRange(registers.Attachments.Values.Select(a => a.FileName ?? string.Empty));
            texts.AddRange(registers.Messages.Values.SelectMany(m => m.Citations.Select(c => c.QuotedText)));
            texts.AddRange(log.Changes.Select(c => c.Envelope.Payload ?? string.Empty));
            return texts;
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
