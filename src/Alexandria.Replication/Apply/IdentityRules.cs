using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;
using Alexandria.Replication.Sites;
using static Alexandria.Replication.Apply.Rule;

namespace Alexandria.Replication.Apply;

/// <summary>
/// The rules of sites, principals, credentials, system roles, local groups, audit events and global
/// settings. Their purge scope is empty (X-9).
/// </summary>
internal static class IdentityRules
{
    public static IEnumerable<ChangeRule> All() =>
    [
        Of<SitePayload>(EntityKind.Site, OperationKind.Create, ScopeRow.Empty, ApplySite),
        Of<SitePayload>(EntityKind.Site, OperationKind.Update, ScopeRow.Empty, ApplySite),
        Of<PrincipalPayload>(EntityKind.Principal, OperationKind.Create, ScopeRow.Empty, CreatePrincipal),
        Of<PrincipalUpdatePayload>(EntityKind.Principal, OperationKind.Update, ScopeRow.Empty, UpdatePrincipal),
        Of<LocalCredentialPayload>(EntityKind.LocalCredential, OperationKind.Create, ScopeRow.Empty, CreateCredential),
        Of<LocalCredentialUpdatePayload>(EntityKind.LocalCredential, OperationKind.Update, ScopeRow.Empty, UpdateCredential),
        Relation<RoleAssignmentRow, RoleAssignmentPayload>(
            EntityKind.RoleAssignment,
            ScopeRow.Empty,
            p => p.Created,
            (c, p) => new RoleAssignmentRow
            {
                Id = c.EntityId,
                SubjectKind = p.SubjectKind,
                SubjectId = p.SubjectId,
                SystemRole = p.SystemRole,
                IsRevoked = p.IsRevoked,
                UpdatedHlc = c.Hlc,
                OriginHlc = c.Hlc,
                Origin = c.Coordinates,
            },
            r => r.UpdatedHlc,
            (held, written) => held with { IsRevoked = written.IsRevoked, UpdatedHlc = written.UpdatedHlc },
            (held, written) => held with { Origin = written.Origin, OriginHlc = written.OriginHlc }),
        Relation<LocalGroupMembershipRow, LocalGroupMembershipPayload>(
            EntityKind.LocalGroupMembership,
            ScopeRow.Empty,
            p => p.Created,
            (c, p) => new LocalGroupMembershipRow
            {
                Id = c.EntityId,
                GroupId = p.GroupId,
                MemberId = p.MemberId,
                IsMember = p.IsMember,
                UpdatedHlc = c.Hlc,
                OriginHlc = c.Hlc,
                Origin = c.Coordinates,
            },
            r => r.UpdatedHlc,
            (held, written) => held with { IsMember = written.IsMember, UpdatedHlc = written.UpdatedHlc },
            (held, written) => held with { Origin = written.Origin, OriginHlc = written.OriginHlc }),
        Of<AuditEventPayload>(EntityKind.AuditEvent, OperationKind.Create, ScopeRow.Empty, CreateAuditEvent),
        Of<SettingPayload>(EntityKind.Setting, OperationKind.Create, ScopeRow.Empty, WriteSetting),
        Of<SettingPayload>(EntityKind.Setting, OperationKind.Update, ScopeRow.Empty, WriteSetting),
    ];

