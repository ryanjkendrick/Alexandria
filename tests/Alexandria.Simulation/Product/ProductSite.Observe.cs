using Alexandria.Core.Storage;
using Alexandria.Replication.Projections;
using Alexandria.Replication.Sites;
using Stored = Alexandria.Core.Storage;

namespace Alexandria.Simulation.Product;

// The observations: the product's rows and records mapped to the contract's snapshots. Nothing is
// computed here that a rule decides; a register is a stored value with the HLC its row keeps for it.
public sealed partial class ProductSiteHost
{
    /// <summary>
    /// The registers, sets, graphs and history this instance holds, the purge set and the stub rows
    /// of purged revisions among them, the generation rows, and its projections as it keeps them,
    /// those per source among them.
    /// </summary>
    public async Task<ReplicatedState> State()
    {
        var rows = await _site.ObserveRows();
        return new ReplicatedState(RegistersOf(rows), ProjectionsOf(await _site.ObserveProjections()));
    }

    /// <summary>Every projection recomputed from scratch by the product's re-projection (P-1, P-9).</summary>
    public async Task<ProjectionState> RecomputedProjections() => ProjectionsOf(await _site.RecomputeProjections());

    /// <summary>
    /// The derived rows this instance keeps by its own predicate (G-6): per generation row whether it
    /// holds the chunks, under which hash, and their full-text entries; its vectors, each shown by the
    /// hash of its bytes; the semantically active generations; what the reconciler queued; and the role
    /// each space has here.
    /// </summary>
    public async Task<DerivedDataState> Derived()
    {
        var seen = await _site.ObserveDerived();
        return new DerivedDataState
        {
            Generations = new ValueMap<EntityId, HeldGeneration>(seen.Generations.Select(g => KeyValuePair.Create(
                g.Generation.Id, new HeldGeneration(g.Generation, g.ChunksPresent, g.FullTextIndexed)
                {
                    ChunksHash = g.ChunksHash,
                    Chunks = g.Chunks is { } chunks ? new ValueList<ChunkContent>(chunks) : null,
                }))),
            Embeddings = new ValueMap<ChunkInSpace, EmbeddingView>(seen.Embeddings.Select(v => KeyValuePair.Create(
                new ChunkInSpace(v.ChunkId, Ref(EntityKind.EmbeddingSpace, v.EmbeddingSpaceId)),
                new EmbeddingView(
                    v.ChunkId,
                    Ref(EntityKind.EmbeddingSpace, v.EmbeddingSpaceId),
                    v.OriginSite,
                    v.OutputHash,
                    ContentHash.FromBytes(System.Security.Cryptography.SHA256.HashData(v.Vector)),
                    v.Origin)))),
            SemanticallyActive = new ValueMap<SourceInSpace, EntityRef>(seen.SemanticallyActive.Select(s => KeyValuePair.Create(Map(s.Key), s.Generation))),
            DueForLocalEmbedding = new ValueSet<SourceInSpace>(seen.Due.Select(d => Map(new SourceSpace(d.Source, d.SpaceId)))),
            Spaces = new ValueMap<EntityId, SpaceAtSite>(seen.Spaces.Select(s => KeyValuePair.Create(
                s.SpaceId,
                new SpaceAtSite(Ref(EntityKind.EmbeddingSpace, s.SpaceId), Ref(EntityKind.ModelProfile, s.ProfileId), To<EmbeddingSpaceRole>(s.Role))))),
        };
    }

