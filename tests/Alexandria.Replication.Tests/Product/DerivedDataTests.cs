using Alexandria.Core;
using Alexandria.Replication.Changes;
using CoreJson = Alexandria.Core.Storage.CoreJson;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using static Alexandria.Replication.Tests.Spec.P0_15.DerivedSetup;

namespace Alexandria.Replication.Tests.Product;

// Derived data driven by a randomised history, for what the scripted histories cannot reach: pages,
// revisions and attachments written at both sites during partitions, with their deletes and
// restores; publications of the same generations at both sites, singly and by runs of ingestion,
// with equal and differing output hashes and some empty; generations under several configurations
// and tool-chain versions, and changes of the active configuration; embedding sets in two spaces,
// one of them served at one site only, singly and by runs of the embedding job; messages citing
// generations; runs of the reconciler and of chunk collection; and expunges of revisions,
// attachments and pages. In every round the minimum age passes once and both sites collect; a
// round may begin, at one site, with a change of the active configuration and the delete of an
// attachment, and end with both undone there and the other site's embedding job run, so that sets
// arrive for generations whose chunks the receiver collected. It is delivered in batches of one to
// three changes from streams drawn from the seed, some delivered twice; one site is re-seeded part
// way; and at the end a restored observer replays it and opens with no help from its peer.
//
// After every write and every batch, at every running instance: the incremental projections
// equal their full recomputation (P-1); no chunks are held under a row recording another hash
// (G-8); no vector is held on a chunk the instance does not hold, nor of a text its row does not
// record (D-4, G-3); and the two sites select the same generation, so of the same hash, for every
// source both hold as current wherever they hold the same generation rows of it and the same
// active configuration (P-8). After every batch, once the puller has judged its buffer again as
// every exchange does (T-4), every embedding set waiting there has a reason that can end (D-4): its
// generation's row, which a running instance holds; the origin's publication, the row it holds
// being another site's of another text; or the chunks of its own lexically active text; and no
// such set holds the applied watermark of its stream (D-5; decision 44), and no watermark ever
// moves backwards, as none may where no build changes (D-5). After every round,
// settled, the sites agree; every set still waiting waits for chunks no instance holds under the
// hash its row records; and a derivation of the recorded text ends that wait (G-8).
public sealed class DerivedDataTests
{
    private const int Rounds = 3;
    private const int StepsPerRound = 16;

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
    public async Task A_random_history_of_derived_data_delivered_in_random_orders_keeps_the_selection_and_the_rows_held_sound(int seed)
    {
        await using var w = await SpecWorld.Create(WorldSpec.TwoSites with { Seed = (ulong)seed });
        var history = new History(w, new Random(seed));
        await history.Setup();
        var backup = await w.TakeBackup(history.B);
        var reseedAfter = history.Random.Next(Rounds - 1);

        for (var round = 0; round < Rounds; round++)
        {
            await w.Cut(w.A, history.B);
            var diverging = await history.Prologue();
            var ageAt = history.Random.Next(StepsPerRound);
            for (var step = 0; step < StepsPerRound; step++)
            {
                if (step == ageAt)
                {
                    // The minimum age passes, and collection runs at both sites: what was inactive
                    // until now loses its chunks, and whatever becomes active again later in the
                    // round lacks them (G-6, G-8).
                    await w.Elapse(TimeSpan.FromDays(91));
                    await w.RunJob(w.A, SiteJob.ChunkCollection);
                    await w.RunJob(history.B, SiteJob.ChunkCollection);
                    await history.AssertSound();
                    continue;
                }

                await w.Elapse(TimeSpan.FromMilliseconds(100 + history.Random.Next(1500)));
                await history.RandomWrite(history.Random.Next(2) == 0 ? w.A : history.B);
                await history.AssertSound();
            }

            await history.Epilogue(diverging);
            await w.Heal(w.A, history.B);
            var (first, second) = history.Random.Next(2) == 0 ? (w.A, history.B) : (history.B, w.A);
            await history.Deliver(first, second, all: history.Random.Next(3) != 0);
            await history.Deliver(second, first, all: history.Random.Next(3) != 0);
            await w.AssertFreshOk(w.A, history.B);
            await history.AssertSound();
            await history.EndEveryWait();
            await w.AssertFreshOk(w.A, history.B);

            if (round == reseedAfter)
            {
                // B is rebuilt from a seed of A: it holds every generation row, the chunks and
                // vectors of the lexically active generation of each current source, and serves no
                // space until told to.
                var seeded = await w.SeedFrom(w.A, history.B);
                if (seeded.Step != RestoreStep.Open)
                {
                    await w.CompleteAssertOpen(seeded.Instance, w.A);
                }

                history.B = seeded.Instance;
                await history.AssertSound();
                await history.Serve(history.B);
                backup = await w.TakeBackup(history.B);
            }
        }

        // A restored observer replays both streams, batch by batch, in an order drawn from the
        // seed. A set waiting there for chunks no instance holds holds no watermark, so the
        // observer opens without help; open, it ends the wait by a derivation of its own.
        var restored = await w.Restore(new RestoreBackup(backup) { Rejoin = true, StopBeforeReplay = true });
        Assert.Equal(RestoreStep.Adopted, restored.Step);
        history.B = restored.Instance;
        await history.Deliver(restored.Instance, w.A, all: true);
        await w.CompleteAssertOpen(restored.Instance, w.A);
        await w.AssertFreshOk(w.A, restored.Instance);
        await history.AssertSound();
        await history.EndEveryWait();
        await w.AssertFreshOk(w.A, restored.Instance);
    }