    /// <summary>
    /// A site's own row, which only that site writes (R-7). Its incarnation registers are updated
    /// in the fixed order of I-5; its name and served spaces are registers (R-1); between two
    /// creations of it, by two incarnations of the site, the one with the lowest HLC keeps its
    /// creation time and coordinates (N-2, N-3).
    /// </summary>
    private static async Task<ChangeDisposition> ApplySite(IRuleContext context, ChangeEnvelope change)
    {
        var payload = Payload<SitePayload>(change);
        var site = new SiteId(change.EntityId.Value);
        var incoming = new IncarnationCandidate(payload.CurrentIncarnation, payload.CurrentIncarnationHlc);
        var existing = await context.Find<SiteRow>(change.EntityId);
        var stored = existing is null ? (IncarnationCandidate?)null : new IncarnationCandidate(existing.CurrentIncarnation, existing.CurrentIncarnationHlc);
        // I-3: every fence is at least this site's received sequence for its incarnation, so the
        // received sequence of every incarnation the update names is read, not only the candidates'.
        var received = new Dictionary<IncarnationId, Sequence>();
        var named = new[] { stored, incoming }.OfType<IncarnationCandidate>().Select(c => c.Incarnation)
            .Concat(existing?.RetiredIncarnations.Keys ?? [])
            .Concat(payload.RetiredIncarnations.Keys)
            .Distinct();
        foreach (var incarnation in named)
        {
            received[incarnation] = await context.Received(new OriginStream(site, incarnation));
        }

        var outcome = IncarnationUpdate.Evaluate(
            stored,
            existing?.RetiredIncarnations ?? ValueMap<IncarnationId, Sequence>.Empty,
            incoming,
            payload.RetiredIncarnations,
            i => received.GetValueOrDefault(i, Sequence.Zero));

        if (existing is null)
        {
            var row = new SiteRow
            {
                Id = site,
                Name = payload.Name,
                CreatedAt = payload.CreatedAt,
                CurrentIncarnation = outcome.Shown.Incarnation,
                CurrentIncarnationHlc = outcome.Shown.AdoptionHlc,
                RetiredIncarnations = outcome.Retired,
                ServedEmbeddingSpaces = payload.ServedEmbeddingSpaces,
                FieldHlcs = new ValueMap<string, Hlc>([
                    KeyValuePair.Create(nameof(SiteRow.Name), change.Hlc),
                    KeyValuePair.Create(nameof(SiteRow.ServedEmbeddingSpaces), change.Hlc)]),
                UpdatedHlc = change.Hlc,
                OriginHlc = change.Hlc,
                Origin = change.Coordinates,
            };

            // I-5 (decisions 58 and 86): what exchanges said of the site's incarnations while its row
            // was not held is merged by the transaction that applies the row, whichever that is, at
            // its end, after every change it brings (IncarnationMerge.MergeKept): merged here, a fence
            // it set would not count the changes of this batch that follow the row.
            context.SiteRowsArrived.Add(site);
            context.Add(row);
            context.Arrived.Add(change.Entity);
            return ChangeDisposition.Applied;
        }

        var creation = change.Operation == OperationKind.Create;
        if (creation && existing.Origin == change.Coordinates)
        {
            return ChangeDisposition.Replayed;
        }

        var merge = new FieldMerge(existing.FieldHlcs, change.Hlc);
        var merged = existing with
        {
            CurrentIncarnation = outcome.Shown.Incarnation,
            CurrentIncarnationHlc = outcome.Shown.AdoptionHlc,
            RetiredIncarnations = outcome.Retired,
            Name = RowRules.Take(merge, nameof(SiteRow.Name), new FieldValue<string>(payload.Name), existing.Name),
            ServedEmbeddingSpaces = RowRules.Take(
                merge, nameof(SiteRow.ServedEmbeddingSpaces), new FieldValue<ValueSet<EntityId>>(payload.ServedEmbeddingSpaces), existing.ServedEmbeddingSpaces),
        };
        merged = merged with { FieldHlcs = merge.FieldHlcs, UpdatedHlc = merge.Highest };
        if (creation && CreationOrder.Precedes(change.Coordinates, change.Hlc, existing.Origin, existing.OriginHlc))
        {
            merged = merged with { CreatedAt = payload.CreatedAt, Origin = change.Coordinates, OriginHlc = change.Hlc };
        }

        // The incarnation registers an adoption writes carry its own HLC: where they hold it already,
        // the handshake having merged the adoption first, the same write has arrived again, as for any
        // register that holds a write's HLC (D-7, R-1; decision 51, the fuzzer's 94).
        var heldAdoption = payload.CurrentIncarnationHlc == change.Hlc
            && stored is { } shown && shown.Incarnation == payload.CurrentIncarnation && shown.AdoptionHlc == change.Hlc;
        return RowRules.Store(context, existing, merged, merge.HeldThisWrite || heldAdoption);
    }