    public async Task<ReplicationState> Replication()
    {
        var seen = await _site.ObserveReplication();
        var clocks = new ClockReadings(
            seen.Clocks.WallClock,
            seen.Clocks.Boot,
            seen.Clocks.SinceBootIncludingSuspend,
            seen.Clocks.SinceBootAwake,
            seen.Clocks.RunningTime,
            seen.Clocks.OperatingSystemSynchronised)
        {
            LastCorroboratedWallClock = seen.Clocks.LastCorroboratedWallClock,
            LastCorroboratedSinceBoot = seen.Clocks.LastCorroboratedSinceBoot,
        };
        // An instance loaded and not adopted writes under no incarnation (I-9): the contract's
        // current incarnation, which is never absent, is then the empty identifier.
        var incarnation = seen.CurrentIncarnation ?? default;
        return new ReplicationState(Context.Site, Context.Instance, !seen.IsRunning ? SiteMode.Stopped : seen.GoneBack ? SiteMode.GoneBack : Map(seen.Mode), incarnation, clocks, _build.Rules, _build)
        {
            ReadOnly = seen.IsRunning ? Map(seen.ReadOnly) : ReadOnlyReason.Stopped,
            LastHlc = seen.LastHlc,
            Incarnations = new ValueList<KnownIncarnation>(seen.Incarnations.Select(i =>
                new KnownIncarnation(i.Site, i.Incarnation, i.IsCurrent) { AdoptionHlc = i.AdoptionHlc, Fence = i.Fence })),
            Cursors = new ValueMap<OriginStream, StreamCursor>(seen.Cursors.Select(c =>
                KeyValuePair.Create(c.Stream, new StreamCursor(c.ReceivedSequence, c.AppliedWatermark)))),
            LogStarts = new ValueMap<OriginStream, LogStart>(seen.LogStarts.Select(s =>
                KeyValuePair.Create(s.Stream, new LogStart(s.Sequence, s.ChangeId)))),
            Buffer = new ValueList<BufferEntry>(seen.Buffer.Select(b =>
                new BufferEntry(new ChangeRef(b.Entry.ChangeId, b.Entry.Coordinates, b.Hlc), b.Type, b.Entry.Reason, b.Entry.ReceivedAt, b.Entry.BufferedRunTime)
                {
                    // An embedding set awaiting a generation is indexed by its source, which it does
                    // not miss: only a change missing its dependencies names them (D-1, D-4).
                    MissingDependencies = b.Entry.Reason == BufferReason.MissingDependencies ? b.Entry.MissingDependencies : ValueSet<EntityRef>.Empty,
                })),
            Peers = new ValueList<PeerView>(seen.Peers.Select(p =>
                new PeerView(p.Site, !p.IsPeer ? PeerStatus.Deregistered : p.IsEnabled ? PeerStatus.Enabled : PeerStatus.Disabled)
                {
                    LastSuccessAt = p.LastSuccessAt,
                    AcknowledgedWatermarks = p.LastReportedWatermarks,
                    ReportedHeads = p.LastReportedHeads,
                    ReportedRules = p.LastReportedRuleVersion is { } current && p.LastReportedMinimumRuleVersion is { } minimum
                        ? new RuleVersions(new RuleVersion(current), new RuleVersion(minimum))
                        : null,
                    IsCurrent = seen.CurrentPeers.Contains(p.Site),
                })),
            RestoreStep = seen.RestorePhase is not { } phase ? null
                : seen.GoneBack && phase != RestorePhase.Open ? Simulation.RestoreStep.GoneBack
                : seen.PrunedHistory && phase != RestorePhase.Open ? Simulation.RestoreStep.PrunedHistory
                : Map(phase, seen.Mode),
            HighWaterMark = seen.HighWaterMark,
        };
    }

    public async Task<ChangeLogState> Log()
    {
        var logged = await _site.ObserveLog();
        return new ChangeLogState(new ValueList<StoredChange>(logged.Select(l =>
            new StoredChange(l.Row.ToEnvelope(), To<StoredForm>(l.Form), l.Row.StoredAt, l.Row.StoredRunTime)
            {
                Disposition = l.Row.StoredDisposition,
            })));
    }

    /// <summary>
    /// The product's alerts and figures, every alert under its contract kind: among them D-10's of a
    /// redaction no expunge accounts for (<see cref="AlertKind.RedactionWithoutExpunge"/>) and K-1's
    /// of a row kept for an embedding set waiting under step 9 of D-4
    /// (<see cref="AlertKind.RowKeptForEmbeddingSet"/>), which the contract gained after P0-16.
    /// </summary>
    public async Task<SiteReport> Report()
    {
        var seen = await _site.ObserveReport();
        var orphans = await _site.ObserveOrphans();
        return new SiteReport(new ValueList<Alert>(seen.Alerts.Select(a => new Alert(Map(a.Kind), IsActive: true)
        {
            Origin = a.Origin,
            Subjects = new ValueSet<EntityRef>(a.Subjects),
            Changes = new ValueSet<ChangeRef>(a.Changes.Select(c => new ChangeRef(c.Id, c.Coordinates, c.Hlc))),
            Figure = a.Figure,
            Position = a.Position,
        })))
        {
            Lag = seen.Lag,
            HlcAheadOfWallClock = seen.HlcAheadOfWallClock,
            ProjectionsMayDiffer = seen.ProjectionsMayDiffer,
            Orphaned = new ValueSet<EntityRef>(orphans),
            ConversationsFlaggedForFurtherRequest = new ValueSet<FlaggedConversation>(
                seen.ConversationFlags.Select(f => new FlaggedConversation(f.Conversation, f.Request))),
            OldestHeldBackByPeer = seen.OldestHeldBackByPeer,
        };
    }

