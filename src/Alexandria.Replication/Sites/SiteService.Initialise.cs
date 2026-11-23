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

    /// <summary>The derived identifier of a role assignment (N-2, R-3); see <see cref="DerivedIds.RoleAssignment"/>.</summary>
    public static EntityId RoleAssignmentId(PrincipalKind subjectKind, EntityId subject, SystemRole role) =>
        DerivedIds.RoleAssignment(subjectKind, subject, role);

    /// <summary>
    /// Writes the site row of an instance's own site and logs it (R-7: only the site writes it): its
    /// creation where the rows hold none, an update otherwise, which leaves its coordinates (N-3).
    /// </summary>
    private static Task<ChangeEnvelope> LogOwnSite(StampedWriter writer, SiteRow? existing, SitePayload payload)
    {
        var entity = new EntityRef(EntityKind.Site, new EntityId(writer.Environment.Site.Value));
        return writer.Record(entity, existing is null ? OperationKind.Create : OperationKind.Update, PurgeScope.Empty, payload, actor: null);
    }

    private static async Task<EntityRef> CreatePrincipal(StampedWriter writer, string displayName)
    {
        var entity = new EntityRef(EntityKind.Principal, writer.Environment.NewId());
        await writer.Record(
            entity,
            OperationKind.Create,
            PurgeScope.Empty,
            new PrincipalPayload(PrincipalKind.User, displayName, null, null, null, IsDisabled: false),
            actor: null);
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
            var stamped = await StampedWriter.Open(environment, writer, stamp, runTime, cancellationToken);

            await LogOwnSite(stamped, null, new SitePayload(
                environment.Name,
                now.WallClock,
                first.Incarnation!.Value,
                stamped.Hlc,
                ValueMap<IncarnationId, Sequence>.Empty,
                ValueSet<EntityId>.Empty));

            var administrator = await CreatePrincipal(stamped, AdministratorName);
            await stamped.Record(
                new EntityRef(EntityKind.LocalCredential, administrator.Id),
                OperationKind.Create,
                PurgeScope.Empty,
                new LocalCredentialPayload(string.Empty, IsEnabled: true, IsBreakGlass: false, MustChangePassword: true),
                actor: null,
                new ValueSet<EntityRef>([administrator]));

            var roleId = DerivedIds.RoleAssignment(PrincipalKind.User, administrator.Id, SystemRole.SystemAdministrator);
            await stamped.Record(
                new EntityRef(EntityKind.RoleAssignment, roleId),
                OperationKind.SetMember,
                PurgeScope.Empty,
                new RoleAssignmentPayload(PrincipalKind.User, administrator.Id, SystemRole.SystemAdministrator, IsRevoked: false, Created: true),
                actor: null,
                new ValueSet<EntityRef>([administrator]));

            var jobs = await CreatePrincipal(stamped, JobsName);
            await stamped.Audit(
                AuditClass.Administrative,
                AuditActions.SiteInitialised,
                null,
                new EntityRef(EntityKind.Site, new EntityId(environment.Site.Value)),
                new { Incarnation = first.Incarnation, Administrator = administrator.Id, Jobs = jobs.Id });
            await writer.Put(
                new SiteStateRow { Site = environment.Site, Mode = ServiceMode.Open, ProjectionRuleVersion = site._build.Rules.Current.Value },
                cancellationToken);
            return TransactionEnd<SiteBootstrapResult>.Committed(new SiteBootstrapResult(administrator, jobs), stamp.Complete(runTime));
        }
    }
}
