using System.Globalization;
using System.Reflection;
using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// Ruling V3 of the fuzzer's second review: the facts a fixed history built by hand asserts at the step it was built for,
/// read from each world after that step (<see cref="OracleOptions.Watch"/>). Each renders without identifiers, so the
/// product's text and the model's can both be held to one expected text; the comparisons already hold the two worlds
/// to each other, and these hold the history to its situation, so that a change of guards or of a step's meaning that
/// turned its key step into one skipped or refused in both worlds fails the history.
/// </summary>
public static class Facts
{
    private static readonly string[] AuditActionNames = [.. typeof(AuditActions)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(f => f.IsLiteral && f.FieldType == typeof(string))
        .Select(f => (string)f.GetRawConstantValue()!)];

    /// <summary>
    /// The step's outcome: skipped; a write committed or refused, with what it logged, each change as its audit action
    /// or as its entity's kind and operation, and the number of dependencies it lists; a pull with each change's
    /// disposition or buffering; a restore's step and refusal.
    /// </summary>
    public static Func<WorldRun, StepResult, Task<string>> Outcome(string site) => (world, result) => OutcomeOf(world, result, site);

    /// <summary>The site's clock: its last corroboration (the time of day of the wall clock) and why it is read-only.</summary>
    public static Func<WorldRun, StepResult, Task<string>> Clock(string site) => async (world, _) =>
    {
        var state = await world.Observe.Replication(world.Site(site)!);
        var corroborated = state.Clocks.LastCorroboratedWallClock is { } at ? at.ToString("HH:mm:ss", CultureInfo.InvariantCulture) : "never";
        return $"corroborated {corroborated}, read-only {state.ReadOnly?.ToString() ?? "no"}";
    };

    /// <summary>
    /// How long before the site's wall clock its last corroboration was taken, date and all, which <see cref="Clock"/>'s
    /// time of day does not tell apart from one whole days earlier. Round twenty-one: decision 85, where the enable that
    /// adopts nothing afresh accepts an awaiting time on its call's answer, so its last corroboration is the enable's.
    /// </summary>
    public static Func<WorldRun, StepResult, Task<string>> CorroboratedBefore(string site) => async (world, _) =>
    {
        var clocks = (await world.Observe.Replication(world.Site(site)!)).Clocks;
        return clocks.LastCorroboratedWallClock is { } at
            ? "last corroborated " + (clocks.WallClock - at).ToString("c", CultureInfo.InvariantCulture) + " before the wall clock"
            : "never corroborated";
    };

    /// <summary>The site's mode, restore step and how many streams its high-water mark names.</summary>
    public static Func<WorldRun, StepResult, Task<string>> Restore(string site) => async (world, _) =>
    {
        var state = await world.Observe.Replication(world.Site(site)!);
        return $"mode {state.Mode}, restore {state.RestoreStep?.ToString() ?? "none"}, high-water mark of {state.HighWaterMark.Count} streams";
    };

    /// <summary>What the site's buffer holds: each change's type and reason.</summary>
    public static Func<WorldRun, StepResult, Task<string>> Buffer(string site) => async (world, _) =>
    {
        var state = await world.Observe.Replication(world.Site(site)!);
        return state.Buffer.Count == 0 ? "buffer empty" : "buffer " + string.Join(", ", state.Buffer.Select(b => $"{b.Type} {b.Reason}"));
    };

    /// <summary>
    /// The entities a write's purges name, in the order its outcome lists them, or those a retention run issued, in its
    /// order (round eighteen, part fifteen: M72): each by its symbol among those given, otherwise by its kind. Where
    /// identifiers of one millisecond fall as minted, X-4's order of a project's pages and documents is the reverse of the
    /// order the history created them in.
    /// </summary>
    public static Func<WorldRun, StepResult, Task<string>> Purged(string site, params string[] symbols) => async (world, result) =>
    {
        var named = new Dictionary<EntityId, string>();
        foreach (var symbol in symbols)
        {
            if (world.Entity(symbol) is { } entity)
            {
                named[entity.Id] = symbol;
            }
        }

        if (result.Outcome is JobReport job)
        {
            return "purged " + string.Join(", ", job.PurgesIssued.Select(e => named.TryGetValue(e.Id, out var symbol) ? symbol : e.Kind.ToString()));
        }

        var logged = await Logged(world, result, site);
        return "purged " + string.Join(", ", logged.Where(e => e.Operation == OperationKind.Purge)
            .Select(e => named.TryGetValue(e.EntityId, out var symbol) ? symbol : e.EntityType.ToString()));
    };

