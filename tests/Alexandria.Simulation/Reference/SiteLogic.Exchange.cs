using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Reference;

// Incarnations, the handshake and what a responder serves, a first start, and the seed.

/// <summary>One incarnation a site reports: current with its adoption HLC, or retired with its fence, and the head it holds.</summary>
internal sealed record IncarnationEntry(SiteId Site, IncarnationId Incarnation, bool IsCurrent, Hlc? Hlc, Sequence? Fence, Sequence Head)
{
    public OriginStream Stream => new(Site, Incarnation);

    public JsonObject ToJson()
    {
        var json = new JsonObject
        {
            ["S"] = Site.Value.ToString("D", CultureInfo.InvariantCulture),
            ["I"] = Incarnation.Value.ToString("D", CultureInfo.InvariantCulture),
            ["C"] = IsCurrent,
            ["Head"] = Head.Value,
        };
        if (Hlc is { } hlc)
        {
            json["Hlc"] = Payload.WriteHlc(hlc);
        }

        if (Fence is { } fence)
        {
            json["Fence"] = fence.Value;
        }

        return json;
    }

    public static IncarnationEntry FromJson(JsonNode node) => new(
        new SiteId(Guid.Parse((string)node["S"]!)),
        new IncarnationId(Guid.Parse((string)node["I"]!)),
        (bool)node["C"]!,
        node["Hlc"] is { } hlc ? Payload.ReadHlc(hlc) : null,
        node["Fence"] is { } fence ? new Sequence((long)fence) : null,
        new Sequence((long)node["Head"]!));
}

/// <summary>What a seed export carries: replicated rows, the cursors to start from, and what the exporter knows of incarnations.</summary>
internal sealed record SeedPayload(
    SiteId Exporter,
    RegisterState Rows,
    ValueMap<OriginStream, Sequence> Cursors,
    IReadOnlyList<(SiteId Site, IncarnationId Incarnation, Hlc Hlc)> Current,
    IReadOnlyList<(IncarnationId Incarnation, SiteId Site, Sequence Fence)> Retired)
{
    private static readonly ConcurrentDictionary<string, SeedPayload> s_vault = new();
    private static long s_last;

    /// <summary>
    /// The bytes of a seed name its rows; the rows themselves, immutable values of the contract, are kept
    /// in a vault of this process. This is the one place the model does not write rows out as bytes: it is
    /// acceptable for now, and a seed written by this model cannot be read by another process.
    /// </summary>
    public SeedFile ToFile()
    {
        var token = Interlocked.Increment(ref s_last).ToString("D12", CultureInfo.InvariantCulture);
        s_vault[token] = this;
        return new SeedFile(System.Text.Encoding.UTF8.GetBytes(token));
    }

    public static SeedPayload FromFile(SeedFile file) =>
        s_vault.TryGetValue(System.Text.Encoding.UTF8.GetString(file.Content.Span), out var payload)
            ? payload
            : throw new ArgumentException("The seed was not written by the reference model.", nameof(file));
}

internal sealed partial class SiteLogic
{
    // ---- A first start ---------------------------------------------------------------------------------

