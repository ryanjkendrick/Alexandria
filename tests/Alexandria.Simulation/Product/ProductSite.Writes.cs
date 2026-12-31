using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Alexandria.Replication.Sites;
using Stored = Alexandria.Core.Storage;

namespace Alexandria.Simulation.Product;

// The writes: every SiteWrite of the contract mapped to the product's domain handler, its outcome
// mapped back. A write of a later package names that package.
public sealed partial class ProductSiteHost
{
    public async Task<WriteOutcome<T>> Write<T>(SiteWrite<T> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        var actor = write.Actor;
        object outcome = write switch
        {
            CreateProject c => Map(await _site.CreateProject(actor, c.RequestedKey, c.Name), r => r),
            UpdateProject u => Map(
                await _site.UpdateProject(actor, u.Project.Id, new ProjectEdit(F(u.RequestedKey), F(u.Name), F(u.Visibility, v => To<Stored.ProjectVisibility>(v)), F(u.IsArchived))),
                Nothing),
            CreatePage c => Map(
                await _site.CreatePage(actor, c.Project.Id, c.Title, c.Text, c.RequestedParent?.Id, c.Position),
                r => new PageCreated(r.Page, r.Revision)),
            UpdatePage u => Map(await _site.UpdatePage(actor, u.Page.Id, new PageEdit(F(u.Title), F(u.Position), Id(u.RequestedParent))), Nothing),
            Move m => Map(await _site.Move(actor, m.Target, m.Project.Id, m.RequestedParent?.Id, m.WithDescendants), Nothing),
            AddRevision a when a.Target.Kind == EntityKind.Document => Map(
                await _site.AddVersion(
                    actor,
                    a.Target,
                    a.Parent.Id,
                    new ValueSet<EntityId>(a.MergedFrom.Select(m => m.Id)),
                    a.FileName,
                    ProductSlice.FileOf(a.Content, a.MediaType),
                    a.Comment,
                    a.ThroughEditor),
                r => r),
            AddRevision a => Map(
                await _site.AddRevision(actor, a.Target, a.Parent.Id, new ValueSet<EntityId>(a.MergedFrom.Select(m => m.Id)), a.Content, a.Summary, a.ThroughEditor),
                r => r),
            Delete d => Map(await _site.Delete(actor, d.Target), Nothing),
            Restore r => Map(await _site.Restore(actor, r.Target), Nothing),
            CreateDocument c => Map(
                await _site.CreateDocument(actor, c.Project.Id, c.Title, c.FileName, ProductSlice.FileOf(c.Content, c.MediaType), c.FolderPath, c.Comment),
                r => new DocumentCreated(r.Document, r.Version)),
            UpdateDocument u => Map(await _site.UpdateDocument(actor, u.Document.Id, F(u.Title), F(u.FolderPath)), Nothing),
            AddAttachment a => Map(await _site.AddAttachment(actor, a.Page.Id, a.FileName, ProductSlice.FileOf(a.Content, a.MediaType)), r => r),
            CreateLabel l => Map(await _site.CreateLabel(actor, l.Name), r => r),
            CreatePrincipal p => Map(await _site.CreatePrincipal(actor, RequestOf(p.Principal)), r => r),
            UpdatePrincipal u => Map(await _site.UpdatePrincipal(actor, u.Principal.Id, F(u.DisplayName), F(u.IsDisabled)), Nothing),
            SetCredential s => Map(
                await _site.SetCredential(
                    actor, s.Principal.Id, new CredentialEdit(F(s.Password), F(s.IsEnabled), F(s.IsBreakGlass), F(s.MustChangePassword), F(s.SignInName))),
                Nothing),
            SetMember s => Map(await _site.SetMember(actor, RequestOf(s.Relation)), r => r),
            CreateModelProfile c => Map(
                await _site.CreateModelProfile(
                    actor,
                    new ProfileRequest(
                        c.Profile.Name,
                        To<Stored.ModelRole>(c.Profile.Role),
                        To<Stored.ModelBackend>(c.Profile.Backend),
                        c.Profile.ModelIdentity,
                        c.Profile.EmbeddingSpace?.Id,
                        c.Profile.IdentityVerified)),
                r => r),
            UpdateModelProfile u => Map(await _site.UpdateModelProfile(actor, u.Profile.Id, F(u.IsRetired), F(u.IdentityVerified)), Nothing),
            SetPolicy { Policy: Policy.ProjectModelPolicy p } => Map(
                await _site.SetProjectPolicy(actor, p.Project.Id, F(p.IsRestricted), Id(p.DefaultProfile)),
                Nothing),
            SetPolicy { Policy: Policy.ModelProfileAccess a } => Map(await _site.SetProfileAccess(actor, a.Profile.Id, a.IsRestricted), Nothing),
            WriteAuditEvent e => Map(await _site.WriteAuditEvent(actor, To<Stored.AuditClass>(e.Class), e.Action, e.Target), r => r),
            CreateConversation c => Map(
                await _site.CreateConversation(
                    actor,
                    To<Stored.ConversationKind>(c.Kind),
                    c.Title,
                    c.ProjectScope is { } scope ? new ValueList<EntityId>(scope.Select(p => p.Id)) : null),
                r => r),
            AddMessage m => Map(await _site.AddMessage(actor, RequestOf(m)), r => r),
            SetGlobalSetting g => Map(await _site.SetGlobalSetting(actor, g.Key, g.Value), Nothing),
            CreateChunkingConfiguration c => Map(
                await _site.CreateChunkingConfiguration(
                    actor, new ChunkingSettingsRequest(c.Settings.Tokenizer, c.Settings.TargetTokens, c.Settings.TokenCap, c.Settings.Overlap)),
                r => r),
            CreateEmbeddingSpace c => Map(
                await _site.CreateEmbeddingSpace(
                    actor,
                    new EmbeddingSpaceRequest(To<Stored.ModelBackend>(c.Space.Backend), c.Space.ModelIdentity, c.Space.Settings, c.Space.Dimensions),
                    ProbesOf(c.Space)),
                r => r),
            SetEmbeddingRole r => Map(await _site.SetEmbeddingRole(actor, r.Space.Id, r.Profile.Id, To<Stored.EmbeddingSpaceRole>(r.Role)), Nothing),
            PublishGeneration p => Map(
                await _site.PublishGeneration(actor, p.Source, p.Root, p.ExtractorVersion, p.ChunkerVersion, p.Configuration.Id, [.. p.Chunks]),
                r => new GenerationPublished(r.Generation, r.OutputHash, r.ChunksStored)),
            PublishChunks p => Map(
                await _site.PublishGeneration(actor, p.Source, p.Root, p.ExtractorVersion, p.ChunkerVersion, p.Configuration.Id, p.Chunks),
                r => new GenerationPublished(r.Generation, r.OutputHash, r.ChunksStored)),
            PublishEmbeddings p => Map(
                await _site.PublishEmbeddings(actor, p.Source, p.Root, p.Generation.Id, p.Space.Id, p.EmbeddedOutputHash, chunk => VectorOf(p.VectorSeed, chunk)),
                Nothing),
            ConfigurePeer { Action: PeerAction.Register } peer =>
                Map(await _site.RegisterPeer(actor, Context.Directory.IdOf(peer.Peer), peer.AcknowledgedPurges, peer.AcknowledgedPrunedChanges), unreceived => new PeerResult(unreceived)),
            ConfigurePeer { Action: PeerAction.Enable or PeerAction.Disable } peer =>
                Map(await _site.EnablePeer(actor, Context.Directory.IdOf(peer.Peer), peer.Action == PeerAction.Enable), unreceived => new PeerResult(unreceived)),
            ConfigurePeer { Action: PeerAction.Deregister } peer =>
                Map(await _site.DeregisterPeer(actor, Context.Directory.IdOf(peer.Peer)), unreceived => new PeerResult(unreceived)),
            AcceptSkew s => Map(await _site.AcceptSkew(actor, Context.Directory.IdOf(s.Origin))),
            Expunge { Target: ExpungeTarget.Entities e } x =>
                Map(await _site.Expunge(actor, [.. e.Targets], x.Reason), purged => new ExpungeResult(new ValueList<EntityRef>(purged))),
            Expunge { Target: ExpungeTarget.ConversationsOf c } x =>
                Map(
                    await _site.ExpungeConversationsOf(
                        actor,
                        new ConversationRequest(c.Principal.Id)
                        {
                            Kind = c.Kind is { } kind ? To<Stored.ConversationKind>(kind) : null,
                            ActiveFrom = c.ActiveFrom,
                            ActiveTo = c.ActiveTo,
                        },
                        x.Reason),
                    purged => new ExpungeResult(new ValueList<EntityRef>(purged))),
            DeleteConversation d => Map(await _site.DeleteConversation(actor, d.Conversation.Id), Nothing),
            DismissConversationFlag d => Map(await _site.DismissConversationFlag(actor, d.Conversation.Id, d.Request.Id), Nothing),
            _ => throw Missing($"{nameof(Write)}({write.GetType().Name})", PackageOf(write)),
        };
        return (WriteOutcome<T>)outcome;
    }