    /// <summary>
    /// How many sources the site's reconciler has queued for local embedding, as the site holds the queue now (G-7). Round
    /// eighteen, part fifteen: M68, where the site's own publication takes an entry off before the next pass.
    /// </summary>
    public static Func<WorldRun, StepResult, Task<string>> Due(string site) => async (world, _) =>
    {
        var derived = await world.Observe.Derived(world.Site(site)!);
        return derived.DueForLocalEmbedding.Count == 0 ? "nothing due" : $"{derived.DueForLocalEmbedding.Count} due";
    };

    /// <summary>The sign-in names the site holds of the principals' credentials, by symbol (P-10). P1A-1.</summary>
    public static Func<WorldRun, StepResult, Task<string>> SignInNames(string site, params string[] principals) => async (world, _) =>
    {
        var credentials = (await world.Observe.State(world.Site(site)!)).Registers.Credentials;
        return string.Join(", ", principals.Select(p => world.Entity(p) is { } e && credentials.TryGetValue(e.Id, out var held)
            ? $"{p} {held.SignInName?.Value ?? "no name"}"
            : $"{p} no credential"));
    };

    /// <summary>
    /// Of each principal its flag and its credential, and of each project its model policy, by symbol: one register as the site shows it, and the registers
    /// nobody has written (R-2, decision 130).
    /// </summary>
    public static Func<WorldRun, StepResult, Task<string>> Unwritten(string site, params string[] symbols) => async (world, _) =>
    {
        var registers = (await world.Observe.State(world.Site(site)!)).Registers;
        return string.Join("; ", symbols.Select(s => world.Entity(s) is not { } e ? $"{s} unresolved" : string.Join(", ", new[]
        {
            registers.Principals.TryGetValue(e.Id, out var p) ? $"{s} disabled {p.IsDisabled.Value}{Left(p.Unwritten)}" : null,
            registers.Credentials.TryGetValue(e.Id, out var c) ? $"credential of {s} enabled {c.IsEnabled.Value}{Left(c.Unwritten)}" : null,
            registers.ProjectModelPolicies.TryGetValue(e.Id, out var m) ? $"policy of {s} restricted {m.IsRestricted.Value}{Left(m.Unwritten)}" : null,
        }.OfType<string>().DefaultIfEmpty($"{s} no row"))));

        static string Left(IEnumerable<string> unwritten) => unwritten.Any() ? " without " + string.Join(" ", unwritten.Order(StringComparer.Ordinal)) : string.Empty;
    };

    /// <summary>
    /// What the site holds of each version, revision or attachment, by symbol: the line a person wrote (its line
    /// ends as bars), the number of the file's bytes and its media type (decisions 115 and 123). P1A-1.
    /// </summary>
    public static Func<WorldRun, StepResult, Task<string>> Files(string site, params string[] symbols) => async (world, _) =>
    {
        var registers = (await world.Observe.State(world.Site(site)!)).Registers;
        return string.Join("; ", symbols.Select(s => world.Entity(s) is not { } e ? $"{s} unresolved"
            : registers.Revisions.TryGetValue(e.Id, out var r)
                ? $"{s}{(r.IsStub ? " stub" : string.Empty)} {Line(r.Comment ?? r.Summary)}{File(r.SizeBytes, r.MediaType)}"
                : registers.Attachments.TryGetValue(e.Id, out var a) ? s + File(a.SizeBytes, a.MediaType) : $"{s} no row"));

        static string Line(string? line) => line is null ? "no line" : "'" + line.ReplaceLineEndings("|") + "'";

        static string File(long? size, string? mediaType) => size is null && mediaType is null ? string.Empty : $" {size?.ToString(CultureInfo.InvariantCulture) ?? "no size"} bytes, {mediaType ?? "no type"}";
    };

    /// <summary>The kind of the principal of the symbol as the site holds it (N-2). Round eighteen, part fifteen: M75.</summary>
    public static Func<WorldRun, StepResult, Task<string>> PrincipalKind(string site, string symbol) => async (world, _) =>
    {
        var state = await world.Observe.State(world.Site(site)!);
        return world.Entity(symbol) is { } e && state.Registers.Principals.TryGetValue(e.Id, out var held) ? $"{symbol} {held.Kind} at {site}" : $"{symbol} not held at {site}";
    };