    /// <summary>I-1: the first incarnation, and the bootstrap administrator and jobs principals, in one transaction.</summary>
    public SiteBootstrap Initialise()
    {
        Store.Incarnation = IncarnationId.NewRandom(Context.Sources.Random);
        var monotonic = Context.Sources.Monotonic;
        Store.CorroboratedWall = Now;
        Store.CorroboratedSinceBoot = monotonic.SinceBootIncludingSuspend;
        var hlc = Stamp();
        Store.CurrentIncarnations[Site] = (Store.Incarnation.Value, hlc);
        var administrator = new EntityRef(EntityKind.Principal, NewId());
        var jobs = new EntityRef(EntityKind.Principal, NewId());
        var tx = new Transaction(this, hlc, administrator);
        tx.Add(EntityKind.Site, new EntityId(Site.Value), OperationKind.Create, SiteBody(Store.Incarnation.Value, []));
        tx.Add(EntityKind.Principal, administrator.Id, OperationKind.Create, new JsonObject { ["Kind"] = nameof(PrincipalKind.User), ["DisplayName"] = "Administrator" });
        tx.Add(
            EntityKind.LocalCredential,
            administrator.Id,
            OperationKind.Create,
            new JsonObject
            {
                ["Principal"] = Payload.Ref(administrator),
                ["PasswordHash"] = RowIds.PasswordHash("bootstrap"),
                ["IsEnabled"] = true,
                ["IsBreakGlass"] = false,
                ["MustChangePassword"] = false,
            },
            [administrator]);
        tx.Add(
            EntityKind.RoleAssignment,
            RowIds.Relation("RoleAssignment", Payload.Ref(administrator), nameof(SystemRole.SystemAdministrator)),
            OperationKind.SetMember,
            new JsonObject
            {
                ["Subject"] = Payload.Ref(administrator),
                ["Object"] = null,
                ["SystemRole"] = nameof(SystemRole.SystemAdministrator),
                ["Flag"] = false,
                ["Created"] = true,
            },
            [administrator]);
        tx.Add(EntityKind.Principal, jobs.Id, OperationKind.Create, new JsonObject { ["Kind"] = nameof(PrincipalKind.User), ["DisplayName"] = "Jobs" });
        return new SiteBootstrap(administrator, jobs);
    }

    private static JsonObject SiteBody(IncarnationId incarnation, IEnumerable<KeyValuePair<OriginStream, Sequence>> retired) => new()
    {
        ["Incarnation"] = incarnation.Value.ToString("D", CultureInfo.InvariantCulture),
        ["Retired"] = Payload.WriteMap(retired),
        ["Served"] = new JsonArray(),
    };

    // ---- Incarnations (I-3, I-4, I-5) --------------------------------------------------------------------

    /// <summary>What this site knows of incarnations, with the heads it holds.</summary>
    public List<IncarnationEntry> Entries() =>
    [
        .. Store.CurrentIncarnations.OrderBy(e => e.Key).Select(e => new IncarnationEntry(e.Key, e.Value.Incarnation, true, e.Value.Hlc, null, Received(new OriginStream(e.Key, e.Value.Incarnation)))),
        .. Store.Retired.OrderBy(e => e.Value.Site).ThenBy(e => e.Key).Select(e => new IncarnationEntry(e.Value.Site, e.Key, false, null, e.Value.Fence, Received(new OriginStream(e.Value.Site, e.Key)))),
    ];

    /// <summary>
    /// I-5, in its fixed order: (1) merge the incoming retired map into the local one, each fence the
    /// maximum of the reported one and this site's received sequence (I-3); (2) remove every retired key
    /// from the candidates; (3) the highest remaining candidate is current, and every other is retired
    /// with a fence equal to this site's received sequence for it.
    /// </summary>
    public void Learn(IEnumerable<IncarnationEntry> entries)
    {
        var incoming = entries.ToList();
        foreach (var entry in incoming.Where(e => e.Fence is not null))
        {
            var fence = entry.Fence!.Value;
            var received = Received(entry.Stream);
            var merged = new Sequence(Math.Max(fence.Value, received.Value));
            Store.Retired[entry.Incarnation] = Store.Retired.TryGetValue(entry.Incarnation, out var held) && held.Fence >= merged ? held : (entry.Site, merged);
        }

        foreach (var site in incoming.Where(e => e.IsCurrent).Select(e => e.Site).Distinct().ToList())
        {
            var candidates = new List<(IncarnationId Incarnation, Hlc Hlc)>();
            if (Store.CurrentIncarnations.TryGetValue(site, out var stored))
            {
                candidates.Add(stored);
            }

            candidates.AddRange(incoming.Where(e => e.IsCurrent && e.Site == site).Select(e => (e.Incarnation, e.Hlc!.Value)));
            var remaining = candidates.Where(c => !Store.Retired.ContainsKey(c.Incarnation)).Distinct().OrderBy(c => c.Hlc).ThenBy(c => c.Incarnation).ToList();
            if (remaining.Count == 0)
            {
                Store.CurrentIncarnations.Remove(site);
                continue;
            }

            var current = remaining[^1];
            foreach (var other in remaining.Take(remaining.Count - 1))
            {
                Store.Retired[other.Incarnation] = (site, Received(new OriginStream(site, other.Incarnation)));
            }

            Store.CurrentIncarnations[site] = current;
        }

        if (Store.Incarnation is { } mine && Store.Retired.ContainsKey(mine))
        {
            throw new SiteHostNotImplementedException("self-fencing of a retired instance (I-8)", "stage 3 of P0-7 (incarnations)");
        }
    }

