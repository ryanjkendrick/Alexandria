using System.Linq.Expressions;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Alexandria.Infrastructure.Persistence;

/// <summary>
/// The EF Core model of one site's database, the same on SQLite and PostgreSQL: the change log, the
/// counter, the site's own state, peers, cursors, the buffer, the records of rejections and
/// removals, and the replicated rows the rules name so far. No relationship is configured, so no
/// replicated row refers to another by a database constraint (N-5); keys are given, never generated
/// by the database (N-1). Every column of a replicated table is mapped with its role for the rules
/// (<see cref="ColumnRole"/>), which <see cref="SiteModel"/> reads back for the schema checks; and
/// every removal of a replicated row is recorded with its cause as the context saves. A projected
/// column (P-1) is a shadow property of its table, absent from the row record. The migrator alone uses
/// a type derived from this one for each provider, which keeps the two sets of migrations apart.
/// </summary>
public class SiteDbContext : DbContext
{
    public SiteDbContext(DbContextOptions<SiteDbContext> options)
        : base(options)
    {
    }

    /// <summary>For the migrator's two contexts, each with options of its own type.</summary>
    private protected SiteDbContext(DbContextOptions options)
        : base(options)
    {
    }

    /// <summary>The tables holding replicated rows, by row type, in the order a seed lists them.</summary>
    internal static readonly IReadOnlyList<Type> ReplicatedRowTypes =
    [
        typeof(SiteRow), typeof(PrincipalRow), typeof(LocalCredentialRow), typeof(RoleAssignmentRow),
        typeof(ProjectRow), typeof(AuditEventRow), typeof(PageRow), typeof(PageRevisionRow), typeof(DocumentRow),
        typeof(DocumentVersionRow), typeof(AttachmentRow), typeof(LabelRow), typeof(LabelAssignmentRow),
        typeof(ProjectMembershipRow), typeof(LocalGroupMembershipRow), typeof(ModelProfileRow),
        typeof(ProjectModelPolicyRow), typeof(ProjectModelPolicyEntryRow), typeof(ModelProfileAccessRow),
        typeof(ModelProfileAccessEntryRow), typeof(ConversationRow), typeof(MessageRow), typeof(GlobalSettingRow),
        typeof(ChunkingConfigurationRow), typeof(EmbeddingSpaceRow), typeof(DerivationGenerationRow), typeof(ChunkRow),
        typeof(EmbeddingRow), typeof(PurgedEntityRow),
    ];

    /// <summary>
    /// What a transaction of this context waits for as it begins, after everything else that is told of its
    /// beginning and before it asks for a lock: on SQLite, the turn in the queue of the process's writers
    /// (<see cref="SqliteTurnInterceptor"/>). Null for a context that waits for nothing.
    /// </summary>
    internal Func<CancellationToken, Task>? BeforeTransaction { get; set; }

    /// <summary>The causes declared for the replicated rows removed in this context and not yet saved.</summary>
    private readonly Dictionary<object, (RemovalCause Cause, EntityRef? Purged)> _declaredRemovals = new(ReferenceEqualityComparer.Instance);

    /// <summary>Declares the cause of a removal of a replicated row, which the save records.</summary>
    internal void DeclareRemoval(ReplicatedRow row, RemovalCause cause, EntityRef? purged) => _declaredRemovals[row] = (cause, purged);

    /// <summary>
    /// Forgets everything this context holds of a transaction that is undone while the context goes
    /// on: the tracked entities, and the causes declared for removals that will never be saved. The
    /// single committer does this between the transactions of a batch.
    /// </summary>
    internal void Forget()
    {
        ChangeTracker.Clear();
        _declaredRemovals.Clear();
        _fencesOrCursorsSaved = false;
    }

    /// <summary>Whether this transaction has saved a site row or a received cursor, which the check of I-3 at its commit reads.</summary>
    private bool _fencesOrCursorsSaved;

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        NoteFencesOrCursors();
        RecordRemovals(Set<RowRemovalRow>().Max(r => (long?)r.Number));
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        NoteFencesOrCursors();
        if (ChangeTracker.Entries<ReplicatedRow>().Any(e => e.State == EntityState.Deleted))
        {
            RecordRemovals(await Set<RowRemovalRow>().MaxAsync(r => (long?)r.Number, cancellationToken));
        }

        return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void NoteFencesOrCursors() =>
        _fencesOrCursorsSaved |= ChangeTracker.Entries()
            .Any(e => e.Entity is SiteRow or ReplicationCursorRow && e.State is EntityState.Added or EntityState.Modified);

