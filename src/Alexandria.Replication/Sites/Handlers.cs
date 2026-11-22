using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;

namespace Alexandria.Replication.Sites;

/// <summary>
/// Creates a project (P-3: the requested key is a register, the key a projection). Its identifier
/// is a UUID v7 from the injected source (N-1). Logs <c>Project.Create</c>, whose purge scope is the
/// project (X-9).
/// </summary>
public sealed class CreateProjectWrite(
    SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, string requestedKey, string name)
    : LocalWrite<EntityRef>(environment, runTime)
{
    protected override Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken) =>
        Task.FromResult(string.IsNullOrWhiteSpace(requestedKey) || name is null ? WriteRefusal.Invalid : null);

    protected override Task<EntityRef> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        var id = Environment.NewId();
        var project = new EntityRef(EntityKind.Project, id);
        var payload = new ProjectPayload(requestedKey, name, string.Empty, ProjectVisibility.Private, IsArchived: false);
        var origin = writer.Log(project, OperationKind.Create, new PurgeScope([project]), payload, actor);
        writer.Data.Add(new ProjectRow
        {
            Id = id,
            RequestedKey = payload.RequestedKey,
            Name = payload.Name,
            Description = payload.Description,
            Visibility = payload.Visibility,
            IsArchived = payload.IsArchived,
            FieldHlcs = writer.FieldHlcs(
                nameof(ProjectRow.RequestedKey), nameof(ProjectRow.Name), nameof(ProjectRow.Description),
                nameof(ProjectRow.Visibility), nameof(ProjectRow.IsArchived)),
            UpdatedHlc = writer.Hlc,
            Origin = origin,
        });
        return Task.FromResult(project);
    }
}

/// <summary>
/// Registers a site as a peer (K-4): a site-local <c>ReplicationPeer</c> row, enabled, and an
/// administrative audit event (<see cref="AuditActions.PeerChanged"/>). Registering a site that is
/// already a peer, or this site itself, is invalid. The result is the number of the peer's changes
/// not received, which for a new registration is none this site can count.
/// </summary>
public sealed class RegisterPeerWrite(SiteEnvironment environment, Func<RunningTime> runTime, EntityId actor, SiteId peer)
    : LocalWrite<long>(environment, runTime)
{
    protected override async Task<WriteRefusal?> Validate(ISiteReader reader, CancellationToken cancellationToken)
    {
        if (peer == Environment.Site)
        {
            return WriteRefusal.Invalid;
        }

        var existing = (await reader.Peers(cancellationToken)).FirstOrDefault(p => p.Site == peer);
        return existing is { IsPeer: true } ? WriteRefusal.Invalid : null;
    }

    protected override async Task<long> Write(StampedWriter writer, CancellationToken cancellationToken)
    {
        await WriteRegistration(writer, actor, peer, cancellationToken);
        return 0;
    }

    /// <summary>What a registration writes: the enabled peer row and its administrative audit event.</summary>
    internal static async Task WriteRegistration(StampedWriter writer, EntityId? actor, SiteId peer, CancellationToken cancellationToken)
    {
        await writer.Data.Put(
            new ReplicationPeerRow { Site = peer, IsEnabled = true, RegisteredAt = writer.Stamp.WallClock },
            cancellationToken);
        writer.Audit(
            AuditClass.Administrative,
            AuditActions.PeerChanged,
            actor,
            new EntityRef(EntityKind.Site, new EntityId(peer.Value)),
            new { Peer = peer, Change = "Register" });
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