    // ---- The projections ---------------------------------------------------------------------

    /// <summary>The product's projections as the contract shows them; nothing is computed here.</summary>
    internal static ProjectionState ProjectionsOf(ProjectionSnapshot snapshot) => new()
    {
        Projects = new ValueMap<EntityId, ProjectProjection>(snapshot.Projects.Select(p =>
            KeyValuePair.Create(p.Key, new ProjectProjection(p.Value.Key, p.Value.KeyTaken, p.Value.IsDeleted, p.Value.HasUnseenContent)))),
        Tree = new ValueMap<EntityId, TreeProjection>(snapshot.Tree.Select(t =>
            KeyValuePair.Create(t.Key, new TreeProjection(t.Value.Parent is { } parent ? Ref(EntityKind.Page, parent) : null, t.Value.IsDisplaced)))),
        Content = new ValueMap<EntityId, ContentProjection>(snapshot.Content.Select(c => KeyValuePair.Create(c.Key, new ContentProjection(
            c.Value.Graph.EffectiveHeads,
            c.Value.Graph.Current is { } current ? Ref(c.Value.RevisionKind, current) : null,
            c.Value.Graph.IsInConflict,
            c.Value.IsDeleted,
            c.Value.IsDeleteConflicted,
            c.Value.IsOrphaned)))),
        AttachmentIsDeleted = snapshot.AttachmentIsDeleted,
        Sources = new ValueMap<EntityId, SourceProjection>(snapshot.Sources.Select(s => KeyValuePair.Create(s.Key, new SourceProjection(
            s.Value.Source,
            s.Value.Root,
            s.Value.IsCurrent,
            s.Value.IsLive,
            s.Value.LexicallyActive is { } generation ? Ref(EntityKind.DerivationGeneration, generation) : null,
            new ValueSet<EntityRef>(s.Value.EmbeddableIn.Select(space => Ref(EntityKind.EmbeddingSpace, space))))))),
    };

    /// <summary>Every removal of a replicated row the storage recorded, with its cause (K-3).</summary>
    public async Task<ValueList<RowRemoval>> Removals() =>
        new((await _site.ObserveRemovals()).Select(r => new RowRemoval(r.Table, To<RemovalKind>(r.Cause)) { Row = r.Row, PurgedEntity = r.PurgedEntity }));

    // ---- The registers -----------------------------------------------------------------------

