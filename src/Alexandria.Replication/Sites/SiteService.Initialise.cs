using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;

namespace Alexandria.Replication.Sites;

public sealed partial class SiteService
{
    /// <summary>The bootstrap administrator's display name.</summary>
    public const string AdministratorName = "Administrator";

    /// <summary>The display name of the principal background jobs act as.</summary>
    public const string JobsName = "Background jobs";

    /// <summary>
    /// The derived identifier of a role assignment (N-2, R-3): tagged with its kind, from the
    /// subject's kind, the subject and the role, in that order, each kind and role by its stable code.
    /// </summary>
    public static EntityId RoleAssignmentId(PrincipalKind subjectKind, EntityId subject, SystemRole role) =>
        new CanonicalInputs(EntityKind.RoleAssignment)
            .Add((int)subjectKind)
            .Add(subject.Value)
            .Add((int)role)
            .Identifier();

    /// <summary>Writes the site row of an instance's own site and logs it (R-7: only the site writes it).</summary>
    private static Coordinates LogOwnSite(StampedWriter writer, SiteRow? existing, SitePayload payload)
    {
        var entity = new EntityRef(EntityKind.Site, new EntityId(writer.Environment.Site.Value));
        var origin = writer.Log(entity, existing is null ? OperationKind.Create : OperationKind.Update, PurgeScope.Empty, payload, actor: null);
        var fields = existing?.FieldHlcs.Where(f => f.Key is not (nameof(SiteRow.Name) or nameof(SiteRow.ServedEmbeddingSpaces)))
            ?? [];
        var row = new SiteRow
        {
            Id = writer.Environment.Site,
            Name = payload.Name,
            CreatedAt = payload.CreatedAt,
            CurrentIncarnation = payload.CurrentIncarnation,
            CurrentIncarnationHlc = writer.Hlc,
            RetiredIncarnations = payload.RetiredIncarnations,
            ServedEmbeddingSpaces = payload.ServedEmbeddingSpaces,
            FieldHlcs = new ValueMap<string, Hlc>(fields.Concat(writer.FieldHlcs(nameof(SiteRow.Name), nameof(SiteRow.ServedEmbeddingSpaces)))),
            UpdatedHlc = writer.Hlc,
            Origin = existing?.Origin ?? origin,
        };
        if (existing is null)
        {
            writer.Data.Add(row);
        }
        else
        {
            writer.Data.Replace(row);
        }

        return origin;
    }

    private static EntityRef CreatePrincipal(StampedWriter writer, string displayName)
    {
        var id = writer.Environment.NewId();
        var entity = new EntityRef(EntityKind.Principal, id);
        var payload = new PrincipalPayload(PrincipalKind.User, displayName, null, null, null, IsDisabled: false);
        var origin = writer.Log(entity, OperationKind.Create, PurgeScope.Empty, payload, actor: null);
        writer.Data.Add(new PrincipalRow
        {
            Id = id,
            Kind = payload.Kind,
            DisplayName = payload.DisplayName,
            IsDisabled = payload.IsDisabled,
            FieldHlcs = writer.FieldHlcs(nameof(PrincipalRow.DisplayName), nameof(PrincipalRow.IsDisabled)),
            UpdatedHlc = writer.Hlc,
            Origin = origin,
        });
        return entity;
    }

    private sealed class InitialiseTransaction(SiteService site) : ISiteTransaction<SiteBootstrapResult>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<TransactionEnd<SiteBootstrapResult>> UnderExclusion(
            ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken)
        {
            if (counter is not null)
            {
                throw new InvalidOperationException("The site is already initialised.");
            }

            var environment = site._environment;
            var first = new SiteCounter
            {
                Site = environment.Site,
                Incarnation = IncarnationId.NewRandom(environment.Random),
                NextSequence = new Sequence(1),
                RunTime = RunningTime.Zero,
            };
            var now = environment.Now();
            var stamp = Stamp.Decide(first, now, environment.SkewBound, () => environment.Synchronisation.IsSynchronised, hasPeer: false).Stamp
                ?? throw new InvalidOperationException("A first start is always accepted (T-5).");
            var runTime = site.CurrentRunTime();
            var stamped = StampedWriter.Open(environment, writer, stamp, runTime);

            LogOwnSite(stamped, null, new SitePayload(
                environment.Name, now.WallClock, first.Incarnation!.Value, ValueMap<IncarnationId, Sequence>.Empty, ValueSet<EntityId>.Empty));

            var administrator = CreatePrincipal(stamped, AdministratorName);
            var credential = new EntityRef(EntityKind.LocalCredential, administrator.Id);
            var credentialPayload = new LocalCredentialPayload(string.Empty, IsEnabled: true, IsBreakGlass: false, MustChangePassword: true);
            var credentialOrigin = stamped.Log(credential, OperationKind.Create, PurgeScope.Empty, credentialPayload, actor: null);
            writer.Add(new LocalCredentialRow
            {
                PrincipalId = administrator.Id,
                PasswordHash = credentialPayload.PasswordHash,
                IsEnabled = credentialPayload.IsEnabled,
                IsBreakGlass = credentialPayload.IsBreakGlass,
                MustChangePassword = credentialPayload.MustChangePassword,
                FieldHlcs = stamped.FieldHlcs(
                    nameof(LocalCredentialRow.PasswordHash), nameof(LocalCredentialRow.IsEnabled),
                    nameof(LocalCredentialRow.IsBreakGlass), nameof(LocalCredentialRow.MustChangePassword)),
                UpdatedHlc = stamped.Hlc,
                Origin = credentialOrigin,
            });

            var roleId = RoleAssignmentId(PrincipalKind.User, administrator.Id, SystemRole.SystemAdministrator);
            var rolePayload = new RoleAssignmentPayload(PrincipalKind.User, administrator.Id, SystemRole.SystemAdministrator, IsRevoked: false);
            var roleOrigin = stamped.Log(new EntityRef(EntityKind.RoleAssignment, roleId), OperationKind.Create, PurgeScope.Empty, rolePayload, actor: null);
            writer.Add(new RoleAssignmentRow
            {
                Id = roleId,
                SubjectKind = rolePayload.SubjectKind,
                SubjectId = rolePayload.SubjectId,
                SystemRole = rolePayload.SystemRole,
                IsRevoked = rolePayload.IsRevoked,
                UpdatedHlc = stamped.Hlc,
                Origin = roleOrigin,
            });

            var jobs = CreatePrincipal(stamped, JobsName);
            stamped.Audit(
                AuditClass.Administrative,
                AuditActions.SiteInitialised,
                null,
                new EntityRef(EntityKind.Site, new EntityId(environment.Site.Value)),
                new { Incarnation = first.Incarnation, Administrator = administrator.Id, Jobs = jobs.Id });
            await writer.Put(new SiteStateRow { Site = environment.Site, Mode = ServiceMode.Open }, cancellationToken);
            return TransactionEnd<SiteBootstrapResult>.Committed(new SiteBootstrapResult(administrator, jobs), stamp.Complete(runTime));
        }
    }
}