    // ---- The handshake ----------------------------------------------------------------------------------------

    public JsonObject Request(string kind)
    {
        var buffered = Buffered();
        return new JsonObject
        {
            ["Kind"] = kind,
            ["Wall"] = Now.UtcTicks,
            ["Rules"] = RulesJson(),
            ["Acks"] = Payload.WriteMap(Streams().Select(s => KeyValuePair.Create(s, Applied(s, buffered)))),
            ["Incs"] = new JsonArray([.. Entries().Select(e => (JsonNode?)e.ToJson())]),
        };
    }

    private JsonObject RulesJson() => new() { ["Cur"] = Build.Rules.Current.Value, ["Min"] = Build.Rules.MinimumCompatible.Value };

    private static RuleVersions ReadRules(JsonNode node) =>
        new(new RuleVersion((int)node["Cur"]!), new RuleVersion((int)node["Min"]!));

    /// <summary>P-9: one side's version is below the other's minimum compatible version.</summary>
    private bool RulesRefused(RuleVersions theirs) =>
        theirs.Current < Build.Rules.MinimumCompatible || Build.Rules.Current < theirs.MinimumCompatible;

    /// <summary>Answers one request of a registered peer (K-4); a handshake is recorded, the read-only incarnation call is not.</summary>
    public JsonObject Respond(SiteId caller, JsonObject request)
    {
        JsonObject Refusal(string result) => new() { ["Result"] = result };
        if (!Store.Peers.TryGetValue(caller, out var peer))
        {
            return Refusal("NotRegistered");
        }

        if (peer.Status == PeerStatus.Deregistered)
        {
            return Refusal("Deregistered");
        }

        var kind = (string)request["Kind"]!;
        if (kind == "Changes")
        {
            return Serve(request);
        }

        if (kind == "Chunks")
        {
            return new JsonObject { ["Result"] = "Ok", ["Chunks"] = new JsonArray() };
        }

        if (kind == "Pull")
        {
            var theirs = ReadRules(request["Rules"]!);
            if (RulesRefused(theirs))
            {
                peer.BelowMinimum = theirs.Current < Build.Rules.MinimumCompatible;
                return Refusal("RuleVersion");
            }

            peer.BelowMinimum = false;

            peer.Acknowledged = Payload.ReadMap((JsonObject)request["Acks"]!).ToDictionary(e => e.Key, e => e.Value);
            Learn(((JsonArray)request["Incs"]!).Select(n => IncarnationEntry.FromJson(n!)));
        }

        return new JsonObject
        {
            ["Result"] = "Ok",
            ["Wall"] = Now.UtcTicks,
            ["Rules"] = RulesJson(),
            ["Incs"] = new JsonArray([.. Entries().Select(e => (JsonNode?)e.ToJson())]),
        };
    }

    /// <summary>I-7: a responder serves every stream it holds, whoever its origin, in sequence order, up to the head it holds.</summary>
    private JsonObject Serve(JsonObject request)
    {
        var stream = Payload.ParseStream((string)request["Stream"]!);
        var after = (long)request["After"]!;
        var through = Math.Min((long)request["Through"]!, Received(stream).Value);
        var limit = (int)(long)request["Limit"]!;
        var changes = Store.Records
            .Where(r => r.Stream == stream && r.Disposition is not { Kind: DispositionKind.Rejected })
            .Where(r => r.Envelope.Coordinates.Sequence.Value > after && r.Envelope.Coordinates.Sequence.Value <= through)
            .OrderBy(r => r.Envelope.Coordinates.Sequence)
            .Take(limit)
            .Select(r => (JsonNode?)Wire.Write(r.Envelope));
        return new JsonObject { ["Result"] = "Ok", ["Changes"] = new JsonArray([.. changes]) };
    }