    internal static RegisterState RegistersOf(IReadOnlyList<ReplicatedRow> rows)
    {
        var relations = new List<RelationView>();
        relations.AddRange(rows.OfType<ProjectMembershipRow>().Select(r =>
            new RelationView(r.Entity, Ref(EntityKind.Project, r.ProjectId), r.Origin)
            {
                Object = Ref(EntityKind.Principal, r.PrincipalId),
                Role = new Register<ProjectRole>(To<ProjectRole>(r.Role), r.UpdatedHlc),
            }));
        relations.AddRange(rows.OfType<LocalGroupMembershipRow>().Select(r =>
            new RelationView(r.Entity, Ref(EntityKind.Principal, r.GroupId), r.Origin)
            {
                Object = Ref(EntityKind.Principal, r.MemberId),
                Flag = new Register<bool>(r.IsMember, r.UpdatedHlc),
            }));
        relations.AddRange(rows.OfType<LabelAssignmentRow>().Select(r =>
            new RelationView(r.Entity, Ref(EntityKind.Label, r.LabelId), r.Origin) { Object = r.Target, Flag = new Register<bool>(r.IsAssigned, r.UpdatedHlc) }));
        relations.AddRange(rows.OfType<RoleAssignmentRow>().Select(r =>
            new RelationView(r.Entity, Ref(EntityKind.Principal, r.SubjectId), r.Origin)
            {
                SystemRole = To<SystemRole>(r.SystemRole),
                Flag = new Register<bool>(r.IsRevoked, r.UpdatedHlc),
            }));
        relations.AddRange(rows.OfType<ProjectModelPolicyEntryRow>().Select(r =>
            new RelationView(r.Entity, Ref(EntityKind.Project, r.ProjectId), r.Origin)
            {
                Object = Ref(EntityKind.ModelProfile, r.ProfileId),
                Flag = new Register<bool>(r.IsAllowed, r.UpdatedHlc),
            }));
        relations.AddRange(rows.OfType<ModelProfileAccessEntryRow>().Select(r =>
            new RelationView(r.Entity, Ref(EntityKind.ModelProfile, r.ProfileId), r.Origin)
            {
                Object = Ref(EntityKind.Principal, r.PrincipalId),
                Flag = new Register<bool>(r.IsAllowed, r.UpdatedHlc),
            }));

        var revisions = rows.OfType<PageRevisionRow>().Select(r => KeyValuePair.Create(r.Id, new RevisionView(
            r.Entity, Ref(EntityKind.Page, r.PageId), r.ParentRevisionId, r.MergedFromRevisionIds, r.Hlc, r.Origin, r.IsStub)
        {
            Content = r.Markdown,
            Summary = r.Summary,
            Author = r.AuthorId is { } author ? Ref(EntityKind.Principal, author) : null,
        })).Concat(rows.OfType<DocumentVersionRow>().Select(v => KeyValuePair.Create(v.Id, new RevisionView(
            v.Entity, Ref(EntityKind.Document, v.DocumentId), v.ParentVersionId, v.MergedFromVersionIds, v.Hlc, v.Origin, v.IsStub)
        {
            Author = v.UploaderId is { } uploader ? Ref(EntityKind.Principal, uploader) : null,
            FileName = v.FileName,
            Comment = v.Comment,
            BlobHash = v.BlobHash,
            SizeBytes = v.SizeBytes,
            MediaType = v.MediaType,
        })));

        return new RegisterState
        {
            Projects = Map(rows.OfType<ProjectRow>(), p => p.Id, p => new ProjectView(
                p.Entity,
                p.Origin,
                Reg(p.RequestedKey, p.FieldHlcs, nameof(ProjectRow.RequestedKey), p.UpdatedHlc),
                Reg(p.Name, p.FieldHlcs, nameof(ProjectRow.Name), p.UpdatedHlc),
                Reg(To<ProjectVisibility>(p.Visibility), p.FieldHlcs, nameof(ProjectRow.Visibility), p.UpdatedHlc),
                new ValueSet<ProjectDeleteRecord>(p.Deletes.Select(d => new ProjectDeleteRecord(d.DeletedHlc, d.ObservedWatermarks, d.ObservedAbove, d.Origin, d.CreatedAt))),
                p.RestoreHlc)),
            Pages = Map(rows.OfType<PageRow>(), p => p.Id, p => new PageView(
                p.Entity,
                p.Origin,
                Reg(Ref(EntityKind.Project, p.ProjectId), p.FieldHlcs, nameof(PageRow.ProjectId), p.UpdatedHlc),
                p.ProjectIdOrigin,
                Reg(p.RequestedParentId is { } parent ? Ref(EntityKind.Page, parent) : (EntityRef?)null, p.FieldHlcs, nameof(PageRow.RequestedParentId), p.UpdatedHlc),
                Reg(p.Title, p.FieldHlcs, nameof(PageRow.Title), p.UpdatedHlc),
                Reg(p.Position, p.FieldHlcs, nameof(PageRow.Position), p.UpdatedHlc),
                DeletesOf(p.Deletes),
                p.RestoreHlc)),
            Documents = Map(rows.OfType<DocumentRow>(), d => d.Id, d => new DocumentView(
                d.Entity,
                d.Origin,
                Reg(Ref(EntityKind.Project, d.ProjectId), d.FieldHlcs, nameof(DocumentRow.ProjectId), d.UpdatedHlc),
                d.ProjectIdOrigin,
                Reg(d.Title, d.FieldHlcs, nameof(DocumentRow.Title), d.UpdatedHlc),
                Reg(d.FolderPath, d.FieldHlcs, nameof(DocumentRow.FolderPath), d.UpdatedHlc),
                DeletesOf(d.Deletes),
                d.RestoreHlc)),
            Revisions = new ValueMap<EntityId, RevisionView>(revisions),
            Attachments = Map(rows.OfType<AttachmentRow>(), a => a.Id, a => new AttachmentView(
                a.Entity,
                Ref(EntityKind.Page, a.PageId),
                a.Origin,
                a.DeletedHlc is { } deleted && a.DeletedOrigin is { } origin && a.DeletedCreatedAt is { } createdAt ? new AttachmentDelete(deleted, origin, createdAt) : null,
                a.RestoreHlc)
            {
                FileName = a.FileName,
                BlobHash = a.BlobHash,
                SizeBytes = a.SizeBytes,
                MediaType = a.MediaType,
            }),
            Labels = Map(rows.OfType<LabelRow>(), l => l.Id, l => new LabelView(l.Entity, l.Name, l.Origin)),
            Relations = new ValueMap<EntityId, RelationView>(relations.Select(r => KeyValuePair.Create(r.Row.Id, r))),
            Principals = Map(rows.OfType<PrincipalRow>(), p => p.Id, p => new PrincipalView(
                p.Entity,
                To<PrincipalKind>(p.Kind),
                p.Origin,
                Reg(p.DisplayName, p.FieldHlcs, nameof(PrincipalRow.DisplayName), p.UpdatedHlc),
                Written(p.IsDisabled, p.FieldHlcs, nameof(PrincipalRow.IsDisabled)))
            {
                Unwritten = Unwritten(p.FieldHlcs, UnwrittenRegisters.IsDisabled),
            }),
            Credentials = Map(rows.OfType<LocalCredentialRow>(), c => c.PrincipalId, c => new CredentialView(
                Ref(EntityKind.Principal, c.PrincipalId),
                Written(c.PasswordHash, c.FieldHlcs, nameof(LocalCredentialRow.PasswordHash)),
                Written(c.IsEnabled, c.FieldHlcs, nameof(LocalCredentialRow.IsEnabled)),
                Written(c.IsBreakGlass, c.FieldHlcs, nameof(LocalCredentialRow.IsBreakGlass)),
                Written(c.MustChangePassword, c.FieldHlcs, nameof(LocalCredentialRow.MustChangePassword)))
            {
                SignInName = Written(c.SignInName, c.FieldHlcs, nameof(LocalCredentialRow.SignInName)),
                Unwritten = Unwritten(
                    c.FieldHlcs,
                    UnwrittenRegisters.SignInName,
                    UnwrittenRegisters.PasswordHash,
                    UnwrittenRegisters.IsEnabled,
                    UnwrittenRegisters.IsBreakGlass,
                    UnwrittenRegisters.MustChangePassword),
            }),
            ModelProfiles = Map(rows.OfType<ModelProfileRow>(), p => p.Id, p => new ModelProfileView(
                p.Entity,
                p.Name,
                To<ModelRole>(p.Role),
                To<ModelBackend>(p.Backend),
                p.EmbeddingSpaceId is { } space ? Ref(EntityKind.EmbeddingSpace, space) : null,
                Reg(p.IsRetired, p.FieldHlcs, nameof(ModelProfileRow.IsRetired), p.UpdatedHlc),
                Reg(p.IdentityVerified, p.FieldHlcs, nameof(ModelProfileRow.IdentityVerified), p.UpdatedHlc))),
            ProjectModelPolicies = Map(rows.OfType<ProjectModelPolicyRow>(), p => p.ProjectId, p => new ProjectModelPolicyView(
                Ref(EntityKind.Project, p.ProjectId),
                Written(p.IsRestricted, p.FieldHlcs, nameof(ProjectModelPolicyRow.IsRestricted)),
                Written(p.DefaultProfileId is { } profile ? Ref(EntityKind.ModelProfile, profile) : (EntityRef?)null, p.FieldHlcs, nameof(ProjectModelPolicyRow.DefaultProfileId)))
            {
                Origin = p.Origin,
                Unwritten = Unwritten(p.FieldHlcs, UnwrittenRegisters.IsRestricted, UnwrittenRegisters.DefaultProfileId),
            }),
            ModelProfileAccess = Map(rows.OfType<ModelProfileAccessRow>(), a => a.ProfileId, a => new ModelProfileAccessView(
                Ref(EntityKind.ModelProfile, a.ProfileId),
                new Register<bool>(a.IsRestricted, a.UpdatedHlc))),
            Conversations = Map(rows.OfType<ConversationRow>(), c => c.Id, c => new ConversationView(
                c.Entity,
                Ref(EntityKind.Principal, c.OwnerId),
                To<ConversationKind>(c.Kind),
                c.CreatedHlc,
                c.Origin,
                Reg(c.Title, c.FieldHlcs, nameof(ConversationRow.Title), c.UpdatedHlc))),
            Messages = Map(rows.OfType<MessageRow>(), m => m.Id, m => new MessageView(
                m.Entity,
                Ref(EntityKind.Conversation, m.ConversationId),
                To<MessageRole>(m.Role),
                m.Hlc,
                m.Origin,
                m.IsRedacted,
                new ValueList<PromptSource>(m.PromptSources.Select(p => new PromptSource(p.Source, p.Root))),
                new ValueList<CitationView>(m.Citations.Select(c => new CitationView(c.Index, c.Source, c.Root, c.Generation, c.Ordinal, c.QuotedText))))
            {
                Content = m.Content,
                InReplyTo = m.InReplyToId is { } question ? Ref(EntityKind.Message, question) : null,
            }),
            AuditEvents = Map(rows.OfType<AuditEventRow>(), a => a.Id, a => new AuditEventView(
                a.Entity, To<AuditClass>(a.Class), a.Action, a.SiteId, a.Hlc, a.Origin)
            {
                Target = a.TargetType is { } kind && a.TargetId is { } target ? new EntityRef(kind, target) : null,
            }),
            Settings = new ValueMap<string, Register<string>>(rows.OfType<GlobalSettingRow>().Select(s =>
                KeyValuePair.Create(s.Key, new Register<string>(s.Value, s.UpdatedHlc)))),
            ChunkingConfigurations = Map(rows.OfType<ChunkingConfigurationRow>(), c => c.Id, c => new ChunkingConfigurationView(
                c.Entity, new ChunkingSettings(c.Tokenizer, c.TargetTokens, c.TokenCap, c.Overlap), c.Origin)),
            EmbeddingSpaces = Map(rows.OfType<EmbeddingSpaceRow>(), s => s.Id, s => new EmbeddingSpaceView(
                s.Entity, new EmbeddingSpaceSpec(To<ModelBackend>(s.Backend), s.ModelIdentity, s.Settings, s.Dimensions), s.Origin, s.ProbeSiteId, s.ProbeVectors)),
            Generations = Map(rows.OfType<DerivationGenerationRow>(), g => g.Id, g => new GenerationView(
                g.Entity,
                g.Source,
                g.ExtractorVersion,
                g.ChunkerVersion,
                Ref(EntityKind.ChunkingConfiguration, g.ConfigId),
                g.OutputHash,
                g.PublishedBySiteId,
                g.Origin)),
            PurgeSet = Map(rows.OfType<PurgedEntityRow>(), p => p.EntityId, p => p.ToRecord()),
            SiteRows = new ValueMap<SiteId, SiteRowView>(rows.OfType<SiteRow>().Select(s => KeyValuePair.Create(s.Id, new SiteRowView(
                s.Id,
                s.CurrentIncarnation,
                s.CurrentIncarnationHlc,
                s.RetiredIncarnations,
                Reg(
                    new ValueSet<EntityRef>(s.ServedEmbeddingSpaces.Select(space => Ref(EntityKind.EmbeddingSpace, space))),
                    s.FieldHlcs,
                    nameof(SiteRow.ServedEmbeddingSpaces),
                    s.UpdatedHlc))))),
        };
    }

