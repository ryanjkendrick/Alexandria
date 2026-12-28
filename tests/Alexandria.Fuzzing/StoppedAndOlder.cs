using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// What a history meets of decisions 146 to 149: an older instance of the peer that answers a restore, and a pull whose instance stops, or is refused, after its handshake. Counted from what a step
/// answered and what the instances show before and after it, at a step of its own or in a race; a pull inside a settle or a convergence point is not looked for. The two
/// of decision 148 are counted by the world at every command (<see cref="WorldRun.EnabledAfterAnAcknowledgedIsolatedLoad"/>). None of it is a check.
/// </summary>
public static partial class Oracle
{
    /// <summary>I-6 (decision 146 (1)): an enabling that a known older instance of the peer alone answered, which leaves the site open isolated.</summary>
    public const string EnabledByAnOlderInstanceAlone = "I-6 an enabling that an older instance of the peer alone answered";

    /// <summary>I-6 (decision 146 (1)): a restore showed a mark, and shows none once a pull has told it of a later incarnation of its peer: the giver is an older instance.</summary>
    public const string MarkPendingAgain = "I-6 a restore's mark pending again, its giver now known for an older instance of the peer";

    /// <summary>I-7 (decision 146 (1)): a restore not yet open pulled from a known older instance of the peer that has pruned the next change the restore lacks of a stream, and goes on.</summary>
    public const string NotStoppedByAnOlderInstance = "I-7 a restore goes on beside an older instance of the peer that has pruned what it lacks";

    /// <summary>I-9 (decision 147 (3)): a pull stopped its restore at pruned history and is answered as completed, though the responder holds changes that it did not bring.</summary>
    public const string CompletedAtTheStopWithoutChanges = "I-9 a pull completed at the restore it stopped at pruned history, changes left behind";

    /// <summary>The same where the restore lacks a chunk set that the responder holds.</summary>
    public const string CompletedAtTheStopWithoutChunks = "I-9 a pull completed at the restore it stopped at pruned history, a chunk set left behind";

    /// <summary>I-9 (decision 147 (3)): a pull that brought changes and is answered as out of reach, its instance having been found gone back by another exchange since its handshake.</summary>
    public const string OutOfReachOnceGoneBack = "I-9 a pull out of reach at an instance that another exchange found gone back";

    /// <summary>I-9, K-4 (decision 147 (3)): a pull that brought changes and is then refused.</summary>
    public const string RefusedAfterTheHandshake = "I-9 a pull refused at a request after its handshake";

    /// <summary>I-6 (decision 148 (6)): an enabling went on at a site whose isolated load was given the acknowledgement of opening degraded.</summary>
    public const string EnabledAfterAnAcknowledgedIsolatedLoad = "I-6 an enabling after an isolated load given the acknowledgement";

    /// <summary>
    /// I-6 (decision 148 (6)): a completion after such an enabling goes on replaying and shows no mark. Its mark was pending when it began, where the acknowledgement would have opened a site that rejoined
    /// and found nobody; or it found a mark standing and saw it become pending. The two are not told apart.
    /// </summary>
    public const string ReplaysOnTheAcknowledgementOfAnIsolatedLoad = "I-6 a completion that the acknowledgement of an isolated load opens nothing for";

    /// <summary>I-9 (decision 149 (1)): a pull whose handshake was refused, by the peer or by its own instance for the rule version, in a race in which its instance went back.</summary>
    public const string RefusedAsItsInstanceGoesBack = "I-9 a pull refused at its handshake beside the exchange that finds its instance gone back";

    /// <summary>I-7 (decision 149 (3)): the load of a seed adopted, though an instance of its exporter's site that runs has pruned the next change that the seed lacks of a stream of its mark.</summary>
    public const string AdoptedThoughItsExporterHasPruned = "I-7 a seed adopted though its exporter has pruned what it needs";

    private sealed partial class Lockstep
    {
        /// <summary>How the puller of a step stands before it.</summary>
        private static async Task<ReplicationState?> PullerBefore(WorldRun world, Step step) =>
            step is PullStep pull && world.Site(pull.Puller) is { } site ? await world.Observe.Replication(site) : null;