    /// <summary>
    /// Every instance of both sites, by name and instance: its mode, and why it is read-only where it is but for its
    /// mode (a stopped instance or one in maintenance is read-only for that). Ruling F7 (round eighteen).
    /// </summary>
    public static Func<WorldRun, StepResult, Task<string>> Instances() => async (world, _) =>
    {
        var texts = new List<string>();
        foreach (var site in world.Sim.Sites.OrderBy(s => s.Name, StringComparer.Ordinal).ThenBy(s => s.Instance))
        {
            var state = await world.Observe.Replication(site);
            var readOnly = state.ReadOnly is { } reason && reason.ToString() != state.Mode.ToString() ? $", read-only {reason}" : string.Empty;
            texts.Add($"{site} {state.Mode}{readOnly}");
        }

        return string.Join(", ", texts);
    };

    /// <summary>The instances, open or degraded, that hold the revision of the symbol. Ruling F7 (round eighteen).</summary>
    public static Func<WorldRun, StepResult, Task<string>> RevisionHeld(string symbol) => async (world, _) =>
    {
        var id = world.Entity(symbol)!.Value.Id;
        var holders = new List<string>();
        foreach (var site in world.Sim.Sites.OrderBy(s => s.Name, StringComparer.Ordinal).ThenBy(s => s.Instance))
        {
            if ((await world.Observe.Replication(site)).Mode is SiteMode.Open or SiteMode.OpenDegraded
                && (await world.Observe.State(site)).Registers.Revisions.ContainsKey(id))
            {
                holders.Add(site.ToString());
            }
        }

        return $"{symbol} held at " + (holders.Count == 0 ? "no open instance" : string.Join(", ", holders));
    };

    /// <summary>
    /// Whether the site holds each generation's chunk set (G-6, G-8), by symbol: an empty set is held as well as one with
    /// chunks. Decisions 70 and 71 (round eighteen).
    /// </summary>
    public static Func<WorldRun, StepResult, Task<string>> ChunksHeld(string site, params string[] generations) => async (world, _) =>
    {
        var derived = await world.Observe.Derived(world.Site(site)!);
        return string.Join(", ", generations.Select(g => world.Entity(g) is { } e && derived.Generations.TryGetValue(e.Id, out var held)
            ? $"{g} {(held.ChunksPresent ? "held" : "absent")}"
            : $"{g} no row"));
    };

    /// <summary>
    /// The incarnations of its own site an instance knows, current and retired, whether it writes under the current one,
    /// and whether it has none (decision 73: an instance that has adopted no incarnation shows none). Decision 72 (round
    /// eighteen): a fresh adoption at a completion's answer adds one.
    /// </summary>
    public static Func<WorldRun, StepResult, Task<string>> Incarnations(string site) => async (world, _) =>
    {
        var state = await world.Observe.Replication(world.Site(site)!);
        var own = state.Incarnations.Where(i => i.Site == state.Site).ToList();
        var writes = state.CurrentIncarnation == default ? "none"
            : own.Any(i => i.IsCurrent && i.Incarnation == state.CurrentIncarnation) ? "the current one" : "a retired one";
        return $"own incarnations {own.Count(i => i.IsCurrent)} current, {own.Count(i => !i.IsCurrent)} retired, writes under {writes}";
    };

    /// <summary>Whether the site's purge set holds each entity, by symbol (X-2). Round eighteen.</summary>
    public static Func<WorldRun, StepResult, Task<string>> InPurgeSet(string site, params string[] symbols) => async (world, _) =>
    {
        var state = await world.Observe.State(world.Site(site)!);
        return string.Join(", ", symbols.Select(s => world.Entity(s) is { } e && state.Registers.PurgeSet.ContainsKey(e.Id) ? $"{s} purged" : $"{s} not purged"));
    };

    /// <summary>The form the site stores a change in (X-2, X-5, X-7), by its symbol. Decision 74 (round eighteen).</summary>
    public static Func<WorldRun, StepResult, Task<string>> Stored(string site, string change) => async (world, _) =>
    {
        var id = world.Change(change)?.Id;
        var stored = (await world.Observe.Log(world.Site(site)!)).Changes.FirstOrDefault(c => c.Envelope.Id == id);
        return $"{change} stored " + (stored is null ? "nowhere" : stored.Form.ToString());
    };

    /// <summary>The message in the site's rows (X-5, X-7): not held, whole, redacted, or with every quoted text blank. Decision 145.</summary>
    public static Func<WorldRun, StepResult, Task<string>> Message(string site, string message) => async (world, _) =>
    {
        var held = (await world.Observe.State(world.Site(site)!)).Registers.Messages;
        return $"{message} " + (world.Entity(message) is not { } entity || !held.TryGetValue(entity.Id, out var view) ? "not held"
            : view.IsRedacted ? "redacted" : view.Citations.Count > 0 && view.Citations.All(c => c.QuotedText.Length == 0) ? "with its quoted text blank" : "whole");
    };

