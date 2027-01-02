using System.Security.Cryptography;
using Alexandria.Core;
using Alexandria.Core.Projections;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;
using Alexandria.Replication.Derived;

namespace Alexandria.Replication.Sites;

// The local writes of identity and access: principals, credentials, relation rows, audit events,
// global settings and peers.

/// <summary>A principal to create: a local one (N-1), or a directory one, named by provider, realm and external identifier (N-2).</summary>
public sealed record PrincipalRequest(PrincipalKind Kind, string DisplayName)
{
    public string? IdentityProvider { get; init; }

    public string? Realm { get; init; }

    public string? ExternalId { get; init; }

    /// <summary>Whether the directory has the principal disabled, as its entry says; null where the entry was not asked. A local principal is created enabled.</summary>
    public bool? IsDisabled { get; init; }

    public bool IsDirectory => IdentityProvider is not null;
}

/// <summary>
/// The fields of a local credential a write sets; null leaves a field. The password is given in clear and
/// stored hashed; a sign-in name is given in any case of its letters, or as null to have none (P-10).
/// </summary>
public sealed record CredentialEdit(
    FieldValue<string>? Password,
    FieldValue<bool>? IsEnabled,
    FieldValue<bool>? IsBreakGlass,
    FieldValue<bool>? MustChangePassword,
    FieldValue<string?>? SignInName = null);

/// <summary>One relation register to write (R-3, R-8), on the row whose identifier is derived from what it relates.</summary>
public abstract record MemberRequest
{
    private MemberRequest()
    {
    }

    /// <summary><c>ProjectMembership.Role</c>; removal is <see cref="ProjectRole.None"/>.</summary>
    public sealed record ProjectMember(EntityId Project, EntityId Principal, ProjectRole Role) : MemberRequest;

    /// <summary><c>LocalGroupMembership.IsMember</c>; removal is false.</summary>
    public sealed record GroupMember(EntityId Group, EntityId Member, bool IsMember) : MemberRequest;

    /// <summary><c>LabelAssignment.IsAssigned</c> on a page or document; removal is false.</summary>
    public sealed record LabelAssigned(EntityId Label, EntityRef Target, bool IsAssigned) : MemberRequest;

    /// <summary><c>RoleAssignment.IsRevoked</c>; removal is true.</summary>
    public sealed record RoleHeld(EntityId Subject, SystemRole Role, bool IsRevoked) : MemberRequest;

    /// <summary><c>ProjectModelPolicyEntry.IsAllowed</c>; removal is false.</summary>
    public sealed record ProjectProfile(EntityId Project, EntityId Profile, bool IsAllowed) : MemberRequest;

    /// <summary><c>ModelProfileAccessEntry.IsAllowed</c>; removal is false.</summary>
    public sealed record ProfilePrincipal(EntityId Profile, EntityId Principal, bool IsAllowed) : MemberRequest;
}