    /// <summary>
    /// I-3 (decision 92), checked as a transaction that saved a site row or a received cursor
    /// commits, everything it wrote saved: no fence of a retired incarnation is below the received
    /// sequence this site holds for that incarnation's stream, which for the stream the instance itself
    /// writes is its head (finding 160). A transaction that would commit one is refused, and rolls back.
    /// </summary>
    internal async Task CheckFencesBeforeCommit(CancellationToken cancellationToken)
    {
        if (!_fencesOrCursorsSaved)
        {
            return;
        }

        _fencesOrCursorsSaved = false;
        var received = (await Set<ReplicationCursorRow>().AsNoTracking().ToListAsync(cancellationToken))
            .ToDictionary(c => c.Stream, c => c.ReceivedSequence);
        if (await Set<SiteCounter>().AsNoTracking().SingleOrDefaultAsync(cancellationToken) is { Stream: { } own } counter)
        {
            received[own] = counter.Head;
        }

        foreach (var site in await Set<SiteRow>().AsNoTracking().ToListAsync(cancellationToken))
        {
            foreach (var (incarnation, fence) in site.RetiredIncarnations)
            {
                if (received.TryGetValue(new OriginStream(site.Id, incarnation), out var cursor) && fence < cursor)
                {
                    throw new InvalidOperationException(
                        $"A transaction would commit the fence {fence.Value} of a retired incarnation of site {site.Id} below the received sequence {cursor.Value} beside it (I-3).");
                }
            }
        }
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.Properties<SiteId>().HaveConversion<SiteIdConverter>();
        configurationBuilder.Properties<IncarnationId>().HaveConversion<IncarnationIdConverter>();
        configurationBuilder.Properties<EntityId>().HaveConversion<EntityIdConverter>();
        configurationBuilder.Properties<ChangeId>().HaveConversion<ChangeIdConverter>();
        configurationBuilder.Properties<BootId>().HaveConversion<BootIdConverter>();
        configurationBuilder.Properties<Sequence>().HaveConversion<SequenceConverter>();
        configurationBuilder.Properties<Hlc>().HaveConversion<HlcConverter>();
        configurationBuilder.Properties<EntityKind>().HaveConversion<EntityKindConverter>();
        configurationBuilder.Properties<OperationKind>().HaveConversion<OperationKindConverter>();
        configurationBuilder.Properties<EntityRef>().HaveConversion<EntityRefConverter>();
        configurationBuilder.Properties<ContentHash>().HaveConversion<ContentHashConverter>();
        configurationBuilder.Properties<RunningTime>().HaveConversion<RunningTimeConverter>();
        configurationBuilder.Properties<TimeSpan>().HaveConversion<DurationConverter>();
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcTicksConverter>();
        configurationBuilder.Properties<ValueMap<string, Hlc>>().HaveConversion<JsonConverter<ValueMap<string, Hlc>>>();
        configurationBuilder.Properties<ValueMap<IncarnationId, Sequence>>().HaveConversion<JsonConverter<ValueMap<IncarnationId, Sequence>>>();
        configurationBuilder.Properties<ValueMap<OriginStream, Sequence>>().HaveConversion<JsonConverter<ValueMap<OriginStream, Sequence>>>();
        configurationBuilder.Properties<ValueSet<EntityId>>().HaveConversion<JsonConverter<ValueSet<EntityId>>>();
        configurationBuilder.Properties<ValueSet<EntityRef>>().HaveConversion<JsonConverter<ValueSet<EntityRef>>>();
        configurationBuilder.Properties<ValueList<EntityId>>().HaveConversion<JsonConverter<ValueList<EntityId>>>();
        configurationBuilder.Properties<ValueList<PromptSourceRecord>>().HaveConversion<JsonConverter<ValueList<PromptSourceRecord>>>();
        configurationBuilder.Properties<ValueList<CitationRecord>>().HaveConversion<JsonConverter<ValueList<CitationRecord>>>();
        configurationBuilder.Properties<ValueList<string>>().HaveConversion<JsonConverter<ValueList<string>>>();
        configurationBuilder.Properties<ChunkLocation>().HaveConversion<JsonConverter<ChunkLocation>>();
        configurationBuilder.Properties<UnregisteredPeerReport>().HaveConversion<JsonConverter<UnregisteredPeerReport>>();
        configurationBuilder.Properties<ValueList<PeerIncarnation>>().HaveConversion<JsonConverter<ValueList<PeerIncarnation>>>();
        configurationBuilder.Properties<PeerReport>().HaveConversion<JsonConverter<PeerReport>>();
        configurationBuilder.Properties<ValueSet<OriginStream>>().HaveConversion<JsonConverter<ValueSet<OriginStream>>>();
        configurationBuilder.Properties<ValueList<PartedStream>>().HaveConversion<JsonConverter<ValueList<PartedStream>>>();
        configurationBuilder.Properties<ValueList<WaitingChange>>().HaveConversion<JsonConverter<ValueList<WaitingChange>>>();
        configurationBuilder.Properties<ValueList<ChangeId>>().HaveConversion<JsonConverter<ValueList<ChangeId>>>();
        configurationBuilder.Properties<ValueSet<ContentDeleteRecord>>().HaveConversion<JsonConverter<ValueSet<ContentDeleteRecord>>>();
        configurationBuilder.Properties<ValueSet<ProjectDeleteRecord>>().HaveConversion<JsonConverter<ValueSet<ProjectDeleteRecord>>>();
        configurationBuilder.Properties<Enum>().HaveConversion<string>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        SiteLocal(modelBuilder);

        // The log: neither replicated nor site-local; one row per change, unique by coordinates. A
        // stub is marked as one (X-2).
        modelBuilder.Entity<ChangeRow>(e =>
        {
            e.ToTable("Change");
            e.HasKey(c => c.Id);
            e.Property(c => c.OriginSite).HasColumnName("OriginSiteId");
            e.Property(c => c.IsStub).Role(ColumnRole.StubFlag);
            e.HasIndex(c => new { c.OriginSite, c.OriginIncarnation, c.Sequence }).IsUnique();
            e.HasIndex(c => c.EntityType);
        });

        Identity(modelBuilder);
        Portal(modelBuilder);
        Assistant(modelBuilder);
        Derived(modelBuilder);
        Purge(modelBuilder);
    }