    /// <summary>What the site knows of the incarnations of its peer's site (I-5), and whether the latest instance of that site writes under one it knows. Decision 145.</summary>
    public static Func<WorldRun, StepResult, Task<string>> KnownOf(string site, string peer) => async (world, _) =>
    {
        var known = (await world.Observe.Replication(world.Site(site)!)).Incarnations;
        var latest = await world.Observe.Replication(world.Site(peer)!);
        var of = known.Where(i => i.Site == latest.Site).ToList();
        return $"incarnations of {peer} {of.Count(i => i.IsCurrent)} current, {of.Count(i => !i.IsCurrent)} retired, the latest {(of.Any(i => i.IsCurrent && i.Incarnation == latest.CurrentIncarnation) ? "current" : "not current")}";
    };

    /// <summary>Whether the mark the site's restore drains to reaches a change (I-6, I-7), by its symbol. Decision 145.</summary>
    public static Func<WorldRun, StepResult, Task<string>> MarkReaches(string site, string change) => async (world, _) =>
    {
        var mark = (await world.Observe.Replication(world.Site(site)!)).HighWaterMark;
        return $"the mark {(world.Change(change) is { } named && mark.TryGetValue(named.Coordinates.Stream, out var at) && at.Value >= named.Coordinates.Sequence.Value ? "reaches" : "does not reach")} {change}";
    };

    /// <summary>The form of each rejected second write of a message in the site's log (X-5, X-7), in order. Decision 144.</summary>
    public static Func<WorldRun, StepResult, Task<string>> SecondWrites(string site) => async (world, _) =>
    {
        var forms = (await world.Observe.Log(world.Site(site)!)).Changes
            .Where(c => c.Envelope.EntityType == EntityKind.Message && c.Envelope.Operation == OperationKind.Update && c.Disposition is { Kind: DispositionKind.Rejected })
            .OrderBy(c => c.Envelope.Coordinates.Sequence.Value).Select(c => c.Form.ToString()).ToList();
        return forms.Count == 0 ? "no second write" : "second writes " + string.Join(", ", forms);
    };

    /// <summary>
    /// A race of a creation against a purge, run by run in the order the race ran them: how many entities the second
    /// step purged, and whether the entity the first created was among them (X-8, decision 73: a request for a principal's
    /// conversations looks again after each purge, so one created between its purges is purged with the rest).
    /// </summary>
    public static Func<WorldRun, StepResult, Task<string>> RacePurges() => (_, result) => Task.FromResult(result.Outcome is RaceOutcome race
        ? string.Join("; ", race.Runs.Select((run, i) =>
        {
            var created = Property(run.First, "Result");
            var purged = (Property(Property(run.Second, "Result"), "Purged") as System.Collections.IEnumerable)?.Cast<object>().ToList() ?? [];
            return $"run {i + 1}: {purged.Count} purged, " + (created is not null && purged.Contains(created) ? "the created one among them" : "not the created one");
        }))
        : "no race");

    /// <summary>
    /// What the two pulls of a race were answered, each with the number of changes it brought (decision 147 (3)), and whether both were under way at once, as <see cref="RacedRestores"/> says it: where
    /// one ended before the other began, neither met anything of the other's under way (decision 149).
    /// </summary>
    public static Func<WorldRun, StepResult, Task<string>> RacedPulls() => (_, result) => Task.FromResult(result.Outcome is RaceOutcome race
        ? string.Join("; ", race.Runs.Select(run => string.Join(", ", new[] { run.First, run.Second }.Select(o => o is DeliveryReport pull ? $"pull {pull.Result} with {pull.Delivered.Count}" : "no pull"))
            + (UnderWayAtOnce(run.Schedule) ? ", under way at once" : ", one after the other")))
        : "no race");

    /// <summary>
    /// What the two loads or completions of a race came to, and whether both were under way at once: by the order the race ran them in, the second of the two to begin began before the first of them
    /// had ended (decision 149: only then can the call of one be answered after the other has adopted).
    /// </summary>
    public static Func<WorldRun, StepResult, Task<string>> RacedRestores() => (_, result) => Task.FromResult(result.Outcome is RaceOutcome race
        ? string.Join("; ", race.Runs.Select(run =>
            string.Join(" beside ", new[] { run.First, run.Second }.Select(o => o is RestoreReport restore ? $"restore {restore.Step}" : "no restore"))
                + (UnderWayAtOnce(run.Schedule) ? ", under way at once" : ", one after the other")))
        : "no race");