    /// <summary>One random history: the world, its chance, the instance that is site B now, and every text derived.</summary>
    private sealed class History(SpecWorld w, Random random)
    {
        private static readonly ChunkingSettings[] Configurations =
            [Settings, new("words", 300, 500, 30), new("sentences", 300, 500, 30)];

        /// <summary>Every text derived in the history, by its output hash: a row's chunks are those of the text its hash names.</summary>
        private readonly Dictionary<ContentHash, ValueList<string>> _texts = new() { [GenerationOutput.Of([])] = ValueList<string>.Empty };

        /// <summary>The applied watermark each instance last showed of each stream: it never moves backwards here, where no build changes (D-5).</summary>
        private readonly Dictionary<(SiteRef Instance, OriginStream Stream), Sequence> _applied = [];

        private EntityRef _s1;
        private EntityRef _p1;
        private EntityRef _s2;
        private EntityRef _p2;
        private EntityRef _project;
        private EntityRef _conversation;

        public Random Random { get; } = random;

        /// <summary>Site B's current instance: the first, or the one a re-seed or a restore made.</summary>
        public SiteRef B { get; set; } = w.B;

        /// <summary>
        /// Two spaces, each with a profile, an active configuration and a second one, a project, a
        /// conversation, and a page written at each site; then both sites serve their spaces.
        /// </summary>
        public async Task Setup()
        {
            await w.Settle();
            (_s1, _p1) = await CreateSpaceAssertCommitted(w, w.A, SpaceSpec, "Embedding");
            (_s2, _p2) = await CreateSpaceAssertCommitted(w, w.A, OtherSpaceSpec, "Other embedding");
            await CreateActiveConfigurationAssertCommitted(w, w.A);
            await w.ActAssertCommitted(new CreateChunkingConfiguration(w.A, w.Admin, Configurations[1]));
            _project = (await w.ActAssertCommitted(new CreateProject(w.A, w.Admin, "docs", "Documents"))).Value;
            _conversation = (await w.ActAssertCommitted(new CreateConversation(w.A, w.Admin, ConversationKind.Documents))).Value;
            await w.Settle();
            await w.ActAssertCommitted(new CreatePage(w.A, w.Admin, _project, "First", "Text"));
            await w.ActAssertCommitted(new CreatePage(w.B, w.Admin, _project, "Second", "Text"));
            await Serve(w.A);
            await Serve(w.B);
            await w.Settle();
        }

