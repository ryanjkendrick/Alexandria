using Alexandria.Simulation;
using Alexandria.Simulation.Engine;

namespace Alexandria.Fuzzing;

/// <summary>One clause of decisions 142 and 143 that the reference model keeps and the product does not yet: what differs for it is expected until the product follows.</summary>
/// <param name="Key">The counter it is counted under, in <see cref="Floors.All"/>, so that the fixed set fails once nothing meets it any more.</param>
/// <param name="Covers">What is taken for this difference and no other.</param>
/// <param name="Ends">The product's work that ends it.</param>
public sealed record ProductBehind(int Decision, string Key, string Covers, string Ends);

/// <summary>
/// The one list of what the fuzzer allows for because the model is ahead of the product by decisions 142 and 143
/// (docs/implementation/fuzzer.md, "The model ahead of the product by decisions 142 to 144"). **The product's pull request takes all of it
/// out**: with this file and its tests deleted, the build fails at each place that uses it, and nothing else knows of it. An alert is allowed for only at
/// the instance, and from the event, at which the clause ends it, as that event is seen in the product's own world (<see cref="PeerCalls"/>).
/// </summary>
public static class ModelAhead
{
    public static ProductBehind EnablingsCallNotSaid { get; } = new(143, "Awaits the product, decision 143 (2): an enabling does not say why its peer gave no answer",
        "PeerCall of an enabling that leaves the instance open isolated with no refusal: null in the product, out of reach or not registered in the model",
        "the product's enabling says whether its peer was out of reach or has not registered the site");

    public static ProductBehind DeregisteredPastEnabling { get; } = new(142, "Awaits the product, decision 142 (1): the alert of a refusal as deregistered kept past an answered enabling",
        "the product's alert DeregisteredByPeer at an instance whose enabling its peer answered, where that enabling was not refused at a fresh adoption and adopted nothing afresh",
        "that alert ends at each answered enabling that is recorded");

    public static ProductBehind DeregisteredPastCompletion { get; } = new(142, "Awaits the product, decision 142 (2): the alert of a refusal as deregistered kept past an answered completion",
        "the same alert at an instance whose completion's call its peer answered, where that completion adopted nothing",
        "that alert ends at each answered call of a completion");

    public static ProductBehind DeregisteredPastLoad { get; } = new(143, "Awaits the product, decision 143 (1): the alert of a refusal as deregistered kept past the answered call of a load that adopted nothing",
        "the same alert at an instance whose load's call its peer answered, where that load adopted nothing",
        "what the peer answers is recorded also where the adoption is refused or the load stops");

    public static ProductBehind NotRegisteredPastCall { get; } = new(142, "Awaits the product, decision 142 (8): the alert of a refusal as not registered kept past an answered call",
        "the product's alert PeerNotRegistered at an instance whose load's, completion's or enabling's call the peer's current incarnation answered",
        "that alert ends at an incarnation call that the peer's current incarnation answers");

    public static ProductBehind RefusalPastTheStop { get; } = new(143, "Awaits the product, decision 143 (4): the alert of a refusal kept at an instance stopped as gone back",
        "either alert at an instance at which both worlds show the alert that it has gone back; that of a refusal as deregistered only where no answer to an exchange of its own "
        + "stopped it, since the product ends it there",
        "the stop as gone back ends the alert of either refusal");

    public static IReadOnlyList<ProductBehind> All { get; } =
        [EnablingsCallNotSaid, DeregisteredPastEnabling, DeregisteredPastCompletion, DeregisteredPastLoad, NotRegisteredPastCall, RefusalPastTheStop];
}

/// <summary>
/// Which instances of the product's world last heard from their peer by an answered read-only incarnation call that the product does not yet record as the
/// rules have it (K-4): read from what the world did and from what its instances show, never from the model. It is forgotten at the next answer the product does record.
/// </summary>
public sealed class PeerCalls(WorldRun world)
{
    /// <param name="Deregistered">The clause by which the call ended the alert of a refusal as deregistered, if the product does not keep it.</param>
    /// <param name="NotRegistered">Whether it ended that of a refusal as not registered too: the peer's current incarnation answered.</param>
    private sealed record Heard(ProductBehind? Deregistered, bool NotRegistered);

    private readonly Dictionary<SiteRef, Heard> _heard = [];
    private readonly Dictionary<BackupRef, Heard?> _inBackup = [];

    private readonly HashSet<SiteRef> _toldByAnExchange = [];