    private static void Derived(ModelBuilder modelBuilder)
    {
        // Content-addressed and immutable (G-2, N-2): two creations are one row, whose fields follow
        // the creation that wins (N-3).
        Replicated<ChunkingConfigurationRow>(modelBuilder, "ChunkingConfiguration", c => c.Id, RowIdentity.Derived, e =>
        {
            e.Property(c => c.Id).Role(ColumnRole.Key);
            e.Property(c => c.Tokenizer).Role(ColumnRole.History);
            e.Property(c => c.TargetTokens).Role(ColumnRole.History);
            e.Property(c => c.TokenCap).Role(ColumnRole.History);
            e.Property(c => c.Overlap).Role(ColumnRole.History);
            e.Property(c => c.CreatedAt).Role(ColumnRole.History);
            e.Property(c => c.OriginHlc).Role(ColumnRole.Coordinates);
        });
        Replicated<EmbeddingSpaceRow>(modelBuilder, "EmbeddingSpace", s => s.Id, RowIdentity.Derived, e =>
        {
            e.Property(s => s.Id).Role(ColumnRole.Key);
            e.Property(s => s.Backend).Role(ColumnRole.History);
            e.Property(s => s.ModelIdentity).Role(ColumnRole.History);
            e.Property(s => s.Settings).Role(ColumnRole.History);
            e.Property(s => s.Dimensions).Role(ColumnRole.History);
            e.Property(s => s.ProbeVectors).Role(ColumnRole.History);
            e.Property(s => s.ProbeSiteId).Role(ColumnRole.History);
            e.Property(s => s.OriginHlc).Role(ColumnRole.Coordinates);
        });

        // A generation is immutable once published, but for the origin-wins replacement of G-3, which
        // takes the winning publication's hash, publisher, coordinates, HLC and creation time together.
        Replicated<DerivationGenerationRow>(modelBuilder, "DerivationGeneration", g => g.Id, RowIdentity.Derived, e =>
        {
            e.Property(g => g.Id).Role(ColumnRole.Key);
            e.Property(g => g.Source).Role(ColumnRole.Reference);
            e.Property(g => g.SourceRoot).Role(ColumnRole.Reference);
            e.Property(g => g.ExtractorVersion).Role(ColumnRole.History);
            e.Property(g => g.ChunkerVersion).Role(ColumnRole.History);
            e.Property(g => g.ConfigId).Role(ColumnRole.Reference);
            e.Property(g => g.OutputHash).Role(ColumnRole.History);
            e.Property(g => g.PublishedBySiteId).Role(ColumnRole.History);
            e.Property(g => g.CreatedAt).Role(ColumnRole.History);
            e.Property(g => g.Hlc).Role(ColumnRole.Coordinates);
            e.HasIndex(g => g.Source);
            e.HasIndex(g => g.SourceRoot);
        });

        // Derived rows kept by a site-local predicate (G-6), sharing their set's coordinates (N-3).
        Replicated<ChunkRow>(modelBuilder, "Chunk", c => c.Id, RowIdentity.Derived, e =>
        {
            e.Property(c => c.Id).Role(ColumnRole.Key);
            e.Property(c => c.GenerationId).Role(ColumnRole.Reference);
            e.Property(c => c.Ordinal).Role(ColumnRole.History);
            e.Property(c => c.Text).Role(ColumnRole.History);
            e.Property(c => c.Heading).Role(ColumnRole.History);
            e.Property(c => c.Location).Role(ColumnRole.History);
            e.Property(c => c.TokenCount).Role(ColumnRole.History);
            e.HasIndex(c => c.GenerationId);
        });
        Replicated<EmbeddingRow>(modelBuilder, "Embedding", v => v.Id, RowIdentity.Derived, e =>
        {
            e.Property(v => v.Id).Role(ColumnRole.Key);
            e.Property(v => v.ChunkId).Role(ColumnRole.Reference);
            e.Property(v => v.EmbeddingSpaceId).Role(ColumnRole.Reference);
            e.Property(v => v.GenerationId).Role(ColumnRole.Reference);
            e.Property(v => v.OutputHash).Role(ColumnRole.History);
            e.Property(v => v.Vector).Role(ColumnRole.History);
            e.Property(v => v.Hlc).Role(ColumnRole.Coordinates);
            e.HasIndex(v => v.GenerationId);
        });
    }

    private static void Purge(ModelBuilder modelBuilder)
    {
        // The purge set (X-1): one row per purged entity, keyed by it, merged as X-1 says.
        Replicated<PurgedEntityRow>(modelBuilder, "PurgedEntity", p => p.EntityId, RowIdentity.KeyedByOwner, e =>
        {
            e.Property(p => p.EntityId).Role(ColumnRole.Key);
            e.Property(p => p.EntityType).Role(ColumnRole.History);
            e.Property(p => p.Reason).Role(ColumnRole.Register);
            e.Property(p => p.PurgedHlc).Role(ColumnRole.Register);
            e.Property(p => p.ActorId).Role(ColumnRole.Reference);
            e.Property(p => p.Expunged).Role(ColumnRole.Register);
            e.Property(p => p.ExpungeReason).Role(ColumnRole.Register);
            e.Property(p => p.ExpungeActorId).Role(ColumnRole.Reference);
            e.Property(p => p.ExpungeHlc).Role(ColumnRole.Register);
            e.Property(p => p.StubOwner).Role(ColumnRole.Reference);
            e.Property(p => p.StubParent).Role(ColumnRole.Reference);
            e.Property(p => p.StubMergedFrom).Role(ColumnRole.Reference);
            e.Property(p => p.StubHlc).Role(ColumnRole.History);
            e.Property(p => p.StubOriginSite).HasColumnName("StubOriginSiteId").Role(ColumnRole.Coordinates);
            e.Property(p => p.StubOriginIncarnation).Role(ColumnRole.Coordinates);
            e.Property(p => p.StubOriginSequence).Role(ColumnRole.Coordinates);
        });
    }

