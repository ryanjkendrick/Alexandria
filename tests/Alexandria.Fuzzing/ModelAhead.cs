using Alexandria.Simulation;
using Alexandria.Simulation.Engine;

namespace Alexandria.Fuzzing;

/// <summary>One clause of decisions 146 and 147 that the reference model keeps and the product does not yet: what differs for it is expected until the product follows.</summary>
/// <param name="Key">The counter it is counted under, in <see cref="Floors.All"/>, so that the fixed set fails once nothing meets it any more.</param>
/// <param name="Rule">The sentence by which the model is right.</param>
/// <param name="Covers">What is taken for this difference and no other.</param>
/// <param name="Ends">The product's work that ends it.</param>
public sealed record ProductBehind(int Decision, string Key, string Rule, string Covers, string Ends);

/// <summary>
/// The one list of what the fuzzer allows for because the model is ahead of the product by decisions 146 and 147 (docs/implementation/fuzzer.md, "The model
/// ahead of the product by decisions 146 and 147"). **The product's pull request takes all of it out**: with this file and its tests deleted, the build fails
/// at each place that uses it, and nothing else knows of it. Each clause is recognised in the product's own world (<see cref="PeerAnswers"/>), never by what the
/// model shows. Two are a field each, and the comparison goes on. Three send the two worlds different ways for good: the comparison of the two ends there, under
/// the clause (<see cref="RunReport.Parted"/>), and each world is still held to its own checks to the end of the history.
/// </summary>
public static class ModelAhead
{
    public static ProductBehind MarkOfAnOlderInstance { get; } = new(146, "Awaits the product, decision 146 (1): a mark an older instance of the peer gave still stands",
        "I-6: an instance that the site knows to be an older one of its peer gives a restore no mark, and a mark it gave before the site knew is pending again",
        "the high-water mark alone, at an instance that knew the giver of its mark for an older one of its peer before it opened, for as long as it shows that mark: "
        + "none in the model, or one that another instance gave it",
        "SiteState.MarkGivenBy, and the derived sense of MarkPending at every reader of it; no mark from such an answer");

    public static ProductBehind CompletionOnThatMark { get; } = new(146, "Awaits the product, decision 146 (1): a completion judged on a mark an older instance of the peer gave",
        "I-6: the mark is pending at such a completion, which asks the peer for one, and opens on that alone",
        "a completion of such an instance, or a completion or a load whose own call an instance known to be an older one answered, that comes to another step, "
        + "or the first pull a convergence point chooses for such an instance by its mark; the worlds part there",
        "CompleteRestore reads MarkPending in the derived sense before it asks and at its open check");

    public static ProductBehind EnabledByAnOlderInstance { get; } = new(146, "Awaits the product, decision 146 (1): an enabling an older instance of the peer alone answers",
        "K-2, K-4: to an enabling the answer of an instance known to be an older one of the peer is none; the site stays open isolated and the report says so",
        "an enabling whose call such an instance answered, where the model leaves the instance open isolated and says that an older instance alone answered; the worlds part there",
        "EnableTransaction treats such an answer, after the comparison of I-10, as a peer that cannot be reached");

    public static ProductBehind StoppedByAnOlderInstance { get; } = new(146, "Awaits the product, decision 146 (1): a restore stopped by what an older instance of the peer has pruned",
        "I-7: what an instance known to be an older one of the peer has pruned stops no restore",
        "a load, a completion, an enabling or a pull that leaves the instance stopped at pruned history on the word of such an instance; the worlds part there",
        "the pruned-history check of a restore passes over what such an instance has pruned");

    public static ProductBehind PullOfAStoppedRestore { get; } = new(147, "Awaits the product, decision 147 (3): a pull that stops its own restore answers out of reach",
        "I-9: a pull whose handshake was completed, at a restore or a seed load stopped at pruned history, is completed whatever was not asked for",
        "the result alone of an exchange whose puller is stopped at pruned history: out of reach in the product, completed in the model",
        "SiteService.Pull reads at its end how the instance stands");

    public static IReadOnlyList<ProductBehind> All { get; } =
        [MarkOfAnOlderInstance, CompletionOnThatMark, EnabledByAnOlderInstance, StoppedByAnOlderInstance, PullOfAStoppedRestore];