    /// <summary>
    /// The puller's evaluation of a handshake answer: the refusals, the peer's record, the incarnations
    /// merged (I-5), and the streams it selects (I-7): each from what it holds to the head, or the fence.
    /// </summary>
    public PullHandshake EvaluateHandshake(SiteId peerSite, JsonObject answer, List<DeliveredChange> fromBuffer)
    {
        var result = (string)answer["Result"]!;
        Store.Peers.TryGetValue(peerSite, out var peer);
        if (result == "NotRegistered")
        {
            if (peer is not null)
            {
                peer.RefusedAsNotRegistered = true;
            }

            return new PullHandshake(ExchangeResult.NotRegistered);
        }

        if (result == "Deregistered")
        {
            throw new SiteHostNotImplementedException("the deregistration refusal (K-4)", "stage 3 of P0-7 (deregistration)");
        }

        if (result == "RuleVersion" || RulesRefused(ReadRules(answer["Rules"]!)))
        {
            if (peer is not null && answer["Rules"] is { } theirs)
            {
                peer.BelowMinimum = ReadRules(theirs).Current < Build.Rules.MinimumCompatible;
            }

            return new PullHandshake(ExchangeResult.RefusedRuleVersion);
        }

        var entries = ((JsonArray)answer["Incs"]!).Select(n => IncarnationEntry.FromJson(n!)).ToList();
        Learn(entries);
        if (peer is not null)
        {
            peer.RefusedAsNotRegistered = false;
            peer.BelowMinimum = false;
            peer.LastSuccessAt = Now;
            peer.ReportedRules = ReadRules(answer["Rules"]!);
            peer.ReportedHeads = entries.ToDictionary(e => e.Stream, e => e.Head);
        }

        // T-4: the buffer is judged again in every exchange, under the build as it is now.
        foreach (var record in Store.Records)
        {
            record.JudgedUnder = Build;
        }

        Rejudge(null, fromBuffer);

        var streams = new List<StreamExtent>();
        foreach (var entry in entries.OrderBy(e => e.Stream))
        {
            if (entry.Stream == CurrentStream)
            {
                continue;
            }

            var through = Store.Retired.TryGetValue(entry.Incarnation, out var fence) ? new Sequence(Math.Min(entry.Head.Value, fence.Fence.Value)) : entry.Head;
            var after = Received(entry.Stream);
            if (after < through)
            {
                streams.Add(new StreamExtent(entry.Stream, after, through));
            }
        }

        return new PullHandshake(ExchangeResult.Completed) { Streams = new ValueList<StreamExtent>(streams), FromBuffer = new ValueList<DeliveredChange>(fromBuffer) };
    }

    // ---- The seed ----------------------------------------------------------------------------------------------

    /// <summary>The seed export: the rows as they are now, and the cursors to start from (replication document, "Seeding").</summary>
    public SeedPayload ExportSeed()
    {
        var buffered = Buffered();
        var cursors = Streams().ToDictionary(s => s, s => Applied(s, buffered));
        cursors[CurrentStream] = new Sequence(Store.OwnSequence);
        return new SeedPayload(
            Site,
            Rows(),
            new ValueMap<OriginStream, Sequence>(cursors),
            [.. Store.CurrentIncarnations.Select(e => (e.Key, e.Value.Incarnation, e.Value.Hlc))],
            [.. Store.Retired.Select(e => (e.Key, e.Value.Site, e.Value.Fence))]);
    }