    private static void SiteLocal(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SiteCounter>(e =>
        {
            e.ToTable("SiteCounter");
            e.HasKey(c => c.Site);
            e.Property(c => c.Site).HasColumnName("SiteId");
        });
        modelBuilder.Entity<SiteStateRow>(e =>
        {
            e.ToTable("SiteState");
            e.HasKey(s => s.Site);
            e.Property(s => s.Site).HasColumnName("SiteId");
        });
        modelBuilder.Entity<ReplicationPeerRow>(e =>
        {
            e.ToTable("ReplicationPeer");
            e.HasKey(p => p.Site);
            e.Property(p => p.Site).HasColumnName("SiteId");
        });
        modelBuilder.Entity<ReplicationCursorRow>(e =>
        {
            e.ToTable("ReplicationCursor");
            e.HasKey(c => new { c.OriginSite, c.OriginIncarnation });
            e.Property(c => c.OriginSite).HasColumnName("OriginSiteId");
        });
        modelBuilder.Entity<BufferedChangeRow>(e =>
        {
            e.ToTable("BufferedChange");
            e.HasKey(b => b.ChangeId);
            e.Property(b => b.OriginSite).HasColumnName("OriginSiteId");
            e.HasIndex(b => new { b.OriginSite, b.OriginIncarnation, b.Sequence });
        });
        modelBuilder.Entity<BufferedDependencyRow>(e =>
        {
            e.ToTable("BufferedDependency");
            e.HasKey(d => new { d.ChangeId, d.Dependency });
            e.HasIndex(d => d.Dependency);
        });
        modelBuilder.Entity<PendingIncarnationsRow>(e =>
        {
            e.ToTable("PendingIncarnations");
            e.HasKey(p => new { p.Site, p.Number });
            e.Property(p => p.Number).ValueGeneratedNever();
            e.Property(p => p.Site).HasColumnName("SiteId");
        });
        modelBuilder.Entity<RejectedChangeRow>(e =>
        {
            e.ToTable("RejectedChange");
            e.HasKey(r => r.ChangeId);
            e.Property(r => r.OriginSite).HasColumnName("OriginSiteId");
        });
        modelBuilder.Entity<RowRemovalRow>(e =>
        {
            e.ToTable("RowRemoval");
            e.HasKey(r => r.Number);
            e.Property(r => r.Number).ValueGeneratedNever();
            e.Ignore(r => r.KeptStub);
            e.HasIndex(r => r.Row);
        });

        // When this site stored each delete record and audit event, kept apart from the change row
        // that carried it (K-2), so that ages are measured once that row is pruned (K-1).
        modelBuilder.Entity<ReceiptRow>(e =>
        {
            e.ToTable("Receipt");
            e.HasKey(r => new { r.Kind, r.Key });

            // Retention reads the activity events past their period, without the administrative ones.
            e.HasIndex(r => new { r.Kind, r.AuditClass, r.StoredAt });
        });
        modelBuilder.Entity<ChangeLogStartRow>(e =>
        {
            e.ToTable("ChangeLogStart");
            e.HasKey(s => new { s.OriginSite, s.OriginIncarnation });
            e.Property(s => s.OriginSite).HasColumnName("OriginSiteId");
        });
        SignIn(modelBuilder);
        FilesAndJobs(modelBuilder);
        Indexes(modelBuilder);

        // Derived data as one site keeps it (R-7, G-6, G-7).
        modelBuilder.Entity<GenerationStoreRow>(e =>
        {
            e.ToTable("GenerationStore");
            e.HasKey(g => g.GenerationId);

            // No index on Source: no statement reads this table by its source (P0-19, part 3), and every
            // write of it would keep one up to date. A later query that needs it declares it with that query.
        });
        modelBuilder.Entity<EmbeddingSpaceStateRow>(e =>
        {
            e.ToTable("SiteEmbeddingSpaceState");
            e.HasKey(s => s.SpaceId);
        });
        modelBuilder.Entity<DueEmbeddingRow>(e =>
        {
            e.ToTable("DueEmbedding");
            e.HasKey(d => new { d.Source, d.SpaceId });
        });
    }

    /// <summary>The sessions open at this site, and the state of signing in to each local account here (R-6).</summary>
    private static void SignIn(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SessionRow>(e =>
        {
            e.ToTable("Session");
            e.HasKey(s => s.Id);
            e.HasIndex(s => s.SecretHash).IsUnique();
            e.HasIndex(s => s.PrincipalId);
        });
        modelBuilder.Entity<LocalLoginStateRow>(e =>
        {
            e.ToTable("LocalLoginState");
            e.HasKey(s => s.PrincipalId);
        });
    }

    /// <summary>The index over the blob store with what pins a blob (K-5), the backups, and the work queue.</summary>
    private static void FilesAndJobs(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<BlobRow>(e =>
        {
            e.ToTable("Blob");
            e.HasKey(b => b.Hash);
        });
        modelBuilder.Entity<BlobPinRow>(e =>
        {
            e.ToTable("BlobPin");
            e.HasKey(p => new { p.OwnerKind, p.OwnerId, p.BlobHash });
            e.HasIndex(p => p.BlobHash);
        });
        modelBuilder.Entity<BackupRecordRow>(e =>
        {
            e.ToTable("BackupRecord");
            e.HasKey(b => b.Id);
        });
        modelBuilder.Entity<JobRow>(e =>
        {
            e.ToTable("Job");
            e.HasKey(j => j.Id);
            e.HasIndex(j => new { j.Status, j.RunAfterRunTime });
        });
    }

    /// <summary>The ingestion of each source, and the feed the in-memory indexes read.</summary>
    private static void Indexes(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<IngestionStateRow>(e =>
        {
            e.ToTable("IngestionState");
            e.HasKey(s => s.Source);
        });
        modelBuilder.Entity<IndexChangeRow>(e =>
        {
            e.ToTable("IndexChange");
            e.HasKey(c => c.Sequence);
            e.Property(c => c.Sequence).ValueGeneratedNever();
        });
        modelBuilder.Entity<IndexCursorRow>(e =>
        {
            e.ToTable("IndexCursor");
            e.HasKey(c => c.Consumer);
        });
    }