        private static async Task CountStoppedAndOlder(WorldRun world, StepResult result, ReplicationState? before, Coverage coverage)
        {
            if (world.EnabledAfterAnAcknowledgedIsolatedLoad > 0)
            {
                coverage.Count(EnabledAfterAnAcknowledgedIsolatedLoad, world.EnabledAfterAnAcknowledgedIsolatedLoad);
            }

            if (world.ReplaysOnTheAcknowledgementOfAnIsolatedLoad > 0)
            {
                coverage.Count(ReplaysOnTheAcknowledgementOfAnIsolatedLoad, world.ReplaysOnTheAcknowledgementOfAnIsolatedLoad);
            }

            world.EnabledAfterAnAcknowledgedIsolatedLoad = world.ReplaysOnTheAcknowledgementOfAnIsolatedLoad = 0;
            if (result is { Action: EnableReplication, Outcome: RestoreReport { PeerCall: ExchangeResult.OlderInstanceAlone } })
            {
                coverage.Count(EnabledByAnOlderInstanceAlone);
            }

            if (result is { Action: SeedSite, Outcome: RestoreReport { Step: RestoreStep.Adopted, Refusal: null } seeded } && await IsPrunedOfItsMark(world, seeded.Instance))
            {
                coverage.Count(AdoptedThoughItsExporterHasPruned);
            }

            if (result.Outcome is RaceOutcome)
            {
                foreach (var refused in Inner(result.Outcome).OfType<DeliveryReport>())
                {
                    if (refused is { Delivered.Count: 0, Result: ExchangeResult.RefusedDeregistered or ExchangeResult.NotRegistered or ExchangeResult.RefusedRuleVersion }
                        && Inner(result.Outcome).OfType<DeliveryReport>().Any(p => p.Result == ExchangeResult.GoneBack && p.Puller == refused.Puller))
                    {
                        coverage.Count(RefusedAsItsInstanceGoesBack);
                    }
                }
            }

            foreach (var pull in (result.Outcome is RaceOutcome ? Inner(result.Outcome) : [result.Outcome]).OfType<DeliveryReport>().Where(p => p.Delivered.Count > 0))
            {
                if (pull.Result is ExchangeResult.RefusedDeregistered or ExchangeResult.NotRegistered or ExchangeResult.RefusedRuleVersion)
                {
                    coverage.Count(RefusedAfterTheHandshake);
                }
                else if (pull.Result == ExchangeResult.Unreachable && (await world.Observe.Replication(pull.Puller)).Mode == SiteMode.GoneBack)
                {
                    coverage.Count(OutOfReachOnceGoneBack);
                }
            }

            if (before is not { Mode: SiteMode.Maintenance, RestoreStep: RestoreStep.Adopted or RestoreStep.Replaying } || result is not { Action: Pull, Outcome: DeliveryReport pulled })
            {
                return;
            }

            var after = await world.Observe.Replication(pulled.Puller);
            var responder = await world.Observe.Replication(pulled.Responder);
            if (after.RestoreStep == RestoreStep.PrunedHistory)
            {
                if (pulled.Result == ExchangeResult.Completed)
                {
                    await CountLeftBehind(world, pulled, after, coverage);
                }

                return;
            }

            if (before.HighWaterMark.Count > 0 && after.HighWaterMark.Count == 0 && Current(before, responder.Site) != Current(after, responder.Site))
            {
                coverage.Count(MarkPendingAgain);
            }

            if (pulled.Result == ExchangeResult.Completed && OlderOnceMerged(before, responder) && await HasPrunedWhatIsNext(world, before, responder))
            {
                coverage.Count(NotStoppedByAnOlderInstance);
            }
        }

        /// <summary>Whether a running instance of another site has received what a seeded instance needs next of a stream of its mark, and has it no longer in its log.</summary>
        private static async Task<bool> IsPrunedOfItsMark(WorldRun world, SiteRef seeded)
        {
            var seed = await world.Observe.Replication(seeded);
            foreach (var instance in world.Sim.Sites)
            {
                var other = await world.Observe.Replication(instance);
                if (other.Site == seed.Site || other.Mode is SiteMode.Stopped or SiteMode.Maintenance or SiteMode.GoneBack)
                {
                    continue;
                }

                var log = (await world.Observe.Log(instance)).Changes.Select(c => c.Envelope.Coordinates).ToHashSet();
                if (seed.HighWaterMark.Any(m => Received(seed, m.Key) + 1 is var next && next <= m.Value.Value && (m.Key.Incarnation == other.CurrentIncarnation || Received(other, m.Key) >= next)
                    && !log.Any(c => c.Stream == m.Key && c.Sequence.Value == next)))
                {
                    return true;
                }
            }

            return false;
        }

        private static IncarnationId? Current(ReplicationState state, SiteId site) => state.Incarnations.FirstOrDefault(i => i.Site == site && i.IsCurrent)?.Incarnation;

        private static async Task CountLeftBehind(WorldRun world, DeliveryReport pulled, ReplicationState after, Coverage coverage)
        {
            if ((await world.Observe.Log(pulled.Responder)).Changes.Any(c => c.Envelope.Coordinates.Sequence.Value > Received(after, c.Envelope.Coordinates.Stream)))
            {
                coverage.Count(CompletedAtTheStopWithoutChanges);
            }

            var held = (await world.Observe.Derived(pulled.Responder)).Generations;
            if ((await world.Observe.Derived(pulled.Puller)).Generations.Any(g => !g.Value.ChunksPresent && held.TryGetValue(g.Key, out var there) && there.ChunksPresent))
            {
                coverage.Count(CompletedAtTheStopWithoutChunks);
            }
        }

        /// <summary>Whether the responder had, and no longer has, the next change that the restore lacks of some stream: another instance has received that change, and it is not in the responder's log.</summary>
        private static async Task<bool> HasPrunedWhatIsNext(WorldRun world, ReplicationState restore, ReplicationState responder)
        {
            var log = (await world.Observe.Log(responder.Instance)).Changes.Select(c => c.Envelope.Coordinates).ToHashSet();
            foreach (var instance in world.Sim.Sites.Where(s => s != restore.Instance))
            {
                var state = await world.Observe.Replication(instance);
                foreach (var (stream, cursor) in state.Cursors)
                {
                    var next = Received(restore, stream) + 1;
                    if (cursor.Received.Value >= next && (stream.Incarnation == responder.CurrentIncarnation || Received(responder, stream) >= next)
                        && !log.Any(c => c.Stream == stream && c.Sequence.Value == next))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static long Received(ReplicationState state, OriginStream stream) => state.Cursors.TryGetValue(stream, out var cursor) ? cursor.Received.Value : 0;
    }
}