    /// <summary>
    /// A principal: a local one, made at one site (N-1), or a directory one, whose identifier is
    /// derived and which two sites can create (N-2); its name and its disabled flag are registers, and
    /// the flag has no HLC where the creation did not give it (R-2).
    /// </summary>
    private static Task<ChangeDisposition> CreatePrincipal(IRuleContext context, ChangeEnvelope change)
    {
        var p = Payload<PrincipalPayload>(change);
        var row = new PrincipalRow
        {
            Id = change.EntityId,
            Kind = p.Kind,
            DisplayName = p.DisplayName,
            IdentityProvider = p.IdentityProvider,
            Realm = p.Realm,
            ExternalId = p.ExternalId,
            IsDisabled = p.IsDisabled?.Value ?? false,
            FieldHlcs = Clocks(change.Hlc, (nameof(PrincipalRow.DisplayName), true), (nameof(PrincipalRow.IsDisabled), p.IsDisabled is not null)),
            UpdatedHlc = change.Hlc,
            OriginHlc = change.Hlc,
            Origin = change.Coordinates,
        };
        if (p.IdentityProvider is null)
        {
            return RowRules.CreateOnce(context, change.EntityId, change, () => row);
        }

        return RowRules.CreateContested(
            context,
            change.EntityId,
            change,
            row,
            (held, written) => MergePrincipal(held, written.OriginHlc, new PrincipalUpdatePayload(new(p.DisplayName), p.IsDisabled)),
            (held, written) => held with
            {
                Kind = written.Kind,
                IdentityProvider = written.IdentityProvider,
                Realm = written.Realm,
                ExternalId = written.ExternalId,
                Origin = written.Origin,
                OriginHlc = written.OriginHlc,
            });
    }

    private static Task<ChangeDisposition> UpdatePrincipal(IRuleContext context, ChangeEnvelope change)
    {
        var p = Payload<PrincipalUpdatePayload>(change);
        return RowRules.Update<PrincipalRow>(context, change.EntityId, change, held => MergePrincipal(held, change.Hlc, p));
    }

    private static (PrincipalRow, bool) MergePrincipal(PrincipalRow held, Hlc hlc, PrincipalUpdatePayload p)
    {
        var m = new FieldMerge(held.FieldHlcs, hlc);
        var row = held with
        {
            DisplayName = RowRules.Take(m, nameof(PrincipalRow.DisplayName), p.DisplayName, held.DisplayName),
            IsDisabled = RowRules.Take(m, nameof(PrincipalRow.IsDisabled), p.IsDisabled, held.IsDisabled),
        };
        return (row with { FieldHlcs = m.FieldHlcs, UpdatedHlc = m.Highest }, m.HeldThisWrite);
    }

    /// <summary>
    /// A local credential, keyed by its principal so that two creations are one row (N-2); each field a
    /// register (R-2), and one the creation was given no value for reads as its default and has no HLC.
    /// </summary>
    private static Task<ChangeDisposition> CreateCredential(IRuleContext context, ChangeEnvelope change)
    {
        var p = Payload<LocalCredentialPayload>(change);
        var row = new LocalCredentialRow
        {
            PrincipalId = change.EntityId,
            SignInName = p.SignInName,
            PasswordHash = p.PasswordHash?.Value ?? string.Empty,
            IsEnabled = p.IsEnabled?.Value ?? true,
            IsBreakGlass = p.IsBreakGlass?.Value ?? false,
            MustChangePassword = p.MustChangePassword?.Value ?? false,
            FieldHlcs = Clocks(
                change.Hlc,
                (nameof(LocalCredentialRow.PasswordHash), p.PasswordHash is not null),
                (nameof(LocalCredentialRow.IsEnabled), p.IsEnabled is not null),
                (nameof(LocalCredentialRow.IsBreakGlass), p.IsBreakGlass is not null),
                (nameof(LocalCredentialRow.MustChangePassword), p.MustChangePassword is not null),
                (nameof(LocalCredentialRow.SignInName), p.SignInName is not null)),
            UpdatedHlc = change.Hlc,
            OriginHlc = change.Hlc,
            Origin = change.Coordinates,
        };
        return RowRules.CreateContested(
            context,
            change.EntityId,
            change,
            row,
            (held, written) => MergeCredential(
                held,
                written.OriginHlc,
                new LocalCredentialUpdatePayload(
                    p.PasswordHash, p.IsEnabled, p.IsBreakGlass, p.MustChangePassword, p.SignInName is { } name ? new(name) : null)),
            (held, written) => held with { Origin = written.Origin, OriginHlc = written.OriginHlc });
    }

    private static Task<ChangeDisposition> UpdateCredential(IRuleContext context, ChangeEnvelope change)
    {
        var p = Payload<LocalCredentialUpdatePayload>(change);
        return RowRules.Update<LocalCredentialRow>(context, change.EntityId, change, held => MergeCredential(held, change.Hlc, p));
    }