    private static void Identity(ModelBuilder modelBuilder)
    {
        Replicated<SiteRow>(modelBuilder, "Site", s => s.Id, RowIdentity.KeyedByOwner, e =>
        {
            e.Property(s => s.Id).Role(ColumnRole.Key);
            e.Property(s => s.Name).Role(ColumnRole.Register);
            e.Property(s => s.CreatedAt).Role(ColumnRole.History);
            e.Property(s => s.CurrentIncarnation).Role(ColumnRole.Register);
            e.Property(s => s.CurrentIncarnationHlc).Role(ColumnRole.Register);
            e.Property(s => s.RetiredIncarnations).Role(ColumnRole.GrowOnlySet);
            e.Property(s => s.ServedEmbeddingSpaces).Role(ColumnRole.SiteFact);
            e.Property(s => s.FieldHlcs).Role(ColumnRole.FieldClocks);
            e.Property(s => s.UpdatedHlc).Role(ColumnRole.FieldClocks);
            e.Property(s => s.OriginHlc).Role(ColumnRole.Coordinates);
        });
        Replicated<PrincipalRow>(modelBuilder, "Principal", p => p.Id, RowIdentity.Derived, e =>
        {
            e.Property(p => p.Id).Role(ColumnRole.Key);
            e.Property(p => p.Kind).Role(ColumnRole.History);
            e.Property(p => p.DisplayName).Role(ColumnRole.Register);
            e.Property(p => p.IdentityProvider).Role(ColumnRole.History);
            e.Property(p => p.Realm).Role(ColumnRole.History);
            e.Property(p => p.ExternalId).Role(ColumnRole.History);
            e.Property(p => p.IsDisabled).Role(ColumnRole.Register);
            e.Property(p => p.FieldHlcs).Role(ColumnRole.FieldClocks);
            e.Property(p => p.UpdatedHlc).Role(ColumnRole.FieldClocks);
            e.Property(p => p.OriginHlc).Role(ColumnRole.Coordinates);
        });
        Replicated<LocalCredentialRow>(modelBuilder, "LocalCredential", c => c.PrincipalId, RowIdentity.KeyedByOwner, e =>
        {
            e.Property(c => c.PrincipalId).Role(ColumnRole.Key);
            e.Property(c => c.SignInName).Role(ColumnRole.Register);
            e.Property(c => c.PasswordHash).Role(ColumnRole.Register);
            e.Property(c => c.IsEnabled).Role(ColumnRole.Register);
            e.Property(c => c.IsBreakGlass).Role(ColumnRole.Register);
            e.Property(c => c.MustChangePassword).Role(ColumnRole.Register);
            e.Property(c => c.FieldHlcs).Role(ColumnRole.FieldClocks);
            e.Property(c => c.UpdatedHlc).Role(ColumnRole.FieldClocks);
            e.Property(c => c.OriginHlc).Role(ColumnRole.Coordinates);

            // Not unique: two sites apart can give one name to two accounts, and whose it is is computed (P-10).
            e.HasIndex(c => c.SignInName);
        });
        Replicated<RoleAssignmentRow>(modelBuilder, "RoleAssignment", r => r.Id, RowIdentity.Derived, e =>
        {
            e.Relation(new RelationModel(
                [nameof(RoleAssignmentRow.SubjectKind), nameof(RoleAssignmentRow.SubjectId), nameof(RoleAssignmentRow.SystemRole)],
                nameof(RoleAssignmentRow.IsRevoked),
                "true"));
            e.Property(r => r.Id).Role(ColumnRole.Key);
            e.Property(r => r.SubjectKind).Role(ColumnRole.History);
            e.Property(r => r.SubjectId).Role(ColumnRole.Reference);
            e.Property(r => r.SystemRole).Role(ColumnRole.History);
            e.Property(r => r.IsRevoked).Role(ColumnRole.Register);
            e.Property(r => r.UpdatedHlc).Role(ColumnRole.Register);
            e.Property(r => r.OriginHlc).Role(ColumnRole.Coordinates);
        });
        Replicated<LocalGroupMembershipRow>(modelBuilder, "LocalGroupMembership", m => m.Id, RowIdentity.Derived, e =>
        {
            e.Relation(new RelationModel(
                [nameof(LocalGroupMembershipRow.GroupId), nameof(LocalGroupMembershipRow.MemberId)],
                nameof(LocalGroupMembershipRow.IsMember),
                "false"));
            e.Property(m => m.Id).Role(ColumnRole.Key);
            e.Property(m => m.GroupId).Role(ColumnRole.Reference);
            e.Property(m => m.MemberId).Role(ColumnRole.Reference);
            e.Property(m => m.IsMember).Role(ColumnRole.Register);
            e.Property(m => m.UpdatedHlc).Role(ColumnRole.Register);
            e.Property(m => m.OriginHlc).Role(ColumnRole.Coordinates);
        });
        Replicated<AuditEventRow>(modelBuilder, "AuditEvent", a => a.Id, RowIdentity.Random, e =>
        {
            e.Property(a => a.Id).Role(ColumnRole.Key);
            e.Property(a => a.Hlc).Role(ColumnRole.History);
            e.Property(a => a.CreatedAt).Role(ColumnRole.History);
            e.Property(a => a.Class).Role(ColumnRole.History);
            e.Property(a => a.SiteId).Role(ColumnRole.History);
            e.Property(a => a.ActorId).Role(ColumnRole.Reference);
            e.Property(a => a.Action).Role(ColumnRole.History);
            e.Property(a => a.TargetType).Role(ColumnRole.History);
            e.Property(a => a.TargetId).Role(ColumnRole.Reference);
            e.Property(a => a.Details).Role(ColumnRole.History);
            e.HasIndex(a => a.Action);
        });
        Replicated<GlobalSettingRow>(modelBuilder, "GlobalSetting", s => s.Id, RowIdentity.Derived, e =>
        {
            e.Property(s => s.Id).Role(ColumnRole.Key);
            e.Property(s => s.Key).Role(ColumnRole.History);
            e.Property(s => s.Value).Role(ColumnRole.Register);
            e.Property(s => s.UpdatedHlc).Role(ColumnRole.Register);
            e.Property(s => s.OriginHlc).Role(ColumnRole.Coordinates);
        });
    }