    /// <summary>
    /// A pull or an enabling beside a deregistration (C-196, decisions 153 and 155): what the first came to, whether the deregistration was accepted, and whether both were under way at once, as
    /// <see cref="RacedRestores"/> says it. Beside one that was accepted, a pull that was refused by the peer had asked before it: afterwards the site asks a peer that it has deregistered nothing.
    /// </summary>
    public static Func<WorldRun, StepResult, Task<string>> RacedWithADeregistration() => (_, result) => Task.FromResult(result.Outcome is RaceOutcome race
        ? string.Join("; ", race.Runs.Select(run => (run.First switch
        {
            DeliveryReport pull => $"pull {pull.Result} with {pull.Delivered.Count}",
            RestoreReport restore => $"restore {restore.Step}",
            _ => "neither",
        }) + (run.Second is WriteOutcome<PeerResult> { Refusal: null } ? ", deregistered" : ", not deregistered") + (UnderWayAtOnce(run.Schedule) ? ", under way at once" : ", one after the other")))
        : "no race");

    /// <summary>Whether the turns of a schedule, F for the first of the race and S for the second, are not all of one and then all of the other.</summary>
    private static bool UnderWayAtOnce(string schedule)
    {
        var turns = schedule.Where(c => c is 'F' or 'S').ToList();
        return turns.Zip(turns.Skip(1)).Count(pair => pair.First != pair.Second) > 1;
    }

    /// <summary>What the site's report alerts, by kind, each with the number of changes it names. Round eighteen.</summary>
    public static Func<WorldRun, StepResult, Task<string>> Alerts(string site) => async (world, _) =>
    {
        var report = await world.Observe.Report(world.Site(site)!);
        return report.Alerts.Count == 0 ? "no alert"
            : "alerts " + string.Join(", ", report.Alerts.Select(a => $"{a.Kind} of {a.Changes.Count}").Order(StringComparer.Ordinal));
    };

    /// <summary>
    /// What the site's report alerts, by kind, each with the site it names (A, B, or none). Round twenty-one: decision 84,
    /// where the alert of an HLC ahead at a seeded site names the site written in the last HLC its load took (T-8).
    /// </summary>
    public static Func<WorldRun, StepResult, Task<string>> AlertsNaming(string site) => async (world, _) =>
    {
        var names = new Dictionary<SiteId, string>();
        foreach (var name in new[] { "A", "B" })
        {
            if (world.Site(name) is { } instance)
            {
                names[(await world.Observe.Replication(instance)).Site] = name;
            }
        }

        var report = await world.Observe.Report(world.Site(site)!);
        return report.Alerts.Count == 0 ? "no alert"
            : "alerts " + string.Join(", ", report.Alerts
                .Select(a => $"{a.Kind} naming {(a.Origin is { } origin ? names.GetValueOrDefault(origin, "another") : "none")}")
                .Order(StringComparer.Ordinal));
    };

    /// <summary>
    /// The site's high-water mark, each stream as the site that writes it (A or B) and the mark, in ordinal order (incarnation
    /// identifiers left out). Decision 104 (1), C-143: a restore told by the peer's current incarnation that it holds another
    /// change lets its mark of that stream fall to what it has received.
    /// </summary>
    public static Func<WorldRun, StepResult, Task<string>> Marks(string site) => async (world, _) =>
    {
        var names = await SiteNames(world);
        var state = await world.Observe.Replication(world.Site(site)!);
        return state.HighWaterMark.Count == 0 ? "no mark"
            : "marks " + string.Join(", ", state.HighWaterMark
                .Select(m => $"{names.GetValueOrDefault(m.Key.Site, "another")} {m.Value.Value}").Order(StringComparer.Ordinal));
    };

    /// <summary>
    /// The site's StreamParted alerts, each as the site whose stream it names, how far past the fence the site holds of that
    /// stream its sequence is, and the site it names. Decision 104 (2), C-144: the alert names the first sequence above the fence.
    /// </summary>
    public static Func<WorldRun, StepResult, Task<string>> Parted(string site) => async (world, _) =>
    {
        var names = await SiteNames(world);
        var state = await world.Observe.Replication(world.Site(site)!);
        var report = await world.Observe.Report(world.Site(site)!);
        var parted = report.Alerts.Where(a => a.Kind == AlertKind.StreamParted && a.Position is not null).Select(a =>
        {
            var position = a.Position!.Value;
            var fence = state.Incarnations.FirstOrDefault(i => i.Site == position.Stream.Site && i.Incarnation == position.Stream.Incarnation)?.Fence;
            var where = fence is { } f ? $"fence+{position.Sequence.Value - f.Value}" : $"at {position.Sequence.Value} with no fence";
            return $"stream of {names.GetValueOrDefault(position.Stream.Site, "another")} {where} naming {(a.Origin is { } o ? names.GetValueOrDefault(o, "another") : "none")}";
        }).Order(StringComparer.Ordinal).ToList();
        return parted.Count == 0 ? "no stream parted" : "parted " + string.Join(", ", parted);
    };