    private static (LocalCredentialRow, bool) MergeCredential(LocalCredentialRow held, Hlc hlc, LocalCredentialUpdatePayload p)
    {
        var m = new FieldMerge(held.FieldHlcs, hlc);
        var row = held with
        {
            PasswordHash = RowRules.Take(m, nameof(LocalCredentialRow.PasswordHash), p.PasswordHash, held.PasswordHash),
            IsEnabled = RowRules.Take(m, nameof(LocalCredentialRow.IsEnabled), p.IsEnabled, held.IsEnabled),
            IsBreakGlass = RowRules.Take(m, nameof(LocalCredentialRow.IsBreakGlass), p.IsBreakGlass, held.IsBreakGlass),
            MustChangePassword = RowRules.Take(m, nameof(LocalCredentialRow.MustChangePassword), p.MustChangePassword, held.MustChangePassword),
            SignInName = RowRules.Take(m, nameof(LocalCredentialRow.SignInName), p.SignInName, held.SignInName),
        };
        return (row with { FieldHlcs = m.FieldHlcs, UpdatedHlc = m.Highest }, m.HeldThisWrite);
    }

    /// <summary>An audit event: immutable history (R-5), made at one site.</summary>
    /// <summary>
    /// An audit event, created once (R-5). This site keeps when it first stored it, apart from the
    /// change row, so that the retention of activity events measures its age on both clocks once that
    /// row is pruned (K-2, K-3).
    /// </summary>
    private static async Task<ChangeDisposition> CreateAuditEvent(IRuleContext context, ChangeEnvelope change)
    {
        var disposition = await CreateAuditEventRow(context, change);
        if (disposition.Kind is DispositionKind.Applied or DispositionKind.Replayed)
        {
            await context.Received(ReceiptKind.AuditEvent, ReceiptKeys.Audit(change.EntityId), Payload<AuditEventPayload>(change).Class);
        }

        return disposition;
    }

    private static Task<ChangeDisposition> CreateAuditEventRow(IRuleContext context, ChangeEnvelope change)
    {
        var p = Payload<AuditEventPayload>(change);
        return RowRules.CreateOnce(context, change.EntityId, change, () => new AuditEventRow
        {
            Id = change.EntityId,
            Hlc = change.Hlc,
            CreatedAt = change.CreatedAt,
            Class = p.Class,
            SiteId = p.SiteId,
            ActorId = change.ActorId,
            Action = p.Action,
            TargetType = p.TargetType,
            TargetId = p.TargetId,
            Details = p.Details,
            Origin = change.Coordinates,
        });
    }

    /// <summary>A global setting: one register, its row derived from its key (N-2).</summary>
    private static async Task<ChangeDisposition> WriteSetting(IRuleContext context, ChangeEnvelope change)
    {
        var p = Payload<SettingPayload>(change);
        var written = new GlobalSettingRow
        {
            Id = change.EntityId,
            Key = p.Key,
            Value = p.Value,
            UpdatedHlc = change.Hlc,
            OriginHlc = change.Hlc,
            Origin = change.Coordinates,
        };
        static (GlobalSettingRow, bool) Merge(GlobalSettingRow held, GlobalSettingRow written)
        {
            var (takes, same) = FieldMerge.Single(held.UpdatedHlc, written.UpdatedHlc);
            return (takes ? held with { Value = written.Value, UpdatedHlc = written.UpdatedHlc } : held, same);
        }

        return change.Operation == OperationKind.Create
            ? await RowRules.CreateContested(context, change.EntityId, change, written, Merge, (held, w) => held with { Key = w.Key, Origin = w.Origin, OriginHlc = w.OriginHlc })
            : await RowRules.Update<GlobalSettingRow>(context, change.EntityId, change, held => Merge(held, written));
    }

    /// <summary>The field clocks of a row created with every named field at one HLC (T-2).</summary>
    public static ValueMap<string, Hlc> Clocks(Hlc hlc, params string[] fields) => new(fields.Select(f => KeyValuePair.Create(f, hlc)));

    /// <summary>The field clocks of a row whose creation gave some of its registers: those have its HLC, and the others none (R-2).</summary>
    public static ValueMap<string, Hlc> Clocks(Hlc hlc, params (string Name, bool Given)[] fields) =>
        Clocks(hlc, [.. fields.Where(f => f.Given).Select(f => f.Name)]);

}