    /// <summary>
    /// The fixed histories whose worlds part, each with its step and clause, and no other: one that parts elsewhere, or no longer, fails. What the product reaches after
    /// it is held as before; what the model shows is in <see cref="ModelShows"/>.
    /// </summary>
    public static IReadOnlyDictionary<string, Parting> Partings { get; } = new Dictionary<string, Parting>(StringComparer.Ordinal)
    {
        ["replays-waiting-older-peer-open"] = new(69, CompletionOnThatMark),
        ["m81"] = new(68, CompletionOnThatMark),
        ["i10-older-instance-not-asked-first"] = new(15, CompletionOnThatMark),
        ["i7-older-instance-shows-the-peers-own-stream-pruned"] = new(13, StoppedByAnOlderInstance),
        ["s104295-only-ever-seeded-and-no-current-instance"] = new(174, CompletionOnThatMark),
        ["s106221-the-current-instance-behind-a-newest-gone-back"] = new(22, CompletionOnThatMark),
    };

    /// <summary>The counters the fixed set reaches only after a parting: their floors count what the product reached there, which is held to its own checks and not compared.</summary>
    public static IReadOnlyList<string> ReachedAfterParting { get; } =
        [Oracle.SeededAgainWithoutCurrentKey, Oracle.CurrentBehindANewerPulledKey];

    /// <summary>
    /// What the model shows at a watched step of a fixed history where a clause makes it another thing than the product shows: the product is held to the fact the
    /// history states, which the product's pull request changes to this one.
    /// </summary>
    public static IReadOnlyDictionary<(string History, int Step), string> ModelShows { get; } = new Dictionary<(string, int), string>
    {
        [("mark-s4", 17)] = "restore OpenDegraded; mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams",
        [("i11-first-restore-retired-at-its-first-pull", 16)] = "pull Completed: ; mode Maintenance, restore PrunedHistory, high-water mark of 0 streams; no peer",
        [("c138-older-instance-answers-first", 15)] = "pull Completed: ; mode Maintenance, restore Adopted, high-water mark of 0 streams",
        [("c138-older-instance-answers-first", 16)] = "mode Maintenance, restore Replaying, high-water mark of 0 streams",
        [("c138-older-instance-answers-first-degraded", 15)] = "pull Completed: ; mode Maintenance, restore Adopted, high-water mark of 0 streams",
        [("c138-older-instance-answers-first-degraded", 16)] = "mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams",
        [("c138-older-instance-answers-first-degraded", 19)] = "mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams",
        [("i10-older-instance-not-asked-first", 10)] = "pull Completed: ; mode Maintenance, restore Adopted, high-water mark of 0 streams",
        [("i10-older-instance-not-asked-first", 11)] = "mode Maintenance, restore Replaying, high-water mark of 0 streams",
        [("i10-older-instance-not-asked-first", 15)] = "mode Maintenance, restore Replaying, high-water mark of 0 streams",
        [("i7-older-instance-shows-the-peers-own-stream-pruned", 14)] = "mode Maintenance, restore Replaying, high-water mark of 3 streams",
        [("i7-older-instance-shows-the-peers-own-stream-pruned", 15)] = "A Stopped, A#2 Open, B Open, read-only IncarnationRetired, B#2 Open",
        [("s102547-parted-above-the-fence-at-an-older-instance", 165)] = "mode OpenDegraded, restore OpenDegraded, high-water mark of 0 streams; parted stream of B fence+1 naming A",
        [("s107497-an-isolated-restore-behind-a-retired-newest", 17)] = "mode Maintenance, restore Replaying, high-water mark of 0 streams; A Stopped, A#2 Maintenance, B Open, B#2 OpenIsolated, B#3 Open, read-only IncarnationRetired; "
            + "own incarnations 1 current, 1 retired, writes under the current one; no mark",
        [("s107598-each-site-to-be-seeded-from-the-other", 22)] = "A Stopped, A#2 Stopped, A#3 Maintenance, B Open, read-only IncarnationRetired, B#2 Stopped, B#3 Open, B#4 OpenDegraded; mode Maintenance, restore Replaying, high-water mark of 5 streams; "
            + "buffer Page.Create MissingDependencies, PageRevision.AddRevision MissingDependencies; buffer Page.Create MissingDependencies, PageRevision.AddRevision MissingDependencies; "
            + "buffer empty",
    };
}