    private static Done Nothing<TProduct>(TProduct result) => default;

    /// <summary>
    /// The probe vectors this instance's web process would compute through the router when it creates
    /// a space (the data model), standing in for the model: distinct per site, so that which site's
    /// probes a space keeps is observable (N-2, ruling N4).
    /// </summary>
    private ContentHash ProbesOf(EmbeddingSpaceSpec space) =>
        ContentHash.FromBytes(SHA256.HashData(Encoding.UTF8.GetBytes($"probes|{Context.Site}|{space.Backend}|{space.ModelIdentity}|{space.Settings}|{space.Dimensions}")));

    /// <summary>
    /// The vector the embedding model would give a chunk, standing in for it: generated from the
    /// action's seed, so two sites' sets for one chunk differ.
    /// </summary>
    private static byte[] VectorOf(int seed, Stored.ChunkRow chunk) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"vector|{seed}|{chunk.Id}|{chunk.Text}")));

    private static FieldValue<T>? F<T>(Edit<T> edit) => edit.IsSet ? new FieldValue<T>(edit.Value!) : null;

    private static FieldValue<TProduct>? F<T, TProduct>(Edit<T> edit, Func<T, TProduct> map) => edit.IsSet ? new FieldValue<TProduct>(map(edit.Value!)) : null;

    private static FieldValue<EntityId?>? Id(Edit<EntityRef?> edit) => edit.IsSet ? new FieldValue<EntityId?>(edit.Value?.Id) : null;

    /// <summary>An enumerated value of the contract as the product's value of the same name, or the reverse.</summary>
    private static TTo To<TTo>(Enum value)
        where TTo : struct, Enum => Enum.Parse<TTo>(value.ToString());

    private static PrincipalRequest RequestOf(PrincipalSpec spec) => spec switch
    {
        PrincipalSpec.LocalUser u => new PrincipalRequest(Stored.PrincipalKind.User, u.DisplayName),
        PrincipalSpec.LocalGroup g => new PrincipalRequest(Stored.PrincipalKind.Group, g.DisplayName),
        PrincipalSpec.DirectoryUser u => new PrincipalRequest(Stored.PrincipalKind.User, u.DisplayName)
        {
            IdentityProvider = u.IdentityProvider,
            Realm = u.Realm,
            ExternalId = u.ExternalId,
            IsDisabled = u.IsDisabled.IsSet ? u.IsDisabled.Value : null,
        },
        PrincipalSpec.DirectoryGroup g => new PrincipalRequest(Stored.PrincipalKind.Group, g.DisplayName)
        {
            IdentityProvider = g.IdentityProvider,
            Realm = g.Realm,
            ExternalId = g.ExternalId,
            IsDisabled = g.IsDisabled.IsSet ? g.IsDisabled.Value : null,
        },
        _ => throw new NotSupportedException($"The host does not know the principal {spec.GetType().Name}."),
    };

    private static MemberRequest RequestOf(Relation relation) => relation switch
    {
        Relation.ProjectMembership m => new MemberRequest.ProjectMember(m.Project.Id, m.Principal.Id, To<Stored.ProjectRole>(m.Role)),
        Relation.LocalGroupMembership g => new MemberRequest.GroupMember(g.Group.Id, g.Member.Id, g.IsMember),
        Relation.LabelAssignment l => new MemberRequest.LabelAssigned(l.Label.Id, l.Target, l.IsAssigned),
        Relation.RoleAssignment r => new MemberRequest.RoleHeld(r.Subject.Id, To<Stored.SystemRole>(r.Role), r.IsRevoked),
        Relation.ProjectModelPolicyEntry p => new MemberRequest.ProjectProfile(p.Project.Id, p.Profile.Id, p.IsAllowed),
        Relation.ModelProfileAccessEntry a => new MemberRequest.ProfilePrincipal(a.Profile.Id, a.Principal.Id, a.IsAllowed),
        _ => throw new NotSupportedException($"The host does not know the relation {relation.GetType().Name}."),
    };

    private static MessageRequest RequestOf(AddMessage message) =>
        new(message.Conversation.Id, To<Stored.MessageRole>(message.Role), message.Content)
        {
            InReplyTo = message.InReplyTo?.Id,
            PromptSources = [.. message.PromptSources.Select(p => new Stored.PromptSourceRecord(p.Source, p.Root))],
            Citations = [.. message.Citations.Select((c, i) => new Stored.CitationRecord(i, c.Source, c.Root, c.Generation, c.Ordinal, c.QuotedText))],
            Outcome = To<Stored.MessageOutcome>(message.Outcome),
            ModelProfile = message.ModelProfile?.Id,
        };

    /// <summary>
    /// A write's outcome as the contract reports it. A refused write keeps nothing, with one exception:
    /// an expunge, of named entities or of a principal's conversations, stopped after some of its
    /// purges committed, each final in a transaction of its own, reports the refusal that stopped it
    /// with those purges and the changes committed (X-4, X-7, X-8).
    /// </summary>
    private static WriteOutcome<TContract> Map<TProduct, TContract>(LocalWriteOutcome<TProduct> outcome, Func<TProduct, TContract> result)
    {
        var changes = new ValueList<ChangeRef>(outcome.Changes.Select(c => new ChangeRef(c.Id, c.Coordinates, c.Hlc)));
        if (outcome.Refusal is { } refusal)
        {
            return new WriteOutcome<TContract>(changes.Count == 0 ? default : result(outcome.Result!), Map(refusal), changes);
        }

        return new WriteOutcome<TContract>(result(outcome.Result!), null, changes) { Hlc = outcome.Hlc };
    }

    /// <summary>The override's outcome, with how many of the changes it accepted are deferred still (T-6).</summary>
    private static WriteOutcome<Done> Map(LocalWriteOutcome<SkewAccepted> outcome) =>
        Map(outcome, Nothing) with { StillDeferred = outcome.IsCommitted ? outcome.Result!.StillDeferred : null };

    private static Refusal Map(WriteRefusal refusal) => new(refusal.Kind switch
    {
        WriteRefusalKind.ReadOnly => RefusalKind.ReadOnly,
        WriteRefusalKind.NotAdopted => RefusalKind.NotAdopted,
        WriteRefusalKind.Purged => RefusalKind.Purged,
        WriteRefusalKind.Forbidden => RefusalKind.Forbidden,
        WriteRefusalKind.Invalid => RefusalKind.Invalid,
        WriteRefusalKind.Unacknowledged => RefusalKind.Unacknowledged,
        _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal.Kind, null),
    })
    {
        ReadOnlyReason = Map(refusal.ReadOnly),
        Entity = refusal.Entity,
        PurgedEntities = refusal.PurgedEntities,
        PrunedChanges = refusal.PrunedChanges,
    };

    private static ReadOnlyReason? Map(ReadOnlyCause? cause) => cause switch
    {
        null => null,
        ReadOnlyCause.ClockJumped => ReadOnlyReason.ClockJumped,
        ReadOnlyCause.ClockUncorroborated => ReadOnlyReason.ClockUncorroborated,
        ReadOnlyCause.LogicalCounterExhausted => ReadOnlyReason.LogicalCounterExhausted,
        ReadOnlyCause.Maintenance => ReadOnlyReason.Maintenance,
        ReadOnlyCause.IncarnationRetired => ReadOnlyReason.IncarnationRetired,
        ReadOnlyCause.DeregisteredByPeer => ReadOnlyReason.DeregisteredByPeer,
        ReadOnlyCause.GoneBack => ReadOnlyReason.GoneBack,
        _ => throw new ArgumentOutOfRangeException(nameof(cause), cause, null),
    };

    /// <summary>The package expected to provide a write's handler, as engine.md lists it.</summary>
    private static string PackageOf<T>(SiteWrite<T> write) => write switch
    {
        _ => "P0-9",
    };
}