    private static async Task<Dictionary<SiteId, string>> SiteNames(WorldRun world)
    {
        var names = new Dictionary<SiteId, string>();
        foreach (var name in new[] { "A", "B" })
        {
            if (world.Site(name) is { } instance)
            {
                names[(await world.Observe.Replication(instance)).Site] = name;
            }
        }

        return names;
    }

    /// <summary>The site's running time (K-2) as its clocks show it. Round eighteen, part seven.</summary>
    public static Func<WorldRun, StepResult, Task<string>> RunningTime(string site) => async (world, _) =>
    {
        var state = await world.Observe.Replication(world.Site(site)!);
        return "running time " + state.Clocks.RunningTime.Elapsed.ToString("c", CultureInfo.InvariantCulture);
    };

    /// <summary>
    /// The heads the site's record of a peer shows that peer reported, one per stream, in ascending order (identifiers
    /// left out). Round eighteen, part seven: seed 1089's race, where the head reported follows the interleaving.
    /// </summary>
    public static Func<WorldRun, StepResult, Task<string>> ReportedHeads(string site, string peer) => async (world, _) =>
    {
        var state = await world.Observe.Replication(world.Site(site)!);
        var peerId = (await world.Observe.Replication(world.Site(peer)!)).Site;
        return state.Peers.FirstOrDefault(p => p.Peer == peerId) is { } record
            ? "heads reported " + string.Join(", ", record.ReportedHeads.Values.Select(h => h.Value).Order())
            : "no record of the peer";
    };

    /// <summary>The rule version the site holds of each peer as the peer last reported it (X-3, K-1). Seed 106,242.</summary>
    public static Func<WorldRun, StepResult, Task<string>> ReportedRules(string site) => async (world, _) =>
        "rule version reported " + string.Join(", ", (await world.Observe.Replication(world.Site(site)!)).Peers
            .Select(p => p.ReportedRules is { } rules ? rules.Current.Value.ToString(CultureInfo.InvariantCulture) : "none"));

    /// <summary>
    /// The site's record of removals (K-3), each as its cause, the kind of the entity purged and the kind of the row
    /// removed, in the record's order. Round eighteen, part eight: seed 1148, where a revision that only waited in the
    /// buffer left no row to remove (M66).
    /// </summary>
    public static Func<WorldRun, StepResult, Task<string>> Removals(string site) => async (world, _) =>
    {
        var removals = await world.Observe.Removals(world.Site(site)!);
        return removals.Count == 0 ? "no removal"
            : "removals " + string.Join(", ", removals.Select(r => $"{r.Cause} of {r.PurgedEntity?.Kind.ToString() ?? "nothing"} {r.Row?.Kind.ToString() ?? "-"}"));
    };

    /// <summary>
    /// How many audit events of the site's log record the action, whichever site wrote them. Round twenty: M86, where the
    /// write that settles an acceptance owed at a site with no peer, its wall clock by then within the skew bound of the
    /// last HLC, writes no event of the acceptance (T-5, decision 83).
    /// </summary>
    public static Func<WorldRun, StepResult, Task<string>> AuditLogged(string site, string action) => async (world, _) =>
    {
        var log = await world.Observe.Log(world.Site(site)!);
        var count = log.Changes.Count(c => c.Envelope.EntityType == EntityKind.AuditEvent && c.Envelope.Payload is { } payload
            && payload.Contains('"' + action + '"', StringComparison.Ordinal));
        return $"{action} logged {count} times";
    };

    /// <summary>
    /// The changes of one type the step's exchanges released from the buffer, in their order, each with what became of it
    /// and whether its one entry says it moved the clock. Round twenty-one: M88, where a set released from skew waits for
    /// a generation released after it in the same transaction, and its entry says it moved the clock (the contract on
    /// <c>MovedClock</c>, decision 84).
    /// </summary>
    public static Func<WorldRun, StepResult, Task<string>> Released(string type) => (_, result) =>
    {
        IEnumerable<DeliveryReport> reports = result.Outcome switch
        {
            DeliveryReport one => [one],
            ValueList<DeliveryReport> many => many,
            _ => [],
        };
        var released = reports.SelectMany(r => r.FromBuffer).Where(c => c.Type.ToString() == type)
            .Select(c => $"{c.Disposition?.ToString() ?? "-"}, {(c.MovedClock ? "moved the clock" : "moved nothing")}").ToList();
        return Task.FromResult(released.Count == 0 ? $"no {type} released" : $"released {type} " + string.Join("; ", released));
    };