        /// <summary>The roles a site gives the spaces: both sites serve the first as active; site B also warms the second.</summary>
        public async Task Serve(SiteRef site)
        {
            await w.ActAssertCommitted(new SetEmbeddingRole(site, w.Admin, _s1, _p1, EmbeddingSpaceRole.Active));
            if (site != w.A)
            {
                await w.ActAssertCommitted(new SetEmbeddingRole(site, w.Admin, _s2, _p2, EmbeddingSpaceRole.Warming));
            }
        }

        /// <summary>One write drawn at random, of what the site holds; a refusal is an outcome like any other.</summary>
        public async Task RandomWrite(SiteRef site)
        {
            var registers = await w.Registers(site);
            var projections = await w.Projections(site);
            var pages = registers.Pages.Values.Select(p => p.Page).ToList();
            var attachments = registers.Attachments.Values.Select(a => a.Attachment).ToList();
            var current = projections.Sources.Values.Where(s => s.IsCurrent).ToList();
            var sources = current.Count != 0 && Random.Next(4) != 0 ? current : projections.Sources.Values.ToList();
            T Pick<T>(IReadOnlyList<T> items) => items[Random.Next(items.Count)];

            switch (Random.Next(30))
            {
                case 0:
                    await w.Act(new CreatePage(site, w.Admin, _project, "Page", "Text"));
                    return;
                case 1:
                    {
                        // An edit of a page's current revision, which supersedes it as a source (P-4).
                        var edited = projections.Content
                            .Where(c => c.Value.CurrentRevision is not null && registers.Pages.ContainsKey(c.Key))
                            .ToList();
                        if (edited.Count != 0)
                        {
                            var (page, content) = Pick(edited);
                            await w.Act(new AddRevision(site, w.Admin, registers.Pages[page].Page, content.CurrentRevision!.Value, "Edited"));
                        }

                        return;
                    }

                case 2 when pages.Count != 0:
                    await w.Act(new AddAttachment(site, w.Admin, Pick(pages), "notes.txt", "Notes"));
                    return;
                case 3:
                case 4:
                    {
                        // Mostly an attachment, whose currency its delete and restore flip (P-7, ruling N6).
                        var targets = attachments.Count != 0 && Random.Next(4) != 0 ? attachments : pages;
                        if (targets.Count != 0 && Random.Next(2) == 0)
                        {
                            await w.Act(new Delete(site, w.Admin, Pick(targets)));
                        }
                        else if (targets.Count != 0)
                        {
                            await w.Act(new Restore(site, w.Admin, Pick(targets)));
                        }

                        return;
                    }

                case 5:
                case 6:
                case 7:
                case 8:
                case 9:
                    if (sources.Count != 0)
                    {
                        await Publish(site, Pick(sources), registers);
                    }

                    return;
                case 10:
                case 11:
                case 12:
                case 13:
                case 14:
                    await Embed(site, registers, projections);
                    return;
                case 15:
                case 16:
                    {
                        // The active configuration moved to another one, and back by a later draw (G-2).
                        var configurations = registers.ChunkingConfigurations.Values.Select(c => c.Configuration).ToList();
                        await w.Act(new SetGlobalSetting(site, w.Admin, SettingKeys.ActiveChunkingConfigurationId, Pick(configurations).Id.ToString()));
                        return;
                    }

                case 17 when Random.Next(3) == 0:
                    await w.Act(new CreateChunkingConfiguration(site, w.Admin, Pick(Configurations)));
                    return;
                case 18:
                case 19:
                    await w.RunJob(site, SiteJob.EmbeddingReconciler);
                    return;
                case 20:
                case 21:
                    await w.RunJob(site, SiteJob.ChunkCollection);
                    return;
                case 22 when registers.Generations.Count != 0:
                    {
                        // A citation keeps its generation's chunks from collection (G-6).
                        var generation = Pick(registers.Generations.Values.ToList());
                        if (projections.Sources.TryGetValue(generation.Source.Id, out var cited))
                        {
                            await w.Act(new AddMessage(site, w.Admin, _conversation, MessageRole.Assistant, "An answer")
                            {
                                Citations = new ValueList<CitationSpec>([new CitationSpec(cited.Source, cited.Root, generation.Generation, 0, "Quoted")]),
                            });
                        }

                        return;
                    }

                case 23 when Random.Next(2) == 0:
                    {
                        var targets = registers.Revisions.Values.Where(r => !r.IsStub).Select(r => r.Revision)
                            .Concat(attachments)
                            .Concat(pages)
                            .ToList();
                        if (targets.Count != 0)
                        {
                            await w.Act(new Expunge(site, w.Admin, ExpungeTarget.Of(Pick(targets)), "Removed"));
                        }

                        return;
                    }

                case 24:
                case 25:
                    await IngestionRun(site);
                    return;
                case 26:
                case 27:
                    await EmbeddingRun(site);
                    return;
                default:
                    if (sources.Count != 0)
                    {
                        await Publish(site, Pick(sources), registers);
                    }

                    return;
            }
        }

