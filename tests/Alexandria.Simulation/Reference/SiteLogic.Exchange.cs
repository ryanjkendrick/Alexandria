using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using Alexandria.Simulation.Hosting;

namespace Alexandria.Simulation.Reference;

// Incarnations, the handshake and what a responder serves, a first start, and the seed.

/// <summary>One incarnation a site reports: current with its adoption HLC, or retired with its fence, and the head it holds.</summary>
internal sealed record IncarnationEntry(SiteId Site, IncarnationId Incarnation, bool IsCurrent, Hlc? Hlc, Sequence? Fence, Sequence Head)
{
    /// <summary>I-7, K-1: where the reporting site serves the stream from: its lowest row, or the sequence after its head when it holds no row.</summary>
    public Sequence Low { get; init; } = new(1);

    /// <summary>K-1 (decision 168): whether the message said from where its sender serves the stream. One from a build before that was reported does not, and is "no later word on it".</summary>
    public bool SaysFromWhere { get; init; } = true;

    /// <summary>I-10: the identifier of the change the reporting site received at <see cref="Head"/>, kept with its cursor; null where it can give none.</summary>
    public ChangeId? Id { get; init; }

    /// <summary>I-10, I-7 (decision 106): the changes of the stream that the reporting site holds in the buffer for a missing dependency, each by its sequence and its identifier.</summary>
    public IReadOnlyList<(Sequence Sequence, ChangeId Id)> Waiting { get; init; } = [];

    public OriginStream Stream => new(Site, Incarnation);

    public JsonObject ToJson()
    {
        var json = new JsonObject
        {
            ["S"] = Site.Value.ToString("D", CultureInfo.InvariantCulture),
            ["I"] = Incarnation.Value.ToString("D", CultureInfo.InvariantCulture),
            ["C"] = IsCurrent,
            ["Head"] = Head.Value,
            ["Low"] = Low.Value,
        };
        if (Hlc is { } hlc)
        {
            json["Hlc"] = Payload.WriteHlc(hlc);
        }

        if (Fence is { } fence)
        {
            json["Fence"] = fence.Value;
        }

        if (Id is { } id)
        {
            json["Id"] = id.Value.ToString("D", CultureInfo.InvariantCulture);
        }

        if (Waiting.Count != 0)
        {
            json["Waits"] = new JsonArray([.. Waiting.Select(w => (JsonNode?)new JsonObject { ["Seq"] = w.Sequence.Value, ["Id"] = w.Id.Value.ToString("D", CultureInfo.InvariantCulture) })]);
        }

        return json;
    }

    public static IncarnationEntry FromJson(JsonNode node) => new(
        new SiteId(Guid.Parse((string)node["S"]!)),
        new IncarnationId(Guid.Parse((string)node["I"]!)),
        (bool)node["C"]!,
        node["Hlc"] is { } hlc ? Payload.ReadHlc(hlc) : null,
        node["Fence"] is { } fence ? new Sequence((long)fence) : null,
        new Sequence((long)node["Head"]!))
    {
        Low = node["Low"] is { } low ? new Sequence((long)low) : new Sequence(1),
        SaysFromWhere = node["Low"] is not null,
        Id = node["Id"] is { } id ? new ChangeId(Guid.Parse((string)id!)) : null,
        Waiting = node["Waits"] is JsonArray waits ? [.. waits.Select(w => (new Sequence((long)w!["Seq"]!), new ChangeId(Guid.Parse((string)w["Id"]!))))] : [],
    };
}