    /// <summary>Several facts of one step, in order.</summary>
    public static Func<WorldRun, StepResult, Task<string>> All(params Func<WorldRun, StepResult, Task<string>>[] facts) => async (world, result) =>
    {
        var texts = new List<string>();
        foreach (var fact in facts)
        {
            texts.Add(await fact(world, result));
        }

        return string.Join("; ", texts);
    };

    private static async Task<string> OutcomeOf(WorldRun world, StepResult result, string site)
    {
        if (result.Skipped is not null)
        {
            return "skipped";
        }

        switch (result.Outcome)
        {
            case null:
                return "no outcome";
            case DeliveryReport pull:
                return $"pull {pull.Result}: " + Delivered(pull.Delivered) + (pull.FromBuffer.Count > 0 ? "; from the buffer " + Delivered(pull.FromBuffer) : string.Empty);
            case RestoreReport restore:
                return $"restore {restore.Step}" + (restore.ChunkSetsAtFault.Count > 0 ? string.Create(CultureInfo.InvariantCulture, $", {restore.ChunkSetsAtFault.Count} chunk sets at fault") : string.Empty)
                    + (restore.Refusal is { } refusal ? ", refused " + Text(refusal) : string.Empty);
            case JobReport job:
                return $"job {job.Job}: {job.PurgesIssued.Count} purged, {job.ChangesPruned.Count} pruned, {job.GenerationsCollected.Count} collected, "
                    + $"{job.VectorsRemoved.Count} vectors removed, {job.QueuedForLocalEmbedding.Count} queued";
        }

        var type = result.Outcome.GetType();
        if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(WriteOutcome<>))
        {
            return type.Name;
        }

        var refused = (Refusal?)type.GetProperty(nameof(WriteOutcome<object>.Refusal))!.GetValue(result.Outcome);
        var changes = (ValueList<ChangeRef>)type.GetProperty(nameof(WriteOutcome<object>.Changes))!.GetValue(result.Outcome)!;
        var head = refused is null ? "committed" : "refused " + Text(refused);
        if (changes.Count == 0)
        {
            return head + ", nothing logged";
        }