        /// <summary>
        /// What a partition may begin with, each by chance, at a site drawn at random: a change of the
        /// active configuration, and the delete of a current attachment. With the minimum age passing
        /// in the round, the generations either one deselects lose their chunks there. Returns the site.
        /// </summary>
        public async Task<SiteRef> Prologue()
        {
            var site = Random.Next(2) == 0 ? w.A : B;
            if (Random.Next(2) == 0)
            {
                var registers = await w.Registers(site);
                registers.Settings.TryGetValue(SettingKeys.ActiveChunkingConfigurationId, out var setting);
                var others = registers.ChunkingConfigurations.Values.Select(c => c.Configuration).Where(c => c.Id.ToString() != setting.Value).ToList();
                if (others.Count != 0)
                {
                    await w.Act(new SetGlobalSetting(site, w.Admin, SettingKeys.ActiveChunkingConfigurationId, others[Random.Next(others.Count)].Id.ToString()));
                }
            }

            if (Random.Next(2) == 0)
            {
                var attachments = (await w.Projections(site)).Sources.Values.Where(s => s.Source.Kind == EntityKind.Attachment && s.IsCurrent).ToList();
                if (attachments.Count != 0)
                {
                    await w.Act(new Delete(site, w.Admin, attachments[Random.Next(attachments.Count)].Source));
                }
            }

            await AssertSound();
            return site;
        }

        /// <summary>
        /// What the partition may end with, each by chance, at that site: the other site's active
        /// configuration, and its deleted attachments restored, so that generations whose chunks it
        /// collected are lexically active there again; and then a run of the embedding job at the
        /// other site, whose sets of those generations then wait there for their chunks (D-4, G-8).
        /// </summary>
        public async Task Epilogue(SiteRef site)
        {
            var other = site == w.A ? B : w.A;
            if (Random.Next(2) == 0)
            {
                (await w.Registers(other)).Settings.TryGetValue(SettingKeys.ActiveChunkingConfigurationId, out var setting);
                if (setting.Value is not null)
                {
                    await w.Act(new SetGlobalSetting(site, w.Admin, SettingKeys.ActiveChunkingConfigurationId, setting.Value));
                }
            }

            if (Random.Next(2) == 0)
            {
                var registers = await w.Registers(site);
                foreach (var (attachment, _) in (await w.Projections(site)).AttachmentIsDeleted.Where(a => a.Value))
                {
                    await w.Act(new Restore(site, w.Admin, registers.Attachments[attachment].Attachment));
                }
            }

            await EmbeddingRun(other);
            await AssertSound();
        }

        /// <summary>A run of ingestion: every current source derived at the site under the active configuration.</summary>
        private async Task IngestionRun(SiteRef site)
        {
            var registers = await w.Registers(site);
            foreach (var source in (await w.Projections(site)).Sources.Values.Where(s => s.IsCurrent))
            {
                await Publish(site, source, registers, activeOnly: true);
            }
        }