    /// <summary>
    /// Loads a seed on an empty store and adopts a new incarnation (I-1, I-6, I-9): the peer's HLCs are
    /// merged first, the old incarnation of this site, if the exporter knew one, is retired at what was
    /// received of it, and the adoption is written under the new incarnation.
    /// </summary>
    public RestoreReport LoadSeed(SeedPayload seed, IReadOnlyList<IncarnationEntry>? reported)
    {
        Store.BaseRows = seed.Rows;
        foreach (var (stream, sequence) in seed.Cursors)
        {
            Store.Cursors[stream] = new CursorRecord(sequence, null);
        }

        foreach (var (site, incarnation, hlc) in seed.Current)
        {
            Store.CurrentIncarnations[site] = (incarnation, hlc);
        }

        foreach (var (incarnation, site, fence) in seed.Retired)
        {
            Store.Retired[incarnation] = (site, fence);
        }

        // Ruling 8 of the second wave: loading a seed registers the exporter as an enabled peer, and fills nothing else site-local.
        // The registration writes the audit event any registration writes, in the adoption below, under the new incarnation.
        Store.Peers[seed.Exporter] = new PeerRecord();

        // I-6: merge the HLCs the peer reports before adopting.
        foreach (var entry in reported ?? [])
        {
            if (entry.Hlc is { } hlc)
            {
                AdvanceTo(hlc);
            }
        }

        if (reported is not null)
        {
            Learn(reported);
        }

        var monotonic = Context.Sources.Monotonic;
        Store.GuardBoot = null; // a seeded instance is judged as after a reboot (T-5).
        Store.CorroboratedWall = Now;
        Store.CorroboratedSinceBoot = monotonic.SinceBootIncludingSuspend;

        var incarnationId = IncarnationId.NewRandom(Context.Sources.Random);
        Store.Incarnation = incarnationId;
        var hlcOfAdoption = Stamp();
        var retiredHere = new List<KeyValuePair<OriginStream, Sequence>>();
        if (Store.CurrentIncarnations.TryGetValue(Site, out var old) && old.Incarnation != incarnationId)
        {
            var oldStream = new OriginStream(Site, old.Incarnation);

            // The peer's received sequence for the old incarnation is part of its fence (I-3).
            var fence = new Sequence(Math.Max(Received(oldStream).Value, reported?.FirstOrDefault(e => e.Incarnation == old.Incarnation)?.Head.Value ?? 0));
            Store.Retired[old.Incarnation] = (Site, fence);
            // I-7: the cursor of an incarnation of its own that it retired starts at what the site holds of it, not at the fence.
            Store.Cursors.TryAdd(oldStream, new CursorRecord(Received(oldStream), null));
        }

        Store.CurrentIncarnations[Site] = (incarnationId, hlcOfAdoption);
        retiredHere.AddRange(Store.Retired.Where(e => e.Value.Site == Site).Select(e => KeyValuePair.Create(new OriginStream(Site, e.Key), e.Value.Fence)));

        var hasRow = seed.Rows.SiteRows.ContainsKey(Site);
        var actor = new EntityRef(EntityKind.Principal, NewId());
        var tx = new Transaction(this, hlcOfAdoption, actor);
        tx.Add(EntityKind.Site, new EntityId(Site.Value), hasRow ? OperationKind.Update : OperationKind.Create, SiteBody(incarnationId, retiredHere));
        AddAudit(tx, AuditClass.Administrative, AuditActions.IncarnationAdopted, new EntityRef(EntityKind.Site, new EntityId(Site.Value)));
        AddAudit(tx, AuditClass.Administrative, AuditActions.PeerChanged, new EntityRef(EntityKind.Site, new EntityId(seed.Exporter.Value)));

        foreach (var entry in reported ?? [])
        {
            if (entry.Stream != CurrentStream)
            {
                Store.HighWaterMark[entry.Stream] = Store.Retired.TryGetValue(entry.Incarnation, out var retired)
                    ? new Sequence(Math.Min(entry.Head.Value, retired.Fence.Value))
                    : entry.Head;
            }
        }

        Store.Mode = SiteMode.Maintenance;
        Store.RestoreStep = RestoreStep.Adopted;
        return new RestoreReport(Context.Instance, RestoreStep.Adopted) { Incarnation = incarnationId };
    }

    /// <summary>Step 5: open once the high-water mark is reached and nothing below it is buffered.</summary>
    public RestoreReport CompleteRestore()
    {
        if (Store.Mode != SiteMode.Maintenance)
        {
            return new RestoreReport(Context.Instance, Store.RestoreStep ?? RestoreStep.Open) { Incarnation = Store.Incarnation };
        }

        var buffered = Buffered();
        var reached = Store.HighWaterMark.All(mark => Applied(mark.Key, buffered) >= mark.Value);
        if (!reached)
        {
            Store.RestoreStep = RestoreStep.Replaying;
            return new RestoreReport(Context.Instance, RestoreStep.Replaying) { Incarnation = Store.Incarnation };
        }

        Store.Mode = SiteMode.Open;
        Store.RestoreStep = RestoreStep.Open;
        return new RestoreReport(Context.Instance, RestoreStep.Open) { Incarnation = Store.Incarnation };
    }
}