    private static void Portal(ModelBuilder modelBuilder)
    {
        Replicated<ProjectRow>(modelBuilder, "Project", p => p.Id, RowIdentity.Random, e =>
        {
            e.Property(p => p.Id).Role(ColumnRole.Key);
            e.Property(p => p.RequestedKey).Role(ColumnRole.Register);
            e.Property(p => p.Name).Role(ColumnRole.Register);
            e.Property(p => p.Description).Role(ColumnRole.Register);
            e.Property(p => p.Visibility).Role(ColumnRole.Register);
            e.Property(p => p.IsArchived).Role(ColumnRole.Register);
            e.Property(p => p.FieldHlcs).Role(ColumnRole.FieldClocks);
            e.Property(p => p.UpdatedHlc).Role(ColumnRole.FieldClocks);
            e.Property(p => p.Deletes).Role(ColumnRole.GrowOnlySet);
            e.Property(p => p.RestoreHlc).Role(ColumnRole.Register);
            e.Projected<string?>(ProjectedColumns.Key);
            e.Projected<bool>(ProjectedColumns.IsDeleted);
            e.Projected<bool>(ProjectedColumns.HasUnseenContent);
        });
        Replicated<ProjectMembershipRow>(modelBuilder, "ProjectMembership", m => m.Id, RowIdentity.Derived, e =>
        {
            e.Relation(new RelationModel(
                [nameof(ProjectMembershipRow.ProjectId), nameof(ProjectMembershipRow.PrincipalId)],
                nameof(ProjectMembershipRow.Role),
                nameof(ProjectRole.None)));
            e.Property(m => m.Id).Role(ColumnRole.Key);
            e.Property(m => m.ProjectId).Role(ColumnRole.Reference);
            e.Property(m => m.PrincipalId).Role(ColumnRole.Reference);
            e.Property(m => m.Role).Role(ColumnRole.Register);
            e.Property(m => m.UpdatedHlc).Role(ColumnRole.Register);
            e.Property(m => m.OriginHlc).Role(ColumnRole.Coordinates);
            e.HasIndex(m => m.ProjectId);
        });
        Replicated<PageRow>(modelBuilder, "Page", p => p.Id, RowIdentity.Random, e =>
        {
            e.Ignore(p => p.ProjectIdOrigin);
            e.Property(p => p.Id).Role(ColumnRole.Key);
            e.Property(p => p.ProjectId).Role(ColumnRole.Register);
            e.Property(p => p.ProjectIdOriginSite).HasColumnName("ProjectIdOriginSiteId").Role(ColumnRole.Coordinates);
            e.Property(p => p.ProjectIdOriginIncarnation).Role(ColumnRole.Coordinates);
            e.Property(p => p.ProjectIdOriginSequence).Role(ColumnRole.Coordinates);
            e.Property(p => p.RequestedParentId).Role(ColumnRole.Register);
            e.Property(p => p.Title).Role(ColumnRole.Register);
            e.Property(p => p.Position).Role(ColumnRole.Register);
            e.Property(p => p.FieldHlcs).Role(ColumnRole.FieldClocks);
            e.Property(p => p.UpdatedHlc).Role(ColumnRole.FieldClocks);
            e.Property(p => p.Deletes).Role(ColumnRole.GrowOnlySet);
            e.Property(p => p.RestoreHlc).Role(ColumnRole.Register);
            e.Projected<EntityId?>(ProjectedColumns.ParentPageId);
            e.Projected<bool>(ProjectedColumns.IsDisplaced);
            e.Projected<bool>(ProjectedColumns.IsDeleted);
            e.Projected<bool>(ProjectedColumns.IsDeleteConflicted);
            e.HasIndex(p => p.ProjectId);
        });
        Replicated<PageRevisionRow>(modelBuilder, "PageRevision", r => r.Id, RowIdentity.Random, e =>
        {
            e.Property(r => r.Id).Role(ColumnRole.Key);
            e.Property(r => r.PageId).Role(ColumnRole.Reference);
            e.Property(r => r.ParentRevisionId).Role(ColumnRole.Reference);
            e.Property(r => r.MergedFromRevisionIds).Role(ColumnRole.Reference);
            e.Property(r => r.AuthorId).Role(ColumnRole.Reference);
            e.Property(r => r.CreatedAt).Role(ColumnRole.History);
            e.Property(r => r.Hlc).Role(ColumnRole.History);
            e.Property(r => r.Markdown).Role(ColumnRole.History);
            e.Property(r => r.Summary).Role(ColumnRole.History);
            e.Property(r => r.IsStub).Role(ColumnRole.StubFlag);
            e.HasIndex(r => r.PageId);
        });
        Replicated<DocumentRow>(modelBuilder, "Document", d => d.Id, RowIdentity.Random, e =>
        {
            e.Ignore(d => d.ProjectIdOrigin);
            e.Property(d => d.Id).Role(ColumnRole.Key);
            e.Property(d => d.ProjectId).Role(ColumnRole.Register);
            e.Property(d => d.ProjectIdOriginSite).HasColumnName("ProjectIdOriginSiteId").Role(ColumnRole.Coordinates);
            e.Property(d => d.ProjectIdOriginIncarnation).Role(ColumnRole.Coordinates);
            e.Property(d => d.ProjectIdOriginSequence).Role(ColumnRole.Coordinates);
            e.Property(d => d.FolderPath).Role(ColumnRole.Register);
            e.Property(d => d.Title).Role(ColumnRole.Register);
            e.Property(d => d.FieldHlcs).Role(ColumnRole.FieldClocks);
            e.Property(d => d.UpdatedHlc).Role(ColumnRole.FieldClocks);
            e.Property(d => d.Deletes).Role(ColumnRole.GrowOnlySet);
            e.Property(d => d.RestoreHlc).Role(ColumnRole.Register);
            e.Projected<bool>(ProjectedColumns.IsDeleted);
            e.Projected<bool>(ProjectedColumns.IsDeleteConflicted);
            e.HasIndex(d => d.ProjectId);
        });
        Replicated<DocumentVersionRow>(modelBuilder, "DocumentVersion", v => v.Id, RowIdentity.Random, e =>
        {
            e.Property(v => v.Id).Role(ColumnRole.Key);
            e.Property(v => v.DocumentId).Role(ColumnRole.Reference);
            e.Property(v => v.ParentVersionId).Role(ColumnRole.Reference);
            e.Property(v => v.MergedFromVersionIds).Role(ColumnRole.Reference);
            e.Property(v => v.BlobHash).Role(ColumnRole.History);
            e.Property(v => v.FileName).Role(ColumnRole.History);
            e.Property(v => v.MediaType).Role(ColumnRole.History);
            e.Property(v => v.SizeBytes).Role(ColumnRole.History);
            e.Property(v => v.Comment).Role(ColumnRole.History);
            e.Property(v => v.UploaderId).Role(ColumnRole.Reference);
            e.Property(v => v.CreatedAt).Role(ColumnRole.History);
            e.Property(v => v.Hlc).Role(ColumnRole.History);
            e.Property(v => v.IsStub).Role(ColumnRole.StubFlag);
            e.HasIndex(v => v.DocumentId);
        });
        Replicated<AttachmentRow>(modelBuilder, "Attachment", a => a.Id, RowIdentity.Random, e =>
        {
            e.Ignore(a => a.DeletedOrigin);
            e.Property(a => a.Id).Role(ColumnRole.Key);
            e.Property(a => a.PageId).Role(ColumnRole.Reference);
            e.Property(a => a.BlobHash).Role(ColumnRole.History);
            e.Property(a => a.FileName).Role(ColumnRole.History);
            e.Property(a => a.MediaType).Role(ColumnRole.History);
            e.Property(a => a.SizeBytes).Role(ColumnRole.History);
            e.Property(a => a.DeletedHlc).Role(ColumnRole.Register);
            e.Property(a => a.DeletedOriginSite).HasColumnName("DeletedOriginSiteId").Role(ColumnRole.Coordinates);
            e.Property(a => a.DeletedOriginIncarnation).Role(ColumnRole.Coordinates);
            e.Property(a => a.DeletedOriginSequence).Role(ColumnRole.Coordinates);
            e.Property(a => a.DeletedCreatedAt).Role(ColumnRole.Register);
            e.Property(a => a.RestoreHlc).Role(ColumnRole.Register);
            e.HasIndex(a => a.PageId);
        });
        Replicated<LabelRow>(modelBuilder, "Label", l => l.Id, RowIdentity.Derived, e =>
        {
            e.Property(l => l.Id).Role(ColumnRole.Key);
            e.Property(l => l.Name).Role(ColumnRole.History);
            e.Property(l => l.OriginHlc).Role(ColumnRole.Coordinates);
        });
        Replicated<LabelAssignmentRow>(modelBuilder, "LabelAssignment", a => a.Id, RowIdentity.Derived, e =>
        {
            e.Relation(new RelationModel(
                [nameof(LabelAssignmentRow.LabelId), nameof(LabelAssignmentRow.Target)],
                nameof(LabelAssignmentRow.IsAssigned),
                "false"));
            e.Property(a => a.Id).Role(ColumnRole.Key);
            e.Property(a => a.LabelId).Role(ColumnRole.Reference);
            e.Property(a => a.Target).Role(ColumnRole.Reference);
            e.Property(a => a.IsAssigned).Role(ColumnRole.Register);
            e.Property(a => a.UpdatedHlc).Role(ColumnRole.Register);
            e.Property(a => a.OriginHlc).Role(ColumnRole.Coordinates);
            e.HasIndex(a => a.Target);
        });
    }