/// <summary>
/// Creates a principal. One of a directory is created with the register <c>IsDisabled</c> only where its
/// entry says that it is disabled (R-2, decision 130). One this site holds already is not created again:
/// the write returns it and writes what the entry says that differs from the held value, the name and
/// the flag in one update, logged as the update it is and, as any update of a principal, without an audit
/// event; where nothing differs it logs nothing. A flag nobody has written reads as "not disabled", so an
/// entry that says so differs from nothing; and what an entry does not say is neither compared nor
/// written (N-2, decision 140).
/// </summary>
public sealed class CreatePrincipalWrite(SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, PrincipalRequest request)
    : LocalWrite<EntityRef>(environment, runTime)
{
    private EntityRef _principal;
    private PrincipalRow? _existing;

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        if (request.DisplayName is null || (request.IsDirectory ? request.Realm is null || request.ExternalId is null : request.IsDisabled is not null))
        {
            return WriteRefusal.Invalid;
        }

        if (request.IsDirectory)
        {
            _principal = new EntityRef(EntityKind.Principal, DerivedIds.DirectoryPrincipal(request.IdentityProvider!, request.Realm!, request.ExternalId!));
            _existing = await reader.Find<PrincipalRow>(_principal.Id, cancellationToken);
        }

        return null;
    }

    protected override async Task<EntityRef> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        if (!request.IsDirectory)
        {
            _principal = new EntityRef(EntityKind.Principal, Environment.NewId());
        }

        if (_existing is null)
        {
            FieldValue<bool>? disabled = !request.IsDirectory ? new(false) : request.IsDisabled == true ? new(true) : null;
            await writer.Record(
                _principal,
                OperationKind.Create,
                new PrincipalPayload(request.Kind, request.DisplayName, request.IdentityProvider, request.Realm, request.ExternalId, disabled),
                actor);
            return _principal;
        }

        FieldValue<string>? name = _existing.DisplayName != request.DisplayName ? new(request.DisplayName) : null;
        FieldValue<bool>? flag = request.IsDisabled is { } says && says != _existing.IsDisabled ? new(says) : null;
        if (name is not null || flag is not null)
        {
            await writer.Record(_principal, OperationKind.Update, new PrincipalUpdatePayload(name, flag), actor);
        }

        return _principal;
    }

    protected override bool ShouldCommit(StampedWriter writer) => writer.Logged.Count != 0;
}

/// <summary>Writes principal registers; disabling writes <c>IsDisabled</c> and keeps the row (R-3).</summary>
public sealed class UpdatePrincipalWrite(
    SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, EntityId principal, FieldValue<string>? displayName, FieldValue<bool>? isDisabled)
    : LocalWrite<bool>(environment, runTime)
{
    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken) =>
        await reader.Find<PrincipalRow>(principal, cancellationToken) is null ? WriteRefusal.Invalid : null;

    protected override async Task<bool> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        // An update that sets no field changes nothing and writes nothing: it succeeds with no change
        // (decision 47).
        if (displayName is null && isDisabled is null)
        {
            return true;
        }

        await writer.Record(
            new EntityRef(EntityKind.Principal, principal), OperationKind.Update, new PrincipalUpdatePayload(displayName, isDisabled), actor);
        return true;
    }

    protected override bool ShouldCommit(StampedWriter writer) => writer.Logged.Count != 0;
}

/// <summary>
/// Writes a local credential's registers, each with its own HLC (R-2): its creation the first time
/// for a principal, keyed by the principal (N-2), an update after, either with the registers it was given
/// a value for and no other: one the creation was not given has no HLC and reads as its default, and a
/// write that gives none writes nothing (R-2, decision 130). A password is stored hashed, with
/// a salt from the injected random source; disabling writes <c>IsEnabled</c> false (R-3). A sign-in name
/// is refused as invalid where it is none by its form, or where another credential here holds it, enabled
/// or not; one that leaves the register as it is, the name it holds already or none over none, is not
/// written, since a higher HLC could lose the name (P-10).
/// </summary>
public sealed class SetCredentialWrite(SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, EntityId principal, CredentialEdit edit)
    : LocalWrite<bool>(environment, runTime)
{
    // The password is hashed when the write is made, before its transaction takes the exclusion,
    // so that the lock is not held for the hash's time.
    private readonly FieldValue<string>? _hash = edit.Password is { } password ? new(PasswordHashes.Hash(password.Value, environment)) : null;
    private bool _exists;
    private FieldValue<string?>? _name;

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        if (await reader.Find<PrincipalRow>(principal, cancellationToken) is not { Kind: PrincipalKind.User }
            || edit.SignInName is { Value: { } given } && !SignInNames.IsValid(given))
        {
            return WriteRefusal.Invalid;
        }

        var held = await reader.Find<LocalCredentialRow>(principal, cancellationToken);
        _exists = held is not null;
        if (edit.SignInName is { } written)
        {
            var name = written.Value is { } text ? SignInNames.Normalise(text) : null;
            if (name != held?.SignInName)
            {
                if (name is not null && await reader.IsSignInNameHeld(name, principal, cancellationToken))
                {
                    return WriteRefusal.Invalid;
                }

                _name = new FieldValue<string?>(name);
            }
        }

        return null;
    }

    protected override async Task<bool> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        var entity = new EntityRef(EntityKind.LocalCredential, principal);
        if (_hash is null && _name is null && edit is { IsEnabled: null, IsBreakGlass: null, MustChangePassword: null })
        {
            // A write that sets no field changes nothing and writes nothing, whether the row is there or
            // not (decisions 47 and 130).
            return true;
        }

        if (_exists)
        {
            await writer.Record(
                entity, OperationKind.Update, new LocalCredentialUpdatePayload(_hash, edit.IsEnabled, edit.IsBreakGlass, edit.MustChangePassword, _name), actor);
        }
        else
        {
            await writer.Record(
                entity,
                OperationKind.Create,
                new LocalCredentialPayload(_hash, edit.IsEnabled, edit.IsBreakGlass, edit.MustChangePassword, _name?.Value),
                actor,
                new ValueSet<EntityRef>([new EntityRef(EntityKind.Principal, principal)]));
        }

        return true;
    }

    protected override bool ShouldCommit(StampedWriter writer) => writer.Logged.Count != 0;
}