    private static EntityRef Ref(EntityKind kind, EntityId id) => new(kind, id);

    private static ValueSet<ContentDeleteRecord> DeletesOf(ValueSet<Stored.ContentDeleteRecord> deletes) =>
        new(deletes.Select(d => new ContentDeleteRecord(d.DeletedHlc, d.DeletedHeads, d.Origin, d.CreatedAt)));

    /// <summary>A field as a register: its value with the HLC its row keeps for it (R-2).</summary>
    private static Register<T> Reg<T>(T value, ValueMap<string, Hlc> fieldHlcs, string field, Hlc fallback) =>
        new(value, fieldHlcs.TryGetValue(field, out var hlc) ? hlc : fallback);

    /// <summary>A register that a creation may leave unwritten (R-2, decision 130): with no HLC where the row keeps none for it, whatever the row's own says.</summary>
    private static Register<T> Written<T>(T value, ValueMap<string, Hlc> fieldHlcs, string field) => Reg(value, fieldHlcs, field, default);

    /// <summary>Those of the registers that the row keeps no HLC for. The contract's names for them are the rows' own, as both are the data model's.</summary>
    private static ValueSet<string> Unwritten(ValueMap<string, Hlc> fieldHlcs, params string[] registers) =>
        new(registers.Where(r => !fieldHlcs.ContainsKey(r)));