/// <summary>Where and why a history stopped being compared because the product is behind.</summary>
public sealed record Parting(int Step, ProductBehind Clause);

/// <summary>
/// Which instance of the peer gave each instance of the product's world its mark, and which of a step's actions met one of <see cref="ModelAhead"/>'s clauses:
/// read from what the world did and what its instances show, never from the model.
/// </summary>
public sealed class PeerAnswers(WorldRun world)
{
    /// <param name="Withdrawn">Whether the instance came to know the giver for an older one of its peer before it opened.</param>
    private sealed record Given(SiteRef By, IncarnationId Incarnation, bool Withdrawn);

    private readonly Dictionary<SiteRef, Given> _given = [];
    private readonly Dictionary<BackupRef, Given?> _inBackup = [];
    private readonly Dictionary<SimulationAction, (SiteRef Site, ProductBehind Clause)> _met = new(ReferenceEqualityComparer.Instance);

    /// <summary>What an action's own instance stood at before it, and how much of the engine's trace there was.</summary>
    public sealed record Standing(SiteRef? Site, bool Withdrawn, RestoreStep? Step, int Traced);

    /// <summary>The clause an action of the product's met, with the instance it met it at.</summary>
    public (SiteRef Site, ProductBehind Clause)? Met(SimulationAction action) => _met.TryGetValue(action, out var met) ? met : null;

    public void NextStep() => _met.Clear();

    /// <summary>The instance whose call last gave this one a mark, where one did.</summary>
    public SiteRef? Giver(SiteRef site) => _given.GetValueOrDefault(site)?.By;

    /// <summary>Whether the mark this instance shows is one that decision 146 withdraws: before it opened it knew the incarnation that gave it for an older one of its peer.</summary>
    public bool MarkWithdrawn(SiteRef site, ReplicationState state)
    {
        if (!_given.TryGetValue(site, out var given) || state.HighWaterMark.Count == 0)
        {
            return false;
        }

        if (!given.Withdrawn && state.RestoreStep is RestoreStep.Adopted or RestoreStep.Replaying or RestoreStep.GoneBack or RestoreStep.PrunedHistory
            && state.Incarnations.Where(i => i.Site != state.Site && i.IsCurrent).MaxBy(i => i.AdoptionHlc) is { } current && current.Incarnation != given.Incarnation)
        {
            _given[site] = given = given with { Withdrawn = true };
        }

        return given.Withdrawn;
    }

    public async Task<Standing> Before(SimulationAction action)
    {
        var site = action switch
        {
            CompleteRestore complete => complete.Site,
            EnableReplication enable => enable.Site,
            Pull pull => pull.Puller,
            StartInstance start => start.Site,
            _ => null,
        };
        var state = site is null ? null : await world.Observe.Replication(site);
        var calls = action is RestoreBackup or SeedSite or CompleteRestore or EnableReplication or StartInstance;
        return new Standing(site, state is not null && MarkWithdrawn(site!, state), state?.RestoreStep, calls ? Engine.Trace.Count : 0);
    }

    public async Task After(SimulationAction action, object? result, Standing before)
    {
        if (action is CompleteRestore or Pull && before is { Withdrawn: true, Step: not RestoreStep.PrunedHistory })
        {
            _met[action] = (before.Site!, ModelAhead.CompletionOnThatMark);
        }

        switch (action)
        {
            case TakeBackup when result is BackupRef backup:
                _inBackup[backup] = _given.GetValueOrDefault(backup.Site);
                break;
            case PutBack put:
                _given.Remove(put.Backup.Site);
                if (_inBackup.GetValueOrDefault(put.Backup) is { } held)
                {
                    _given[put.Backup.Site] = held;
                }

                break;
            case RestoreBackup or SeedSite or CompleteRestore or EnableReplication when result is RestoreReport report:
                await Called(action, report.Instance, before);
                break;
            case StartInstance start:
                await Called(action, start.Site, before);
                break;
            case Pull pull when before.Step != RestoreStep.PrunedHistory
                && await world.Observe.Replication(pull.Puller) is { RestoreStep: RestoreStep.PrunedHistory } stopped
                && await Older(stopped, pull.Responder):
                _met[action] = (pull.Puller, ModelAhead.StoppedByAnOlderInstance);
                break;
        }
    }