    private static void Assistant(ModelBuilder modelBuilder)
    {
        Replicated<ModelProfileRow>(modelBuilder, "ModelProfile", p => p.Id, RowIdentity.Random, e =>
        {
            e.Property(p => p.Id).Role(ColumnRole.Key);
            e.Property(p => p.Name).Role(ColumnRole.History);
            e.Property(p => p.Role).Role(ColumnRole.History);
            e.Property(p => p.Backend).Role(ColumnRole.History);
            e.Property(p => p.ModelIdentity).Role(ColumnRole.History);
            e.Property(p => p.EmbeddingSpaceId).Role(ColumnRole.Reference);
            e.Property(p => p.IsRetired).Role(ColumnRole.Register);
            e.Property(p => p.IdentityVerified).Role(ColumnRole.Register);
            e.Property(p => p.FieldHlcs).Role(ColumnRole.FieldClocks);
            e.Property(p => p.UpdatedHlc).Role(ColumnRole.FieldClocks);
        });
        Replicated<ProjectModelPolicyRow>(modelBuilder, "ProjectModelPolicy", p => p.ProjectId, RowIdentity.KeyedByOwner, e =>
        {
            e.Property(p => p.ProjectId).Role(ColumnRole.Key);
            e.Property(p => p.IsRestricted).Role(ColumnRole.Register);
            e.Property(p => p.DefaultProfileId).Role(ColumnRole.Register);
            e.Property(p => p.FieldHlcs).Role(ColumnRole.FieldClocks);
            e.Property(p => p.UpdatedHlc).Role(ColumnRole.FieldClocks);
            e.Property(p => p.OriginHlc).Role(ColumnRole.Coordinates);
        });
        Replicated<ProjectModelPolicyEntryRow>(modelBuilder, "ProjectModelPolicyEntry", p => p.Id, RowIdentity.Derived, e =>
        {
            e.Relation(new RelationModel(
                [nameof(ProjectModelPolicyEntryRow.ProjectId), nameof(ProjectModelPolicyEntryRow.ProfileId)],
                nameof(ProjectModelPolicyEntryRow.IsAllowed),
                "false"));
            e.Property(p => p.Id).Role(ColumnRole.Key);
            e.Property(p => p.ProjectId).Role(ColumnRole.Reference);
            e.Property(p => p.ProfileId).Role(ColumnRole.Reference);
            e.Property(p => p.IsAllowed).Role(ColumnRole.Register);
            e.Property(p => p.UpdatedHlc).Role(ColumnRole.Register);
            e.Property(p => p.OriginHlc).Role(ColumnRole.Coordinates);
            e.HasIndex(p => p.ProjectId);
        });
        Replicated<ModelProfileAccessRow>(modelBuilder, "ModelProfileAccess", a => a.ProfileId, RowIdentity.KeyedByOwner, e =>
        {
            e.Property(a => a.ProfileId).Role(ColumnRole.Key);
            e.Property(a => a.IsRestricted).Role(ColumnRole.Register);
            e.Property(a => a.UpdatedHlc).Role(ColumnRole.Register);
            e.Property(a => a.OriginHlc).Role(ColumnRole.Coordinates);
        });
        Replicated<ModelProfileAccessEntryRow>(modelBuilder, "ModelProfileAccessEntry", a => a.Id, RowIdentity.Derived, e =>
        {
            e.Relation(new RelationModel(
                [nameof(ModelProfileAccessEntryRow.ProfileId), nameof(ModelProfileAccessEntryRow.PrincipalId)],
                nameof(ModelProfileAccessEntryRow.IsAllowed),
                "false"));
            e.Property(a => a.Id).Role(ColumnRole.Key);
            e.Property(a => a.ProfileId).Role(ColumnRole.Reference);
            e.Property(a => a.PrincipalId).Role(ColumnRole.Reference);
            e.Property(a => a.IsAllowed).Role(ColumnRole.Register);
            e.Property(a => a.UpdatedHlc).Role(ColumnRole.Register);
            e.Property(a => a.OriginHlc).Role(ColumnRole.Coordinates);
        });
        Replicated<ConversationRow>(modelBuilder, "Conversation", c => c.Id, RowIdentity.Random, e =>
        {
            e.Property(c => c.Id).Role(ColumnRole.Key);
            e.Property(c => c.OwnerId).Role(ColumnRole.Reference);
            e.Property(c => c.Kind).Role(ColumnRole.History);
            e.Property(c => c.Title).Role(ColumnRole.Register);
            e.Property(c => c.ProjectScope).Role(ColumnRole.ListRegister);
            e.Property(c => c.CreatedAt).Role(ColumnRole.History);
            e.Property(c => c.CreatedHlc).Role(ColumnRole.History);
            e.Property(c => c.FieldHlcs).Role(ColumnRole.FieldClocks);
            e.Property(c => c.UpdatedHlc).Role(ColumnRole.FieldClocks);
            e.HasIndex(c => c.OwnerId);
        });

        // A message is history (R-5), changed only as a purge defines: its citations' quoted text
        // blanked (X-5), and the whole message redacted by an expunge (X-7), which IsRedacted marks.
        Replicated<MessageRow>(modelBuilder, "Message", m => m.Id, RowIdentity.Random, e =>
        {
            e.Property(m => m.Id).Role(ColumnRole.Key);
            e.Property(m => m.ConversationId).Role(ColumnRole.Reference);
            e.Property(m => m.Role).Role(ColumnRole.History);
            e.Property(m => m.Content).Role(ColumnRole.History);
            e.Property(m => m.IsRedacted).Role(ColumnRole.History);
            e.Property(m => m.CreatedAt).Role(ColumnRole.History);
            e.Property(m => m.Hlc).Role(ColumnRole.History);
            e.Property(m => m.AuthorId).Role(ColumnRole.Reference);
            e.Property(m => m.ModelProfileId).Role(ColumnRole.Reference);
            e.Property(m => m.InReplyToId).Role(ColumnRole.Reference);
            e.Property(m => m.Outcome).Role(ColumnRole.History);
            e.Property(m => m.PromptSources).Role(ColumnRole.History);
            e.Property(m => m.Citations).Role(ColumnRole.History);
            e.HasIndex(m => m.ConversationId);
        });
    }