/// <summary>
/// Writes one relation register (<c>SetMember</c>) on the one row whose identifier is derived from
/// what it relates (R-3, R-8, N-2): the write that first names a pair at this site creates the row,
/// and its change says so (D-7), listing what the row relates (D-1); a later one writes its
/// register and lists nothing. Then, except for a label assignment, an administrative audit event.
/// </summary>
public sealed class SetMemberWrite(SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, MemberRequest request)
    : LocalWrite<EntityRef>(environment, runTime)
{
    private EntityRef _row;
    private bool _created;
    private object _payload = new();
    private ValueSet<EntityRef> _dependencies = ValueSet<EntityRef>.Empty;
    private IReadOnlyList<EntityRef> _belongsTo = [];

    /// <summary>The project of a membership or a policy entry, or the page or document of a label assignment: their scope (X-9).</summary>
    protected override Task<IReadOnlyList<EntityRef>> PurgeChecked(ISiteReader reader, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<EntityRef>>(request switch
        {
            MemberRequest.ProjectMember m => [new EntityRef(EntityKind.Project, m.Project)],
            MemberRequest.LabelAssigned l => [l.Target],
            MemberRequest.ProjectProfile p => [new EntityRef(EntityKind.Project, p.Project)],
            _ => [],
        });

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        bool exists;
        switch (request)
        {
            case MemberRequest.ProjectMember m:
                if (await reader.Find<ProjectRow>(m.Project, cancellationToken) is null || await reader.Find<PrincipalRow>(m.Principal, cancellationToken) is null
                    || await SiteSees.ProjectDeleted(reader, m.Project, cancellationToken))
                {
                    return WriteRefusal.Invalid;
                }

                _row = new EntityRef(EntityKind.ProjectMembership, DerivedIds.ProjectMembership(m.Project, m.Principal));
                exists = await reader.Find<ProjectMembershipRow>(_row.Id, cancellationToken) is not null;
                _payload = new ProjectMembershipPayload(m.Project, m.Principal, m.Role, !exists);
                _dependencies = new([new EntityRef(EntityKind.Project, m.Project), new EntityRef(EntityKind.Principal, m.Principal)]);
                _belongsTo = [new EntityRef(EntityKind.Project, m.Project)];
                break;

            case MemberRequest.GroupMember g:
                if (await reader.Find<PrincipalRow>(g.Group, cancellationToken) is not { Kind: PrincipalKind.Group, IdentityProvider: null }
                    || await reader.Find<PrincipalRow>(g.Member, cancellationToken) is null)
                {
                    return WriteRefusal.Invalid;
                }

                _row = new EntityRef(EntityKind.LocalGroupMembership, DerivedIds.LocalGroupMembership(g.Group, g.Member));
                exists = await reader.Find<LocalGroupMembershipRow>(_row.Id, cancellationToken) is not null;
                _payload = new LocalGroupMembershipPayload(g.Group, g.Member, g.IsMember, !exists);
                _dependencies = new([new EntityRef(EntityKind.Principal, g.Group), new EntityRef(EntityKind.Principal, g.Member)]);
                break;

            case MemberRequest.LabelAssigned l:
                var target = l.Target.Kind == EntityKind.Page ? await reader.Find<PageRow>(l.Target.Id, cancellationToken) is not null
                    : l.Target.Kind == EntityKind.Document && await reader.Find<DocumentRow>(l.Target.Id, cancellationToken) is not null;
                if (!target || await reader.Find<LabelRow>(l.Label, cancellationToken) is null || await SiteSees.InDeletedProject(reader, l.Target, cancellationToken))
                {
                    return WriteRefusal.Invalid;
                }

                _row = new EntityRef(EntityKind.LabelAssignment, DerivedIds.LabelAssignment(l.Label, l.Target));
                exists = await reader.Find<LabelAssignmentRow>(_row.Id, cancellationToken) is not null;
                _payload = new LabelAssignmentPayload(l.Label, l.Target, l.IsAssigned, !exists);
                _dependencies = new([new EntityRef(EntityKind.Label, l.Label), l.Target]);
                _belongsTo = [l.Target];
                break;

            case MemberRequest.RoleHeld r:
                if (await reader.Find<PrincipalRow>(r.Subject, cancellationToken) is not { } subject)
                {
                    return WriteRefusal.Invalid;
                }

                _row = new EntityRef(EntityKind.RoleAssignment, DerivedIds.RoleAssignment(subject.Kind, r.Subject, r.Role));
                exists = await reader.Find<RoleAssignmentRow>(_row.Id, cancellationToken) is not null;
                _payload = new RoleAssignmentPayload(subject.Kind, r.Subject, r.Role, r.IsRevoked, !exists);
                _dependencies = new([new EntityRef(EntityKind.Principal, r.Subject)]);
                break;

            case MemberRequest.ProjectProfile p:
                if (await reader.Find<ProjectRow>(p.Project, cancellationToken) is null || await reader.Find<ModelProfileRow>(p.Profile, cancellationToken) is null
                    || await SiteSees.ProjectDeleted(reader, p.Project, cancellationToken))
                {
                    return WriteRefusal.Invalid;
                }

                _row = new EntityRef(EntityKind.ProjectModelPolicyEntry, DerivedIds.ProjectModelPolicyEntry(p.Project, p.Profile));
                exists = await reader.Find<ProjectModelPolicyEntryRow>(_row.Id, cancellationToken) is not null;
                _payload = new ProjectModelPolicyEntryPayload(p.Project, p.Profile, p.IsAllowed, !exists);
                _dependencies = new([new EntityRef(EntityKind.Project, p.Project), new EntityRef(EntityKind.ModelProfile, p.Profile)]);
                _belongsTo = [new EntityRef(EntityKind.Project, p.Project)];
                break;

            case MemberRequest.ProfilePrincipal a:
                if (await reader.Find<ModelProfileRow>(a.Profile, cancellationToken) is null || await reader.Find<PrincipalRow>(a.Principal, cancellationToken) is null)
                {
                    return WriteRefusal.Invalid;
                }

                _row = new EntityRef(EntityKind.ModelProfileAccessEntry, DerivedIds.ModelProfileAccessEntry(a.Profile, a.Principal));
                exists = await reader.Find<ModelProfileAccessEntryRow>(_row.Id, cancellationToken) is not null;
                _payload = new ModelProfileAccessEntryPayload(a.Profile, a.Principal, a.IsAllowed, !exists);
                _dependencies = new([new EntityRef(EntityKind.ModelProfile, a.Profile), new EntityRef(EntityKind.Principal, a.Principal)]);
                break;

            default:
                return WriteRefusal.Invalid;
        }

        _created = !exists;
        return null;
    }

    protected override async Task<EntityRef> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        // What the row relates is listed by its creation alone: a later write to the row is an update
        // (D-7), which requires the row without listing it and names nothing new, the pair being fixed
        // by the row's identifier (D-1).
        await writer.Record(_row, OperationKind.SetMember, _payload, actor, _created ? _dependencies : null, belongsTo: _belongsTo);
        if (request is not MemberRequest.LabelAssigned)
        {
            await writer.Audit(AuditClass.Administrative, AuditActions.PermissionChanged, actor, _row, new { Row = _row.Id, Created = _created });
        }

        return _row;
    }
}