    /// <summary>
    /// Whether the product owes the end of this alert at the stop as gone back: always for a refusal as not registered; for one as deregistered not where the
    /// answer to a pull of the instance's own stopped it (decision 102), which the product keeps to.
    /// </summary>
    public bool OwedAtTheStop(SiteRef site, AlertKind kind) => kind == AlertKind.PeerNotRegistered || !_toldByAnExchange.Contains(site);

    /// <summary>The clause by which this instance's alert of this kind has ended although the product shows it, or null.</summary>
    public ProductBehind? Ended(SiteRef site, AlertKind kind) => _heard.GetValueOrDefault(site) is not { } heard ? null
        : kind == AlertKind.DeregisteredByPeer ? heard.Deregistered
        : kind == AlertKind.PeerNotRegistered && heard.NotRegistered ? ModelAhead.NotRegisteredPastCall
        : null;

    /// <summary>The incarnation an instance writes under before an action that may adopt another.</summary>
    public async Task<IncarnationId?> Before(SimulationAction action) => action switch
    {
        EnableReplication enable => (await world.Observe.Replication(enable.Site)).CurrentIncarnation,
        CompleteRestore complete => (await world.Observe.Replication(complete.Site)).CurrentIncarnation,
        _ => null,
    };

    public async Task After(SimulationAction action, object? result, IncarnationId? before)
    {
        switch (action)
        {
            case TakeBackup when result is BackupRef backup:
                _inBackup[backup] = _heard.GetValueOrDefault(backup.Site);
                break;
            case PutBack put:
                _toldByAnExchange.Remove(put.Backup.Site);
                Set(put.Backup.Site, _inBackup.GetValueOrDefault(put.Backup));
                break;
            case RestoreBackup restore when result is RestoreReport report:
                Set(report.Instance, _inBackup.GetValueOrDefault(restore.Backup));
                await Called(report, ModelAhead.DeregisteredPastLoad, before);
                break;
            case SeedSite when result is RestoreReport report:
                await Called(report, ModelAhead.DeregisteredPastLoad, before);
                break;
            case CompleteRestore when result is RestoreReport report:
                await Called(report, ModelAhead.DeregisteredPastCompletion, before);
                break;
            case EnableReplication when result is RestoreReport report:
                await Called(report, ModelAhead.DeregisteredPastEnabling, before);
                break;
            case Pull when result is DeliveryReport one:
                await Exchanged(one);
                break;
            case Settle when result is ValueList<DeliveryReport> several:
                foreach (var each in several)
                {
                    await Exchanged(each);
                }

                break;
        }
    }

    private void Set(SiteRef site, Heard? heard)
    {
        if (heard is null)
        {
            _heard.Remove(site);
        }
        else
        {
            _heard[site] = heard;
        }
    }

    /// <summary>
    /// The call of a load, a completion or an enabling is the first request the instance sent in the action, and an exchange is any after it. Whether the peer answered or
    /// refused it follows from the peer's row for the site, which no such action changes.
    /// </summary>
    private async Task Called(RestoreReport report, ProductBehind clause, IncarnationId? before)
    {
        var site = report.Instance;
        var simulation = world.Sim;
        while (simulation is PlantedWorld planted)
        {
            simulation = planted.Inner;
        }

        var sent = ((SimulatedWorld)simulation).Trace.Reverse().TakeWhile(l => !l.StartsWith("act ", StringComparison.Ordinal))
            .Where(l => l.StartsWith($"send {site}->", StringComparison.Ordinal)).Reverse().ToList();
        if (sent.Count == 0 || !sent[0].Contains(" answered with ", StringComparison.Ordinal))
        {
            return; // no call, or one that reached nobody: the last answer the instance has is what it was.
        }

        var peer = sent[0][$"send {site}->".Length..].Split(':')[0];
        var asked = await world.Observe.Replication(world.Sim.Sites.First(s => s.ToString() == peer));
        var caller = await world.Observe.Replication(site);
        switch (asked.Peers.FirstOrDefault(p => p.Peer == caller.Site)?.Status)
        {
            case null:
                return; // refused as not registered, which is no answer.
            case PeerStatus.Deregistered:
                _heard.Remove(site); // the product records this refusal, as the rules have it.
                return;
        }

        if (clause == ModelAhead.DeregisteredPastEnabling && report is { Step: RestoreStep.OpenIsolated, Refusal: not null })
        {
            return; // K-2: an enabling refused at its fresh adoption records nothing.
        }

        // An adoption of the product's own records the answer, for the alert of a refusal as deregistered. The same clause may be met by several calls: the last says which.
        var adopted = report.Incarnation is { } now && now != before;
        var exchanged = sent.Count > 1;
        var current = IsCurrent(asked, caller);
        var earlier = _heard.GetValueOrDefault(site);
        Set(site, new Heard(adopted || exchanged ? null : clause, current ? !exchanged : earlier?.NotRegistered ?? false));
    }