    private static ValueMap<EntityId, TView> Map<TRow, TView>(IEnumerable<TRow> rows, Func<TRow, EntityId> key, Func<TRow, TView> view) =>
        new(rows.Select(r => KeyValuePair.Create(key(r), view(r))));

    // ---- The model ---------------------------------------------------------------------------

    internal static TableDescription Map(TableModel table) =>
        new(
            table.Name,
            table.IsReplicated,
            table.Identity is { } identity ? To<IdentityKind>(identity) : IdentityKind.Random,
            new ValueList<ColumnDescription>(table.Columns.Select(c =>
                new ColumnDescription(c.Name, c.Role is { } role ? To<ColumnRole>(role) : ColumnRole.Undeclared) { Grants = c.Grants })))
        {
            Relation = table.Relation is { } relation
                ? new RelationDescription(new ValueList<string>(relation.DerivedFrom), relation.RemovalColumn, relation.RemovedValue)
                : null,
        };

    internal static PurgeScopeRow Map(ScopeRow row) => To<PurgeScopeRow>(row);

    // ---- The rest ----------------------------------------------------------------------------

    private static SiteMode Map(ServiceMode mode) => mode switch
    {
        ServiceMode.Open => SiteMode.Open,
        ServiceMode.Maintenance => SiteMode.Maintenance,
        ServiceMode.OpenIsolated => SiteMode.OpenIsolated,
        ServiceMode.OpenDegraded => SiteMode.OpenDegraded,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
    };