        var log = (await world.Observe.Log(world.Site(site)!)).Changes.ToDictionary(c => c.Envelope.Id, c => c.Envelope);
        return head + ": " + string.Join(", ", changes.Select(c => log.TryGetValue(c.Id, out var envelope) ? Describe(envelope) : "a change not in the log"));
    }

    /// <summary>The envelopes a write's outcome lists, in its order; none for anything else.</summary>
    private static async Task<List<ChangeEnvelope>> Logged(WorldRun world, StepResult result, string site)
    {
        var type = result.Outcome?.GetType();
        if (type is null || !type.IsGenericType || type.GetGenericTypeDefinition() != typeof(WriteOutcome<>))
        {
            return [];
        }

        var changes = (ValueList<ChangeRef>)type.GetProperty(nameof(WriteOutcome<object>.Changes))!.GetValue(result.Outcome)!;
        var log = (await world.Observe.Log(world.Site(site)!)).Changes.ToDictionary(c => c.Envelope.Id, c => c.Envelope);
        return [.. changes.Where(c => log.ContainsKey(c.Id)).Select(c => log[c.Id])];
    }

    private static object? Property(object? value, string name) => value?.GetType().GetProperty(name)?.GetValue(value);

    private static string Delivered(IEnumerable<DeliveredChange> changes) =>
        string.Join(", ", changes.Select(c => c.Buffered is { } reason ? $"{c.Type} buffered {reason}" : $"{c.Type} {c.Disposition?.ToString() ?? "-"}"));

    private static string Text(Refusal refusal) =>
        (refusal.ReadOnlyReason is { } reason ? $"{refusal.Kind}/{reason}" : refusal.Kind.ToString())
        + (refusal.PurgedEntities is { } purged ? string.Create(CultureInfo.InvariantCulture, $" ({purged} purged)") : string.Empty)
        + (refusal.PrunedChanges is { } pruned ? string.Create(CultureInfo.InvariantCulture, $" ({pruned} pruned)") : string.Empty);

    /// <summary>
    /// The log starts the site shows (K-1, decision 122): of each stream, named by the instance that writes under it, the sequence, and whether the change named there is the one each
    /// running instance that holds a row there holds.
    /// </summary>
    public static Func<WorldRun, StepResult, Task<string>> LogStarts(string site) => async (world, _) =>
    {
        var writers = new Dictionary<OriginStream, string>();
        var rows = new List<(string Holder, ChangeEnvelope Envelope)>();
        foreach (var instance in world.Sim.Sites.OrderBy(s => s.Name, StringComparer.Ordinal).ThenBy(s => s.Instance))
        {
            var state = await world.Observe.Replication(instance);
            writers.TryAdd(new OriginStream(state.Site, state.CurrentIncarnation), instance.ToString());
            if (state.Mode != SiteMode.Stopped)
            {
                rows.AddRange((await world.Observe.Log(instance)).Changes.Select(c => (instance.ToString(), c.Envelope)));
            }
        }

        var starts = (await world.Observe.Replication(world.Site(site)!)).LogStarts;
        return starts.Count == 0 ? "no log start" : "log start " + string.Join(", ", starts.Select(s =>
        {
            var held = rows.Where(r => r.Envelope.Coordinates.Stream == s.Key && r.Envelope.Coordinates.Sequence == s.Value.Sequence)
                .Select(r => (r.Envelope.Id == s.Value.Change ? "that of " : "not that of ") + r.Holder).Distinct().ToList();
            var named = s.Value.Change is null ? "naming no change" : held.Count == 0 ? "naming a change no instance holds" : "naming " + string.Join(" and ", held);
            return string.Create(CultureInfo.InvariantCulture, $"of {writers.GetValueOrDefault(s.Key, "another")} at {s.Value.Sequence.Value} {named}");
        }).Order(StringComparer.Ordinal));
    };

    /// <summary>The peers the site holds rows for, each named A or B, with its status (K-4). P1A-0.</summary>
    public static Func<WorldRun, StepResult, Task<string>> Peers(string site) => async (world, _) =>
    {
        var names = new Dictionary<SiteId, string>();
        foreach (var name in new[] { "A", "B" })
        {
            if (world.Site(name) is { } instance)
            {
                names[(await world.Observe.Replication(instance)).Site] = name;
            }
        }

        var peers = (await world.Observe.Replication(world.Site(site)!)).Peers;
        return peers.Count == 0 ? "no peer" : "peers " + string.Join(", ", peers.Select(p => $"{names.GetValueOrDefault(p.Peer, "another")} {p.Status}").Order(StringComparer.Ordinal));
    };

    /// <summary>The peers the site shows as current for retention (X-3), each named A or B. Decision 122, part B.</summary>
    public static Func<WorldRun, StepResult, Task<string>> PeersCurrent(string site) => async (world, _) =>
    {
        var names = await SiteNames(world);
        var current = (await world.Observe.Replication(world.Site(site)!)).Peers.Where(p => p.IsCurrent).Select(p => names.GetValueOrDefault(p.Peer, "another")).Order(StringComparer.Ordinal).ToList();
        return current.Count == 0 ? "no peer current" : "current " + string.Join(", ", current);
    };

    /// <summary>
    /// What a load, a completion, an enabling or a start answers (K-2, I-10, decisions 165 and 168): the step, the instance that writes under the incarnation it names, if it names one, and the refusal.
    /// </summary>
    public static Func<WorldRun, StepResult, Task<string>> Answer() => async (world, result) =>
    {
        if (result.Outcome is not RestoreReport report)
        {
            return result.Skipped is null ? "no report of a restore" : "skipped";
        }

        var named = "no incarnation";
        if (report.Incarnation is { } incarnation)
        {
            named = "an incarnation no instance has";
            foreach (var instance in world.Sim.Sites.Where(s => s.Name == report.Instance.Name))
            {
                named = (await world.Observe.Replication(instance)).CurrentIncarnation == incarnation ? $"incarnation of {instance}" : named;
            }
        }

        return $"{report.Step}, {named}, {(report.Refusal is { } refusal ? "refused " + Text(refusal) : "no refusal")}";
    };

    private static string Describe(ChangeEnvelope envelope)
    {
        // A purge's payload names its reason (an expunge's is "Expunge", as is the expunge's audit action), so a purge is
        // described by what it purges.
        var action = envelope.Operation != OperationKind.Purge && envelope.Payload is { } payload
            ? AuditActionNames.FirstOrDefault(a => payload.Contains('"' + a + '"', StringComparison.Ordinal))
            : null;
        var what = action ?? $"{envelope.EntityType} {envelope.Operation}";
        return envelope.Dependencies.Count == 0 ? what : $"{what} listing {envelope.Dependencies.Count}";
    }
}
