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
    /// The entities a write's purges name, in the order its outcome lists them: each by its symbol among those given,
    /// otherwise by its kind. Where identifiers of one millisecond fall as minted, X-4's order of a project's pages and
    /// documents is the reverse of the order the history created them in.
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

        var logged = await Logged(world, result, site);
        return "purged " + string.Join(", ", logged.Where(e => e.Operation == OperationKind.Purge)
            .Select(e => named.TryGetValue(e.EntityId, out var symbol) ? symbol : e.EntityType.ToString()));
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
                return $"restore {restore.Step}" + (restore.Refusal is { } refusal ? ", refused " + Text(refusal) : string.Empty);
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

    private static string Delivered(IEnumerable<DeliveredChange> changes) =>
        string.Join(", ", changes.Select(c => c.Buffered is { } reason ? $"{c.Type} buffered {reason}" : $"{c.Type} {c.Disposition?.ToString() ?? "-"}"));

    private static string Text(Refusal refusal) => refusal.ReadOnlyReason is { } reason ? $"{refusal.Kind}/{reason}" : refusal.Kind.ToString();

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