    private static AlertKind Map(SiteAlertKind alert) => alert switch
    {
        SiteAlertKind.ClockJumped => AlertKind.ClockJumped,
        SiteAlertKind.ClockUncorroborated => AlertKind.ClockUncorroborated,
        SiteAlertKind.LogicalCounterExhausted => AlertKind.LogicalCounterExhausted,
        SiteAlertKind.ChangeRejected => AlertKind.ChangeRejected,
        SiteAlertKind.PeerNotRegistered => AlertKind.PeerNotRegistered,
        SiteAlertKind.OwnChangesLacked => AlertKind.OwnChangesLacked,
        SiteAlertKind.BufferedUnknown => AlertKind.BufferedUnknown,
        SiteAlertKind.ClockSkewDeferred => AlertKind.ClockSkewDeferred,
        SiteAlertKind.SkewAccepted => AlertKind.SkewAccepted,
        SiteAlertKind.HlcAheadOfWallClock => AlertKind.HlcAheadOfWallClock,
        SiteAlertKind.WallClockParted => AlertKind.WallClockParted,
        SiteAlertKind.SelfFenced => AlertKind.SelfFenced,
        SiteAlertKind.PrunedHistory => AlertKind.PrunedHistory,
        SiteAlertKind.PeerBelowMinimumRuleVersion => AlertKind.PeerBelowMinimumRuleVersion,
        SiteAlertKind.GenerationOutputDiffers => AlertKind.GenerationOutputDiffers,
        SiteAlertKind.NoChunksWithRecordedHash => AlertKind.NoChunksWithRecordedHash,
        SiteAlertKind.DeregisteredByPeer => AlertKind.DeregisteredByPeer,
        SiteAlertKind.GoneBack => AlertKind.GoneBack,
        SiteAlertKind.StreamParted => AlertKind.StreamParted,
        SiteAlertKind.LostHistory => AlertKind.LostHistory,
        SiteAlertKind.WaitingForUnknownPurge => AlertKind.WaitingForUnknownPurge,
        SiteAlertKind.StubWithoutPurge => AlertKind.StubWithoutPurge,
        SiteAlertKind.RedactionWithoutExpunge => AlertKind.RedactionWithoutExpunge,
        SiteAlertKind.PruningHeldByWaitingSet => AlertKind.RowKeptForEmbeddingSet,
        _ => throw new ArgumentOutOfRangeException(nameof(alert), alert, null),
    };

    internal static RemovalKind Map(Stored.RemovalCause cause) => To<RemovalKind>(cause);
}
