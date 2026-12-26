using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Alexandria.Simulation.Hosting;
using ChunkContent = Alexandria.Core.Storage.ChunkContent;

namespace Alexandria.Simulation.Reference;

// Stage 5, derived data (G-1 to G-8, D-4, P-8). The rows (generations, configurations, spaces, profiles,
// policies, settings) are functions of the set (Recomputation, Projections). What a site holds of them, the
// chunks and the vectors, is its own predicate and is kept in the store (G-6): it is changed by events, not
// recomputed.

internal sealed partial class SiteLogic
{
    /// <summary>The reference of an embedding row in a removal: derived from the chunk and the space, as an embedding has no identifier of its own (it is keyed by both).</summary>
    private static EntityId EmbeddingRowId(EntityId chunk, EntityRef space) => RowIds.Derived("Embedding", Text(chunk), Text(space.Id));

    private static string Text(EntityId id) => id.Value.ToString("D", CultureInfo.InvariantCulture);

    /// <summary>G-1: a generation's identifier is derived from everything that determines its output.</summary>
    internal static EntityId GenerationId(EntityRef source, int extractor, int chunker, EntityRef configuration) =>
        RowIds.Derived(
            "DerivationGeneration",
            source.Kind.Name,
            Text(source.Id),
            extractor.ToString(CultureInfo.InvariantCulture),
            chunker.ToString(CultureInfo.InvariantCulture),
            Text(configuration.Id));

    /// <summary>N-2: an embedding set's identifier is derived from its generation and its space.</summary>
    internal static EntityId EmbeddingSetId(EntityRef generation, EntityRef space) => RowIds.Derived("EmbeddingSet", Text(generation.Id), Text(space.Id));

    /// <summary>G-1: a chunk's identifier is derived from its generation and ordinal.</summary>
    private static EntityId ChunkId(EntityId generation, int ordinal) =>
        RowIds.Derived("Chunk", Text(generation), ordinal.ToString(CultureInfo.InvariantCulture));