/// <summary>Writes an audit event concerning a target; its purge scope is empty whatever the target (X-9).</summary>
public sealed class WriteAuditEventWrite(
    SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, AuditClass auditClass, string action, EntityRef? target)
    : LocalWrite<EntityRef>(environment, runTime)
{
    protected override Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken) =>
        Task.FromResult(string.IsNullOrWhiteSpace(action) ? WriteRefusal.Invalid : null);

    protected override Task<EntityRef> Write(StampedWriter writer, CancellationToken cancellationToken) =>
        writer.Audit(auditClass, action, actor, target, new { Target = target?.Id });
}

/// <summary>Writes a global setting's register (R-1): its creation the first time, keyed by its name (N-2), an update after.</summary>
public sealed class SetGlobalSettingWrite(SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, string key, string value)
    : LocalWrite<bool>(environment, runTime)
{
    private bool _exists;

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(key) || value is null)
        {
            return WriteRefusal.Invalid;
        }

        // The one setting whose value names an entity: the active chunking configuration (G-2), one
        // this site holds (decision 48).
        if (key == DerivedSettings.ActiveChunkingConfigurationId && Guid.TryParse(value, out var configuration)
            && await reader.Find<ChunkingConfigurationRow>(new EntityId(configuration), cancellationToken) is null)
        {
            return WriteRefusal.Invalid;
        }

        _exists = await reader.Find<GlobalSettingRow>(DerivedIds.Setting(key), cancellationToken) is not null;
        return null;
    }

    protected override async Task<bool> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        await writer.Record(
            new EntityRef(EntityKind.Setting, DerivedIds.Setting(key)),
            _exists ? OperationKind.Update : OperationKind.Create,
            new SettingPayload(key, value),
            actor);
        return true;
    }
}