/// <summary>What a seed export carries: replicated rows, the cursors to start from, and what the exporter knows of incarnations.</summary>
internal sealed record SeedPayload(
    SiteId Exporter,
    RegisterState Rows,
    ValueMap<OriginStream, Sequence> Cursors,
    IReadOnlyList<(SiteId Site, IncarnationId Incarnation, Hlc Hlc)> Current,
    IReadOnlyList<(IncarnationId Incarnation, SiteId Site, Sequence Fence)> Retired,
    IReadOnlyDictionary<EntityId, HeldChunks> Chunks,
    IReadOnlyDictionary<ChunkInSpace, (EmbeddingView View, EntityId Generation, Hlc Hlc)> Vectors)
{
    /// <summary>The newest HLC the exporter holds: some rows (a label, say) show none, and the seeded site's adoption is stamped above it (T-5, R-1).</summary>
    public Hlc? Last { get; init; }

    /// <summary>T-7: the creation time of the change at each cursor's watermark, which a seed's cursors carry.</summary>
    public IReadOnlyDictionary<OriginStream, DateTimeOffset> CreatedAt { get; init; } = new Dictionary<OriginStream, DateTimeOffset>();

    /// <summary>I-10: the identifier of the change at each cursor, which a seed's cursors carry as the exporter's do; a stream it can name none of is left out.</summary>
    public IReadOnlyDictionary<OriginStream, ChangeId> ReceivedIds { get; init; } = new Dictionary<OriginStream, ChangeId>();

    /// <summary>X-8 (round fourteen, F-36): what a flag reads of the audit event rows the seed carries (their details), which the rows of the contract do not show.</summary>
    public IReadOnlyDictionary<EntityId, string> AuditDetails { get; init; } = new Dictionary<EntityId, string>();

    /// <summary>X-8 (round fourteen, F-36): what a flag reads of the message rows the seed carries (their conversation and when each was written).</summary>
    public IReadOnlyDictionary<EntityId, (EntityId Conversation, DateTimeOffset WrittenAt)> MessagesWritten { get; init; } =
        new Dictionary<EntityId, (EntityId Conversation, DateTimeOffset WrittenAt)>();

    /// <summary>N-3, D-7, N-4 (round fourteen, M12): what the rules read of the rows the seed carries that the rows of the contract do not show.</summary>
    public HiddenRows Hidden { get; init; } = HiddenRows.Empty;

    /// <summary>N-2: which of the principals the seed carries are a directory's: their rows record what the identifier is derived from, which the contract's view does not show.</summary>
    public IReadOnlyList<EntityId> DirectoryPrincipals { get; init; } = [];

    private static readonly ConcurrentDictionary<string, SeedPayload> s_vault = new();
    private static long s_last;

    /// <summary>The seed with other chunks for a generation whose chunks it carries, and another hash for its row where one is given (ForgeSeed). The vectors stay as they are.</summary>
    public SeedPayload WithChunks(EntityRef generation, IReadOnlyList<HeldChunk> chunks, ContentHash? recordedHash)
    {
        if (!Chunks.TryGetValue(generation.Id, out var carried) || carried.Chunks.Count != chunks.Count)
        {
            throw new ArgumentException("A seed is forged where it carries as many chunks of the generation.", nameof(generation));
        }

        var row = Rows.Generations[generation.Id];
        return this with
        {
            Rows = recordedHash is { } hash
                ? Rows with { Generations = new ValueMap<EntityId, GenerationView>(Rows.Generations.Select(g => g.Key == generation.Id ? KeyValuePair.Create(g.Key, row with { OutputHash = hash }) : g)) }
                : Rows,
            Chunks = Chunks.ToDictionary(c => c.Key, c => c.Key == generation.Id ? new HeldChunks(recordedHash ?? carried.Hash, chunks) : c.Value),
        };
    }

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
        Accept(); // T-5: a first start is a corroboration, and its time is the second reference of the guard.
        var hlc = Stamp();
        Store.CurrentIncarnations[Site] = (Store.Incarnation.Value, hlc);
        var administrator = new EntityRef(EntityKind.Principal, NewId());
        var jobs = new EntityRef(EntityKind.Principal, NewId());
        var tx = new Transaction(this, hlc, administrator) { NoActor = true }; // no principal exists before the changes of an initialisation.
        tx.Add(EntityKind.Site, new EntityId(Site.Value), OperationKind.Create, SiteBody(Store.Incarnation.Value, []), noActor: true); // R-7: a change to a site's own row carries no actor.
        tx.Add(EntityKind.Principal, administrator.Id, OperationKind.Create, LocalUserBody("Administrator"));
        tx.Add(
            EntityKind.LocalCredential,
            administrator.Id,
            OperationKind.Create,
            new JsonObject { ["Principal"] = Payload.Ref(administrator), ["PasswordHash"] = RowIds.PasswordHash("bootstrap") }, // R-2: what it is given, and no default beside it.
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
        tx.Add(EntityKind.Principal, jobs.Id, OperationKind.Create, LocalUserBody("Jobs"));
        AddAudit(tx, AuditClass.Administrative, AuditActions.SiteInitialised, new EntityRef(EntityKind.Site, new EntityId(Site.Value))); // I-1: the first start is audited.
        return new SiteBootstrap(administrator, jobs);
    }

    /// <summary>R-2 (decision 130): the creation of a local principal gives each of its registers a value; only that of a directory principal may leave one unwritten.</summary>
    private static JsonObject LocalUserBody(string displayName) => new() { ["Kind"] = nameof(PrincipalKind.User), ["DisplayName"] = displayName, ["IsDisabled"] = false };

    private static JsonObject SiteBody(IncarnationId incarnation, IEnumerable<KeyValuePair<OriginStream, Sequence>> retired, IEnumerable<EntityRef>? served = null) => new()
    {
        ["Incarnation"] = incarnation.Value.ToString("D", CultureInfo.InvariantCulture),
        ["Retired"] = Payload.WriteMap(retired),
        ["Served"] = Payload.RefArray(served ?? []),
    };

    // ---- Incarnations (I-3, I-4, I-5) --------------------------------------------------------------------

    /// <summary>
    /// What this site knows of incarnations, with the heads it holds. I-10: every head is given with the identifier of the change received there, kept with the cursor.
    /// This is what the site shows of the incarnations it knows (I-5: a site that holds no row of a site knows no incarnation of it).
    /// </summary>
    public List<IncarnationEntry> Entries() =>
    [
        .. Store.CurrentIncarnations.OrderBy(e => e.Key).Select(e => new IncarnationEntry(e.Key, e.Value.Incarnation, true, e.Value.Hlc, null, Received(new OriginStream(e.Key, e.Value.Incarnation))) { Low = ServedFrom(new OriginStream(e.Key, e.Value.Incarnation)), Id = ReceivedId(new OriginStream(e.Key, e.Value.Incarnation)) }),
        .. Store.Retired.OrderBy(e => e.Value.Site, IdentifierOrder.Sites).ThenBy(e => e.Key, IdentifierOrder.Incarnations).Select(e => new IncarnationEntry(e.Value.Site, e.Key, false, null, e.Value.Fence, Received(new OriginStream(e.Value.Site, e.Key))) { Low = ServedFrom(new OriginStream(e.Value.Site, e.Key)), Id = ReceivedId(new OriginStream(e.Value.Site, e.Key)) }),
    ];

    /// <summary>
    /// What an exchange reports of how far this site has received (the request's and the answer's report of streams, heads and identifiers): <see cref="Entries"/>, and
    /// (decision 104) every other stream this site has received of, whose incarnation it knows neither as current nor as retired (it holds no row of that stream's site,
    /// I-5), with its head and identifier and no word of its incarnation. The observed state does not show such a stream as a known incarnation. Decision 106: each names
    /// as well the changes of its stream that this site holds in the buffer for a missing dependency, whatever else D-10 says of what they wait for (a buffer reason stays
    /// the missing dependency beside a purge that waits); a forged change is no part of what is reported.
    /// </summary>
    public List<IncarnationEntry> ReportEntries()
    {
        var waiting = Buffered().Where(r => !r.Forged && WaitsForADependency(r)).ToLookup(r => r.Stream);
        return
        [
            .. StreamsReported().Select(e => e with
            {
                Waiting = [.. waiting[e.Stream].OrderBy(r => r.Envelope.Coordinates.Sequence).Select(r => (r.Envelope.Coordinates.Sequence, r.Envelope.Id))],
            }),
        ];
    }

    private List<IncarnationEntry> StreamsReported() =>
    [
        .. Entries(),
        .. Streams()
            .Where(s => s.Site != Site && !Store.Retired.ContainsKey(s.Incarnation) && !(Store.CurrentIncarnations.TryGetValue(s.Site, out var current) && current.Incarnation == s.Incarnation))
            .Where(s => Received(s) > Sequence.Zero)
            .OrderBy(s => s.Site, IdentifierOrder.Sites).ThenBy(s => s.Incarnation, IdentifierOrder.Incarnations)
            .Select(s => new IncarnationEntry(s.Site, s.Incarnation, false, null, null, Received(s)) { Low = ServedFrom(s), Id = ReceivedId(s) }),
    ];

    /// <summary>I-7, I-10 (decision 104): an entry that reports a head and says nothing of its incarnation, from a site that knows it neither as current nor as retired.</summary>
    public static bool SaysNothingOfItsIncarnation(IncarnationEntry entry) => !entry.IsCurrent && entry.Fence is null;

    /// <summary>
    /// Decision 104: the entries of a report that say something of their incarnation. All that a site merges, credits, asks for or takes a mark from is in these. The streams whose
    /// incarnation the peer does not know are read by the comparison of I-10 (<see cref="ShowsGoneBack"/>, decision 154) and by what is kept of the last report (<see cref="NoteReport"/>).
    /// </summary>
    public static List<IncarnationEntry> Known(IEnumerable<IncarnationEntry> report) => [.. report.Where(e => !SaysNothingOfItsIncarnation(e))];

    /// <summary>
    /// D-5, I-7 (decision 126): a change that was admitted and then rejected, for whatever reason, is a change of its stream as any other and is served; what was turned away at
    /// admission is in no log. "A row above the received cursor of its stream, or above the last sequence written where the stream is the site's own, is no part of the stream:
    /// it is not served, and does not count as where the stream is served from."
    /// </summary>
    private bool IsServed(ChangeRecord record) => record.Envelope.Coordinates.Sequence <= Received(record.Stream);

    /// <summary>I-7, K-1: a site holds each stream without a gap from its lowest row to its head, and serves it from there; with no row, from the sequence after its head.</summary>
    private Sequence ServedFrom(OriginStream stream)
    {
        var rows = Store.Records.Where(r => r.Stream == stream && IsServed(r)).Select(r => r.Envelope.Coordinates.Sequence.Value).ToList();
        return rows.Count == 0 ? new Sequence(Received(stream).Value + 1) : new Sequence(rows.Min());
    }

    /// <summary>
    /// I-5, I-9: what was said of the incarnations of a site is "kept, every report in the order it came, and merged in that order by whichever transaction applies the row ... at its
    /// end, after every change it brings". The host calls this as each transaction ends.
    /// </summary>
    public void MergeWhatWasKept()
    {
        if (Store.KeptReports.Count == 0)
        {
            return;
        }

        var held = Rows().SiteRows;
        foreach (var site in Store.KeptReports.Select(r => r.Of).Distinct().Where(held.ContainsKey).ToList())
        {
            var reports = Store.KeptReports.Where(r => r.Of == site).ToList();
            Store.KeptReports.RemoveAll(r => r.Of == site);
            foreach (var report in reports)
            {
                Learn(report.Entries);
            }

            DropWhatAnOlderInstanceReported(site);
            if (OfExchange is { } exchange && exchange.Peer == site)
            {
                JudgeTheAnswerOf(exchange);
            }
        }
    }

    /// <summary>
    /// K-1: "A report kept from an instance that the row shows to be an older one is dropped, but for what is kept of an older instance": from where it serves the stream it writes under
    /// itself. Each part of a kept report is the last that came, and names the instance that gave it.
    /// </summary>
    private void DropWhatAnOlderInstanceReported(SiteId peer)
    {
        if (!Store.Peers.TryGetValue(peer, out var record) && !Store.Unregistered.TryGetValue(peer, out record))
        {
            return;
        }

        bool IsOlder(IncarnationId? by) => by is not null && !IsCurrentOnceMerged(peer, by, []);
        if (IsOlder(record.PrunedBy))
        {
            KeepWhatItsOlderGiverSaidOfItsOwnStream(record, peer);
            (record.Pruned, record.PrunedBy) = ([], null);
        }

        if (IsOlder(record.AcknowledgedBy))
        {
            (record.Acknowledged, record.AcknowledgedBy, record.AcknowledgedUnder) = ([], null, null);

            // K-1, X-3 (decision 162): "where the acknowledgement kept is an older instance's, the last pull counts no more for X-3, whoever answered it: the versions may have come with that
            // acknowledgement". The rule versions themselves stay, "whoever gave them, until a message that records others"; so do the time of the pull and the heads, where it stays.
            record.LastPullCountsNoMore();
        }

        if (IsOlder(record.LastSuccessBy))
        {
            (record.ReportedHeads, record.LastSuccessAt, record.LastSuccessRun, record.LastSuccessUnder, record.LastSuccessBy) = ([], null, null, null, null);
        }
    }

    /// <summary>The answer to the handshake of an exchange: who gave it, when it came, and how many refusals and how many answers this site had recorded by then, this one among them.</summary>
    public sealed record ExchangeAnswer(SiteId Peer, IncarnationId? By, JsonObject Content, DateTimeOffset At, RunningTime Run, (long Deregistered, long NotRegistered) Refusals, long ExchangesAnswered);

    /// <summary>The exchange that the transaction in hand belongs to, if it belongs to one (K-1).</summary>
    public ExchangeAnswer? OfExchange { get; set; }

    /// <summary>
    /// K-1: the transaction that applies the peer's <c>Site</c> row has merged what was kept; "from then on the answer of the exchange it belongs to is judged as K-4 judges one at a site that
    /// held the row when the exchange began". Where the peer's current incarnation gave it, it lifts the fence of a refusal as deregistered and ends the alert of a refusal as not registered,
    /// but not of one that came after it. "The transaction that lifts it registers the peer once it has done so, where nothing else refuses the site's writes, and what the answer reports is
    /// recorded after that" (K-4); at a peer that was registered its report is kept since it came. A mark falls with the next report, and not here.
    /// </summary>
    private void JudgeTheAnswerOf(ExchangeAnswer exchange)
    {
        if (HasDeregistered(exchange.Peer) || !IsCurrentOnceMerged(exchange.Peer, exchange.By, []))
        {
            return;
        }

        if (Store.Refusals.NotRegistered == exchange.Refusals.NotRegistered)
        {
            EndNotRegisteredFor(exchange.Peer);
        }

        if (Store.DeregisteredByPeer && Store.Refusals.Deregistered == exchange.Refusals.Deregistered)
        {
            Store.DeregisteredByPeer = false;

            // K-1 (decision 162): "Where another exchange has been answered since, whoever answered it, the transaction writes nothing of its own answer: not its pull, its heads or its rule
            // versions. Where it registers the peer it then moves the answer that was kept", which the registration does, "and the peer is not current until the next exchange".
            if (RegisterThePeerPointedAt(exchange.Peer) && Store.ExchangesAnswered == exchange.ExchangesAnswered)
            {
                RecordAnswer(Store.Peers[exchange.Peer], exchange);
            }
        }
    }

    /// <summary>X-3, K-1, P-9: what the answer to a handshake, credited to the peer, records on the peer's row: the exchange it answered, the heads and the versions it reports, and from where it serves its streams.</summary>
    private void RecordAnswer(PeerRecord peer, ExchangeAnswer exchange)
    {
        var entries = Known(((JsonArray)exchange.Content["Incs"]!).Select(n => IncarnationEntry.FromJson(n!)));
        peer.BelowMinimum = false;
        peer.LastReachedRun = exchange.Run;
        peer.LastRules = ReadRules(exchange.Content["Rules"]!);

        // X-3: the last success is the last exchange the peer's current incarnation answered, with the heads it reported then; whether that pull has completed is judged when a decision reads it.
        peer.ReportedHeads = entries.ToDictionary(e => e.Stream, e => e.Head);
        peer.ReportedRules = peer.LastRules;
        peer.LastSuccessAt = exchange.At;
        peer.LastSuccessRun = exchange.Run;
        peer.LastSuccessUnder = Store.Incarnation;
        peer.LastSuccessBy = exchange.By;
        NotePruned(peer, exchange.Peer, exchange.By, entries);
    }

    /// <summary>
    /// K-1, I-5: whether this site knows the incarnations of <paramref name="site"/>: it holds the site's row, and has merged what it had kept until the row came. A transaction that has
    /// applied the row and not ended knows none yet, since it merges at its end.
    /// </summary>
    private bool KnowsIncarnationsOf(SiteId site) => Rows().SiteRows.ContainsKey(site) && !Store.KeptReports.Any(r => r.Of == site);

    /// <summary>
    /// I-5 (decision 145): what the answer to a read-only incarnation call says of another site's incarnations "is merged as from an exchange, or kept where the site holds no row
    /// of that site", by a completion the answer does not stop and by an enabling that is not refused, where they adopt nothing on it. What it says of this site's own
    /// "is taken in only by an adoption made on it"; the next exchange says it again.
    /// </summary>
    private void LearnOfOtherSites(PeerAnswer answer) => Learn(answer.Entries.Where(e => e.Site != Site));

    /// <summary>
    /// I-5, in its fixed order: (1) merge the incoming retired map into the local one, each fence the
    /// maximum of the reported one and this site's received sequence (I-3); (2) remove every retired key
    /// from the candidates; (3) the highest remaining candidate is current, and every other is retired
    /// with a fence equal to this site's received sequence for it.
    /// </summary>
    public bool Learn(IEnumerable<IncarnationEntry> entries)
    {
        var wasFenced = IsFenced;

        // I-5, I-9, K-1, decision 47, decision 56 (138): a site merges what an exchange says of incarnations only into a Site row it holds, on both sides of an exchange: the
        // stored candidate of I-5 is that row, which arrives as its site's own first change, and a site that holds no row yet for a site knows no incarnation of it. What an
        // exchange says of a site whose row is not held waits, and is merged when the row arrives.
        var withRows = Rows().SiteRows.Keys.ToHashSet();
        var all = Known(entries); // decision 104: a head with no word of its incarnation is merged into nothing.
        Store.KeptReports.AddRange(all.Where(e => e.Site != Site && !withRows.Contains(e.Site)).GroupBy(e => e.Site).Select(g => new KeptReport(g.Key, [.. g])));

        var incoming = all.Where(e => e.Site == Site || withRows.Contains(e.Site)).ToList();
        foreach (var entry in incoming.Where(e => e.Fence is not null))
        {
            var fence = entry.Fence!.Value;
            var received = Received(entry.Stream);
            var merged = new Sequence(Math.Max(fence.Value, received.Value));
            Store.Retired[entry.Incarnation] = Store.Retired.TryGetValue(entry.Incarnation, out var held) && held.Fence >= merged ? held : (entry.Site, merged);
        }

        // Decision 160: a side "that knows no current incarnation of a site sends the retired ones alone", and what it retires is no candidate here either: every site the report speaks of is judged.
        foreach (var site in incoming.Select(e => e.Site).Distinct().ToList())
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
                // I-5: "no incarnation of that site is current until an update brings one; the Site row goes on showing the incarnation it showed last, which the retired map holds."
                if (Store.CurrentIncarnations.Remove(site, out var last))
                {
                    Store.LastCurrent[site] = last;
                }

                continue;
            }

            var current = remaining[^1];
            foreach (var other in remaining.Take(remaining.Count - 1))
            {
                Store.Retired[other.Incarnation] = (site, Received(new OriginStream(site, other.Incarnation)));
            }

            Store.CurrentIncarnations[site] = current;
        }

        // I-8: an instance that learns its incarnation is retired is fenced; its fence is what it has written (I-3).
        return !wasFenced && IsFenced;
    }

    /// <summary>
    /// K-1, X-3: whether what <paramref name="by"/> reports is credited to <paramref name="peer"/>: it is the peer's current incarnation as this site knows it. A site that holds the row of the
    /// peer's site and knows none as current (I-5) credits nobody, neither one it holds as retired nor one it was not told of; one that holds no row of it (decision 56) turns nobody away.
    /// </summary>
    private bool IsCredited(SiteId peer, IncarnationId by) =>
        Store.CurrentIncarnations.TryGetValue(peer, out var current) ? current.Incarnation == by : !Rows().SiteRows.ContainsKey(peer);

    // ---- The handshake ----------------------------------------------------------------------------------------

    public JsonObject Request(string kind)
    {
        var buffered = Buffered();
        return new JsonObject
        {
            ["Kind"] = kind,
            ["Wall"] = Now.UtcTicks,
            ["Rules"] = RulesJson(),
            ["By"] = Store.Incarnation?.Value.ToString("D", CultureInfo.InvariantCulture), // K-1: a report is credited to the incarnation the reporting instance writes under.
            ["Acks"] = Payload.WriteMap(Streams().Select(s => KeyValuePair.Create(s, Applied(s, buffered)))),
            ["Incs"] = new JsonArray([.. ReportEntries().Select(e => (JsonNode?)e.ToJson())]),
        };
    }

    private JsonObject RulesJson() => new() { ["Cur"] = Build.Rules.Current.Value, ["Min"] = Build.Rules.MinimumCompatible.Value };

    private static RuleVersions ReadRules(JsonNode node) =>
        new(new RuleVersion((int)node["Cur"]!), new RuleVersion((int)node["Min"]!));

    /// <summary>
    /// P-9: "a site refuses to replicate with a peer below its minimum": it judges the peer's version by its own minimum, and leaves it to the peer to judge its own version by the
    /// peer's. So a responder below its caller's minimum answers, and the caller refuses the answer, which names its sender.
    /// </summary>
    private bool RulesRefused(RuleVersions theirs) => theirs.Current < Build.Rules.MinimumCompatible;

    /// <summary>
    /// I-10, the contract on Respond: the answer of an instance that has gone back, which says nothing but that it takes part in no exchange. The caller treats it as no
    /// answer and records nothing of it.
    /// </summary>
    public const string OutOfExchange = "OutOfExchange";

    /// <summary>I-10: a responder's answer to a request for a stream of the puller's site, where it holds another change at the sequence the puller asked from.</summary>
    public const string HoldsAnother = "HoldsAnother";

    /// <summary>Answers one request of a registered peer (K-4); a handshake is recorded, the read-only incarnation call is not.</summary>
    public JsonObject Respond(SiteId caller, JsonObject request)
    {
        JsonObject Refusal(string result) => new() { ["Result"] = result };
        if (HasGoneBack)
        {
            return Refusal(OutOfExchange); // I-10: it takes part in no exchange.
        }

        if (!Store.Peers.TryGetValue(caller, out var peer))
        {
            return Refusal("NotRegistered");
        }

        if (peer.Status == PeerStatus.Deregistered)
        {
            return Refusal("Deregistered");
        }

        var kind = (string)request["Kind"]!;
        var fenced = false;
        if (kind == "Changes")
        {
            return Serve(caller, request);
        }

        if (kind == "Chunks")
        {
            return ServeChunks(request);
        }

        if (kind == "Pull")
        {
            // I-10: the puller's request reports how far it has received every stream it knows, with the identifier of the change there. A responder that finds there
            // that it has gone back is judged before it serves anything and before it merges anything else of the request, its rule version included: it stops, and
            // tells the puller nothing. Of a stream of this site that it does not write under, only the peer's current incarnation is heard, as this site knows that
            // incarnation once the request is merged (decision 97); told of one by an older instance, it goes on, and serves it nothing of that stream.
            var report = ((JsonArray)request["Incs"]!).Select(n => IncarnationEntry.FromJson(n!)).ToList();
            var reported = Known(report); // decision 104: what is merged and credited; the streams whose incarnation the puller does not know are read by the comparison (decision 154) and by NoteReport.
            if (ShowsGoneBack(caller, ReadBy(request), report))
            {
                StopGoneBack(caller);
                return Refusal(OutOfExchange);
            }

            var theirs = ReadRules(request["Rules"]!);
            peer.LastRules = theirs;
            if (RulesRefused(theirs))
            {
                // P-9: a request refused for the rule version records the peer's rule versions "and nothing else of what it reports". A request that is not refused is judged
                // below, once what it says of incarnations is merged (K-1).
                RecordRefusedVersions(peer, ReadBy(request), theirs);
                peer.BelowMinimum = theirs.Current < Build.Rules.MinimumCompatible;
                var refused = Refusal("RuleVersion");
                refused["Rules"] = RulesJson(); // the refusing site tells its version, so the refused one knows at once whether the peer is below its own minimum.
                return refused;
            }

            peer.BelowMinimum = false;
            var fromOlder = KnownAsOlder(caller, ReadBy(request), reported); // judged as this site will know the peer once the request is merged.
            NoteReport(caller, ReadBy(request), report); // I-10 (decision 98): a report counts whichever side of an exchange it came from.
            fenced = Learn(reported);
            CorroborateByExchange(new DateTimeOffset((long)request["Wall"]!, TimeSpan.Zero));

            // K-1: a report is kept only from the incarnation this site knows as the peer's current one, once it has merged what the request says of incarnations.
            var by = request["By"] is { } named ? new IncarnationId(Guid.Parse((string)named!)) : (IncarnationId?)null;
            if (by is { } reporter && IsCredited(caller, reporter))
            {
                peer.Acknowledged = Payload.ReadMap((JsonObject)request["Acks"]!).ToDictionary(e => e.Key, e => e.Value);
                peer.AcknowledgedBy = reporter;
                peer.AcknowledgedUnder = Store.Incarnation;
                peer.ReportedRules = theirs; // X-3: the rule version is the peer's latest report, the one in its own request if that came later.

                // K-1, I-7, decision 51 (96), decision 56 (139): a report counts wherever it arrived. A request carries, as an answer does, where its sender serves each
                // stream from: a responder learns from its puller's request that the puller serves a stream only from above this site's cursor, and the alert of pruned
                // history stands from then; it need not wait until its own pull is answered.
                NotePruned(peer, caller, reporter, reported);
            }
            else if (fromOlder && by is { } olderInstance)
            {
                // K-1 (decision 102): what an older instance of the peer says of where it serves the stream it writes under itself is kept beside the report of the
                // peer's current incarnation, on either side of an exchange.
                NotePrunedByOlder(peer, caller, olderInstance, reported);
            }
        }

        return new JsonObject
        {
            ["Result"] = "Ok",
            ["Wall"] = Now.UtcTicks,
            ["Rules"] = RulesJson(),
            ["Fenced"] = fenced,
            ["By"] = Store.Incarnation?.Value.ToString("D", CultureInfo.InvariantCulture),
            ["Incs"] = new JsonArray([.. ReportEntries().Select(e => (JsonNode?)e.ToJson())]),
        };
    }

    /// <summary>
    /// I-7: a responder serves every stream it holds, whoever its origin, in sequence order, up to the head it holds. I-10: the request names the change the puller holds
    /// where it asks from. Of a stream of this responder's own site that is a report like any other, judged before anything is served: one that shows the responder has
    /// gone back is answered as out of exchange, and the host stops the responder (this is a read); of a stream this responder does not write under that is so only where
    /// the puller is the peer's current incarnation as this site knows it, and otherwise it serves nothing of that stream and says so, and goes on (decision 97): so it
    /// does where it holds no row of the puller's site, or knows the puller as an older instance, or the request names no incarnation (decision 104). Of a
    /// stream of the puller's site, a responder that holds another change there serves nothing of it and says so.
    /// </summary>
    private JsonObject Serve(SiteId caller, JsonObject request)
    {
        var stream = Payload.ParseStream((string)request["Stream"]!);
        var after = (long)request["After"]!;
        var afterId = request["AfterId"] is { } named ? new ChangeId(Guid.Parse((string)named!)) : (ChangeId?)null;
        if (Differs(stream, new Sequence(after), afterId))
        {
            return WritesUnder(stream) || IsCurrentOnceMerged(caller, ReadBy(request), [])
                ? new JsonObject { ["Result"] = OutOfExchange }
                : HoldsAnotherAnswer();
        }

        if (stream.Site == caller && HoldsAnotherAt(stream, new Sequence(after), afterId))
        {
            return HoldsAnotherAnswer();
        }

        var through = Math.Min((long)request["Through"]!, Received(stream).Value);
        var limit = (int)(long)request["Limit"]!;

        // I-7, K-1: a request from below the lowest row is answered with nothing: no batch crosses a gap.
        var gap = after + 1 < ServedFrom(stream).Value;
        var changes = Store.Records
            .Where(r => !gap)
            .Where(r => r.Stream == stream && IsServed(r))
            .Where(r => r.Envelope.Coordinates.Sequence.Value > after && r.Envelope.Coordinates.Sequence.Value <= through)
            .OrderBy(r => r.Envelope.Coordinates.Sequence)
            .Take(limit)
            .Select(r => (JsonNode?)Wire.Write(r.LogRow));
        return new JsonObject
        {
            ["Result"] = "Ok",
            ["By"] = Store.Incarnation?.Value.ToString("D", CultureInfo.InvariantCulture), // I-10: the puller judges whose changes it admits as it admits them.
            ["Changes"] = new JsonArray([.. changes]),
        };
    }

    /// <summary>
    /// K-4 (decision 82, M84): the alert of a refusal as not registered ends at an answer credited to the peer's current incarnation (K-1), and at an exchange refused in
    /// another way, as deregistered or for a rule version, whichever instance of the peer answers it: the site has then been told something else of where it stands.
    /// A completed exchange answered by an old instance does not end it.
    /// </summary>
    private static void EndNotRegistered(PeerRecord? peer)
    {
        if (peer is not null)
        {
            peer.RefusedAsNotRegistered = false;
        }
    }

    /// <summary>
    /// P-9, K-2 (decision 137): a message refused for its rule version records the versions it carries unless this site knows its sender, <paramref name="by"/>, to be an old
    /// instance of the peer: one it holds as retired (I-5). A sender this site has not heard of, or that names no incarnation, counts as any other, since a refused message is
    /// merged into nothing and so tells of none. It is judged as this site knows the peer now.
    /// </summary>
    private void RecordRefusedVersions(PeerRecord peer, IncarnationId? by, RuleVersions theirs)
    {
        if (by is not { } sender || !Store.Retired.ContainsKey(sender))
        {
            peer.ReportedRules = theirs;
        }
    }

    /// <summary>K-4 (decision 82, M84): a read-only call refused as deregistered by an instance of <paramref name="site"/> ends the alert of a refusal as not registered.</summary>
    public void EndNotRegisteredFor(SiteId site) => EndNotRegistered(Store.Peers.TryGetValue(site, out var record) ? record : null);

    /// <summary>
    /// K-4: "a site that receives that refusal fences itself read-only as under I-8 and raises an alert, since anything it wrote from then on would reach nobody". So does an
    /// instance opened isolated at the call its enabling makes: it is open. Decision 153: a site that has itself deregistered that peer by then, and not registered it again,
    /// records nothing of the refusal, neither on the peer's row nor on its own state, whichever call or exchange it answers.
    /// </summary>
    public void RefusedAsDeregisteredBy(SiteId site)
    {
        if (HasDeregistered(site))
        {
            return;
        }

        Store.DeregisteredByPeer = true;
        Store.Refusals = Store.Refusals with { Deregistered = Store.Refusals.Deregistered + 1 };
        Store.LastAnswerDeregistered = true;
        EndNotRegisteredFor(site);
    }

    /// <summary>
    /// K-4 (decision 142): what the read-only call of a load, of a completion or of an enabling tells of where the site stands, recorded before anything else is made of it, and
    /// whatever becomes of the step that made the call; an enabling that records nothing is rolled back whole. A refusal as deregistered fences the instance, "from the moment it
    /// opens", with its alert, which takes the place of that of a refusal as not registered. "One whose call is answered ends the alert ... and leaves the fence", whichever instance
    /// of the peer answers; where that is the peer's current incarnation, as this site knows it once the answer is merged, the answer ends the alert of a refusal as not registered
    /// too; a site that holds no row of the peer's site takes no answer for such a one (K-1). A peer out of reach, or one that has not registered the site, has said nothing: the last answer the rows hold is the last the site has.
    /// </summary>
    public void Hear(PeerAnswer? answer, bool refusedAsDeregistered, SiteId? called)
    {
        if (answer is not null)
        {
            Store.LastAnswerDeregistered = false;
            if (IsCurrentOnceMerged(answer.Peer, answer.By, answer.Entries))
            {
                EndNotRegisteredFor(answer.Peer);
            }
        }
        else if (refusedAsDeregistered && called is { } site)
        {
            RefusedAsDeregisteredBy(site);
        }
    }

    /// <summary>Whether the peer has refused a request, the handshake's or a later one, and not answered it or stopped.</summary>
    public static bool IsRefusal(JsonObject answer) => (string)answer["Result"]! is "NotRegistered" or "Deregistered" or "RuleVersion";

    /// <summary>
    /// K-4, I-9, P-9 (decision 147): records a refusal that the peer gives to a request of an exchange: "a refusal of a request for changes or for chunk sets is treated as one of
    /// the handshake is". So does a restore or a seed load that has stopped at pruned history; an instance that has gone back does not come here. The refusal is the pull's answer.
    /// </summary>
    public ExchangeResult TakeRefusal(SiteId peerSite, JsonObject refusal)
    {
        Store.Peers.TryGetValue(peerSite, out var peer);
        switch ((string)refusal["Result"]!)
        {
            case "NotRegistered":
                // K-4 (round fourteen, M13): an instance whose restore or seed load is not yet open treats "not registered" as a peer it cannot reach (I-6): it is no answer.
                // The instance raises no alert, and what its loaded rows hold of the peer's last answer stands, the fence and the alert alike. Once open it is a running site:
                // the refusal raises the alert, and, an answer of another kind, ends the alert of a refusal as deregistered and lifts no fence.
                // Decision 153: a site that has itself deregistered that peer by then records nothing of it; the refusal is the pull's answer all the same.
                if (Store.Mode != SiteMode.Maintenance && !HasDeregistered(peerSite))
                {
                    Store.LastAnswerDeregistered = false;
                    Store.Refusals = Store.Refusals with { NotRegistered = Store.Refusals.NotRegistered + 1 };
                    if (peer is not null)
                    {
                        peer.RefusedAsNotRegistered = true;
                    }
                }

                return ExchangeResult.NotRegistered;

            case "Deregistered":
                RefusedAsDeregisteredBy(peerSite);
                return ExchangeResult.RefusedDeregistered;

            default:
                // Decision 161: "a refusal that arrives after the site has deregistered the peer records nothing, whatever its kind"; it is the pull's answer all the same.
                if (HasDeregistered(peerSite))
                {
                    return ExchangeResult.RefusedRuleVersion;
                }

                // P-9 (decision 137): "A refusal received from the peer names no sender, and the versions in it are not recorded; the peer's own request brings them."
                Store.LastAnswerDeregistered = false; // decision 58 (n134): any other answer, a refusal included, ends the alert of the refusal as deregistered.
                NoteRuleVersionRefused(peer, refusal);
                return ExchangeResult.RefusedRuleVersion;
        }
    }

    /// <summary>
    /// K-4 (decision 82, M84): an exchange refused for a rule version ends the alert of a refusal as not registered, whichever instance of the peer answers it and whichever side
    /// finds the rule version. P-9: the alert of a peer below the minimum follows the versions in the message.
    /// </summary>
    private void NoteRuleVersionRefused(PeerRecord? peer, JsonObject message)
    {
        EndNotRegistered(peer);
        if (peer is not null && message["Rules"] is { } theirs)
        {
            peer.BelowMinimum = ReadRules(theirs).Current < Build.Rules.MinimumCompatible;
            peer.LastRules = ReadRules(theirs);
        }
    }

    /// <summary>
    /// The puller's evaluation of a handshake answer: the refusals, the peer's record, the incarnations
    /// merged (I-5), and the streams it selects (I-7): each from what it holds to the head, or the fence. It runs the first part of the judging of the buffer (T-4, X-4), and
    /// leaves in <paramref name="judging"/> where that stands.
    /// </summary>
    public PullHandshake EvaluateHandshake(SiteId peerSite, JsonObject answer, JudgingProgress judging)
    {
        var result = (string)answer["Result"]!;
        var fromBuffer = new List<DeliveredChange>();

        if (HasGoneBack || (StoppedAtPrunedHistory && result == "Ok"))
        {
            // I-10, K-2 (decision 145): an instance that has gone back since it sent the request "applies and records nothing of one that was under way when it stopped, a refusal
            // included". Decision 146: whether or not the answer shows again that it has gone back; to it the peer is out of reach. I-9: a restore or a seed load that the
            // pruned-history check has stopped since "applies and records nothing more, but for a refusal that its peer gives it". Decision 147: "An answer that it would itself have
            // refused for the rule version (P-9) is dropped as any other is, since it judges no answer of an exchange any more". The caller discards the transaction, so that no
            // counter is stored.
            return new PullHandshake(ExchangeResult.Unreachable);
        }

        // I-10: the answer reports how far the responder has received every stream it knows, with the identifier of the change there. The puller compares what it says of
        // the streams of its own site with its log as it stands now, before it merges anything else of the answer, and stops for good where it has gone back. Of a stream of
        // its site that it does not write under, only the peer's current incarnation is heard, as this site knows it once the answer is merged (decision 97); told of one by
        // an older instance, it goes on, and that instance serves it nothing of the stream, which it asks for from where it holds it.
        // Decision 154: of every stream that the responder names, whether or not it knows the stream's incarnation.
        if (result == "Ok" && ShowsGoneBack(peerSite, ReadBy(answer), [.. ((JsonArray)answer["Incs"]!).Select(n => IncarnationEntry.FromJson(n!))]))
        {
            StopGoneBack(peerSite);
            return new PullHandshake(ExchangeResult.GoneBack);
        }

        if (IsRefusal(answer))
        {
            return new PullHandshake(TakeRefusal(peerSite, answer));
        }

        Store.Peers.TryGetValue(peerSite, out var peer);
        Store.LastAnswerDeregistered = false; // decision 58 (n134): any other answer ends the alert of the refusal as deregistered.
        Store.ExchangesAnswered++; // K-1 (decision 162): also where this site refuses the answer for its rule version: the peer has spoken later.
        if (RulesRefused(ReadRules(answer["Rules"]!)))
        {
            if (peer is not null)
            {
                // P-9 (decision 137): an answer that this site refuses names its sender.
                RecordRefusedVersions(peer, ReadBy(answer), ReadRules(answer["Rules"]!));
            }

            NoteRuleVersionRefused(peer, answer);
            return new PullHandshake(ExchangeResult.RefusedRuleVersion);
        }

        var report = ((JsonArray)answer["Incs"]!).Select(n => IncarnationEntry.FromJson(n!)).ToList();
        var entries = Known(report); // decisions 104 and 154: what is merged, asked for and credited; the streams whose incarnation the responder does not know are read by NoteReport alone.
        var fromOlder = KnownAsOlder(peerSite, ReadBy(answer), entries); // I-10 (decision 98): judged as this site will know the peer once the answer is merged.
        NoteReport(peerSite, ReadBy(answer), report);
        var pullerFenced = Learn(entries);
        CorroborateByExchange(new DateTimeOffset((long)answer["Wall"]!, TimeSpan.Zero));

        // X-3: a pull counts only if the peer's current incarnation answered it, as this site knows once it has merged the answer;
        // an answer from any other instance delivers its changes and records nothing of the peer.
        var answeredBy = ReadBy(answer);
        // K-1, decision 56 (138): a site that holds no row yet for the peer's site knows no incarnation of it; it keeps the report, and counts nothing from it until the
        // row arrives (X-3 reads the peer's current incarnation).
        var kept = answeredBy is { } incarnation && IsCredited(peerSite, incarnation);

        // K-1 (decision 122): "Nor does it take the answer for one of the peer's current incarnation: until it holds that row, no answer lifts the fence of a refusal as deregistered; none ends
        // the alert of a refusal as not registered ...; and none lowers a mark". The transaction that applies the row judges the answer of its own exchange (JudgeTheAnswerOf).
        var ofTheCurrent = IsCurrentOnceMerged(peerSite, answeredBy, []);
        var exchange = OfExchange = new ExchangeAnswer(peerSite, answeredBy, answer, Now, RunTime, Store.Refusals, Store.ExchangesAnswered);
        if (ofTheCurrent)
        {
            // K-4, decision 59: the fence of a refusal as deregistered lifts only when an exchange with the peer as it now is completes; an old instance's answer is not one, since it
            // says nothing of whether the current one has registered this site again. (Round fourteen, M7: l59, c101): so it does at a site that has not registered the peer that
            // refused it, by the same sentence.
            Store.DeregisteredByPeer = false;
        }

        // K-4 (decisions 91 and 95): an answer, not a refusal, is the peer answering: a restore that has yet to register the peer it was pointed at does so now, where the
        // site may write, after what the answer corroborates of its time. The answer is then that of a registered peer. Decision 146: "So is one that lifts the fence of a refusal
        // as deregistered: the transaction that lifts it registers the peer once it has done so, where nothing else refuses the site's writes, and what the answer reports is
        // recorded after that."
        if (RegisterThePeerPointedAt(peerSite))
        {
            Store.Peers.TryGetValue(peerSite, out peer);
        }

        if (peer is not null)
        {
            peer.BelowMinimum = false;
            peer.LastReachedRun = RunTime;

            if (kept)
            {
                RecordAnswer(peer, exchange);
            }

            if (ofTheCurrent)
            {
                // K-1, decision 58 (c42): only an answer credited to the peer's current incarnation clears the alert of a refusal as not registered; an old instance's
                // answer says nothing of whether the current one has registered this site.
                EndNotRegistered(peer);
            }

            if (fromOlder && answeredBy is { } olderInstance)
            {
                // K-1 (decision 102): an older instance's answer records nothing of the peer but this: from where it serves the stream it writes under itself, kept beside
                // the report of the peer's current incarnation, which neither clears nor replaces it.
                NotePrunedByOlder(peer, peerSite, olderInstance, entries);
            }

            peer.LastRules = ReadRules(answer["Rules"]!);
        }

        else if (kept || fromOlder)
        {
            // K-1 (decision 122): the alert of pruned history "names the peer that answered, also at a site that has not registered it".
            if (!Store.Unregistered.TryGetValue(peerSite, out var unregistered))
            {
                Store.Unregistered[peerSite] = unregistered = new PeerRecord();
            }

            if (kept)
            {
                NotePruned(unregistered, peerSite, answeredBy, entries);
            }
            else
            {
                NotePrunedByOlder(unregistered, peerSite, answeredBy!.Value, entries);
            }
        }

        if (ofTheCurrent && (peer is not null || peerSite == Store.RestorePeer))
        {
            // Decision 59 (n101), round thirteen (c49, c101): a mark already taken falls with the answer of the peer as it now is, also at a site that has not registered the peer its
            // restore was pointed at. I-6, K-4 (decision 72, M38): an exchange gives no pending mark: what it brings is applied, and the next completion still asks.
            LowerMarkTo(entries);
        }

        // T-4: the buffer is judged again in every exchange in which the site pulls and is not refused (decision 164), under the build as it is now, each change at its turn (D-5). X-4 (decision 139): this is the first part, in the
        // transaction that records the handshake; where a purge bounds it, the host runs the parts that follow, each a transaction of its own.
        foreach (var record in Store.Records.Where(r => r.Own || r.Disposition is not null))
        {
            record.Judged(Build); // D-9 (decision 74): judged, so its form is next derived from the whole purge set, where the build reads it.
        }

        var released = new HashSet<ChangeRecord>();
        JudgePart(judging, fromBuffer, released, began: true);
        JudgeWhatWaited(fromBuffer, released);

        var streams = new List<StreamExtent>();
        // I-7, I-6, decision 80 (M77): the check of a restore is of the handshake in front of it: what this handshake shows pruned is read for it, not the record of the peer
        // above.
        var shownPruned = new List<OriginStream>();
        // Decision 58 (c60, n107): a pull of everything takes the streams the responder reports in ascending order of site identifier, then of incarnation identifier,
        // compared as bytes, each to its extent, batch by batch; a restore's replay, which pulls the same way, takes them in the same order.
        foreach (var entry in entries.OrderBy(e => e.Stream.Site, IdentifierOrder.Sites).ThenBy(e => e.Stream.Incarnation, IdentifierOrder.Incarnations))
        {
            if (entry.Stream == CurrentStream)
            {
                continue;
            }

            if (entry.Stream.Site == Site && fromOlder && !MayAskAnOlderInstance(entry.Stream))
            {
                continue; // I-10 (decision 98): of a stream of its own site that it does not write under, an instance asks an older instance of the peer for nothing yet.
            }

            var through = Store.Retired.TryGetValue(entry.Incarnation, out var fence) ? new Sequence(Math.Min(entry.Head.Value, fence.Fence.Value)) : entry.Head;
            var after = Received(entry.Stream);
            if (after < through)
            {
                if (after.Value + 1 < entry.Low.Value)
                {
                    shownPruned.Add(entry.Stream);
                    continue; // I-7: the peer no longer holds what this site needs: no fetch is made across the gap.
                }

                streams.Add(new StreamExtent(entry.Stream, after, through));
            }
        }

        // I-7, decision 58 (n119): a restore whose peer has pruned what its replay still needs stops at that check, and the check is made at every handshake: the step moves
        // when the handshake shows it, not when the restore is next completed. I-7 (e10, e77): only what the replay still needs counts, a stream below its mark, or any while
        // the mark is pending; what was pruned above a mark already reached is not needed.
        // X-4 (decision 139): "needed" is read from what the site has received: the gap lies above that, so where the mark does not, what was pruned is above the mark, which "stops
        // nothing", whatever still waits in the buffer or for the parts of the judging that follow this one.
        // Decision 80 (M81): no rule asks for a peer row before a restore stops (I-6 takes the mark "whether or not the restore holds a row for it").
        // Decision 146: nor does what an older instance has pruned stop a restore, whatever the stream: "the peer's current incarnation may serve it, and shows it itself where it
        // cannot". A seed takes its exporter as it is. Decision 148: a restore without the row of the peer's site knows such an instance by what it has kept, this answer included.
        if (!(Store.SeededFrom is null && IsOlderToARestore(peerSite, answeredBy, entries)) && shownPruned.Any(s => MarkPending || (Store.HighWaterMark.TryGetValue(s, out var needed) && Received(s) < needed))
            && Store.Mode == SiteMode.Maintenance && !Store.AdoptionRefused && Store.RestoreStep is RestoreStep.Adopted or RestoreStep.Replaying)
        {
            Store.RestoreStep = RestoreStep.PrunedHistory;
            Store.PrunedFrom ??= peerSite;
        }

        return new PullHandshake(ExchangeResult.Completed)
        {
            Streams = new ValueList<StreamExtent>(streams),
            FromBuffer = new ValueList<DeliveredChange>(fromBuffer),
            ResponderFenced = answer["Fenced"] is { } responderFenced && (bool)responderFenced,
            PullerFenced = pullerFenced,
        };
    }

    /// <summary>
    /// I-6, I-7, K-1, decision 59 (n101): a restore's mark is what the peer's current incarnation reports, and it falls with that report. Where the peer, seeded since, now
    /// reports less of a stream than a mark not yet reached asks for, the changes above it existed only at the peer's lost instance and no exchange can bring them: the mark is
    /// what the peer now reports, and the restore can complete. A stream that its current incarnation does not report at all, whosever it is, it reports none of; and one of this site's
    /// "whose incarnation the peer does not know, or no longer knows, counts here as not reported" (decision 154), which <paramref name="entries"/> leaves out.
    /// Decision 61 (M1): the fall is of the peer's part of the mark alone. A mark never falls below what the site itself has received of the stream, the loaded rows and what
    /// it has received since, which it holds already and has nothing to wait for. Nor is a mark ever raised here (decision 101): where the site has received more than it asks
    /// for, part of it waiting in the buffer, the mark stays.
    /// </summary>
    private void LowerMarkTo(IReadOnlyList<IncarnationEntry> entries)
    {
        // A load whose adoption was refused shows Replaying (round fourteen) but has captured no mark of its own: what it holds is the backup's, which nothing lowers.
        if (Store.Mode != SiteMode.Maintenance || Store.AdoptionRefused || Store.RestoreStep is not (RestoreStep.Adopted or RestoreStep.Replaying) || MarkPending || Store.HighWaterMark.Count == 0)
        {
            return;
        }

        var buffered = Buffered();
        foreach (var (stream, mark) in Store.HighWaterMark.ToList())
        {
            var head = entries.FirstOrDefault(e => e.Stream == stream)?.Head ?? Sequence.Zero;
            if (head < mark && Applied(stream, buffered) < mark)
            {
                var lower = Received(stream) > head ? Received(stream) : head;
                Store.HighWaterMark[stream] = lower < mark ? lower : mark;
            }
        }
    }

    // ---- The seed ----------------------------------------------------------------------------------------------

    /// <summary>The seed export: the rows as they are now, and the cursors to start from (replication document, "Seeding").</summary>
    public SeedPayload ExportSeed()
    {
        var buffered = Buffered();
        var cursors = Streams().ToDictionary(s => s, s => Applied(s, buffered));
        cursors[CurrentStream] = new Sequence(Store.OwnSequence);
        var created = new Dictionary<OriginStream, DateTimeOffset>();
        foreach (var (stream, sequence) in cursors.Where(c => c.Value > Sequence.Zero))
        {
            if (Store.Records.FirstOrDefault(r => r.Stream == stream && r.Envelope.Coordinates.Sequence == sequence)?.Envelope.CreatedAt is { } at)
            {
                created[stream] = at;
            }
            else if (Store.Cursors.TryGetValue(stream, out var kept) && kept.AppliedCreatedAt is { } keptAt)
            {
                created[stream] = keptAt;
            }
        }

        // I-10: each cursor is carried with the identifier of the change at it. The exporter's own is the change it wrote last; another stream's cursor is its applied
        // watermark, which names the change kept with the received cursor where the two meet, and otherwise the change the exporter holds there, a forgery apart, in its row or
        // (decision 122) at the stream's log start where that row was pruned. Where neither is known the seed names none, and nothing is concluded from it.
        var ids = new Dictionary<OriginStream, ChangeId>();
        foreach (var (stream, sequence) in cursors.Where(c => c.Value > Sequence.Zero))
        {
            var id = stream == CurrentStream || sequence == Received(stream) ? ReceivedId(stream) : HeldAt(stream, sequence);
            if (id is { } known)
            {
                ids[stream] = known;
            }
        }

        var counted = Counted();
        var rows = Rows();
        return new SeedPayload(
            Site,
            rows,
            new ValueMap<OriginStream, Sequence>(cursors),
            [.. Store.CurrentIncarnations.Select(e => (e.Key, e.Value.Incarnation, e.Value.Hlc))],
            [.. Store.Retired.Select(e => (e.Key, e.Value.Site, e.Value.Fence))],
            SeedChunks(),
            Store.VectorGeneration.Where(e => SeedChunks().ContainsKey(e.Value)).ToDictionary(e => e.Key, e => (Store.Vectors[e.Key], e.Value, Store.VectorHlc[e.Key])))
        {
            Last = Store.LastHlc,
            CreatedAt = created,
            ReceivedIds = ids,
            AuditDetails = HeldAuditDetails(counted).Where(e => rows.AuditEvents.ContainsKey(e.Key)).ToDictionary(e => e.Key, e => e.Value.ToJsonString()),
            MessagesWritten = HeldMessageTimes(counted).Where(e => rows.Messages.ContainsKey(e.Key)).ToDictionary(e => e.Key, e => e.Value),
            Hidden = HiddenNow(counted, rows),
            DirectoryPrincipals = [.. rows.Principals.Keys.Where(IsDirectoryPrincipal)],
        };
    }

    /// <summary>
    /// G-6, the data model, decision 55 (133, corrected): a seed carries, for each current source its exporter holds, live or not, the chunks of its lexically active generation and the vectors on them;
    /// it carries nothing of a superseded source.
    /// </summary>
    private Dictionary<EntityId, HeldChunks> SeedChunks()
    {
        if (Store.Chunks.Count == 0)
        {
            return [];
        }

        var rows = Rows();
        var sources = Projections.Of(rows).Sources;
        return Store.Chunks
            .Where(c => rows.Generations.TryGetValue(c.Key, out var g) && sources.TryGetValue(g.Source.Id, out var s) && s.LexicallyActiveGeneration == g.Generation && s.IsCurrent)
            .ToDictionary(c => c.Key, c => c.Value);
    }
}