        /// <summary>
        /// A run of the embedding job: the lexically active generation of every current source whose
        /// chunks the site holds, in every space it serves.
        /// </summary>
        private async Task EmbeddingRun(SiteRef site)
        {
            var held = (await w.Derived(site)).Generations;
            var spaces = site == w.A ? new[] { _s1 } : [_s1, _s2];
            foreach (var source in (await w.Projections(site)).Sources.Values)
            {
                if (source.IsCurrent && source.LexicallyActiveGeneration is { } generation && held.TryGetValue(generation.Id, out var chunks) && chunks.ChunksPresent)
                {
                    foreach (var space in spaces)
                    {
                        await w.Act(new PublishEmbeddings(site, w.Jobs, source.Source, source.Root, generation, space) { VectorSeed = Random.Next(3) });
                    }
                }
            }
        }

        /// <summary>
        /// A derivation of a source at the site, under a configuration and tool-chain versions drawn at
        /// random: most often the text common to both sites for that generation, so that their hashes
        /// are equal; now and then one of the site's own, so that they differ (G-3); and rarely an
        /// empty one, which has no chunk (G-5).
        /// </summary>
        private async Task Publish(SiteRef site, SourceProjection source, RegisterState registers, bool activeOnly = false)
        {
            var configurations = registers.ChunkingConfigurations.Values.Select(c => c.Configuration).ToList();
            registers.Settings.TryGetValue(SettingKeys.ActiveChunkingConfigurationId, out var setting);
            var active = configurations.Where(c => c.Id.ToString() == setting.Value).ToList();
            var configuration = active.Count != 0 && (activeOnly || Random.Next(3) != 0) ? active[0] : configurations[Random.Next(configurations.Count)];
            var extractor = Random.Next(3) == 0 ? 2 : 1;
            var chunker = Random.Next(4) == 0 ? 2 : 1;
            var tag = $"{source.Source.Id}-{extractor}-{chunker}-{configuration.Id}";
            var variant = Random.Next(10);
            ValueList<string> chunks = variant < 6 ? new([$"Common {tag} a", $"Common {tag} b"])
                : variant < 9 ? new([$"{site} {tag}"])
                : ValueList<string>.Empty;
            _texts[GenerationOutput.Of(chunks)] = chunks;
            await w.Act(new PublishGeneration(site, w.Jobs, source.Source, source.Root, extractor, chunker, configuration, chunks));
        }

        /// <summary>
        /// An embedding set of a generation whose chunks the site holds, mostly the lexically active
        /// one of a current source, in one of the two spaces, with one of three vector seeds.
        /// </summary>
        private async Task Embed(SiteRef site, RegisterState registers, ProjectionState projections)
        {
            var held = (await w.Derived(site)).Generations.Values
                .Where(g => g.ChunksPresent && registers.Generations.ContainsKey(g.Generation.Id))
                .Select(g => g.Generation)
                .ToList();
            var active = held
                .Where(g => projections.Sources.Values.Any(s => s.IsCurrent && s.LexicallyActiveGeneration == g))
                .ToList();
            var from = active.Count != 0 && Random.Next(4) != 0 ? active : held;
            if (from.Count == 0)
            {
                return;
            }

            var generation = registers.Generations[from[Random.Next(from.Count)].Id];
            if (projections.Sources.TryGetValue(generation.Source.Id, out var source))
            {
                var space = Random.Next(3) == 0 ? _s2 : _s1;
                await w.Act(new PublishEmbeddings(site, w.Jobs, source.Source, source.Root, generation.Generation, space) { VectorSeed = Random.Next(3) });
            }
        }