    /// <summary>The call of a load, a completion, an enabling or a start is the first request the instance sent in the action. A completion asks only where its mark is pending, so an answer gives one.</summary>
    private async Task Called(SimulationAction action, SiteRef site, Standing before)
    {
        var sent = Engine.Trace.Skip(before.Traced).FirstOrDefault(l => l.StartsWith($"send {site}->", StringComparison.Ordinal));
        if (sent is null || !sent.Contains(" answered with ", StringComparison.Ordinal))
        {
            return;
        }

        var name = sent[$"send {site}->".Length..].Split(':')[0];
        var peer = world.Sim.Sites.First(s => s.ToString() == name);
        var asked = await world.Observe.Replication(peer);
        var caller = await world.Observe.Replication(site);
        if (asked.Peers.FirstOrDefault(p => p.Peer == caller.Site)?.Status is null or PeerStatus.Deregistered)
        {
            return; // refused, which is no answer.
        }

        var older = await Older(caller, peer);

        // I-7: "the answer to its load's call gives its mark, whichever instance it is".
        if (action is SeedSite)
        {
            _given.Remove(site);
        }
        else
        {
            _given[site] = new Given(peer, asked.CurrentIncarnation, Withdrawn: older);
        }

        if (older)
        {
            if (caller.RestoreStep == RestoreStep.PrunedHistory)
            {
                _met[action] = (site, ModelAhead.StoppedByAnOlderInstance);
            }
            else if (action is EnableReplication)
            {
                _met[action] = (site, ModelAhead.EnabledByAnOlderInstance);
            }
            else if (action is CompleteRestore or RestoreBackup)
            {
                _met[action] = (site, ModelAhead.CompletionOnThatMark);
            }
        }
    }

    /// <summary>I-6, I-10: whether the caller, once the answer is merged, knows the instance that answers for an older one of its peer.</summary>
    private async Task<bool> Older(ReplicationState caller, SiteRef peer) => Oracle.OlderOnceMerged(caller, await world.Observe.Replication(peer));

    private SimulatedWorld Engine
    {
        get
        {
            var simulation = world.Sim;
            while (simulation is PlantedWorld planted)
            {
                simulation = planted.Inner;
            }

            return (SimulatedWorld)simulation;
        }
    }
}

public static partial class Oracle
{
    private sealed partial class Lockstep
    {
        /// <summary>The model's outcome as the product gives it for want of <see cref="ModelAhead.PullOfAStoppedRestore"/>. Everything else stands.</summary>
        private async Task<object?> AsTheProductAnswers(object? shown, object? modelled)
        {
            if (!options.AllowModelAhead)
            {
                return modelled;
            }

            switch (shown, modelled)
            {
                case (ConvergeOutcome ps, ConvergeOutcome ms):
                    var outcomes = new List<object?>(ms.Outcomes);
                    for (var i = 0; i < Math.Min(ps.Outcomes.Count, ms.Outcomes.Count); i++)
                    {
                        outcomes[i] = await AsTheProductAnswers(ps.Outcomes[i], ms.Outcomes[i]);
                    }

                    return ms with { Outcomes = new(outcomes) };
                case (ValueList<DeliveryReport> ps, ValueList<DeliveryReport> ms) when ps.Count == ms.Count:
                    var reports = new List<DeliveryReport>();
                    for (var i = 0; i < ms.Count; i++)
                    {
                        reports.Add((DeliveryReport)(await AsTheProductAnswers(ps[i], ms[i]))!);
                    }

                    return new ValueList<DeliveryReport>(reports);
                case (DeliveryReport { Result: ExchangeResult.Unreachable } p, DeliveryReport { Result: ExchangeResult.Completed } m)
                    when p.Puller == m.Puller && p.Responder == m.Responder
                        && (await product.Observe.Replication(p.Puller)).RestoreStep == RestoreStep.PrunedHistory
                        && (await model!.Observe.Replication(m.Puller)).RestoreStep == RestoreStep.PrunedHistory:
                    report.Coverage.Count(ModelAhead.PullOfAStoppedRestore.Key);
                    return m with { Result = p.Result };
                default:
                    return modelled;
            }
        }