    /// <summary>
    /// A replicated table: its key, how its rows are identified, its origin coordinates as three
    /// columns (N-3), and the roles of its other columns, which <paramref name="configure"/> declares.
    /// </summary>
    private static void Replicated<T>(
        ModelBuilder modelBuilder, string table, Expression<Func<T, object?>> key, RowIdentity identity, Action<EntityTypeBuilder<T>> configure)
        where T : ReplicatedRow
    {
        EntityTypeBuilder<T> e = modelBuilder.Entity<T>();
        e.ToTable(table);
        e.HasKey(key);
        e.Ignore(r => r.Origin);
        e.HasAnnotation(SiteModel.ReplicatedAnnotation, true);
        e.HasAnnotation(SiteModel.IdentityAnnotation, identity);
        e.Property(r => r.OriginSite).HasColumnName("OriginSiteId").Role(ColumnRole.Coordinates);
        e.Property(r => r.OriginIncarnation).Role(ColumnRole.Coordinates);
        e.Property(r => r.OriginSequence).Role(ColumnRole.Coordinates);
        configure(e);
    }

    /// <summary>Adds a record of removal, numbered in order, for every replicated row deleted in this save.</summary>
    private void RecordRemovals(long? highest)
    {
        var next = highest ?? 0;
        foreach (var entry in ChangeTracker.Entries<ReplicatedRow>().Where(e => e.State == EntityState.Deleted).ToList())
        {
            var (cause, purged) = _declaredRemovals.TryGetValue(entry.Entity, out var declared) ? declared : (RemovalCause.Other, null);
            var (owner, stub) = RowRemovalRow.KeptOf(entry.Entity);
            Add(new RowRemovalRow
            {
                Number = ++next,
                Table = entry.Metadata.GetTableName() ?? entry.Metadata.ClrType.Name,
                Row = entry.Entity.Entity,
                Cause = cause,
                PurgedEntity = purged,
                Owner = owner,
                Stub = stub,
            });
        }

        _declaredRemovals.Clear();
    }
}

/// <summary>
/// The names of the projected columns (P-1): shadow properties of the replicated tables, so that no
/// row record a rule reads or writes has them as members. Only the projection port reads and
/// writes them (<see cref="SiteDataAccess"/>).
/// </summary>
internal static class ProjectedColumns
{
    public const string ParentPageId = nameof(ParentPageId);
    public const string IsDisplaced = nameof(IsDisplaced);
    public const string IsDeleted = nameof(IsDeleted);
    public const string IsDeleteConflicted = nameof(IsDeleteConflicted);
    public const string Key = nameof(Key);
    public const string HasUnseenContent = nameof(HasUnseenContent);
}

/// <summary>Declaring the role of a column of a replicated table where it is mapped.</summary>
internal static class ColumnRoles
{
    public static PropertyBuilder<T> Role<T>(this PropertyBuilder<T> property, ColumnRole role, bool grants = false)
    {
        ArgumentNullException.ThrowIfNull(property);
        property.HasAnnotation(SiteModel.RoleAnnotation, role);
        return grants ? property.HasAnnotation(SiteModel.GrantsAnnotation, true) : property;
    }

    /// <summary>A projected column (P-1): a shadow property with the role of a projection.</summary>
    public static PropertyBuilder<TValue> Projected<TValue>(this EntityTypeBuilder entity, string name)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return entity.Property<TValue>(name).Role(ColumnRole.Projection);
    }

    public static EntityTypeBuilder<T> Relation<T>(this EntityTypeBuilder<T> entity, RelationModel relation)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        return entity.HasAnnotation(SiteModel.RelationAnnotation, relation);
    }
}