/// <summary>
/// Registers a site as a peer (K-4): a site-local <c>ReplicationPeer</c> row, enabled, and an
/// administrative audit event (<see cref="AuditActions.PeerChanged"/>). Registering a site that is
/// already a peer, or this site itself, is invalid. Registering again a peer this site deregistered is
/// refused until the request acknowledges two numbers, each by itself, as it stands now and no other:
/// the purges this site's retention issued since, and the changes of its own streams that it no longer
/// holds and the peer may lack (<see cref="PrunedAndNotAcknowledged"/>). The refusal gives each number that
/// is asked for; one that is none is not asked for, whatever the request gives. It comes last and changes
/// nothing (K-4; decisions 91, 94, 122 and 152).
/// The result is the number of the peer's changes not received, which for a new registration is
/// none this site can count.
/// </summary>
public sealed class RegisterPeerWrite(SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, SiteId peer, long? acknowledgedPurges = null, long? acknowledgedPrunedChanges = null)
    : LocalWrite<long>(environment, runTime)
{
    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        if (peer == Environment.Site)
        {
            return WriteRefusal.Invalid;
        }

        var existing = (await reader.Peers(cancellationToken)).FirstOrDefault(p => p.Site == peer);
        if (existing is not { } deregistered)
        {
            return null;
        }

        if (deregistered.IsPeer)
        {
            return WriteRefusal.Invalid;
        }

        var purged = deregistered.PurgedSinceDeregistered;
        var pruned = await PrunedAndNotAcknowledged(reader, Environment.Site, deregistered, cancellationToken);
        return (purged == 0 || acknowledgedPurges == purged) && (pruned == 0 || acknowledgedPrunedChanges == pruned)
            ? null
            : new WriteRefusal(WriteRefusalKind.Unacknowledged)
            {
                PurgedEntities = purged == 0 ? null : purged,
                PrunedChanges = pruned == 0 ? null : pruned,
            };
    }

    /// <summary>
    /// K-4 (decisions 122 and 152): how many changes of this site's own streams, its retired ones among them,
    /// lie at or below their log starts and above what the peer last acknowledged of the stream, each stream
    /// counted by itself. The acknowledgement is taken as the peer's row gives it, whichever incarnation of
    /// this site recorded it, unlike in K-1. It counts for nothing where the instance that gave it is no
    /// longer the peer's current one as this site knows it, nor at a site that holds no row of the peer's
    /// site and so knows none to be current; a stream of which none counts is counted from its first change.
    /// </summary>
    private static async Task<long> PrunedAndNotAcknowledged(ISiteReader reader, SiteId self, ReplicationPeerRow peer, CancellationToken cancellationToken)
    {
        var acknowledged = peer.WatermarksReportedBy is { } reporter
            && await reader.Find<SiteRow>(new EntityId(peer.Site.Value), cancellationToken) is { } site
            && site.CurrentIncarnation == reporter && !site.RetiredIncarnations.ContainsKey(reporter)
                ? peer.LastReportedWatermarks
                : ValueMap<OriginStream, Sequence>.Empty;
        return (await reader.LogStarts(cancellationToken))
            .Where(s => s.OriginSite == self)
            .Sum(s => Math.Max(0, s.Sequence.Value - acknowledged.GetValueOrDefault(s.Stream, Sequence.Zero).Value));
    }

    protected override async Task<long> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        await WriteRegistration(writer, actor, peer, cancellationToken);
        return 0;
    }

    /// <summary>
    /// What a registration writes: the enabled peer row and its administrative audit event. A
    /// registration of the peer a restore waits to register, an operator's by hand included, ends the
    /// wait (K-4; decision 96). One that finds the peer deregistered starts it with no report: the new row
    /// has none, and what its current incarnation last reported of this site's streams goes from the state
    /// (I-10; decision 122). A first registration clears nothing of it: a restore's may follow the answer
    /// it has just heard, in the same transaction.
    /// </summary>
    internal static async Task WriteRegistration(StampedWriter writer, EntityId? actor, SiteId peer, CancellationToken cancellationToken)
    {
        var deregistered = (await writer.Data.Peers(cancellationToken)).FirstOrDefault(p => p.Site == peer);
        var state = await writer.Data.State(cancellationToken);

        // K-1: the peer's word on pruning. A first registration moves what was kept of it on the state,
        // whole. A registration again keeps what an older instance of the peer, known as one by now or not
        // yet, said of the stream it writes under (decisions 102, 165 and 168): the alert stands while the
        // site needs those changes, and that instance, fenced, may never report again.
        var unregistered = state?.LastReportedIncarnationsWithoutPeerRow is { } kept && kept.Peer == peer ? kept : null;
        var word = deregistered is null ? PeerWord.Of(unregistered) : await PeerWord.RegisteredAgain(writer.Data, deregistered, cancellationToken);

        // K-4: a refusal as deregistered that the site kept on its state, holding no row for the peer
        // that refused it, moves to the row registered for that peer, the fence and the alert alike
        // (phase 0 has one peer): registering lifts neither. From then on the row's answers end the
        // alert and a completed exchange with the peer's current incarnation lifts the fence, as on
        // any peer's row; kept on the state, nothing would ever lift them once the row is held.
        await writer.Data.Put(
            new ReplicationPeerRow
            {
                Site = peer,
                IsEnabled = true,
                RegisteredAt = writer.Stamp.WallClock,
                LastReportedIncarnations = word.Last,
                OlderInstancesServeFrom = word.OlderInstancesServeFrom,
                FencedAsDeregistered = state?.FencedAsDeregisteredWithoutPeerRow == true,
                LastError = state?.LastAnsweredDeregisteredWithoutPeerRow == true ? PeerError.Deregistered : null,
            },
            cancellationToken);
        if (state is not null)
        {
            var next = state with
            {
                PeerToRegister = state.PeerToRegister == peer ? null : state.PeerToRegister,
                FencedAsDeregisteredWithoutPeerRow = false,
                LastAnsweredDeregisteredWithoutPeerRow = false,
                LastReportedIncarnationsWithoutPeerRow = unregistered is null ? state.LastReportedIncarnationsWithoutPeerRow : null,
            };
            if (deregistered is not null)
            {
                next = next with
                {
                    PeerReportedBy = null,
                    PeerReportedHeads = ValueMap<OriginStream, Sequence>.Empty,
                    PeerReportedWaiting = ValueList<WaitingChange>.Empty,
                    PeerReportedUnknown = ValueSet<OriginStream>.Empty,
                };
            }

            if (next != state)
            {
                await writer.Data.Put(next, cancellationToken);
            }
        }

        await writer.Audit(
            AuditClass.Administrative,
            AuditActions.PeerChanged,
            actor,
            new EntityRef(EntityKind.Site, new EntityId(peer.Value)),
            new { Peer = peer, Change = "Register" });
    }
}