        /// <summary>
        /// Pulls into <paramref name="puller"/> from <paramref name="responder"/> in batches of one to
        /// three changes, each from a stream drawn at random among those with changes the puller has
        /// not received, some delivered twice; all of them, or a random part. After each batch, the
        /// instances are sound, and once the puller has judged its buffer again every set waiting
        /// there has a reason that can end.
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
                await AssertSound();
                await w.Handshake(puller, responder);
                await AssertEveryWaitHasAReasonThatCanEnd(puller);
                budget -= count;
                pending[stream] -= count;
                if (pending[stream] == 0)
                {
                    pending.Remove(stream);
                }
            }
        }

        /// <summary>
        /// What holds at every running instance after every write and every batch: P-1, G-8, and D-4
        /// and G-3 on the vectors held; and between the two sites, P-8 wherever their inputs agree.
        /// </summary>
        public async Task AssertSound()
        {
            var running = await w.RunningInstances();
            foreach (var instance in running)
            {
                await w.AssertProjectionsMatchRecomputation(instance);
                await AssertChunksOnlyUnderRecordedHash(w, instance);
                await AssertVectorsOnlyOnHeldChunksOfTheRecordedText(instance);
                foreach (var (stream, cursor) in (await w.Replication(instance)).Cursors)
                {
                    Assert.True(
                        !_applied.TryGetValue((instance, stream), out var before) || cursor.Applied >= before,
                        $"D-5: the applied watermark of {stream} at {instance} moved backwards, from {before} to {cursor.Applied}.");
                    _applied[(instance, stream)] = cursor.Applied;
                }
            }

            if (running.Contains(w.A) && running.Contains(B))
            {
                await AssertSelectionAgreesWhereTheInputsDo(w.A, B);
            }
        }

        /// <summary>
        /// After a settled round, at each running instance: every set still waiting waits for the
        /// chunks of its own lexically active text, which no running instance holds under the hash
        /// its row records, or the settling would have obtained them (G-8); a derivation of that text
        /// at the instance stores them, and the set leaves the buffer at once (D-4).
        /// </summary>
        public async Task EndEveryWait()
        {
            var waits = new List<(SiteRef Instance, ChangeRef Set, GenerationView Row, SourceProjection Source)>();
            foreach (var instance in await w.RunningInstances())
            {
                foreach (var (set, row, source) in await WaitingForChunks(instance))
                {
                    await AssertNoInstanceHoldsTheChunks(row);
                    waits.Add((instance, set, row, source));
                }
            }

            foreach (var (instance, set, row, source) in waits)
            {
                await w.ActAssertCommitted(new PublishGeneration(
                    instance, w.Jobs, source.Source, source.Root, row.ExtractorVersion, row.ChunkerVersion, row.Configuration, Text(row)));
                Assert.True(
                    (await w.Replication(instance)).Buffer.All(b => b.Change != set),
                    $"D-4: the set at {set.Coordinates} still waits at {instance} once its generation's chunks are derived there.");
            }
        }

        /// <summary>
        /// D-4 for every set waiting at the instance, its buffer just judged again: its generation's
        /// row is absent and a running instance holds it (steps 7 to 9 have nothing to read yet);
        /// or, the set having passed steps 3 to 5, the row records another text and was published by
        /// a site other than the source's origin, whose own derivation ends the wait (step 7); or it
        /// records the set's own text, lexically active, whose chunks the instance does not hold
        /// (steps 6, 8, 9), which a peer's chunk set or a derivation ends (G-8). And no such set holds
        /// its stream's applied watermark, which stops only below a change buffered for another
        /// reason, or at the received cursor (D-5; decision 44).
        /// </summary>
        private async Task AssertEveryWaitHasAReasonThatCanEnd(SiteRef instance)
        {
            var registers = await w.Registers(instance);
            var projections = await w.Projections(instance);
            var derived = await w.Derived(instance);
            var replication = await w.Replication(instance);
            foreach (var stream in replication.Buffer.Select(b => b.Change.Coordinates.Stream).Distinct())
            {
                var cursor = replication.CursorOf(stream);
                var holding = replication.Buffer
                    .Where(b => b.Change.Coordinates.Stream == stream && b.Reason != BufferReason.AwaitingGeneration)
                    .Select(b => (Sequence?)b.Change.Coordinates.Sequence)
                    .Min();
                var expected = holding is { } lowest && lowest <= cursor!.Received ? new Sequence(lowest.Value - 1) : cursor!.Received;
                Assert.True(
                    cursor.Applied == expected,
                    $"D-5: the applied watermark of {stream} at {instance} is {cursor.Applied}, where only changes buffered for another reason than step 9 of D-4 hold it ({expected}).");
            }

            foreach (var entry in replication.Buffer.Where(b => b.Reason == BufferReason.AwaitingGeneration))
            {
                var set = await SetOf(instance, entry.Change);
                var what = $"The set at {entry.Change.Coordinates} waiting at {instance}";
                if (!registers.Generations.TryGetValue(set.GenerationId, out var row))
                {
                    var held = false;
                    foreach (var other in await w.RunningInstances())
                    {
                        held |= (await w.Registers(other)).Generations.ContainsKey(set.GenerationId);
                    }

                    Assert.True(held, $"D-4: {what} waits for a generation row no running instance holds.");
                    continue;
                }

                Assert.True(
                    derived.Spaces.TryGetValue(set.SpaceId, out var served) && served.Role != EmbeddingSpaceRole.Retired,
                    $"D-4 step 3: {what} waits in a space the instance does not serve.");
                Assert.True(
                    projections.Sources.TryGetValue(set.Source.Id, out var source) && source.IsCurrent && source.IsLive,
                    $"D-4 step 4: {what} waits for a source that is not current and live there.");
                Assert.True(
                    source!.EmbeddableIn.Contains(new EntityRef(EntityKind.EmbeddingSpace, set.SpaceId)),
                    $"D-4 step 4: {what} waits for a source not embeddable in its space there.");
                if (row.OutputHash != set.OutputHash)
                {
                    Assert.True(
                        row.PublishedBySiteId != OriginOf(registers, set.Source),
                        $"D-4 step 7: {what} waits although the row of another text was published by the source's origin.");
                    continue;
                }

                Assert.True(source.LexicallyActiveGeneration == row.Generation, $"D-4 step 8: {what} waits for a generation that is not lexically active.");
                Assert.False(
                    derived.Generations.TryGetValue(set.GenerationId, out var chunks) && chunks.ChunksPresent,
                    $"D-4 step 6: {what} waits although the instance holds its generation's chunks under its hash.");
            }
        }

        /// <summary>
        /// The sets waiting at a settled instance, each asserted to wait for the chunks of its own
        /// lexically active text, with its generation's row and its source there.
        /// </summary>
        private async Task<IReadOnlyList<(ChangeRef Set, GenerationView Row, SourceProjection Source)>> WaitingForChunks(SiteRef instance)
        {
            await AssertEveryWaitHasAReasonThatCanEnd(instance);
            var registers = await w.Registers(instance);
            var projections = await w.Projections(instance);
            var waiting = new List<(ChangeRef, GenerationView, SourceProjection)>();
            foreach (var entry in (await w.Replication(instance)).Buffer.Where(b => b.Reason == BufferReason.AwaitingGeneration))
            {
                var set = await SetOf(instance, entry.Change);
                Assert.True(
                    registers.Generations.TryGetValue(set.GenerationId, out var row) && row.OutputHash == set.OutputHash,
                    $"D-4: once settled, the set at {entry.Change.Coordinates} at {instance} waits only for the chunks of its own text, every publication having arrived.");
                waiting.Add((entry.Change, row!, projections.Sources[set.Source.Id]));
            }

            return waiting;
        }

        private async Task<EmbeddingSetPayload> SetOf(SiteRef instance, ChangeRef change)
        {
            var stored = await w.StoredChange(instance, change);
            Assert.True(stored?.Envelope.Payload is not null, $"The set at {change.Coordinates} is stored whole at {instance}.");
            return CoreJson.Deserialize<EmbeddingSetPayload>(stored!.Envelope.Payload!);
        }

        private static SiteId OriginOf(RegisterState registers, EntityRef source) =>
            registers.Revisions.TryGetValue(source.Id, out var revision) ? revision.Origin.Origin
            : registers.Attachments.TryGetValue(source.Id, out var attachment) ? attachment.Origin.Origin
            : throw new InvalidOperationException($"No row of the source {source}.");

        private async Task AssertNoInstanceHoldsTheChunks(GenerationView row)
        {
            foreach (var instance in await w.RunningInstances())
            {
                var held = (await w.Derived(instance)).Generations;
                Assert.False(
                    held.TryGetValue(row.Generation.Id, out var entry) && entry.ChunksPresent && entry.ChunksHash == row.OutputHash,
                    $"G-8: {instance} holds the chunks of {row.Generation} under the recorded hash, which a settled peer would have obtained.");
            }
        }

        private ValueList<string> Text(GenerationView row) =>
            _texts.TryGetValue(row.OutputHash, out var text)
                ? text
                : throw new InvalidOperationException($"No text of the history has the hash {row.OutputHash} that the row of {row.Generation} records.");

        /// <summary>
        /// Every vector the instance holds is on a chunk of a generation whose chunks it holds, and
        /// of the text that generation's row records (D-4, G-3): the chunks are those of that text, by
        /// their identifiers, which the generation and the ordinal give (G-1).
        /// </summary>
        private async Task AssertVectorsOnlyOnHeldChunksOfTheRecordedText(SiteRef instance)
        {
            var rows = (await w.Registers(instance)).Generations;
            var derived = await w.Derived(instance);
            var chunks = new Dictionary<EntityId, ContentHash>();
            foreach (var held in derived.Generations.Values.Where(g => g.ChunksPresent))
            {
                var row = rows[held.Generation.Id];
                for (var ordinal = 0; ordinal < Text(row).Count; ordinal++)
                {
                    chunks[DerivedIds.Chunk(row.Generation.Id, ordinal)] = row.OutputHash;
                }
            }

            foreach (var vector in derived.Embeddings.Values)
            {
                Assert.True(chunks.TryGetValue(vector.Chunk, out var hash), $"D-4: {instance} holds a vector on the chunk {vector.Chunk}, which it does not hold.");
                Assert.True(hash == vector.OutputHash, $"G-3: {instance} holds a vector of the text {vector.OutputHash} on a chunk whose row records {hash}.");
            }
        }

        /// <summary>
        /// P-8: for every source both instances hold as current, with the same generation rows of it
        /// and the same active configuration, the same lexically active generation.
        /// </summary>
        private async Task AssertSelectionAgreesWhereTheInputsDo(SiteRef first, SiteRef second)
        {
            var (r1, r2) = (await w.Registers(first), await w.Registers(second));
            var (p1, p2) = (await w.Projections(first), await w.Projections(second));
            r1.Settings.TryGetValue(SettingKeys.ActiveChunkingConfigurationId, out var active1);
            r2.Settings.TryGetValue(SettingKeys.ActiveChunkingConfigurationId, out var active2);
            if (active1.Value != active2.Value)
            {
                return;
            }

            foreach (var (id, source) in p1.Sources)
            {
                if (!source.IsCurrent || !p2.Sources.TryGetValue(id, out var other) || !other.IsCurrent)
                {
                    continue;
                }

                var of1 = r1.Generations.Values.Where(g => g.Source.Id == id).ToHashSet();
                var of2 = r2.Generations.Values.Where(g => g.Source.Id == id).ToHashSet();
                if (of1.SetEquals(of2))
                {
                    Assert.True(
                        source.LexicallyActiveGeneration == other.LexicallyActiveGeneration,
                        $"P-8: {first} selects {source.LexicallyActiveGeneration} for {source.Source} and {second} {other.LexicallyActiveGeneration}, from the same generation rows.");
                }
            }
        }
    }
}