        /// <summary>Both sides without the mark, where the product shows one that is withdrawn and the model none, or one that another instance gave: <see cref="ModelAhead.MarkOfAnOlderInstance"/>.</summary>
        private (ReplicationState Product, ReplicationState Model) WithoutWithdrawnMark(SiteRef site, ReplicationState shown, ReplicationState modelled)
        {
            if (!options.AllowModelAhead || !product.Answers.MarkWithdrawn(site, shown) || shown.HighWaterMark == modelled.HighWaterMark
                || (modelled.HighWaterMark.Count > 0 && model!.Answers.Giver(site) == product.Answers.Giver(site)))
            {
                return (shown, modelled);
            }

            report.Coverage.Count(ModelAhead.MarkOfAnOlderInstance.Key);
            var none = ValueMap<OriginStream, Sequence>.Empty;
            return (shown with { HighWaterMark = none }, modelled with { HighWaterMark = none });
        }

        /// <summary>
        /// Whether the worlds part at this step because the product is behind: the first of the step's actions that the two do not do alike, or whose outcomes
        /// differ, is one at which the product met such a clause and the model did what the clause says; or all are alike, and one of them stopped the
        /// product's restore alone. What follows in the step, and after it, follows from that.
        /// </summary>
        private async Task<bool> PartsHere(Step step, StepResult p, StepResult m, object? modelled)
        {
            if (!options.AllowModelAhead)
            {
                return false;
            }

            static List<(SimulationAction? Action, object? Outcome)> Done(StepResult result, object? outcome) => outcome is ConvergeOutcome converge
                ? [.. converge.Actions.Zip(converge.Outcomes, (a, o) => ((SimulationAction?)a, o))]
                : [(result.Action, outcome)];

            string Text((SimulationAction? Action, object? Outcome) done, Names names) =>
                (done.Action is null ? string.Empty : Canon.Render(done.Action, names)) + Environment.NewLine + string.Join(Environment.NewLine, OutcomeLines(done.Outcome, names));

            var ps = Done(p, p.Outcome);
            var ms = Done(m, modelled);
            var first = 0;
            while (first < Math.Min(ps.Count, ms.Count) && Text(ps[first], _pairing.Product) == Text(ms[first], _pairing.Model))
            {
                if (ps[first].Action is { } alike && product.Answers.Met(alike) is { } stopping && stopping.Clause == ModelAhead.StoppedByAnOlderInstance
                    && (await model!.Observe.Replication(stopping.Site)).RestoreStep != RestoreStep.PrunedHistory)
                {
                    Part(step, stopping.Clause);
                    return true;
                }

                first++;
            }

            if (first >= ps.Count || first >= ms.Count || ps[first].Action is not { } done || ms[first].Action is not { } asDone || product.Answers.Met(done) is not { } met)
            {
                return false;
            }

            static SiteRef? Replayed(SimulationAction action) => action switch { Pull pull => pull.Puller, CompleteRestore complete => complete.Site, _ => null };
            if (Canon.Render(done, _pairing.Product) != Canon.Render(asDone, _pairing.Model))
            {
                // The convergence point pulls a restore from the instance that holds what its mark still needs, so it chooses otherwise by a mark that is pending.
                var chosen = met.Clause == ModelAhead.CompletionOnThatMark && Replayed(done) == met.Site && Replayed(asDone) == met.Site;
                if (chosen)
                {
                    Part(step, met.Clause);
                }

                return chosen;
            }

            if (ps[first].Outcome is not RestoreReport shown || ms[first].Outcome is not RestoreReport followed)
            {
                return false;
            }

            var asTheRuleSays = met.Clause == ModelAhead.EnabledByAnOlderInstance
                ? followed is { Step: RestoreStep.OpenIsolated, PeerCall: ExchangeResult.OlderInstanceAlone, Refusal: null }
                : met.Clause == ModelAhead.StoppedByAnOlderInstance
                    ? shown.Step == RestoreStep.PrunedHistory && followed.Step != RestoreStep.PrunedHistory
                    : shown.Step != followed.Step;
            if (asTheRuleSays)
            {
                Part(step, met.Clause);
            }

            return asTheRuleSays;
        }

        private void Part(Step step, ProductBehind clause)
        {
            report.Coverage.Count(clause.Key);
            report.Parted = new Parting(step.Id, clause);
            report.CrossStopped ??= $"step {step.Id} (parted: {clause.Key})";
            _cross = false;
            _stepCompared = false;
        }
    }
}