/// <summary>
/// Enables or disables a registered peer (K-4): a disabled peer is not pulled from and still holds
/// the log and tombstones. With its administrative audit event. A site that is not a peer is invalid.
/// </summary>
public sealed class EnablePeerWrite(SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, SiteId peer, bool enabled)
    : LocalWrite<long>(environment, runTime)
{
    private ReplicationPeerRow? _row;

    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        _row = (await reader.Peers(cancellationToken)).FirstOrDefault(p => p.Site == peer);
        return _row is { IsPeer: true } ? null : WriteRefusal.Invalid;
    }

    protected override async Task<long> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        await writer.Data.Put(_row! with { IsEnabled = enabled }, cancellationToken);
        await writer.Audit(
            AuditClass.Administrative,
            AuditActions.PeerChanged,
            actor,
            new EntityRef(EntityKind.Site, new EntityId(peer.Value)),
            new { Peer = peer, Change = enabled ? "Enable" : "Disable" });
        return 0;
    }
}

/// <summary>
/// The guard's judgement when the service starts (T-5): within one boot nothing happens; after a
/// reboot a time within the bound, or one the operating system's flag corroborates, is accepted and
/// its readings kept, and a site with no peer accepts it with an audit event. A time that awaits
/// corroboration stays awaiting, and is looked at again at every write. Nothing is written unless a
/// time is accepted.
/// </summary>
internal sealed class ClockAcceptanceWrite(SiteEnvironment environment, Func<RunningTime> runTime)
    : LocalWrite<bool>(environment, runTime)
{
    protected override Task<bool> Write(StampedWriter writer, CancellationToken cancellationToken) =>
        Task.FromResult(writer.Stamp.Corroborated is not null);

    protected override bool ShouldCommit(StampedWriter writer) => writer.Stamp.Corroborated is not null;
}

/// <summary>
/// The stored form of a local password: PBKDF2 with SHA-256, its iteration count, salt and hash in
/// one value. The salt comes from the injected random source (principle 10).
/// </summary>
internal static class PasswordHashes
{
    public static string Hash(string password, SiteEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(password);
        Span<byte> salt = stackalloc byte[16];
        environment.Random.Fill(salt);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, environment.PasswordIterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2-sha256${environment.PasswordIterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }
}