    private static ContentHash HashOf(params string[] parts) =>
        ContentHash.FromBytes(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\u001f', parts))));

    // ---- Writes ------------------------------------------------------------------------------------------------

    private WriteOutcome<EntityRef> CreateChunkingConfiguration(CreateChunkingConfiguration write)
    {
        var s = write.Settings;
        var id = RowIds.Derived(
            "ChunkingConfiguration",
            s.Tokenizer,
            s.TargetTokens.ToString(CultureInfo.InvariantCulture),
            s.TokenCap.ToString(CultureInfo.InvariantCulture),
            s.Overlap.ToString(CultureInfo.InvariantCulture));
        var configuration = new EntityRef(EntityKind.ChunkingConfiguration, id);
        if (Rows().ChunkingConfigurations.ContainsKey(id))
        {
            return new WriteOutcome<EntityRef>(configuration, null, ValueList<ChangeRef>.Empty); // N-2: idempotent.
        }

        var tx = Begin(write.Actor);
        tx.Add(
            EntityKind.ChunkingConfiguration,
            id,
            OperationKind.Create,
            new JsonObject { ["Tokenizer"] = s.Tokenizer, ["TargetTokens"] = s.TargetTokens, ["TokenCap"] = s.TokenCap, ["Overlap"] = s.Overlap });
        return tx.Done(configuration);
    }

    private WriteOutcome<Done> SetGlobalSetting(SetGlobalSetting write)
    {
        // D-1: the active chunking configuration must be one the site holds.
        if (write.Key == SettingKeys.ActiveChunkingConfigurationId
            && !(Guid.TryParse(write.Value, out var configuration) && Rows().ChunkingConfigurations.ContainsKey(new EntityId(configuration))))
        {
            return Refused<Done>(RefusalKind.Invalid);
        }

        var id = RowIds.Derived("Setting", write.Key);
        var exists = Rows().Settings.ContainsKey(write.Key);
        var tx = Begin(write.Actor);
        tx.Add(EntityKind.Setting, id, exists ? OperationKind.Update : OperationKind.Create, new JsonObject { ["Key"] = write.Key, ["Value"] = write.Value });
        return tx.Done(default(Done));
    }

    private WriteOutcome<EntityRef> CreateEmbeddingSpace(CreateEmbeddingSpace write)
    {
        var spec = write.Space;
        var id = RowIds.Derived(
            "EmbeddingSpace",
            spec.Backend.ToString(),
            spec.ModelIdentity,
            spec.Settings,
            spec.Dimensions.ToString(CultureInfo.InvariantCulture));
        var space = new EntityRef(EntityKind.EmbeddingSpace, id);
        if (Rows().EmbeddingSpaces.ContainsKey(id))
        {
            return new WriteOutcome<EntityRef>(space, null, ValueList<ChangeRef>.Empty); // N-2: idempotent.
        }

        // N-2: the creating site computes probe vectors of its own, so that which site's were kept can be seen.
        var tx = Begin(write.Actor);
        tx.Add(
            EntityKind.EmbeddingSpace,
            id,
            OperationKind.Create,
            new JsonObject
            {
                ["Backend"] = spec.Backend.ToString(),
                ["ModelIdentity"] = spec.ModelIdentity,
                ["Settings"] = spec.Settings,
                ["Dimensions"] = spec.Dimensions,
                ["Probe"] = HashOf("probe", Site.Value.ToString("D", CultureInfo.InvariantCulture), Text(id)).ToString(),
            });
        return tx.Done(space);
    }

    private WriteOutcome<EntityRef> CreateModelProfile(CreateModelProfile write)
    {
        var spec = write.Profile;
        if (spec.EmbeddingSpace is { } space && !Recomputation.ExistingInRows(Rows()).Contains(space))
        {
            return Refused<EntityRef>(RefusalKind.Invalid);
        }

        var tx = Begin(write.Actor);
        var id = NewId();
        tx.Add(
            EntityKind.ModelProfile,
            id,
            OperationKind.Create,
            new JsonObject
            {
                ["Name"] = spec.Name,
                ["Role"] = spec.Role.ToString(),
                ["Backend"] = spec.Backend.ToString(),
                ["ModelIdentity"] = spec.ModelIdentity,
                ["EmbeddingSpace"] = Payload.RefOrNull(spec.EmbeddingSpace),
                ["IdentityVerified"] = spec.IdentityVerified,
            },
            []); // D-1: the profile's creation lists no embedding space.
        return tx.Done(new EntityRef(EntityKind.ModelProfile, id));
    }

    private WriteOutcome<Done> UpdateModelProfile(UpdateModelProfile write)
    {
        if (!Rows().ModelProfiles.ContainsKey(write.Profile.Id))
        {
            return Refused<Done>(RefusalKind.Invalid);
        }

        var body = new JsonObject();
        if (write.IsRetired.IsSet)
        {
            body["IsRetired"] = write.IsRetired.Value;
        }

        if (write.IdentityVerified.IsSet)
        {
            body["IdentityVerified"] = write.IdentityVerified.Value;
        }

        if (body.Count == 0)
        {
            return NothingWritten();
        }

        var tx = Begin(write.Actor);
        tx.Add(EntityKind.ModelProfile, write.Profile.Id, OperationKind.Update, body);
        return tx.Done(default(Done));
    }

    private WriteOutcome<Done> SetPolicy(SetPolicy write)
    {
        var rows = Rows();
        var existing = Recomputation.ExistingInRows(rows);
        var tx0 = write.Policy;
        if (tx0 is Policy.ProjectModelPolicy project)
        {
            var seen = See();
            if (!rows.Projects.ContainsKey(project.Project.Id) || ProjectIsDeleted(seen, project.Project)
                || (project.DefaultProfile is { IsSet: true, Value: { } profile } && !existing.Contains(profile)))
            {
                return Refused<Done>(RefusalKind.Invalid);
            }

            var body = new JsonObject { ["Project"] = Payload.Ref(project.Project) };
            if (project.IsRestricted.IsSet)
            {
                body["IsRestricted"] = project.IsRestricted.Value;
            }

            if (project.DefaultProfile.IsSet)
            {
                body["DefaultProfile"] = Payload.RefOrNull(project.DefaultProfile.Value);
            }

            if (!project.IsRestricted.IsSet && !project.DefaultProfile.IsSet)
            {
                return NothingWritten(); // R-1: an update that sets no field, and a creation that gives no value (decision 130).
            }

            // D-1 (round seventeen, M30): the project is the row's own key, listed by the creation alone; a default profile the write names is listed by either.
            var policyExists = rows.ProjectModelPolicies.ContainsKey(project.Project.Id);
            var tx = Begin(write.Actor);
            tx.Add(
                EntityKind.ProjectModelPolicy,
                project.Project.Id,
                policyExists ? OperationKind.Update : OperationKind.Create,
                body,
                [.. policyExists ? Array.Empty<EntityRef>() : [project.Project], .. project.DefaultProfile is { IsSet: true, Value: { } p } ? [p] : Array.Empty<EntityRef>()],
                [project.Project]);
            AddAudit(tx, AuditClass.Administrative, AuditActions.PermissionChanged, new EntityRef(EntityKind.ProjectModelPolicy, project.Project.Id)); // the policy row.
            return tx.Done(default(Done));
        }

        var access = (Policy.ModelProfileAccess)tx0;
        if (!rows.ModelProfiles.ContainsKey(access.Profile.Id))
        {
            return Refused<Done>(RefusalKind.Invalid);
        }

        // D-1 (round seventeen, M30): the profile is the row's own key, listed by the creation alone.
        var accessExists = rows.ModelProfileAccess.ContainsKey(access.Profile.Id);
        var accessTx = Begin(write.Actor);
        accessTx.Add(
            EntityKind.ModelProfileAccess,
            access.Profile.Id,
            accessExists ? OperationKind.Update : OperationKind.Create,
            new JsonObject { ["Profile"] = Payload.Ref(access.Profile), ["IsRestricted"] = access.IsRestricted },
            accessExists ? [] : [access.Profile]);
        AddAudit(accessTx, AuditClass.Administrative, AuditActions.PermissionChanged, new EntityRef(EntityKind.ModelProfileAccess, access.Profile.Id)); // the policy row.
        return accessTx.Done(default(Done));
    }

    /// <summary>G-7, R-7: the role a space has here and the profile run for it are site-local; the site's own row says which spaces it serves.</summary>
    private WriteOutcome<Done> SetEmbeddingRole(SetEmbeddingRole write)
    {
        var rows = Rows();
        if (!rows.EmbeddingSpaces.ContainsKey(write.Space.Id)
            || !rows.ModelProfiles.TryGetValue(write.Profile.Id, out var profile)
            || profile.EmbeddingSpace != write.Space)
        {
            return Refused<Done>(RefusalKind.Invalid);
        }

        Store.Spaces[write.Space.Id] = new SpaceAtSite(write.Space, write.Profile, write.Role);
        if (write.Role == EmbeddingSpaceRole.Active)
        {
            // A cut-over makes the warming space active and the old one retired: exactly one space is active.
            foreach (var other in Store.Spaces.Where(e => e.Key != write.Space.Id && e.Value.Role == EmbeddingSpaceRole.Active).Select(e => e.Key).ToList())
            {
                Store.Spaces[other] = Store.Spaces[other] with { Role = EmbeddingSpaceRole.Retired };
            }
        }

        var served = Store.Spaces.Values.Where(s => s.Role != EmbeddingSpaceRole.Retired).Select(s => s.Space).OrderBy(s => s);
        var tx = Begin(write.Actor);
        tx.Add(
            EntityKind.Site,
            new EntityId(Site.Value),
            OperationKind.Update,
            SiteBody(CurrentStream.Incarnation, Store.Retired.Where(r => r.Value.Site == Site).Select(r => KeyValuePair.Create(new OriginStream(Site, r.Key), r.Value.Fence)), served),
            noActor: true); // R-7: a change to a site's own row carries no actor; the administrator is in the audit event of the transaction.
        if (write.Role is EmbeddingSpaceRole.Active or EmbeddingSpaceRole.Retired)
        {
            AddAudit(tx, AuditClass.Administrative, AuditActions.EmbeddingRoleChanged, write.Space);
        }

        return tx.Done(default(Done));
    }

    /// <summary>The page or document a source belongs to, as its row gives it; null where the site holds no row of the source.</summary>
    private static EntityRef? OwnerOf(RegisterState rows, EntityRef source) =>
        rows.Revisions.TryGetValue(source.Id, out var revision) ? revision.Owner
        : rows.Attachments.TryGetValue(source.Id, out var attachment) ? attachment.Page
        : null;

    private SiteId? OriginSiteOf(RegisterState rows, EntityRef source) =>
        rows.Revisions.TryGetValue(source.Id, out var revision) ? revision.Origin.Origin
        : rows.Attachments.TryGetValue(source.Id, out var attachment) ? attachment.Origin.Origin
        : null;

    /// <summary>
    /// G-3, G-8: publishes a generation. Where its row exists: at the origin site of the source the derivation
    /// publishes and replaces a row another site published; elsewhere it is a re-derivation, which stores its chunks
    /// only under the recorded hash, and otherwise asks the peer for the recorded chunk set.
    /// </summary>
    private WriteOutcome<GenerationPublished> PublishGeneration(PublishGeneration write) =>
        PublishGeneration(
            new PublishChunks(write.Site, write.Actor, write.Source, write.Root, write.ExtractorVersion, write.ChunkerVersion, write.Configuration, ValueList<ChunkContent>.Empty),
            [.. write.Chunks.Select(HeldChunk.OfText)]);

    /// <summary>
    /// G-3: "A local publication in which a chunk has not this form, or in which a chunk's text, a heading or a block identifier holds what R-9 refuses, is refused as invalid and
    /// stores nothing."
    /// </summary>
    private WriteOutcome<GenerationPublished> PublishGeneration(PublishChunks write, IReadOnlyList<HeldChunk> chunks)
    {
        if (chunks.Any(c => c.HoldsARefusedText || !c.HasForm))
        {
            return Refused<GenerationPublished>(RefusalKind.Invalid);
        }

        var rows = Rows();
        if ((!rows.Revisions.ContainsKey(write.Source.Id) && !rows.Attachments.ContainsKey(write.Source.Id))
            || !rows.ChunkingConfigurations.ContainsKey(write.Configuration.Id))
        {
            return Refused<GenerationPublished>(RefusalKind.Invalid);
        }

        // The contract on PublishGeneration, decision 84 (M91): the root named is the page or document the source belongs to, as the source's row gives it; a call that
        // names another is refused as invalid. The refusal as purged (X-2), of the source or of the root named, comes before this, as for any local write.
        if (write.Root != OwnerOf(rows, write.Source))
        {
            return Refused<GenerationPublished>(RefusalKind.Invalid);
        }

        var id = GenerationId(write.Source, write.ExtractorVersion, write.ChunkerVersion, write.Configuration);
        var generation = new EntityRef(EntityKind.DerivationGeneration, id);
        var hash = HeldChunk.OutputHashOf(chunks);
        var isOrigin = OriginSiteOf(rows, write.Source) == Site;
        rows.Generations.TryGetValue(id, out var held);
        var publish = held is null || (isOrigin && held.PublishedBySiteId != Site); // G-1: a published generation is immutable; G-3: the origin replaces a row another site published.
        if (!publish)
        {
            if (held!.OutputHash == hash)
            {
                if (HoldsChunksOf(held))
                {
                    // G-8 (decision 144): "chunks it already holds stay as they are, with their token counts". Nothing is stored, and the outcome says so.
                    return new WriteOutcome<GenerationPublished>(new GenerationPublished(generation, hash, false), null, ValueList<ChangeRef>.Empty);
                }

                _sourcesOfGenerations.Add(write.Source.Id); // D-4 (decision 142): the site comes to hold chunks it did not hold.
                Store.Chunks[id] = new HeldChunks(hash, chunks);
                Store.Want.Remove(id);
                Store.DerivedOtherHash.Remove(id);
                RetryAwaiting();
                return new WriteOutcome<GenerationPublished>(new GenerationPublished(generation, hash, true), null, ValueList<ChangeRef>.Empty);
            }

            // G-8: stores nothing under a row that records another hash and asks its peer for the chunk set. Decision 56 (134): this derivation gave another hash, so the peer's
            // answer to the request it makes now decides the alert; an earlier answer does not. Decision 56 (143): the outcome carries the hash of the text this call derived.
            // Decision 58 (n52): it asks for what it lacks; a site that still holds the chunks under the recorded hash has nothing to be supplied, and asks nobody.
            if (!HoldsChunksOf(held))
            {
                Store.Want.Add(id);
                Store.DerivedOtherHash.Add(id);
                Store.Unsupplied.Remove(id);
            }
            return new WriteOutcome<GenerationPublished>(new GenerationPublished(generation, hash, false), null, ValueList<ChangeRef>.Empty);
        }

        if (held is not null && held.OutputHash != hash)
        {
            Store.ContestedGenerations.Add(id); // G-3 (decision 80, M82): the origin's publication meets a row another site published with other text.
        }

        var tx = Begin(write.Actor);
        tx.Add(
            EntityKind.DerivationGeneration,
            id,
            OperationKind.PublishGeneration,
            new JsonObject
            {
                ["Source"] = Payload.Ref(write.Source),
                ["Root"] = Payload.Ref(write.Root), // the data model, X-9 (decision 136): what a publication and an embedding set give of themselves.
                ["Extractor"] = write.ExtractorVersion,
                ["Chunker"] = write.ChunkerVersion,
                ["Configuration"] = Payload.Ref(write.Configuration),
                ["OutputHash"] = hash.ToString(),
                ["Chunks"] = HeldChunk.WriteAll(chunks),
            },
            [write.Source],
            [write.Source, write.Root]);
        if (Store.Chunks.TryGetValue(id, out var old) && old.Hash != hash)
        {
            DropGeneration(id, rewrittenOrdinals: chunks.Count);
        }

        Store.Chunks[id] = new HeldChunks(hash, chunks);
        Store.Want.Remove(id);
        Store.DerivedOtherHash.Remove(id);
        _sourcesOfGenerations.Add(write.Source.Id);
        RetryAwaiting();
        return tx.Done(new GenerationPublished(generation, hash, true));
    }

    private WriteOutcome<Done> PublishEmbeddings(PublishEmbeddings write)
    {
        var rows = Rows();
        if ((!rows.Revisions.ContainsKey(write.Source.Id) && !rows.Attachments.ContainsKey(write.Source.Id))
            || !rows.EmbeddingSpaces.ContainsKey(write.Space.Id)
            || !(Store.Spaces.TryGetValue(write.Space.Id, out var served) && Serves(served)) // G-6: the job embeds only in a space the site serves, active or warming.
            || !Store.Chunks.TryGetValue(write.Generation.Id, out var chunks)
            || !rows.Generations.TryGetValue(write.Generation.Id, out var generationRow)
            || generationRow.Source != write.Source || OwnerOf(rows, write.Source) != write.Root) // D-7 (decision 136): a site writes no set that every other site would reject.
        {
            return Refused<Done>(RefusalKind.Invalid);
        }

        var hash = write.EmbeddedOutputHash ?? chunks.Hash;
        // D-4, decision 58 (n33): it would write no vector where the vectors are already held, that is held vectors of that generation, space and output hash that this set
        // would not replace under G-4: the vectors of the source's origin win, ties by the lowest site. The origin's own set over a received one replaces them, and is committed.
        // Over a set of this site itself it replaces nothing: a write is stamped above every HLC the site holds, and of two sets of one site the lowest HLC wins.
        var originSite = OriginSiteOf(rows, write.Source);
        bool Keeps(EmbeddingView held) =>
            (held.OriginSiteId == originSite ? 0 : 1).CompareTo(Site == originSite ? 0 : 1) is var byOrigin && (byOrigin != 0 ? byOrigin : IdentifierOrder.Sites.Compare(held.OriginSiteId, Site)) <= 0;
        if (chunks.Chunks.Count != 0 && Enumerable.Range(0, chunks.Chunks.Count).All(i =>
            Store.Vectors.TryGetValue(new ChunkInSpace(ChunkId(write.Generation.Id, i), write.Space), out var held) && held.OutputHash == hash && Keeps(held)))
        {
            return Refused<Done>(RefusalKind.Invalid);
        }

        // G-5, D-4 steps 4 and 5, decision 52 (104): a publication that writes no vector is refused as invalid, whatever the reason: the source is not embeddable
        // in the space (not current, not live, orphaned, its project's policy forbids the space), or D-4's judgement would discard the set.
        var projections = Projections.Of(rows);
        if (!projections.Sources.TryGetValue(write.Source.Id, out var sourceView) || !sourceView.EmbeddableIn.Contains(write.Space))
        {
            return Refused<Done>(RefusalKind.Invalid);
        }

        // G-5 (decision 77, M67): "a site sends a source's text only to the exact profile it runs for the space, and only if the project's policy allows that profile.
        // Where it does not, the site embeds nothing for the source." A publication is refused as invalid where the site may not compute, though the source is
        // embeddable in the space through another site's profile.
        if (!MayCompute(rows, projections, write.Source, write.Space))
        {
            return Refused<Done>(RefusalKind.Invalid);
        }

        // D-4 steps 6, 7 and 9, decision 53 (119), finding 140: a set of another text than the row holds writes no vector here, whoever published the row: step 6 applies only a set
        // of the row's hash, and this site holds chunks only under that hash (G-8). Discarded at step 7 or buffered at step 9, it is refused as invalid.
        if (generationRow.OutputHash != hash || HigherRankedIsEmbedded(rows, write.Source, RankOf(generationRow), write.Space))
        {
            return Refused<Done>(RefusalKind.Invalid);
        }

        var vectors = Enumerable.Range(0, chunks.Chunks.Count)
            .Select(i => (Chunk: ChunkId(write.Generation.Id, i), Vector: HashOf("vector", write.VectorSeed.ToString(CultureInfo.InvariantCulture), Text(ChunkId(write.Generation.Id, i)), Text(write.Space.Id), Site.Value.ToString("D", CultureInfo.InvariantCulture))))
            .ToList();
        var tx = Begin(write.Actor);
        var change = tx.Add(
            EntityKind.EmbeddingSet,
            EmbeddingSetId(write.Generation, write.Space),
            OperationKind.PublishEmbeddings,
            new JsonObject
            {
                ["Source"] = Payload.Ref(write.Source),
                ["Root"] = Payload.Ref(write.Root),
                ["Extractor"] = generationRow.ExtractorVersion, // the data model (decision 136): the versions and the configuration of the generation it embedded.
                ["Chunker"] = generationRow.ChunkerVersion,
                ["Configuration"] = Payload.Ref(generationRow.Configuration),
                ["Generation"] = Payload.Ref(write.Generation),
                ["Space"] = Payload.Ref(write.Space),
                ["OutputHash"] = hash.ToString(),
                ["Vectors"] = new JsonArray([.. vectors.Select(v => (JsonNode?)new JsonObject { ["Chunk"] = Text(v.Chunk), ["Vector"] = v.Vector.ToString() })]),
            },
            [write.Source, write.Space],
            [write.Source, write.Root]);
        StoreVectors(rows, change.Coordinates, change.Hlc, Site, hash, write.Generation.Id, write.Space, write.Source, vectors);

        // G-7 (decision 78, M68): the site's own publication of the vectors an entry of the reconciler's queue asked for, those of the source's lexically active
        // generation in the space, is the work done and takes the entry off at once. Vectors received from another site do not: they leave it to the next pass.
        if (sourceView.LexicallyActiveGeneration == write.Generation)
        {
            Store.Due.Remove(new SourceInSpace(write.Source, write.Space));
        }

        _sourcesOfGenerations.Add(write.Source.Id);
        RetryAwaiting();
        return tx.Done(default(Done));
    }

    // ---- What a site holds (G-4, G-6, G-8) --------------------------------------------------------------------------

    /// <summary>
    /// K-3, decision 54 (123): a derived row that leaves the site is recorded with the removal that took it, as a removal of derived rows. Each removal is recorded as it happens: a row
    /// of the same identifier may be written again and leave again, and the record then holds two.
    /// </summary>
    private void RecordDerivedRemoval(string table, EntityRef row) =>
        Store.RemovalLog.Add(new RowRemoval(table, RemovalKind.DerivedRows) { Row = row });

    /// <summary>
    /// Removes a generation's chunks. Replaced is not removed (decision 54): where a winning text replaces them, a chunk at an ordinal the winner also has is rewritten under its own
    /// identifier and records nothing, so only ordinals from <paramref name="rewrittenOrdinals"/> are recorded.
    /// </summary>
    private void RemoveChunks(EntityId generation, int rewrittenOrdinals = 0)
    {
        if (Store.Chunks.Remove(generation, out var held))
        {
            for (var ordinal = rewrittenOrdinals; ordinal < held.Chunks.Count; ordinal++)
            {
                RecordDerivedRemoval("Chunk", new EntityRef(EntityKind.Chunk, ChunkId(generation, ordinal)));
            }
        }
    }

    private void RemoveVector(ChunkInSpace key)
    {
        if (Store.Vectors.Remove(key))
        {
            RecordDerivedRemoval("Embedding", new EntityRef(EntityKind.Embedding, EmbeddingRowId(key.Chunk, key.Space)));
        }

        Store.VectorGeneration.Remove(key);
        Store.VectorHlc.Remove(key);
    }

    private void DropGeneration(EntityId generation, bool record = true, int rewrittenOrdinals = 0)
    {
        if (record)
        {
            RemoveChunks(generation, rewrittenOrdinals);
        }
        else
        {
            Store.Chunks.Remove(generation);
        }

        foreach (var key in Store.VectorGeneration.Where(e => e.Value == generation).Select(e => e.Key).OrderBy(k => k).ToList())
        {
            if (record)
            {
                RemoveVector(key);
            }
            else
            {
                Store.Vectors.Remove(key);
                Store.VectorGeneration.Remove(key);
                Store.VectorHlc.Remove(key);
            }
        }
    }

    /// <summary>G-3, G-6: a generation row's output replaced a loser's: its chunks and the vectors computed from them go.</summary>
    private IEnumerable<GenerationView> RankedGenerations(RegisterState rows, EntityRef source)
    {
        var active = Projections.ActiveConfiguration(rows);
        return rows.Generations.Values
            .Where(g => g.Source == source)
            .OrderBy(g => g.Configuration.Id == active ? 1 : 0)
            .ThenBy(g => g.ExtractorVersion)
            .ThenBy(g => g.ChunkerVersion)
            .ThenBy(g => g.Configuration.Id, IdentifierOrder.Entities);
    }

    /// <summary>What P-8 ranks a generation of a source by: whether its configuration is the active one is asked of the rows.</summary>
    private sealed record GenerationRank(EntityId Configuration, int Extractor, int Chunker);

    private static GenerationRank RankOf(GenerationView row) => new(row.Configuration.Id, row.ExtractorVersion, row.ChunkerVersion);

    /// <summary>D-4 step 5: whether a generation of the source that ranks above this one (P-8) is fully embedded in the space here. The site need not hold the row of the one ranked.</summary>
    private bool HigherRankedIsEmbedded(RegisterState rows, EntityRef source, GenerationRank rank, EntityRef space)
    {
        var active = Projections.ActiveConfiguration(rows);
        int Compare(GenerationRank a, GenerationRank b) =>
            (a.Configuration == active).CompareTo(b.Configuration == active) is var byActive && byActive != 0 ? byActive
            : a.Extractor.CompareTo(b.Extractor) is var byExtractor && byExtractor != 0 ? byExtractor
            : a.Chunker.CompareTo(b.Chunker) is var byChunker && byChunker != 0 ? byChunker
            : IdentifierOrder.Entities.Compare(a.Configuration, b.Configuration);
        return rows.Generations.Values.Any(g => g.Source == source && Compare(RankOf(g), rank) > 0 && FullyEmbedded(g.Generation.Id, space));
    }

    private bool FullyEmbedded(EntityId generation, EntityRef space) =>
        Store.Chunks.TryGetValue(generation, out var held)
        && held.Chunks.Count != 0
        && Enumerable.Range(0, held.Chunks.Count).All(i => Store.Vectors.ContainsKey(new ChunkInSpace(ChunkId(generation, i), space)));

    /// <summary>
    /// G-4, D-4 step 6: stores a set. A stored set computed from another hash is replaced; of two vectors for one
    /// chunk and space with the same text, the one from the origin site of the source wins, ties by lowest site id, and between two sets of one site, which two of its incarnations
    /// wrote, the one with the lowest HLC (N-2, decision 143), whichever arrived first.
    /// G-6: the vectors of a generation that is no longer semantically active in the space go.
    /// </summary>
    private ChangeDisposition StoreVectors(
        RegisterState rows,
        Coordinates origin,
        Hlc hlc,
        SiteId publisher,
        ContentHash hash,
        EntityId generation,
        EntityRef space,
        EntityRef source,
        IEnumerable<(EntityId Chunk, ContentHash Vector)> vectors)
    {
        var changed = false;
        var replayed = true;
        var incoming = vectors.ToList();
        foreach (var key in Store.VectorGeneration.Where(e => e.Value == generation && e.Key.Space == space && Store.Vectors[e.Key].OutputHash != hash).Select(e => e.Key).OrderBy(k => k).ToList())
        {
            if (incoming.Any(v => v.Chunk == key.Chunk))
            {
                // G-4, decision 54: a stored vector replaced by another for the same chunk and space has not left: nothing is recorded.
                Store.Vectors.Remove(key);
                Store.VectorGeneration.Remove(key);
                Store.VectorHlc.Remove(key);
            }
            else
            {
                RemoveVector(key);
            }

            changed = true;
        }

        var originSite = OriginSiteOf(rows, source);
        foreach (var (chunk, vector) in incoming)
        {
            var key = new ChunkInSpace(chunk, space);
            if (Store.Vectors.TryGetValue(key, out var held) && held.OutputHash == hash && HeldWins(key, held))
            {
                replayed &= held.Origin == origin;
                continue;
            }

            replayed = false;
            changed = true;
            Store.Vectors[key] = new EmbeddingView(chunk, space, publisher, hash, vector, origin);
            Store.VectorGeneration[key] = generation;
            Store.VectorHlc[key] = hlc;
        }

        bool HeldWins(ChunkInSpace key, EmbeddingView held)
        {
            var byOrigin = (held.OriginSiteId == originSite ? 0 : 1).CompareTo(publisher == originSite ? 0 : 1);
            var bySite = byOrigin != 0 ? byOrigin : IdentifierOrder.Sites.Compare(held.OriginSiteId, publisher);
            return bySite != 0 ? bySite < 0 : Store.VectorHlc[key] <= hlc;
        }

        // D-7: applied when it altered anything; the same set arriving again is a replay; one that lost G-4 altered nothing and is superseded.
        return changed ? ChangeDisposition.Applied : replayed ? ChangeDisposition.Replayed : ChangeDisposition.Superseded;
    }

    /// <summary>
    /// D-7: what a received publication or embedding set is rejected for, or null. A contradiction (decisions 131 and 135) comes before the dependencies
    /// (<see cref="Recomputation.MissingDependencies"/>) and is asked first; the rest once the source's row is held. G-3 (decisions 123 and 125): of a publication, a text that R-9
    /// refuses, a chunk without the form a local one must have, and chunks that do not give the hash it carries. Decision 136: of either, "where the page or document it gives is not
    /// the one its source has", which for a set is before step 3 of D-4. None of it asks whether the site holds the row (decision 127).
    /// </summary>
    private static RejectionReason? FaultOf(ChangeRecord record, RegisterState rows)
    {
        var change = record.Envelope;
        if (change.Operation != OperationKind.PublishGeneration && change.Operation != OperationKind.PublishEmbeddings)
        {
            return null;
        }

        if (PayloadForms.Contradicts(change))
        {
            return RejectionReason.Fault;
        }

        if (change.Operation == OperationKind.PublishGeneration)
        {
            var chunks = HeldChunk.ReadAll(record.Body["Chunks"])!; // D-9: one that cannot be read has not come this far.
            if (!chunks.All(c => c.HasForm))
            {
                return RejectionReason.MalformedChunk;
            }

            if (chunks.Any(c => c.HoldsARefusedText))
            {
                return RejectionReason.Fault; // R-9 names no reason of its own.
            }

            if (HeldChunk.OutputHashOf(chunks) != ContentHash.Parse(Payload.Str(record.Body, "OutputHash")))
            {
                return RejectionReason.WrongOutputHash;
            }
        }

        return OwnerOf(rows, Payload.Reference(record.Body, "Source")) is { } owner && owner != Payload.Reference(record.Body, "Root") ? RejectionReason.Fault : null;
    }

    /// <summary>G-3, G-6, G-8: after a generation joined, the chunks held follow the row: a loser's go, the winner's payload is stored if the generation is lexically active here.</summary>
    private void OnGenerationJoined(ChangeRecord record, RegisterState rows)
    {
        var id = record.Envelope.EntityId;
        if (!rows.Generations.TryGetValue(id, out var row))
        {
            return;
        }

        _sourcesOfGenerations.Add(row.Source.Id);
        var payloadHash = ContentHash.Parse(Payload.Str(record.Body, "OutputHash"));
        if (Store.Chunks.TryGetValue(id, out var held) && held.Hash != row.OutputHash)
        {
            // G-3, decision 54: the winner's chunks, where this publication is the winner, rewrite those at their ordinals; the rest of the loser's are removed.
            DropGeneration(id, rewrittenOrdinals: payloadHash == row.OutputHash ? (record.Body["Chunks"] as JsonArray)?.Count ?? 0 : 0);
        }

        // G-3, D-7 (decision 144): "The winner's chunks then take the place of those the site holds, with their token counts and coordinates, and the vectors on them stay", since the
        // hash does not cover the token counts. This publication was applied, so it is the winner where the row has its coordinates.
        // G-6, D-4 step 6 (ruling of P0-17, finding 81): an applied publication stores the chunks it carries whatever the generation's rank; only collection removes them, after the minimum age.
        // Decision 51 (81), decision 52 (101): and whatever the state of its source (deleted, not current).
        if (row.Origin == record.Envelope.Coordinates)
        {
            Store.Chunks[id] = new HeldChunks(payloadHash, HeldChunk.ReadAll(record.Body["Chunks"])!);
            Store.Want.Remove(id); // G-8: a site that holds the chunks under the recorded hash asks its peer for none.
            Store.DerivedOtherHash.Remove(id);
        }
    }

    // ---- D-4: an embedding set judged against rows ------------------------------------------------------------------

    /// <summary>
    /// D-4, steps 3 to 9 (steps 1 and 2 are the purge check and the dependency check of D-7): the disposition of a
    /// set, or null while it waits for its generation.
    /// </summary>
    private ChangeDisposition? JudgeSet(ChangeRecord record, RegisterState rows)
    {
        var body = record.Body;
        var change = record.Envelope;
        var source = Payload.Reference(body, "Source");
        var generation = Payload.Reference(body, "Generation");
        var space = Payload.Reference(body, "Space");
        var hash = ContentHash.Parse(Payload.Str(body, "OutputHash"));

        if (!Store.Spaces.TryGetValue(space.Id, out var role) || role.Role == EmbeddingSpaceRole.Retired)
        {
            return ChangeDisposition.Discarded(3);
        }

        var projections = Projections.Of(rows);
        if (!projections.Sources.TryGetValue(source.Id, out var sourceView))
        {
            return null;
        }

        var project = rows.Pages.TryGetValue(sourceView.Root.Id, out var page) ? page.ProjectId.Value
            : rows.Documents.TryGetValue(sourceView.Root.Id, out var document) ? document.ProjectId.Value
            : default;
        // G-5: orphaned content (X-2) is embeddable in no space: it has no project, and so no policy that could allow a profile, whatever the policy of the project it was
        // last in. A received set for it is discarded here, as the other uses of the predicate (the projection's EmbeddableIn) say.
        var orphaned = projections.Content.TryGetValue(sourceView.Root.Id, out var root) && root.IsOrphaned;
        if (!sourceView.IsCurrent || !sourceView.IsLive || orphaned || !Projections.PolicyAllows(rows, project, space.Id))
        {
            return ChangeDisposition.Discarded(4);
        }

        rows.Generations.TryGetValue(generation.Id, out var row);

        // The data model (decision 136): the set gives the versions and the configuration of its generation, "so that step 5 of D-4 can rank the set before the generation's row is
        // here".
        if (HigherRankedIsEmbedded(rows, source, new GenerationRank(Payload.Reference(body, "Configuration").Id, (int)body["Extractor"]!, (int)body["Chunker"]!), space))
        {
            return ChangeDisposition.Discarded(5);
        }

        if (row is not null && row.OutputHash == hash && Store.Chunks.TryGetValue(generation.Id, out var held) && held.Hash == hash)
        {
            var vectors = ((JsonArray)body["Vectors"]!).Select(n => (new EntityId(Guid.Parse((string)n!["Chunk"]!)), ContentHash.Parse((string)n["Vector"]!)));
            var stored = StoreVectors(rows, change.Coordinates, change.Hlc, change.Coordinates.Origin, hash, generation.Id, space, source, vectors);
            if (stored.Kind == DispositionKind.Applied)
            {
                _sourcesOfGenerations.Add(source.Id);
            }

            return stored;
        }

        if (row is not null && row.OutputHash != hash && row.PublishedBySiteId == OriginSiteOf(rows, source))
        {
            return ChangeDisposition.Discarded(7);
        }

        if (row is not null && row.OutputHash == hash && !Store.Chunks.ContainsKey(generation.Id))
        {
            if (sourceView.LexicallyActiveGeneration != row.Generation)
            {
                return ChangeDisposition.Discarded(8);
            }

            Store.Want.Add(generation.Id); // G-8: a set waiting for the chunks of the lexically active generation makes the site fetch them.
        }

        return null;
    }

    /// <summary>D-5: the sets that wait for a generation and have had their turn in the part of a judging that this transaction runs.</summary>
    private readonly HashSet<ChangeRecord> _setsAtTheirTurn = [];

    /// <summary>D-4: the sources of which this transaction published, embedded or collected a generation, or came to hold the chunks of one, since the waiting sets were last judged.</summary>
    private readonly HashSet<EntityId> _sourcesOfGenerations = [];

    /// <summary>
    /// G-8: whether the site holds the chunks of a generation under the hash its row records. What it then derives once more or is sent it neither stores nor needs, and no waiting set
    /// is judged for it: D-4 (decision 142) judges those where "the site comes to hold chunks of one that it did not hold".
    /// </summary>
    private bool HoldsChunksOf(GenerationView row) => Store.Chunks.TryGetValue(row.Generation.Id, out var held) && held.Hash == row.OutputHash;

    /// <summary>
    /// D-4 step 9: judges again the sets that wait for a generation and have had their turn in this part of a judging, and "every set buffered for a source ... whenever a generation of
    /// that source is published, embedded or collected at the site"; at no other moment, whatever else has changed that a judging would read. A set applied here embeds a generation, so
    /// those that go on waiting for its source are judged again, until none is applied. D-5, decision 59 (n61): in the order a pull takes changes, ascending site, incarnation and
    /// sequence. The contract on MovedClock, decision 84 (M88): a set that passed the skew check in this transaction (<paramref name="movedInThis"/>, the changes the transaction
    /// released from the skew buffer) and waited in it for a generation released after it says so in the one entry the transaction gives it; one that passed in an earlier
    /// transaction leaves with the flag false.
    /// </summary>
    private void RetryAwaiting(List<DeliveredChange>? fromBuffer = null, HashSet<ChangeRecord>? movedInThis = null)
    {
        while (_setsAtTheirTurn.Count != 0 || _sourcesOfGenerations.Count != 0)
        {
            // D-5, D-9: a set that a build which cannot read it has judged again waits as unknown, and is judged again only by a build that reads it, in an exchange.
            var due = Store.Records.Where(r => r.Awaiting && !Recomputation.IsUnknown(r, Build)
                && (_setsAtTheirTurn.Contains(r) || _sourcesOfGenerations.Contains(Payload.Reference(r.Body, "Source").Id))).Order(BufferOrder).ToList();
            _setsAtTheirTurn.Clear();
            _sourcesOfGenerations.Clear();
            JudgeWaitingSets(due, fromBuffer, movedInThis);
        }
    }

    /// <summary>One round of <see cref="RetryAwaiting"/>.</summary>
    private void JudgeWaitingSets(List<ChangeRecord> due, List<DeliveredChange>? fromBuffer, HashSet<ChangeRecord>? movedInThis)
    {
        var rows = Rows();
        foreach (var record in due)
        {
            if (Recomputation.IsUnknown(record.Envelope, Build))
            {
                // D-9 (decision 74), D-5: the set is judged again under the build the site runs now. A build older than the one that buffered it cannot read it: it
                // judges it again as unknown, and the set holds the watermark from then. It is not judged by D-4.
                record.Judged(Build);
                continue;
            }

            var outcome = JudgeSet(record, rows);
            if (outcome is not null)
            {
                record.Awaiting = false;
                record.Disposition = outcome;
                var change = record.Envelope;
                fromBuffer?.Add(new DeliveredChange(new ChangeRef(change.Id, change.Coordinates, change.Hlc), change.Type)
                {
                    Disposition = outcome,
                    MovedClock = movedInThis?.Contains(record) ?? false,
                });
            }
        }
    }

    // ---- Site-local bookkeeping after each transaction (G-6, G-7) -----------------------------------------------------

    /// <summary>
    /// G-6: what a site holds follows its rows. A generation whose row is gone (its source purged) loses its chunks
    /// and vectors; a held generation neither lexically nor semantically active is noted with the time it became
    /// so, on both clocks (GenerationStore); an embeddable source lacking vectors is noted for the reconciler.
    /// </summary>
    public void SyncDerived()
    {
        if (Store.Chunks.Count == 0 && Store.Vectors.Count == 0 && Store.Spaces.Count == 0 && Store.Inactive.Count == 0 && Store.FirstHeld.Count == 0
            && (Store.BaseRows?.Generations.Count ?? 0) == 0 && !Store.Records.Any(r => r.Envelope.EntityType == EntityKind.DerivationGeneration))
        {
            return;
        }

        var rows = Rows();
        foreach (var gone in Store.Chunks.Keys.Where(g => !rows.Generations.ContainsKey(g)).Concat(Store.VectorGeneration.Values.Where(g => !rows.Generations.ContainsKey(g))).Distinct().ToList())
        {
            // X-5, K-3: the chunks and the embeddings of a generation the purge removed go with it, each removal recorded under the purge of the entity purged.
            if (Store.RemovalLog.LastOrDefault(r => r.Table == "DerivationGeneration" && r.Cause == RemovalKind.Purge && r.Row is { } row && row.Id == gone)?.PurgedEntity is { } purged)
            {
                var removed = new List<RowRemoval>();
                if (Store.Chunks.TryGetValue(gone, out var held))
                {
                    for (var ordinal = 0; ordinal < held.Chunks.Count; ordinal++)
                    {
                        removed.Add(new RowRemoval("Chunk", RemovalKind.Purge) { Row = new EntityRef(EntityKind.Chunk, ChunkId(gone, ordinal)), PurgedEntity = purged });
                    }
                }

                foreach (var vector in Store.VectorGeneration.Where(v => v.Value == gone).Select(v => v.Key).OrderBy(k => k))
                {
                    removed.Add(new RowRemoval("Embedding", RemovalKind.Purge) { Row = new EntityRef(EntityKind.Embedding, EmbeddingRowId(vector.Chunk, vector.Space)), PurgedEntity = purged });
                }

                foreach (var removal in removed.Where(r => !Store.RemovalLog.Contains(r)))
                {
                    Store.RemovalLog.Add(removal);
                }
            }

            DropGeneration(gone, record: false); // recorded above, under the purge.
            Store.Inactive.Remove(gone);
        }

        // G-6, K-2: the minimum age of a generation's chunks runs from when it last was active (lexically or semantically, or cited), whether or not the site held its chunks
        // then: so every generation the site holds a row of is followed, and what was noted of one is kept when its chunks are collected, and is still the time it last was
        // active if they are stored again. A generation never active here since the site has held its row is noted from when it first held it.
        var projections = Projections.Of(rows);
        foreach (var generation in rows.Generations.Keys.Concat(Store.Chunks.Keys).Distinct().ToList())
        {
            if (IsActive(rows, projections, generation))
            {
                Store.Inactive.Remove(generation);
            }
            else
            {
                Store.Inactive.TryAdd(generation, (Now, RunTime));
            }
        }

        foreach (var generation in Store.Inactive.Keys.Where(g => !rows.Generations.ContainsKey(g) && !Store.Chunks.ContainsKey(g)).ToList())
        {
            Store.Inactive.Remove(generation);
        }

        // G-7 (decision 78, M69): the grace period is counted once, from when the site first held the generation's row, which is noted here, at the transaction that brought
        // the row (published here, applied, or given by a seed at its import), and kept while the site holds the row, whether or not its chunks are collected since.
        foreach (var generation in rows.Generations.Keys)
        {
            Store.FirstHeld.TryAdd(generation, RunTime);
        }

        foreach (var generation in Store.FirstHeld.Keys.Where(g => !rows.Generations.ContainsKey(g)).ToList())
        {
            Store.FirstHeld.Remove(generation);
        }

        // G-5, X-5 (finding n111): a purged source has no row and is not embeddable; nothing of it is due for local embedding, whenever the reconciler last ran. G-7
        // (decision 78): the purge of its source is one of the two exceptions that take an entry off between passes; the other is in PublishEmbeddings.
        Store.Due.RemoveWhere(k => !projections.Sources.ContainsKey(k.Source.Id));
    }

    /// <summary>
    /// G-6: a held generation is kept while it is the lexically active generation of a current source, live or not, the semantically active one in a space, or cited by a message held here.
    /// Lexical activity is a projection of the source (P-8), and the delete of a page, a document or a project does not change it: it ends a current source's full-text entries and its
    /// vectors (G-5), not its chunks, which are kept while the site holds the source (G-6's last paragraph, decision 55). An attachment deleted by its own registers or with its page is
    /// not current (P-7, the contract's attachment liveness), so its chunks go once aged.
    /// </summary>
    private bool IsActive(RegisterState rows, ProjectionState projections, EntityId generation)
    {
        if (!rows.Generations.TryGetValue(generation, out var row))
        {
            return false;
        }

        if (projections.Sources.TryGetValue(row.Source.Id, out var source) && source.LexicallyActiveGeneration == row.Generation && source.IsCurrent)
        {
            return true;
        }

        // G-6 (decision 73): at a site never told what it serves (it holds no role for any space, a retired one included), every space counts for keeping: the generation of
        // a current source that would be semantically active in a space, were the site serving it, keeps its chunks as an active one does, so the vectors its seed carried
        // keep the chunks they sit on until the role is given. Selection is not changed: nothing is semantically active at such a site.
        var spaces = Store.Spaces.Count == 0 ? rows.EmbeddingSpaces.Values.Select(s => s.Space) : Store.Spaces.Values.Where(Serves).Select(s => s.Space);
        if (spaces.Any(space => SemanticallyActive(rows, projections, row.Source, space) == row.Generation))
        {
            return true;
        }

        return rows.Messages.Values.Any(m => m.Citations.Any(c => c.Generation == row.Generation));
    }

    /// <summary>G-6: a space is served here while it is active or warming; a retired one is not.</summary>
    private static bool Serves(SpaceAtSite space) => space.Role != EmbeddingSpaceRole.Retired;

    /// <summary>
    /// P-8, G-6: the semantically active generation of a source in a space is the newest of its generations fully embedded here, in a space where the source is embeddable (G-5):
    /// whether or not the reconciler has yet removed the vectors of a source that is not (decision 55, finding 129).
    /// </summary>
    private EntityRef? SemanticallyActive(RegisterState rows, ProjectionState projections, EntityRef source, EntityRef space) =>
        projections.Sources.TryGetValue(source.Id, out var view) && view.EmbeddableIn.Contains(space)
            ? RankedGenerations(rows, source).Reverse().FirstOrDefault(g => FullyEmbedded(g.Generation.Id, space))?.Generation
            : null;

    /// <summary>
    /// G-5 (decision 77, M67): whether this site may compute vectors of a source in a space, which is narrower than the source being embeddable there: "a site sends a
    /// source's text only to the exact profile it runs for the space, and only if the project's policy allows that profile". The profile it runs for the space is not
    /// retired, and for a restricted project it has a verified identity and an entry of the project's policy allows it. The source's being embeddable through another
    /// site's profile of the space lets this site hold vectors of it, not compute them.
    /// </summary>
    private bool MayCompute(RegisterState rows, ProjectionState projections, EntityRef source, EntityRef space)
    {
        if (!Store.Spaces.TryGetValue(space.Id, out var at) || !projections.Sources.TryGetValue(source.Id, out var view))
        {
            return false;
        }

        var profile = at.Profile;
        var project = rows.Pages.TryGetValue(view.Root.Id, out var page) ? page.ProjectId.Value
            : rows.Documents.TryGetValue(view.Root.Id, out var document) ? document.ProjectId.Value : default;
        return rows.ModelProfiles.TryGetValue(profile.Id, out var runs) && !runs.IsRetired.Value
            && (!(rows.ProjectModelPolicies.TryGetValue(project.Id, out var policy) && policy.IsRestricted.Value)
                || (runs.IdentityVerified.Value && rows.Relations.TryGetValue(RowIds.Relation("ProjectModelPolicyEntry", Payload.Ref(project), Payload.Ref(profile)), out var entry) && entry.Flag is { Value: true }));
    }

    /// <summary>G-5, G-7: embeddable sources in spaces served here that lack vectors, whose chunks are held.</summary>
    private HashSet<SourceInSpace> LackingNow(RegisterState rows, ProjectionState projections)
    {
        var lacking = new HashSet<SourceInSpace>();
        foreach (var space in Store.Spaces.Values.Where(s => s.Role != EmbeddingSpaceRole.Retired))
        {
            foreach (var source in projections.Sources.Values.Where(s => s.EmbeddableIn.Contains(space.Space)))
            {
                if (source.LexicallyActiveGeneration is { } generation && Store.Chunks.ContainsKey(generation.Id) && !FullyEmbedded(generation.Id, space.Space))
                {
                    lacking.Add(new SourceInSpace(source.Source, space.Space));
                }
            }
        }

        return lacking;
    }

    // ---- Jobs: collection (G-6) and the reconciler (G-5, G-7) ------------------------------------------------------------

    /// <summary>
    /// G-6, K-2: removes the chunks of generations neither active nor cited that have been so for the minimum age on both clocks. A generation whose output is empty is never
    /// collected (decision 70): it is not named, and its empty chunk set stays held as it was.
    /// </summary>
    public JobReport CollectChunks()
    {
        var rows = Rows();
        var projections = Projections.Of(rows);
        var collected = new List<EntityRef>();
        var age = Context.Settings.MinimumAge;
        foreach (var generation in Store.Chunks.Keys.OrderBy(k => k).ToList())
        {
            if (IsActive(rows, projections, generation))
            {
                Store.Inactive.Remove(generation);
                continue;
            }

            if (!Store.Inactive.TryGetValue(generation, out var since))
            {
                Store.Inactive[generation] = (Now, RunTime);
                continue;
            }

            // G-6 (decision 70, M36): a generation whose output is empty is never collected: it has no chunk to remove, and the site goes on holding its empty chunk set.
            if (Now - since.Wall >= age && RunTime - since.Run >= age && GenerationOutput.HasChunks(Store.Chunks[generation].Hash))
            {
                RemoveChunks(generation);
                if (rows.Generations.TryGetValue(generation, out var gone))
                {
                    _sourcesOfGenerations.Add(gone.Source.Id);
                }

                // G-6, decision 55: the vectors on the chunks go with them, each recorded as a removal of derived rows: a vector without its chunk can select nothing.
                foreach (var key in Store.VectorGeneration.Where(e => e.Value == generation).Select(e => e.Key).OrderBy(k => k).ToList())
                {
                    RemoveVector(key);
                }

                collected.Add(new EntityRef(EntityKind.DerivationGeneration, generation)); // G-6: what was noted of it stays: the time it last was active does not move.
            }
        }

        RetryAwaiting();
        return new JobReport(SiteJob.ChunkCollection) { GenerationsCollected = new ValueList<EntityRef>(collected) };
    }

    /// <summary>
    /// G-5, G-7: removes the vectors of sources that are no longer embeddable in their space, and queues for local
    /// embedding the embeddable sources that still lack vectors once the origin's backlog has passed them and the
    /// grace period has passed, or once an unreachable origin has been waited for long enough.
    /// </summary>
    public JobReport Reconcile()
    {
        var rows = Rows();
        var projections = Projections.Of(rows);
        var removed = new List<SourceInSpace>();
        var held = Store.VectorGeneration
            .Where(e => rows.Generations.ContainsKey(e.Value))
            .Select(e => new SourceInSpace(rows.Generations[e.Value].Source, e.Key.Space))
            .Distinct()
            .OrderBy(k => k)
            .ToList();
        foreach (var key in held)
        {
            if (!projections.Sources.TryGetValue(key.Source.Id, out var source) || !source.EmbeddableIn.Contains(key.Space))
            {
                foreach (var vector in Store.VectorGeneration.Where(e => e.Key.Space == key.Space && rows.Generations.TryGetValue(e.Value, out var g) && g.Source == key.Source).Select(e => e.Key).OrderBy(k => k).ToList())
                {
                    RemoveVector(vector);
                }

                removed.Add(key);
            }
        }

        // G-6: a site keeps no vectors in a space it no longer serves; one never given a role for any space removes nothing on that ground.
        if (Store.Spaces.Count != 0)
        {
            foreach (var group in Store.VectorGeneration.Where(e => !(Store.Spaces.TryGetValue(e.Key.Space.Id, out var at) && Serves(at)) && rows.Generations.ContainsKey(e.Value))
                .GroupBy(e => new SourceInSpace(rows.Generations[e.Value].Source, e.Key.Space)).OrderBy(g => g.Key).ToList())
            {
                foreach (var vector in group.Select(e => e.Key).OrderBy(k => k).ToList())
                {
                    RemoveVector(vector);
                }

                if (!removed.Contains(group.Key))
                {
                    removed.Add(group.Key);
                }
            }
        }

        // G-6, decision 53 (117): the vectors of a generation that is no longer semantically active in a space go with the job, not with the set that supersedes them:
        // until then a purge that removes them records the removal of each, those of a generation that is not the lexically active one included.
        foreach (var group in Store.VectorGeneration.Where(e => rows.Generations.ContainsKey(e.Value)).GroupBy(e => (e.Key.Space, Source: rows.Generations[e.Value].Source)).ToList())
        {
            var ranked = RankedGenerations(rows, group.Key.Source).Reverse().ToList();
            if (ranked.FirstOrDefault(g => FullyEmbedded(g.Generation.Id, group.Key.Space)) is { } newest)
            {
                var superseded = group.Where(e => e.Value != newest.Generation.Id && ranked.FindIndex(g => g.Generation.Id == e.Value) > ranked.IndexOf(newest)).Select(e => e.Key).OrderBy(k => k).ToList();
                foreach (var key in superseded)
                {
                    RemoveVector(key); // K-3, decision 53 (117): a removal of derived rows, recorded with its cause.
                }

                // The job's report names the vectors it removed, by source and space (finding n126): these as much as the others.
                if (superseded.Count != 0 && new SourceInSpace(group.Key.Source, group.Key.Space) is var removedHere && !removed.Contains(removedHere))
                {
                    removed.Add(removedHere);
                }
            }
        }

        var lacking = LackingNow(rows, projections);
        Store.Due.Clear();
        foreach (var key in lacking.OrderBy(k => k))
        {
            // G-7 (decision 78, M69): the grace period is counted once, from when the site first held the source's lexically active generation: a source that stopped
            // being current or embeddable and is so again does not start it anew.
            var generation = projections.Sources[key.Source.Id].LexicallyActiveGeneration!.Value;
            var since = Store.FirstHeld.TryGetValue(generation.Id, out var firstHeld) ? firstHeld : RunTime;
            var origin = OriginSiteOf(rows, key.Source);
            if (!MayCompute(rows, projections, key.Source, key.Space))
            {
                continue;
            }

            var graced = RunTime - since >= Context.Settings.EmbeddingGracePeriod; // G-7: measured on the running-time counter, so that a wall clock that steps neither lengthens nor shortens the wait.
            var peer = origin is { } o && Store.Peers.TryGetValue(o, out var record) ? record : null;
            // G-7, decision 80 (M78): an origin the site has deregistered, or has never reached, has not been reached within the timeout, however lately it answered before:
            // no exchange is bringing its vectors, and the site embeds locally at once.
            var unreachable = peer is null || peer.Status == PeerStatus.Deregistered || peer.LastReachedRun is not { } reached
                || RunTime - reached >= Context.Settings.OriginUnreachableTimeout;
            // G-7 (decision 52, finding 110): a site waits for an origin's vectors only while the origin's own row says it serves the space, the origin has been reached
            // within the timeout and the grace period has not run; an origin that does not serve the space has no backlog to wait for, and the site embeds locally at once.
            var originServes = origin is { } served && rows.SiteRows.TryGetValue(served, out var originRow) && originRow.ServedEmbeddingSpaces.Value.Contains(key.Space);
            if (origin == Site || !originServes || graced || unreachable) // decision 53 (120): only while the grace period has not run, whether or not the site has caught up with the origin.
            {
                Store.Due.Add(key);
            }
        }

        return new JobReport(SiteJob.EmbeddingReconciler)
        {
            VectorsRemoved = new ValueList<SourceInSpace>(removed),
            QueuedForLocalEmbedding = new ValueList<SourceInSpace>(Store.Due.OrderBy(k => k)),
        };
    }

    // ---- Observation ----------------------------------------------------------------------------------------------------

    public DerivedDataState Derived()
    {
        var rows = Rows();
        var projections = Projections.Of(rows);
        var generations = rows.Generations.Values.ToDictionary(
            g => g.Generation.Id,
            g => new HeldGeneration(
                g.Generation,
                Store.Chunks.ContainsKey(g.Generation.Id),
                Store.Chunks.ContainsKey(g.Generation.Id) && projections.Sources.TryGetValue(g.Source.Id, out var s) && s.LexicallyActiveGeneration == g.Generation && s.IsCurrent && s.IsLive)
            {
                ChunksHash = Store.Chunks.TryGetValue(g.Generation.Id, out var held) ? held.Hash : null,
                Chunks = held is null ? null : new ValueList<ChunkContent>(held.Chunks.Select(c => c.ToContent())),
            });
        var active = new Dictionary<SourceInSpace, EntityRef>();
        foreach (var space in Store.Spaces.Values.Where(Serves))
        {
            foreach (var source in rows.Generations.Values.Select(g => g.Source).Distinct())
            {
                if (SemanticallyActive(rows, projections, source, space.Space) is { } generation)
                {
                    active[new SourceInSpace(source, space.Space)] = generation;
                }
            }
        }

        return new DerivedDataState
        {
            Generations = new(generations),
            Embeddings = new(Store.Vectors),
            SemanticallyActive = new(active),
            DueForLocalEmbedding = new ValueSet<SourceInSpace>(Store.Due),
            Spaces = new(Store.Spaces),
        };
    }

    /// <summary>
    /// G-3 (decision 80, M82): a received publication joined where the site holds the generation's row with another output hash: two publications of different text
    /// have met here, whichever wins and whether or not the other is still in the log (pruned, or folded into what a seed or a backup brought). The comparison is
    /// against the hash the site holds for the generation, so the alert is read from what the site holds.
    /// </summary>
    private void NoteContest(EntityId entity, OperationKind operation, JsonObject body, RegisterState heldBefore)
    {
        if (operation == OperationKind.PublishGeneration && heldBefore.Generations.TryGetValue(entity, out var held)
            && held.OutputHash != ContentHash.Parse(Payload.Str(body, "OutputHash")))
        {
            Store.ContestedGenerations.Add(entity);
        }
    }

    /// <summary>G-3, G-8: alerts of derived data.</summary>
    public IEnumerable<Alert> DerivedAlerts(RegisterState rows)
    {
        var counted = Counted();
        var sources = Projections.Of(rows).Sources;
        // Decision 55 (125): the alert is read from what the site holds, not from the log: a generation is contested once two publications of different text have been held, and pruning the
        // change rows does not end it.
        var contested = counted.Where(r => r.Envelope.Operation == OperationKind.PublishGeneration).GroupBy(r => r.Envelope.EntityId)
            .Where(g => g.Select(r => Payload.Str(r.Body, "OutputHash")).Distinct().Count() > 1).Select(g => g.Key).Concat(Store.ContestedGenerations).Distinct().ToList();
        foreach (var generation in contested)
        {
            // G-3: the alert stands while the contested generation is the lexically active one of its source; a newer generation ends it.
            if (rows.Generations.TryGetValue(generation, out var row)
                && sources.TryGetValue(row.Source.Id, out var projection) && projection.LexicallyActiveGeneration is { } active && active.Id == generation)
            {
                yield return new Alert(AlertKind.GenerationOutputDiffers, true)
                {
                    Subjects = new ValueSet<EntityRef>([row.Source]),
                };
            }
        }

        // G-8: the alert stands while all four hold. Decision 59 (n2 and its group): the generation is the lexically active one of its source (P-8), since a generation a newer one
        // has replaced is no longer what the source is served from, and the newer one is the remedy, as for the alert of G-3. Decision 58 (n2): this site holds no chunks under the
        // hash the row records, for a site that holds them has nothing to be supplied. Decision 56 (134): this site's own derivation gave another hash than the row records, and
        // its peer, asked since, did not supply chunks with the recorded hash; that no site holds them is not enough.
        var unsupplied = Store.Unsupplied
            .Where(g => rows.Generations.TryGetValue(g, out var row)
                && sources.TryGetValue(row.Source.Id, out var projection) && projection.LexicallyActiveGeneration is { } active && active.Id == g
                && !(Store.Chunks.TryGetValue(g, out var held) && held.Hash == row.OutputHash)
                && Store.DerivedOtherHash.Contains(g))
            .Select(g => rows.Generations[g].Source).ToList();
        if (unsupplied.Count != 0)
        {
            yield return new Alert(AlertKind.NoChunksWithRecordedHash, true) { Subjects = new ValueSet<EntityRef>(unsupplied) };
        }
    }

    // ---- G-8: chunk sets between sites ---------------------------------------------------------------------------------------

    /// <summary>G-8: a responder serves a generation's chunk set only when it holds it under the hash the row records.</summary>
    public JsonObject ServeChunks(JsonObject request)
    {
        var rows = Rows();
        var sets = new JsonArray();
        foreach (var node in (JsonArray)request["Want"]!)
        {
            var id = new EntityId(Guid.Parse((string)node!));
            if (Store.ForgedServed.TryGetValue(id, out var forged))
            {
                sets.Add(new JsonObject { ["Generation"] = Text(id), ["Chunks"] = HeldChunk.WriteAll(forged) }); // the contract on ForgeServedChunks.
                continue;
            }

            if (rows.Generations.TryGetValue(id, out var row) && Store.Chunks.TryGetValue(id, out var held) && held.Hash == row.OutputHash)
            {
                sets.Add(new JsonObject { ["Generation"] = Text(id), ["Chunks"] = HeldChunk.WriteAll(held.Chunks) });
            }
        }

        return new JsonObject { ["Result"] = "Ok", ["Sets"] = sets };
    }

    /// <summary>
    /// G-8: stores the chunk sets obtained (verified against the recorded hash), and notes those no site could supply. Decision 125: "A served set that has a null in it, or a
    /// chunk without the form of G-3, is not stored and counts as one the peer has not supplied." The hash alone would not tell: it writes 0 for no page, and leaves the token
    /// count out. R-9: nor is a set stored in which a text holds what that rule refuses.
    /// </summary>
    public ChunkSetOutcome ObtainChunks(JsonObject answer, IReadOnlyCollection<EntityId> wanted)
    {
        var rows = Rows();
        var obtained = new List<EntityRef>();
        foreach (var set in ((JsonArray?)answer["Sets"]) ?? [])
        {
            if (set is not JsonObject served || Reading.Text(served["Generation"]) is not { } named || HeldChunk.ReadAll(served["Chunks"]) is not { } chunks || !chunks.All(c => c.HasForm && !c.HoldsARefusedText))
            {
                continue;
            }

            var id = new EntityId(Guid.Parse(named));
            if (rows.Generations.TryGetValue(id, out var row) && HeldChunk.OutputHashOf(chunks) == row.OutputHash)
            {
                if (HoldsChunksOf(row))
                {
                    continue; // G-8 (decision 144): a publication brought them or the site derived them meanwhile. "None of it is stored, the chunks held keep their token counts".
                }

                _sourcesOfGenerations.Add(row.Source.Id); // D-4 (decision 142): the site comes to hold chunks it did not hold.
                Store.Chunks[id] = new HeldChunks(row.OutputHash, chunks);
                Store.Want.Remove(id);
                Store.Unsupplied.Remove(id);
                Store.DerivedOtherHash.Remove(id);
                obtained.Add(row.Generation);
            }
        }

        // G-8 (decision 144): a generation whose chunks the site holds by now is reported "neither as obtained nor as one the peer has not supplied", whatever the peer answered for it.
        foreach (var id in wanted.Where(w => !(rows.Generations.TryGetValue(w, out var row) && HoldsChunksOf(row))))
        {
            Store.Unsupplied.Add(id);
        }

        var fromBuffer = new List<DeliveredChange>();
        RetryAwaiting(fromBuffer);
        return new ChunkSetOutcome(new ValueList<EntityRef>(obtained)) { FromBuffer = new ValueList<DeliveredChange>(fromBuffer) };
    }
}