    /// <summary>An exchange that was answered: the product records it, and the alerts are held to the rules from there.</summary>
    private async Task Exchanged(DeliveryReport exchange)
    {
        if (exchange.Result == ExchangeResult.GoneBack)
        {
            _toldByAnExchange.Add(exchange.Puller);
        }

        if (exchange.Result == ExchangeResult.Unreachable || !_heard.TryGetValue(exchange.Puller, out var heard))
        {
            return;
        }

        var current = IsCurrent(await world.Observe.Replication(exchange.Responder), await world.Observe.Replication(exchange.Puller));
        Set(exchange.Puller, new Heard(null, heard.NotRegistered && !current));
    }

    /// <summary>K-1: whether the instance that answers writes under its site's current incarnation, as the caller knows it once the answer is merged.</summary>
    private static bool IsCurrent(ReplicationState asked, ReplicationState caller)
    {
        var known = caller.Incarnations.Concat(asked.Incarnations).Where(i => i.Site == asked.Site && i.IsCurrent).MaxBy(i => i.AdoptionHlc);
        return known?.Incarnation == asked.CurrentIncarnation;
    }
}

public static partial class Oracle
{
    private sealed partial class Lockstep
    {
        private readonly HashSet<(SiteRef, ProductBehind, int)> _countedBehind = [];

        /// <summary>The model's outcome as the product gives it for want of <see cref="ModelAhead.EnablingsCallNotSaid"/>. Everything else stands.</summary>
        private object? WithoutEnablingsCall(SimulationAction? action, object? shown, object? modelled)
        {
            if (shown is ConvergeOutcome ps && modelled is ConvergeOutcome ms && ps.Outcomes.Count == ms.Outcomes.Count)
            {
                return ms with { Outcomes = new(ms.Outcomes.Select((o, i) => WithoutEnablingsCall(ms.Actions[i], ps.Outcomes[i], o))) };
            }

            if (action is EnableReplication && shown is RestoreReport { PeerCall: null }
                && modelled is RestoreReport { Step: RestoreStep.OpenIsolated, Refusal: null, PeerCall: ExchangeResult.Unreachable or ExchangeResult.NotRegistered } said)
            {
                report.Coverage.Count(ModelAhead.EnablingsCallNotSaid.Key);
                return said with { PeerCall = null };
            }

            return modelled;
        }

        /// <summary>
        /// The product's report without an alert of a refusal that has ended by one of the clauses of <see cref="ModelAhead"/>: the alert whole, as the contract has it, where the model
        /// has none of its kind. An alert that the model has, one the product lacks, and every other line stand.
        /// </summary>
        private SiteReport WithoutEndedAlerts(int step, SiteRef site, SiteReport shown, SiteReport modelled, ReplicationState productState)
        {
            var stopped = shown.Alerts.Any(a => a is { Kind: AlertKind.GoneBack, IsActive: true }) && modelled.Alerts.Any(a => a is { Kind: AlertKind.GoneBack, IsActive: true });
            var kept = new List<Alert>();
            foreach (var alert in shown.Alerts)
            {
                var clause = stopped && product.Calls!.OwedAtTheStop(site, alert.Kind) ? ModelAhead.RefusalPastTheStop : product.Calls!.Ended(site, alert.Kind);
                var expected = new Alert(alert.Kind, true) { Origin = alert.Kind == AlertKind.PeerNotRegistered ? productState.Peers.FirstOrDefault()?.Peer : null };
                if (clause is null || alert != expected || alert.Kind is not (AlertKind.DeregisteredByPeer or AlertKind.PeerNotRegistered) || modelled.Alerts.Any(a => a.Kind == alert.Kind))
                {
                    kept.Add(alert);
                }
                else if (_countedBehind.Add((site, clause, step)))
                {
                    report.Coverage.Count(clause.Key);
                }
            }

            return kept.Count == shown.Alerts.Count ? shown : shown with { Alerts = new(kept) };
        }
    }
}
