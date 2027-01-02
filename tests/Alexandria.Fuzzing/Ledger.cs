using System.Globalization;
using System.Text;
using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// The harness's own record of what was committed and where it went (P1A-0, part D). It asks neither the product nor the model what
/// should have survived. After every action a world performs (and after a race) it reads, through the contract, the log and the
/// cursors of each instance the action could have changed, and notes:
/// <list type="bullet">
/// <item>every change an instance commits: a row of its own current stream that it shows for the first time, with its
/// identifier, coordinates and envelope as committed;</item>
/// <item>what each instance holds: every committed change whose row it has stored (a rejected row is not held), and what it took
/// over from an artefact at a restore, a seed or a put back;</item>
/// <item>what each artefact holds: a backup what its instance held when it was taken; a seed what its exporter held at or below the
/// starting cursors the seed reports;</item>
/// <item>which changes are forgeries (the outcome of <see cref="DeliverForged"/>), which no instance committed.</item>
/// </list>
/// At each convergence point, at every newest instance that is open, every noted change is received by its cursor, with the same
/// identifier and content where its row is kept, or is named as exactly one of the names below, each worked out from this record and
/// never from the instance's own excuse: written after going back, above a fence, lost with its instance; a change received in
/// another form is a stub or purged where the purge is held there. Anything else is a finding (<c>[ledger]</c>).
/// </summary>
public sealed class Ledger
{
    public const string Received = "Ledger received";
    public const string StubOrPurged = "Ledger a stub or purged";
    public const string LostWithItsInstance = "Ledger lost with its instance";
    public const string AboveAFence = "Ledger above a fence";
    public const string AfterGoingBack = "Ledger written after going back";

    /// <summary>Of the changes lost with their instance, those at or below a fence the judged instance holds (I-7).</summary>
    public const string LostAtOrBelowAFence = "Ledger lost with its instance, at or below a fence held";
    /// <summary>
    /// A change not received, held only by instances that answer exchanges but hold its stream from a sequence above what the
    /// instance judged needs next: they serve a stream only from where they hold it without a gap (I-7, K-1), so nobody owes it.
    /// </summary>
    public const string HeldWhereNoneCanServe = "Ledger held only where it cannot be served from";

    /// <summary>A change held as a stub whose purge is a noted change the ledger names lost (above a fence, or lost with its instance).</summary>
    public const string StubWhosePurgeIsLost = "Ledger a stub whose purge is lost";

    /// <summary>
    /// Seed 103,109 (the ruling on it; K-1, I-10, D-10): a change held as a stub whose purge only instances that cannot between them
    /// serve its stream without a gap from just above the judged instance's cursor still hold: lost to that instance.
    /// </summary>
    public const string StubWhosePurgeIsHeldOnlyPastAGap = "Ledger a stub whose purge is held only past a gap";

    /// <summary>A message held redacted or blanked where no purge is held, and a noted purge is one the ledger names lost.</summary>
    public const string RedactedWhosePurgeIsLost = "Ledger a message in another form whose purge is lost";

    /// <summary>Seed 101,259: a change held as a stub whose purge waits in the same instance's buffer.</summary>
    public const string StubWhosePurgeIsBuffered = "Ledger a stub whose purge waits in its own buffer";


    /// <summary>
    /// Decision 98 (I-10, C-140): a change of a stream that parted between the newest instances and an older instance of the other site,
    /// held only by that older instance, where the instance judged or the newest instance of the stream's site raises the alert
    /// StreamParted for that stream at or below the change's sequence, or above it where everything the older instance holds from the
    /// change up to the alert's sequence is what the alerting instance does not hold. It is reported, not owed.
    /// </summary>
    public const string PartedAndReported = "Ledger parted from an older instance, reported by StreamParted";

    /// <summary>
    /// Decision 104 (2), C-144 (seed 102,547): a change of a retired stream of the alerting instance's own site, above the fence that
    /// instance holds, held only by an older instance of the other site that does not know the change's incarnation (so it can
    /// neither learn the incarnation retired nor raise its fence, I-3, I-5), where the alerting instance raised StreamParted naming
    /// exactly the first sequence above its fence. It is reported, not owed.
    /// </summary>
    public const string AboveTheFenceAtAnOlderInstanceReported = "Ledger above the fence at an older instance that does not know its incarnation, reported by StreamParted (decision 104)";

    /// <summary>
    /// Decision 100 (I-10, seed 100,403): a change its writer committed before it was put back, above the state it was put back to,
    /// held only by an older instance of the other site, where the writer raised GoneBack: that alert is also the notice that what
    /// it wrote before may be held by an older instance of the peer alone. Not where the peer's current incarnation holds it.
    /// </summary>
    public const string BeforeGoingBackReported = "Ledger written before going back, held by an older instance, reported by GoneBack";

    /// <summary>
    /// Decision 100 (3) with a holder of the writer's own site (seed 104,136, the lead's ruling on it): a change its writer committed
    /// before it was put back, above the state it was put back to, where the only holders that answer are older instances of the
    /// writer's own site and the instance judged has received the stream at or past its sequence (the writer gave it again), so that
    /// it asks nobody for it. Accepted as lost only where the writer shows GoneBack, the notice; without that alert it is a finding.
    /// </summary>
    public const string BeforeGoingBackAtTheWritersSiteReported = "Ledger written before going back, held by an older instance of the writer's own site, reported by GoneBack";

    /// <summary>
    /// Seeds 110,315 and 110,419 (I-10, K-4): a change its writer committed before it was put back, above the state put back to,
    /// held by an older instance, where the parting lies below the log start: the site put back pruned past everything it wrote
    /// since with its peer deregistered, so nothing is left to compare and no GoneBack is raised. "Below the log start it is pruned
    /// history, which does not say that the site has gone back": the alert of an instance of the peer that received the change is
    /// the notice, and what it alone holds is carried over by hand.
    /// </summary>
    public const string PartedBelowTheLogStartReported = "Ledger written before going back, held by an older instance, the parting below the log start, reported by PrunedHistory";

    /// <summary>
    /// Seed 109,412 (I-10, K-1): the same, where the log start is one "a seed's starting cursor names". The site put back gave the sequence again and was then seeded
    /// from a peer that had taken what it wrote since, before the older instance of the peer, which holds what was lost, had met it again. The alert of pruned history at that holder
    /// is the notice, and what it alone holds is carried over by hand.
    /// </summary>
    public const string PartedBelowASeededLogStartReported = "Ledger written before going back, held by an older instance, the parting below a log start that a seed brought, reported by PrunedHistory";

    /// <summary>
    /// I-10 (decision 98; seeds 100,382, 101,200 and 101,468): a change of a stream of its writer's site, held only by older instances
    /// of the other site, which serve it to nobody: the newest instance of their own site never exchanges with them, and the newest
    /// instance of the writer's site asks an older instance of its peer nothing of that stream while it has received as much of it as
    /// the peer's newest instance has. Only where the writer raised GoneBack, whose alert is the notice that what it wrote, since it
    /// went back or before, held by an older instance of the peer alone, is carried over by hand.
    /// </summary>
    /// <summary>Decision 101 (seed 101,100): held only by its writer, retired before it registered its peer, as SelfFenced reports.</summary>
    public const string RetiredBeforeRegistering = "Ledger held by its writer, retired before it registered its peer, reported by SelfFenced (decision 101)";

    public const string NotAskedReportedByGoneBack = "Ledger held by an older instance the newest may not ask (I-10), reported by GoneBack";

    /// <summary>
    /// Seed 105,038 (ruling F-8): a change that only instances of the site of the instance judged hold and answer with, where that
    /// instance, the newest, is retired and no instance of the other site is open. Instances of one site never exchange, and nobody else
    /// could pass the change on, so it is not owed. Everything else is judged there as anywhere.
    /// </summary>
    public const string RetiredWhereNoPeerAnswers = "Excluded ledger: a change held only at its own site, by an instance that answers, where the instance judged is retired and no instance of its peer is open";

    /// <summary>
    /// Seed 107,598 (I-7, D-10, the state recorded with seed 103,109): a change that only instances of the site of the instance judged answer
    /// with, while no instance of the other site is open and its newest is kept in replay by lost history. Instances of one site never
    /// exchange, so only that newest instance could pass the change on, whether or not it holds it yet.
    /// </summary>
    public const string PeerInReplayByLostHistory = "Excluded ledger: a change held at its own site by an instance that answers, where the peer has no open instance and its newest is kept in replay by lost history";

    public const string HeldWhereNothingAnswers = "Excluded ledger: a change held only at an instance that no exchange reaches at rest";

    /// <summary>
    /// Decision 102 (1), K-1, C-142 (seed 101,559): a change of the stream an older instance of the other site writes under itself,
    /// which that instance pruned (or holds only past a gap it pruned) and nobody else holds, that the instance judged needs, where
    /// it shows the alert of pruned history naming that site: what that instance wrote from the gap on is carried over by hand.
    /// </summary>
    public const string OlderInstancePrunedReported = "Ledger pruned by an older instance of its own stream, held by nobody else, reported by PrunedHistory (decision 102)";

    /// <summary>
    /// Seed 103,109 under decision 106 (the lead's ruling; I-7, K-1): a change that instances which answer hold, where every
    /// instance of the other site that answers turns the instance judged away for what it has pruned of a stream that instance needs,
    /// and the instance judged shows the alert of pruned history naming that site. It is reported, not owed.
    /// </summary>
    public const string TurnedAwayReported = "Ledger held only where the instance judged is turned away for pruned history, reported by PrunedHistory";

    private readonly WorldRun _world;
    private readonly Dictionary<ChangeId, Noted> _noted = [];
    private readonly Dictionary<Coordinates, List<ChangeId>> _at = [];
    private readonly HashSet<ChangeId> _forged = [];
    private readonly Dictionary<SiteRef, Holding> _instances = [];
    private readonly Dictionary<BackupRef, Holding> _backups = [];
    private readonly Dictionary<SeedRef, Holding> _seeds = [];
    private readonly Dictionary<SiteRef, Seen> _seen = [];

    /// <summary>Changes a put back lost from their writer's holding, above the state put back to, by the writer (decision 100).</summary>
    private readonly Dictionary<ChangeId, SiteRef> _lostAtPutBack = [];

    /// <summary>The writers of <see cref="_lostAtPutBack"/> whose report shows the alert GoneBack, as read at the last judgement.</summary>
    private readonly HashSet<SiteRef> _goneBackAlerted = [];

    /// <summary>Every writer of a noted change whose report shows the alert GoneBack, as read at the last judgement.</summary>
    private readonly HashSet<SiteRef> _writersGoneBack = [];

    /// <summary>
    /// Decision 101 (seed 101,100): every writer of a noted change whose incarnation is retired, whose report shows SelfFenced and
    /// which holds no row of its peer, as read at the last judgement: it can no longer register its peer, so what it wrote reaches
    /// nobody and is carried over by hand.
    /// </summary>
    private readonly HashSet<SiteRef> _writersRetiredUnregistered = [];

    /// <summary>The sites each instance names in an active alert of pruned history, as read at the last judgement, of the instances that hold a change lost at a put back.</summary>
    private readonly Dictionary<SiteRef, HashSet<SiteId>> _prunedNamedAt = [];

    /// <summary>How far an instance pruned each stream while it held its peer deregistered, by age alone (K-4), since it was last put back.</summary>
    private readonly Dictionary<(SiteRef Site, OriginStream Stream), long> _prunedDeregistered = [];

    /// <summary>
    /// I-10: an instance put back, with an instance of the other site that holds what it lost there: the two had an exchange that was answered
    /// while the one put back still held a change, or its head, to compare with what the other had received, and it did not stop.
    /// </summary>
    private readonly HashSet<(SiteRef PutBack, SiteRef Holder)> _stopMissed = [];

    /// <summary>The starting cursors of each seed.</summary>
    private readonly Dictionary<SeedRef, ValueMap<OriginStream, Sequence>> _seedStarts = [];

    /// <summary>Each instance a seed made, with the seed's starting cursors and what had been lost at a put back by then.</summary>
    private readonly Dictionary<SiteRef, (ValueMap<OriginStream, Sequence> Starts, HashSet<ChangeId> Lost)> _seeded = [];

    /// <summary>
    /// I-10: an answered exchange of a holder of a change lost at a put back with an instance of the writer's site that held another change of the stream at the sequence the holder had
    /// received it to. It shows that the stream parted: the instance told stops as gone back or raises StreamParted.
    /// </summary>
    private readonly HashSet<(SiteRef Holder, SiteRef Told, ChangeId Lost)> _toldOfAParting = [];

    /// <summary>Of <see cref="_toldOfAParting"/>, where the instance told shows neither, as read at the last judgement.</summary>
    private readonly HashSet<(SiteRef Holder, ChangeId Lost)> _partingNotShown = [];

    /// <summary>Every instance that was ever read stopped as gone back, whatever it was replaced by since: its GoneBack is the notice of what it lost (decision 100).</summary>
    private readonly HashSet<SiteRef> _everGoneBack = [];

    internal Ledger(WorldRun world) => _world = world;

    /// <summary>One change as its instance committed it.</summary>
    private sealed record Noted(ChangeEnvelope Envelope, SiteRef Writer, bool AfterGoingBack)
    {
        /// <summary>The sites of every instance that has held it, its writer's included.</summary>
        public HashSet<string> HeldAt { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>What an instance or an artefact holds, by this record.</summary>
    private sealed class Holding
    {
        public HashSet<ChangeId> Has { get; init; } = [];

        /// <summary>The stream the instance wrote under when this was taken (for a backup: its instance's).</summary>
        public OriginStream? Own { get; set; }

        /// <summary>Set by a put back that lost changes of the instance's own stream: what it writes there afterwards.</summary>
        public OriginStream? WentBack { get; set; }

        public Holding Copy() => new() { Has = [.. Has], Own = Own };
    }

    /// <summary>What an instance showed when it was last read.</summary>
    private sealed record Seen(ReplicationState Replication, ChangeLogState? Log);

    /// <summary>Reads every instance once, as the world stands when the run begins: what each holds is where it starts.</summary>
    internal async Task Start()
    {
        await LookAll();

        // The second site was seeded from the first when the world was built (World.cs): what its cursors pass, it holds.
        foreach (var (site, seen) in _seen)
        {
            var holding = HoldingOf(site);
            foreach (var (stream, cursor) in seen.Replication.Cursors)
            {
                foreach (var noted in _noted.Values.Where(n => n.Envelope.Coordinates.Stream == stream && n.Envelope.Coordinates.Sequence <= cursor.Received))
                {
                    Hold(site, holding, noted.Envelope.Id);
                }
            }
        }
    }

    /// <summary>After an action: notes what it committed and what it moved, from its outcome and what the instances now show.</summary>
    internal async Task After(SimulationAction action, object? outcome)
    {
        var before = Before([(action, outcome)]);
        await Follow(action, outcome);
        NoteAfter(before, [(action, outcome)]);
    }

    private async Task Follow(SimulationAction action, object? outcome)
    {
        switch (action)
        {
            case DeliverForged forged when outcome is DeliveryReport report:
                foreach (var delivered in report.Delivered)
                {
                    _forged.Add(delivered.Change.Id);
                }

                await Look([forged.Receiver]);
                return;
            case ForgeInLog forged:
                // The change is no longer what was committed: like any forgery it is followed nowhere. No generator draws one.
                if (_noted.Remove(forged.Change.Id, out var replaced))
                {
                    _at[replaced.Envelope.Coordinates].Remove(forged.Change.Id);
                }

                _forged.Add(forged.Change.Id);
                await Look([forged.Site]);
                return;
            case TakeBackup taken when outcome is BackupRef backup:
                await Look([taken.Site]);
                _backups[backup] = HoldingOf(taken.Site).Copy();
                return;
            case ExportSeed export when outcome is SeedRef seed:
                await Look([export.Exporter]);
                await NoteSeed(export.Exporter, seed);
                return;
            case ForgeSeed forged when outcome is SeedRef altered && _seeds.TryGetValue(forged.Seed, out var carried):
                _seeds[altered] = carried.Copy(); // only the texts of a generation's chunks are another's
                _seedStarts[altered] = _seedStarts[forged.Seed];
                return;
            case PutBack put when _backups.TryGetValue(put.Backup, out var from):
                {
                    foreach (var key in _prunedDeregistered.Keys.Where(k => k.Site == put.Backup.Site).ToList())
                    {
                        _prunedDeregistered.Remove(key);
                    }

                    var holding = HoldingOf(put.Backup.Site);
                    if (from.Own is { } stream && Highest(holding.Has, stream) > Highest(from.Has, stream))
                    {
                        holding.WentBack = stream; // it gives again sequences it gave before (I-10)
                        var putBackTo = Highest(from.Has, stream);
                        foreach (var id in holding.Has.Where(id => _noted.TryGetValue(id, out var n) && n.Writer == put.Backup.Site
                            && n.Envelope.Coordinates.Stream == stream && n.Envelope.Coordinates.Sequence.Value > putBackTo))
                        {
                            _lostAtPutBack[id] = put.Backup.Site;
                        }
                    }

                    holding.Has.Clear();
                    holding.Has.UnionWith(from.Has);
                    break;
                }

            case RestoreBackup restore when outcome is RestoreReport report && _backups.TryGetValue(restore.Backup, out var from) && !_instances.ContainsKey(report.Instance):
                _instances[report.Instance] = from.Copy();
                break;
            case SeedSite seeded when outcome is RestoreReport report && _seeds.TryGetValue(seeded.Seed, out var from) && !_instances.ContainsKey(report.Instance):
                _instances[report.Instance] = from.Copy();
                _seeded[report.Instance] = (_seedStarts[seeded.Seed], [.. _lostAtPutBack.Keys]);
                break;
            case SimulationAction when action.GetType().BaseType is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(SiteWrite<>):
                await Look([(SiteRef)type.GetProperty(nameof(SiteWrite<int>.Site))!.GetValue(action)!]);
                return;
        }

        await LookAll();
    }

    /// <summary>What a seed carries: of what its exporter holds, what lies at or below the seed's own starting cursors, so that it does not matter what the exporter took or wrote since.</summary>
    private async Task NoteSeed(SiteRef exporter, SeedRef seed)
    {
        var cursors = (await _world.Observe.Seed(seed)).StartingCursors;
        _seedStarts[seed] = cursors;
        _seeds[seed] = new Holding
        {
            Has = [.. HoldingOf(exporter).Has.Where(id => _noted.TryGetValue(id, out var n)
                && cursors.TryGetValue(n.Envelope.Coordinates.Stream, out var through) && n.Envelope.Coordinates.Sequence <= through)],
        };
    }

    /// <summary>After a race: both actions may have written and moved changes anywhere.</summary>
    internal async Task AfterRace(IReadOnlyList<(SimulationAction Action, object? Outcome)> raced)
    {
        var before = Before(raced);
        await LookAll();
        foreach (var (action, outcome) in raced)
        {
            if (action is ExportSeed export && outcome is SeedRef seed)
            {
                await NoteSeed(export.Exporter, seed);
            }
        }

        NoteAfter(before, raced);
    }

    /// <summary>
    /// What the instances showed before an action, or the two of a race, as the notes of F (seeds 110,076, 110,315 and 110,419) need it: which instances put back had an answered exchange with a
    /// holder of what they lost there while there was something to compare; which held their peer deregistered; and what each put back had recorded of its peer.
    /// </summary>
    private (List<(SiteRef PutBack, SiteRef Holder)> Compared, HashSet<SiteRef> Deregistered, Dictionary<SiteRef, ReplicationState> PutBack) Before(
        IReadOnlyList<(SimulationAction Action, object? Outcome)> actions)
    {
        var compared = new List<(SiteRef, SiteRef)>();
        foreach (var exchange in actions.SelectMany(a => a.Outcome switch { DeliveryReport one => [one], ValueList<DeliveryReport> several => several, _ => (IEnumerable<DeliveryReport>)[] })
            .Where(e => e.Result == ExchangeResult.Completed))
        {
            compared.AddRange(new[] { (exchange.Puller, exchange.Responder), (exchange.Responder, exchange.Puller) }
                .Where(p => _seen.TryGetValue(p.Item1, out var putBack) && _seen.TryGetValue(p.Item2, out var holder) && MustStop(p.Item1, putBack, p.Item2, holder)));
            foreach (var (told, holder) in new[] { (exchange.Puller, exchange.Responder), (exchange.Responder, exchange.Puller) })
            {
                _toldOfAParting.UnionWith(_lostAtPutBack.Keys.Where(lost => TellsOfAParting(holder, told, lost)).Select(lost => (holder, told, lost)));
            }
        }

        return (compared, [.. _seen.Where(s => HoldsItsPeerDeregistered(s.Value.Replication)).Select(s => s.Key)],
            _lostAtPutBack.Values.Distinct().Where(_seen.ContainsKey).ToDictionary(s => s, s => _seen[s].Replication));
    }

    private void NoteAfter((List<(SiteRef PutBack, SiteRef Holder)> Compared, HashSet<SiteRef> Deregistered, Dictionary<SiteRef, ReplicationState> PutBack) before,
        IReadOnlyList<(SimulationAction Action, object? Outcome)> actions)
    {
        // K-4: "a site that was put back and has its peer deregistered prunes by age alone". What it pruned with its peer registered it may prune only once acknowledged (K-1).
        foreach (var (action, outcome) in actions)
        {
            if (action is RunJob { Site: var site } && outcome is JobReport { ChangesPruned: var pruned } && before.Deregistered.Contains(site) && HoldsItsPeerDeregistered(_seen[site].Replication))
            {
                foreach (var change in pruned.Where(c => _noted.ContainsKey(c.Id)))
                {
                    var key = (site, change.Coordinates.Stream);
                    _prunedDeregistered[key] = Math.Max(_prunedDeregistered.GetValueOrDefault(key), change.Coordinates.Sequence.Value);
                }
            }
        }

        // The pulls a restore, a seed or an enabling makes of its own are not reported: the one put back shows that it answered one by what it then has of its peer.
        foreach (var made in actions.Select(a => a.Outcome).OfType<RestoreReport>().Select(r => r.Instance))
        {
            foreach (var (putBack, was) in before.PutBack)
            {
                if (_seen.TryGetValue(made, out var holder) && _seen.TryGetValue(putBack, out var now) && !now.Replication.Peers.Equals(was.Peers)
                    && MustStop(putBack, new Seen(was, now.Log), made, holder))
                {
                    before.Compared.Add((putBack, made));
                }
            }
        }

        _stopMissed.UnionWith(before.Compared.Where(c => _seen[c.PutBack].Replication.Mode is not (SiteMode.GoneBack or SiteMode.Stopped)));
    }

    private static bool HoldsItsPeerDeregistered(ReplicationState state) => state.Peers.Count > 0 && state.Peers.All(p => p.Status == PeerStatus.Deregistered);

    /// <summary>
    /// I-10: whether an exchange of the two shows that the one put back has gone back: the other holds a change it lost there of the stream it still writes under, and has received that stream
    /// to a sequence at or above the log start, where the one put back holds another change, or has written less.
    /// </summary>
    private bool MustStop(SiteRef putBack, Seen shown, SiteRef holder, Seen other)
    {
        var own = new OriginStream(shown.Replication.Site, shown.Replication.CurrentIncarnation);
        return putBack.Name != holder.Name
            && _lostAtPutBack.Any(l => l.Value == putBack && _noted.TryGetValue(l.Key, out var lost) && lost.Envelope.Coordinates.Stream == own && HoldingOf(holder).Has.Contains(l.Key))
            && other.Replication.Cursors.TryGetValue(own, out var to) && !BelowTheLog(shown, own, to.Received.Value);
    }

    /// <summary>
    /// I-10: whether an exchange of the two, as they last showed themselves, compares two changes of the stream of a change lost at a put back and finds them different: the holder has that
    /// change, the one told is of the writer's site, has the stream past the change without it, and has a row, or the log start, at the sequence the holder has received the stream to.
    /// </summary>
    private bool TellsOfAParting(SiteRef holder, SiteRef told, ChangeId lost)
    {
        if (!_noted.TryGetValue(lost, out var noted) || told.Name != noted.Writer.Name || holder.Name == told.Name || !HoldingOf(holder).Has.Contains(lost) || HoldingOf(told).Has.Contains(lost)
            || !_seen.TryGetValue(holder, out var tells) || !_seen.TryGetValue(told, out var hears))
        {
            return false;
        }

        var stream = noted.Envelope.Coordinates.Stream;
        return tells.Replication.Cursors.TryGetValue(stream, out var to) && ReachOf(told, hears.Replication, stream) >= to.Received.Value && !BelowTheLog(hears, stream, to.Received.Value);
    }

    /// <summary>How far an instance has a stream: what it has received of it, or, of the one it writes under, for which it keeps no cursor, what it has written.</summary>
    private long ReachOf(SiteRef site, ReplicationState state, OriginStream stream) =>
        stream == new OriginStream(state.Site, state.CurrentIncarnation) ? Highest(HoldingOf(site).Has, stream)
            : state.Cursors.TryGetValue(stream, out var cursor) ? cursor.Received.Value : 0;

    private Task LookAll() => Look([.. _world.Sim.Sites]);

    private static long Highest(IEnumerable<ChangeId> has, OriginStream stream, IReadOnlyDictionary<ChangeId, Noted> noted) =>
        has.Select(id => noted.TryGetValue(id, out var n) && n.Envelope.Coordinates.Stream == stream ? n.Envelope.Coordinates.Sequence.Value : 0).DefaultIfEmpty(0).Max();

    private long Highest(IEnumerable<ChangeId> has, OriginStream stream) => Highest(has, stream, _noted);

    private Holding HoldingOf(SiteRef site) => _instances.TryGetValue(site, out var held) ? held : _instances[site] = new Holding();

    private void Hold(SiteRef site, Holding holding, ChangeId id)
    {
        if (holding.Has.Add(id) && _noted.TryGetValue(id, out var noted))
        {
            noted.HeldAt.Add(site.Name);
        }
    }

    /// <summary>
    /// Reads the instances named (a stopped one only once: its database does not change while it is down) and notes, first, every
    /// change an instance shows of its own current stream for the first time, then what each holds, so that a change written and
    /// received within one race is noted as its writer's.
    /// </summary>
    private async Task Look(IReadOnlyList<SiteRef> sites)
    {
        var read = new List<(SiteRef Site, Seen Seen)>();
        foreach (var site in sites)
        {
            var replication = await _world.Observe.Replication(site);
            if (replication.Mode == SiteMode.Stopped && _seen.TryGetValue(site, out var was) && was.Replication.Mode == SiteMode.Stopped)
            {
                continue;
            }

            var seen = new Seen(replication, await _world.Observe.Log(site));
            _seen[site] = seen;
            if (replication.Mode == SiteMode.GoneBack)
            {
                _everGoneBack.Add(site);
            }

            read.Add((site, seen));
        }

        foreach (var (site, seen) in read)
        {
            var own = new OriginStream(seen.Replication.Site, seen.Replication.CurrentIncarnation);
            var holding = HoldingOf(site);
            holding.Own = own;
            foreach (var row in seen.Log!.Changes)
            {
                var envelope = row.Envelope;
                if (_forged.Contains(envelope.Id) || _noted.ContainsKey(envelope.Id) || envelope.Coordinates.Stream != own)
                {
                    continue;
                }

                _noted[envelope.Id] = new Noted(envelope, site, holding.WentBack == own);
                (_at.TryGetValue(envelope.Coordinates, out var ids) ? ids : _at[envelope.Coordinates] = []).Add(envelope.Id);
            }
        }

        foreach (var (site, seen) in read)
        {
            var holding = HoldingOf(site);
            foreach (var row in seen.Log!.Changes)
            {
                if (row.Disposition is not { Kind: DispositionKind.Rejected } && _noted.ContainsKey(row.Envelope.Id))
                {
                    Hold(site, holding, row.Envelope.Id);
                }
            }
        }
    }

    /// <summary>
    /// At a convergence point, after its last action: every noted change at every newest instance that is open (open or degraded),
    /// received or named. Each name is counted; what fits none is a finding.
    /// </summary>
    internal async Task<List<Finding>> Judge(int step, Coverage coverage)
    {
        await LookAll();
        var findings = new List<Finding>();
        var newest = new HashSet<SiteRef>(_world.Sim.Sites.GroupBy(s => s.Name).Select(g => g.OrderBy(s => s.Instance).Last()));
        _goneBackAlerted.Clear();
        foreach (var writer in _lostAtPutBack.Values.Distinct())
        {
            if ((await _world.Observe.Report(writer)).Alerts.Any(a => a.Kind == AlertKind.GoneBack))
            {
                _goneBackAlerted.Add(writer);
            }
        }

        _prunedNamedAt.Clear();
        foreach (var (instance, holding) in _instances)
        {
            if (_lostAtPutBack.Any(l => l.Value.Name != instance.Name && holding.Has.Contains(l.Key)))
            {
                _prunedNamedAt[instance] = [.. (await _world.Observe.Report(instance)).Alerts
                    .Where(a => a.IsActive && a.Kind == AlertKind.PrunedHistory && a.Origin is not null).Select(a => a.Origin!.Value)];
            }
        }

        _partingNotShown.Clear();
        foreach (var (holder, told, lost) in _toldOfAParting)
        {
            var stream = _noted[lost].Envelope.Coordinates.Stream;
            if (!(await _world.Observe.Report(told)).Alerts.Any(a => a.Kind == AlertKind.GoneBack || (a.Kind == AlertKind.StreamParted && a.Position?.Stream == stream)))
            {
                _partingNotShown.Add((holder, lost));
            }
        }

        _writersGoneBack.Clear();
        _writersRetiredUnregistered.Clear();
        foreach (var writer in _noted.Values.Select(n => n.Writer).Distinct())
        {
            var alerts = (await _world.Observe.Report(writer)).Alerts;
            if (alerts.Any(a => a.Kind == AlertKind.GoneBack))
            {
                _writersGoneBack.Add(writer);
            }

            var state = await _world.Observe.Replication(writer);
            if (alerts.Any(a => a.Kind == AlertKind.SelfFenced) && state.ReadOnly is ReadOnlyReason.IncarnationRetired
                && state.Peers.All(p => p.Peer == state.Site))
            {
                _writersRetiredUnregistered.Add(writer);
            }
        }

        foreach (var site in newest.OrderBy(s => s.Name, StringComparer.Ordinal))
        {
            var seen = _seen[site];
            if (seen.Replication.Mode is not (SiteMode.Open or SiteMode.OpenDegraded))
            {
                coverage.Count($"Ledger: a newest instance not judged ({seen.Replication.Mode})");
                continue;
            }

            findings.AddRange(await JudgeAt(site, seen, newest, await PartedAlerts(site, newest), step, coverage));
        }

        return findings;
    }

    /// <summary>
    /// The alerts StreamParted raised at the instance judged and at the newest instance of each site, by the stream they name: the
    /// lowest sequence named for it, and the instance that raised it (decision 98).
    /// </summary>
    private async Task<Dictionary<OriginStream, (long Sequence, SiteRef At)>> PartedAlerts(SiteRef site, HashSet<SiteRef> newest)
    {
        var parted = new Dictionary<OriginStream, (long Sequence, SiteRef At)>();
        foreach (var at in newest.Append(site).Distinct())
        {
            if (!_seen.TryGetValue(at, out var seen) || seen.Replication.Mode == SiteMode.Stopped)
            {
                continue;
            }

            foreach (var alert in (await _world.Observe.Report(at)).Alerts.Where(a => a.Kind == AlertKind.StreamParted && a.Position is not null))
            {
                var position = alert.Position!.Value;
                if (!parted.TryGetValue(position.Stream, out var was) || was.Sequence > position.Sequence.Value)
                {
                    parted[position.Stream] = (position.Sequence.Value, at);
                }
            }
        }

        return parted;
    }

    private async Task<List<Finding>> JudgeAt(
        SiteRef site, Seen seen, HashSet<SiteRef> newest, Dictionary<OriginStream, (long Sequence, SiteRef At)> parted, int step, Coverage coverage)
    {
        var findings = new List<Finding>();
        void Find(string what, string detail) => findings.Add(new Finding("ledger", $"{_world.Implementation}: {what}", step, $"at {site}: {detail}"));

        var replication = seen.Replication;
        var own = new OriginStream(replication.Site, replication.CurrentIncarnation);
        var holding = HoldingOf(site);
        var rows = new Dictionary<Coordinates, StoredChange>();
        foreach (var row in seen.Log!.Changes)
        {
            rows[row.Envelope.Coordinates] = row;
        }

        // A change received is one that was committed, with the same identifier, coordinates and content.
        foreach (var row in seen.Log.Changes)
        {
            var envelope = row.Envelope;
            if (_forged.Contains(envelope.Id) || row.Disposition is { Kind: DispositionKind.Rejected })
            {
                continue;
            }

            if (!_noted.TryGetValue(envelope.Id, out var noted))
            {
                Find("a change stored that no instance committed", $"{Describe(envelope)}, {row.Form}");
            }
            else if (Differs(noted.Envelope, envelope, row.Form) is { } differs)
            {
                Find("a change stored with other content than was committed", $"{Describe(envelope)}: {differs}; committed by {noted.Writer}");
            }
        }

        var purged = (await _world.Observe.State(site)).Registers.PurgeSet;

        // Decision 102 (1): the sites the instance judged names in an active alert of pruned history.
        var prunedNamed = (await _world.Observe.Report(site)).Alerts
            .Where(a => a.IsActive && a.Kind == AlertKind.PrunedHistory && a.Origin is not null).Select(a => a.Origin!.Value).ToHashSet();
        foreach (var noted in _noted.Values.OrderBy(n => n.Envelope.Coordinates))
        {
            var c = noted.Envelope;
            var at = c.Coordinates;
            var displaced = _at[at].Any(other => other != c.Id && holding.Has.Contains(other));
            bool received;
            if (at.Stream == own)
            {
                received = holding.Has.Contains(c.Id);
            }
            else
            {
                var cursor = replication.Cursors.TryGetValue(at.Stream, out var s) ? s.Received : Sequence.Zero;
                if (cursor >= at.Sequence)
                {
                    received = holding.Has.Contains(c.Id);
                    if (!received && !displaced)
                    {
                        Find("the received cursor passed a committed change the instance never stored", $"{Describe(c)}, committed by {noted.Writer}; the cursor is at {cursor.Value.ToString(CultureInfo.InvariantCulture)}");
                        continue;
                    }
                }
                else
                {
                    received = false;
                    if (holding.Has.Contains(c.Id))
                    {
                        Find("a change held above its received cursor", $"{Describe(c)}, committed by {noted.Writer}; the cursor is at {cursor.Value.ToString(CultureInfo.InvariantCulture)}");
                        continue;
                    }
                }
            }

            if (received)
            {
                if (rows.TryGetValue(at, out var row) && row.Envelope.Id == c.Id && row.Form != StoredForm.Whole && !c.IsStub)
                {
                    // Held in another form: a stub of X-2 or X-5 where an entity of its scope is purged here, or a message's
                    // redacted or blanked form (X-5, X-7) where a purge is held here.
                    var held = row.Form == StoredForm.Stub ? c.PurgeScope.Entities.Any(e => purged.ContainsKey(e.Id)) : purged.Count > 0;
                    if (!held && row.Form == StoredForm.Stub && PurgeIsLost(c, site, seen, holding, newest, pastAGap: true)
                        && !PurgeIsLost(c, site, seen, holding, newest))
                    {
                        // Seed 103,109 (K-1): the purge's only holders cannot serve it across a gap they pruned.
                        coverage.Count(StubWhosePurgeIsHeldOnlyPastAGap);
                        continue;
                    }

                    if (!held && row.Form == StoredForm.Stub && PurgeIsLost(c, site, seen, holding, newest))
                    {
                        // The purge that made it a stub was committed, this instance never had it and nobody can give it: the
                        // ledger names that purge lost (above a fence, or lost with its instance), so the stub is not a fault here.
                        coverage.Count(StubWhosePurgeIsLost);
                        continue;
                    }

                    if (!held && row.Form != StoredForm.Stub && PurgeIsLost(c, site, seen, holding, newest, anyEntity: true))
                    {
                        // Seed 102,521 (X-6, K-4): a message redacted where it was written, received in that form, while the
                        // purge that redacted it was lost with its instance (the writer, seeded over before anyone pulled it).
                        // As the redacted form is judged by any purge held here, it is judged by any purge lost here.
                        coverage.Count(RedactedWhosePurgeIsLost);
                        continue;
                    }

                    if (!held && row.Form == StoredForm.Stub && PurgeWaitsInTheBuffer(c, seen))
                    {
                        // Seed 101,259 (X-2, T-4): the purge that made it a stub is held here, waiting in this instance's own
                        // buffer; it applies when its wait ends, so the stub is not a loss.
                        coverage.Count(StubWhosePurgeIsBuffered);
                        continue;
                    }

                    if (!held)
                    {
                        Find("a change held in another form where its purge is not held", $"{Describe(c)}, {row.Form}");
                        continue;
                    }

                    coverage.Count(StubOrPurged);
                }
                else
                {
                    coverage.Count(Received);
                }

                continue;
            }

            // Not received: who could still give it, and to whom (Classify).
            var gone = Classify(noted, site, seen, holding, newest, parted, prunedNamed);
            switch (gone.Kind)
            {
                case Gone.Answering when replication.ReadOnly is ReadOnlyReason.IncarnationRetired && gone.Holders.All(h => h.Name == site.Name)
                    && !_seen.Any(kv => kv.Key.Name != site.Name && kv.Value.Replication.Mode is SiteMode.Open or SiteMode.OpenDegraded):
                    coverage.Count(RetiredWhereNoPeerAnswers);
                    break;
                case Gone.Answering:
                    Find("a committed change not received while an instance that answers holds it", $"{Describe(c)}, committed by {noted.Writer}; held by {string.Join(", ", gone.Holders)}");
                    break;
                case Gone.Removed:
                    // X-3 removes a row only once the peer has received it, and I-7 turns away a peer that needs one removed.
                    Find("a committed change not received, its row removed where it was held", $"{Describe(c)}, committed by {noted.Writer}; removed at {string.Join(", ", gone.Holders)}");
                    break;
                case Gone.Waiting:
                    coverage.Count(HeldWhereNothingAnswers);
                    break;
                case Gone.PeerInReplay:
                    coverage.Count(PeerInReplayByLostHistory);
                    break;
                case Gone.CannotServe:
                    coverage.Count(HeldWhereNoneCanServe);
                    break;
                case Gone.AfterGoingBack:
                    coverage.Count(AfterGoingBack);
                    break;
                case Gone.Parted:
                    coverage.Count(PartedAndReported);
                    break;
                case Gone.AboveTheFenceAtAnOlderInstance:
                    coverage.Count(AboveTheFenceAtAnOlderInstanceReported);
                    break;
                case Gone.BeforeGoingBack:
                    coverage.Count(BeforeGoingBackReported);
                    break;
                case Gone.BeforeGoingBackAtTheWritersSite:
                    coverage.Count(BeforeGoingBackAtTheWritersSiteReported);
                    break;
                case Gone.PartedBelowTheLogStart:
                    coverage.Count(PartedBelowTheLogStartReported);
                    break;
                case Gone.PartedBelowASeededLogStart:
                    coverage.Count(PartedBelowASeededLogStartReported);
                    break;
                case Gone.NotAsked:
                    coverage.Count(NotAskedReportedByGoneBack);
                    break;
                case Gone.RetiredUnregistered:
                    coverage.Count(RetiredBeforeRegistering);
                    break;
                case Gone.OlderPrunedReported:
                    coverage.Count(OlderInstancePrunedReported);
                    break;
                case Gone.OlderPrunedUnreported:
                    // K-1 (decision 102): the site that needs what an older instance of its peer pruned of its own stream raises the
                    // alert of pruned history naming the peer, and it stands while the site needs any of it.
                    Find("a committed change an older instance pruned of its own stream, not received, and no alert of pruned history names its site", $"{Describe(c)}, committed by {noted.Writer}");
                    break;
                case Gone.TurnedAwayReported:
                    coverage.Count(TurnedAwayReported);
                    break;
                case Gone.AboveAFence:
                    coverage.Count(AboveAFence);
                    break;
                case Gone.LostAtOrBelowAFence:
                    // I-7: what lies between the peer's head and a fence was never reported before its instance was lost, and a
                    // mark set there falls with what the peer reports, so nothing waits for it. Lost with its instance, and
                    // counted apart as well.
                    coverage.Count(LostWithItsInstance);
                    coverage.Count(LostAtOrBelowAFence);
                    break;
                default:
                    coverage.Count(LostWithItsInstance);
                    break;
            }
        }

        return findings;
    }

    /// <summary>What became of a noted change an instance judged did not receive.</summary>
    private enum Gone
    {
        /// <summary>An instance that answers exchanges holds its row and can serve it: not lost, a finding.</summary>
        Answering,

        /// <summary>A newest instance that is open held it and its row is gone: a finding.</summary>
        Removed,

        /// <summary>Held only at a newest instance in maintenance or isolated, which no exchange reaches at rest: left out.</summary>
        Waiting,

        /// <summary>Of the instances that answer only those of the judged instance's own site hold it, and the other site has nothing open and its newest in replay for lost history: left out.</summary>
        PeerInReplay,

        /// <summary>Held only by instances that answer but hold its stream above what the instance judged needs next.</summary>
        CannotServe,

        AfterGoingBack,

        /// <summary>Held only by an older instance of the other site from which the stream has parted, as an alert reports.</summary>
        Parted,

        /// <summary>Above the fence, held only by an older instance that does not know its incarnation, as StreamParted reports (decision 104).</summary>
        AboveTheFenceAtAnOlderInstance,

        /// <summary>Written before going back, above the state put back to, held only by an older instance, as GoneBack reports.</summary>
        BeforeGoingBack,

        /// <summary>The same, where only older instances of the writer's own site answer, the instance judged past its sequence (seed 104,136).</summary>
        BeforeGoingBackAtTheWritersSite,

        /// <summary>Written before going back, held only by older instances, the parting below the log start, as PrunedHistory reports.</summary>
        PartedBelowTheLogStart,

        /// <summary>The same, below a log start that a seed brought to the instance that replaced the writer (seed 109,412).</summary>
        PartedBelowASeededLogStart,

        /// <summary>Held only by its writer, retired before it registered its peer, as SelfFenced reports (decision 101).</summary>
        RetiredUnregistered,

        /// <summary>Pruned of its own stream by an older instance of the other site, held by nobody else, as PrunedHistory reports.</summary>
        OlderPrunedReported,

        /// <summary>The same with no alert of pruned history naming the writer's site at the instance judged: a finding.</summary>
        OlderPrunedUnreported,

        /// <summary>Held where it could be served from, by instances that turn the instance judged away for pruned history, as PrunedHistory reports.</summary>
        TurnedAwayReported,

        /// <summary>Held only by older instances of the other site that the newest may not ask (I-10), as the writer's GoneBack reports.</summary>
        NotAsked,
        AboveAFence,
        LostAtOrBelowAFence,
        Lost,
    }

    /// <summary>The outcome of <see cref="Classify"/>: what became of the change, and the instances the finding or exclusion names.</summary>
    private sealed record Missed(Gone Kind, List<SiteRef> Holders);

    /// <summary>
    /// Who could still give a change the instance judged does not hold, and to whom. An instance that holds its row and answers
    /// exchanges (open or degraded) could give it to the other site, which gives it on, if it can serve it
    /// (<see cref="CanServe"/>); one that is stopped, has gone back, no longer holds it, or is not the newest of its site and does
    /// not answer, is gone. A newest instance that does not answer at rest is neither. Where nobody can, the name is worked out
    /// from the ledger's own record.
    /// </summary>
    private Missed Classify(
        Noted noted, SiteRef site, Seen seen, Holding holding, HashSet<SiteRef> newest, Dictionary<OriginStream, (long Sequence, SiteRef At)> parted,
        IReadOnlySet<SiteId>? prunedNamed = null)
    {
        var c = noted.Envelope;
        var at = c.Coordinates;
        var replication = seen.Replication;

        // Decision 102 (1), K-1, C-142 (seed 101,559): a change of the stream an older instance of the other site writes under
        // itself, which that instance has pruned, or holds only past a gap it pruned, and which no other instance holds. The site
        // judged needs it (it knows that incarnation retired with a fence at or above the change) and nobody can serve it. Named
        // so only where the instance judged shows the alert of pruned history naming the writer's site; without it, a finding.
        if (WriterPrunedItsOwnStream(noted, replication))
        {
            return new Missed(prunedNamed?.Contains(at.Origin) == true ? Gone.OlderPrunedReported : Gone.OlderPrunedUnreported, [noted.Writer]);
        }

        var answering = new List<SiteRef>();
        var waiting = new List<SiteRef>();
        var pruned = new List<SiteRef>();
        var cannotServe = new List<SiteRef>();
        var partedFrom = new List<SiteRef>();
        var aboveTheFence = new List<SiteRef>();
        var heldBeforeGoingBack = new List<SiteRef>();
        var heldAtTheWritersSite = new List<SiteRef>();
        var partedBelow = new List<SiteRef>();
        var partedBelowASeed = new List<SiteRef>();
        var notAsked = new List<SiteRef>();
        var retiredUnregistered = new List<SiteRef>();
        foreach (var (other, held) in _instances)
        {
            if (other == site || !held.Has.Contains(c.Id) || !_seen.TryGetValue(other, out var o))
            {
                continue;
            }

            // Decision 101 (seed 101,100): the writer itself, retired before it registered its peer, holds it; it can no longer
            // register the peer (the registration writes an audit event), so the peer's pulls stay refused and what it wrote reaches
            // nobody. Its standing SelfFenced is the notice.
            if (other == noted.Writer && _writersRetiredUnregistered.Contains(other))
            {
                retiredUnregistered.Add(other);
                continue;
            }

            // Decisions 97 and 98 (I-10, C-140; seeds 100,143, 100,190, 100,403): an older instance of the other site from which the
            // stream has parted serves nothing of it to the newest instances, nor they to it, so it owes the change to nobody,
            // whichever of the two the writer wrote before or after going back. Only where an alert says so: the instance told
            // raises StreamParted, which names the stream and the lowest sequence it was told of, and what only the older instance
            // holds is carried over by hand. Without the alert the change stays owed, and not receiving it is a finding.
            if (other.Name != noted.Writer.Name && !newest.Contains(other) && AboveTheFenceAsReported(parted, o, at))
            {
                aboveTheFence.Add(other);
                continue;
            }

            if (other.Name != noted.Writer.Name && !newest.Contains(other) && PartedAsReported(parted, held, at))
            {
                partedFrom.Add(other);
                continue;
            }

            // Decision 100 (seed 100,403): what the writer committed before it went back, above the state it was put back to, held
            // by an older instance of the other site, is reported by the writer's GoneBack, which stands for good.
            if (other.Name != noted.Writer.Name && !newest.Contains(other)
                && _lostAtPutBack.TryGetValue(c.Id, out var writer) && writer == noted.Writer && _goneBackAlerted.Contains(writer))
            {
                heldBeforeGoingBack.Add(other);
                continue;
            }

            // Seeds 110,315 and 110,419 (I-10): the same, where the comparison that would show the going back has no row left to make.
            if (other != noted.Writer && !newest.Contains(other) && PartedBelowTheLogStart(noted, site, replication))
            {
                partedBelow.Add(other);
                continue;
            }

            // Seed 109,412 (I-10, K-1): the same, where the log start came with a seed.
            if (other.Name != noted.Writer.Name && !newest.Contains(other) && PartedBelowASeededLogStart(noted, site, replication, other, newest))
            {
                partedBelowASeed.Add(other);
                continue;
            }

            // I-10 (decision 98; seeds 100,382, 101,200, 101,468): an older instance of the other site gives a change of a stream of the
            // writer's site to nobody while the newest instance of the writer's site may not ask it (NotAskedOf). Only where the writer
            // raised GoneBack, which stands for good and is the notice of what it wrote that an older instance of the peer alone holds.
            if (other.Name != noted.Writer.Name && !newest.Contains(other) && _writersGoneBack.Contains(noted.Writer)
                && NotAskedOf(at, noted.Writer.Name, newest))
            {
                notAsked.Add(other);
                continue;
            }

            var mode = o.Replication.Mode;
            var hasRow = o.Log?.Changes.Any(r => r.Envelope.Id == c.Id) == true;
            if (mode is SiteMode.Open or SiteMode.OpenDegraded && hasRow)
            {
                // Seed 104,136 (the lead's ruling; decision 100 (3)): the loss of a change written before going back where the holder
                // that answers is an older instance of the writer's own site. The instance judged has received the stream past the
                // change's sequence, which the writer gave again after going back, so it asks nobody for it; below that sequence the
                // older instance could still give it, and it stays owed.
                var putBackAndReported = _lostAtPutBack.TryGetValue(c.Id, out var putBack) && putBack == noted.Writer && _goneBackAlerted.Contains(putBack);
                var past = replication.Cursors.TryGetValue(at.Stream, out var received) && received.Received >= at.Sequence;
                (!CanServe(o, replication, at) ? cannotServe
                    : other.Name == noted.Writer.Name && other != noted.Writer && !newest.Contains(other) && putBackAndReported && past ? heldAtTheWritersSite
                    : answering).Add(other);
            }
            else if (newest.Contains(other) && mode is SiteMode.Open or SiteMode.OpenDegraded)
            {
                pruned.Add(other);
            }
            else if (newest.Contains(other) && mode is SiteMode.Maintenance or SiteMode.OpenIsolated)
            {
                waiting.Add(other);
            }
        }

        // Seed 107,598 (103,109's state, I-7, D-10): nobody can pass on what only instances of the judged instance's own site answer with.
        if (answering.Count > 0 && answering.All(h => h.Name == site.Name) && PeerKeptInReplayByLostHistory(site, newest))
        {
            return new Missed(Gone.PeerInReplay, answering);
        }

        if (answering.Count > 0)
        {
            return new Missed(pruned.Count == 0 && NobodyServes(site, seen, newest, prunedNamed) ? Gone.TurnedAwayReported : Gone.Answering, answering);
        }

        if (pruned.Count > 0)
        {
            return new Missed(Gone.Removed, pruned);
        }

        if (waiting.Count > 0)
        {
            return new Missed(Gone.Waiting, waiting);
        }

        if (cannotServe.Count > 0)
        {
            return new Missed(Gone.CannotServe, cannotServe);
        }

        if (heldAtTheWritersSite.Count > 0)
        {
            return new Missed(Gone.BeforeGoingBackAtTheWritersSite, heldAtTheWritersSite);
        }

        if (partedFrom.Count > 0)
        {
            return new Missed(Gone.Parted, partedFrom);
        }

        if (aboveTheFence.Count > 0)
        {
            return new Missed(Gone.AboveTheFenceAtAnOlderInstance, aboveTheFence);
        }

        if (heldBeforeGoingBack.Count > 0)
        {
            return new Missed(Gone.BeforeGoingBack, heldBeforeGoingBack);
        }

        if (partedBelow.Count > 0)
        {
            return new Missed(Gone.PartedBelowTheLogStart, partedBelow);
        }

        if (partedBelowASeed.Count > 0)
        {
            return new Missed(Gone.PartedBelowASeededLogStart, partedBelowASeed);
        }

        if (notAsked.Count > 0)
        {
            return new Missed(Gone.NotAsked, notAsked);
        }

        if (retiredUnregistered.Count > 0)
        {
            return new Missed(Gone.RetiredUnregistered, retiredUnregistered);
        }

        if (noted.AfterGoingBack)
        {
            return new Missed(Gone.AfterGoingBack, []);
        }

        if (replication.Incarnations.FirstOrDefault(i => i.Site == at.Origin && i.Incarnation == at.Incarnation && !i.IsCurrent) is { Fence: { } fence })
        {
            return new Missed(fence >= at.Sequence ? Gone.LostAtOrBelowAFence : noted.HeldAt.All(name => name == noted.Writer.Name) ? Gone.AboveAFence : Gone.Lost, []);
        }

        return new Missed(Gone.Lost, []);
    }

    /// <summary>
    /// Seeds 110,315 and 110,419 (I-10): whether the change was lost at a put back of its writer, the instance judged has received
    /// its stream past its sequence, and an instance of the other site that received the change shows an
    /// active alert of pruned history naming the writer's site, having received the stream to less than the instance judged has, below everything the writer's log still keeps: "a
    /// side that has received a stream only to below the other's log start lacks changes that were pruned, and the alert of pruned
    /// history shows that. It does not show whether the two histories had parted as well". Then no exchange owes it: "what it alone holds is
    /// looked for, and carried over by hand". Two more are asked: the writer pruned past that position while it held its peer deregistered, by
    /// age alone (K-4), and not past what a registered peer had acknowledged (K-1); and no answered exchange, with that instance or another of the
    /// other site, should have stopped it before (<see cref="StopMissed"/>). Without all of it the change stays owed.
    /// </summary>
    private bool PartedBelowTheLogStart(Noted noted, SiteRef site, ReplicationState judged)
    {
        var at = noted.Envelope.Coordinates;
        var past = ReachOf(site, judged, at.Stream);
        return _lostAtPutBack.TryGetValue(noted.Envelope.Id, out var putBack) && putBack == noted.Writer
            && past >= at.Sequence.Value
            && _prunedNamedAt.Any(kv => kv.Key.Name != noted.Writer.Name && kv.Value.Contains(at.Origin)
                && _instances[kv.Key].Has.Contains(noted.Envelope.Id)
                && _seen.TryGetValue(kv.Key, out var told) && told.Replication.Cursors.TryGetValue(at.Stream, out var to) && to.Received.Value < past
                && _seen.TryGetValue(noted.Writer, out var writer) && BelowTheLog(writer, at.Stream, to.Received.Value)
                && _prunedDeregistered.GetValueOrDefault((noted.Writer, at.Stream)) > to.Received.Value
                && !StopMissed(noted.Writer));
    }

    /// <summary>
    /// Seed 109,412 (I-10, K-1): whether the change was lost at a put back of its writer, the instance judged has the stream past its sequence, the holder, an older instance
    /// of the other site, shows an active alert of pruned history naming the writer's site, and the newest instance of that site is another than the writer, was seeded after the loss,
    /// and has its log start of the stream above what the holder has received, by the seed's own starting cursor and with no row at or below it. Nothing is left there to compare, so no exchange
    /// owes the change. Nor may the holder have met an instance of the writer's site that held another change there, the writer among them, without that one showing it: by
    /// stopping as gone back, or by StreamParted. And where the writer stopped as gone back, or should have, whichever instance of the other site showed it (<see cref="StopMissed"/>), its own alert is the notice (decision 100) and not this. Without all of it the change stays owed.
    /// </summary>
    private bool PartedBelowASeededLogStart(Noted noted, SiteRef site, ReplicationState judged, SiteRef holder, HashSet<SiteRef> newest)
    {
        var id = noted.Envelope.Id;
        var at = noted.Envelope.Coordinates;
        return _lostAtPutBack.TryGetValue(id, out var putBack) && putBack == noted.Writer && !_everGoneBack.Contains(putBack)
            && ReachOf(site, judged, at.Stream) >= at.Sequence.Value
            && _prunedNamedAt.TryGetValue(holder, out var named) && named.Contains(at.Origin)
            && _seen.TryGetValue(holder, out var told) && told.Replication.Cursors.TryGetValue(at.Stream, out var to)
            && newest.FirstOrDefault(s => s.Name == noted.Writer.Name) is { } replaced && replaced != noted.Writer
            && _seeded.TryGetValue(replaced, out var seed) && seed.Lost.Contains(id)
            && seed.Starts.TryGetValue(at.Stream, out var start) && start > to.Received
            && _seen.TryGetValue(replaced, out var shown) && BelowTheLog(shown, at.Stream, to.Received.Value)
            && !StopMissed(noted.Writer) && !_partingNotShown.Contains((holder, id));
    }

    /// <summary>
    /// I-10: whether an answered exchange with any instance of the other site showed the instance put back that it has gone back, and it did not stop. Its GoneBack would have been the notice of
    /// everything it lost there, whichever instance holds it, so no other notice takes its place.
    /// </summary>
    private bool StopMissed(SiteRef putBack) => _stopMissed.Any(s => s.PutBack == putBack);

    /// <summary>
    /// Whether the instance keeps nothing to compare at the position: its lowest row of the stream lies more than one above it, since the log start just below that row names the change there (K-1).
    /// Where it keeps a row, GoneBack is the notice, and the alert of pruned history is none (seed 100,403).
    /// Where it holds no row of the stream, its log start says it.
    /// </summary>
    private static bool BelowTheLog(Seen seen, OriginStream stream, long position)
    {
        var start = seen.Replication.LogStarts.TryGetValue(stream, out var kept) ? kept.Sequence.Value : 0;
        return (seen.Log?.Changes ?? ValueList<StoredChange>.Empty).Where(r => r.Envelope.Coordinates.Stream == stream).Select(r => r.Envelope.Coordinates.Sequence.Value).DefaultIfEmpty(start + 1).Min() > position + 1;
    }

    /// <summary>
    /// Seed 107,598 (I-7, D-10; the state recorded with seed 103,109): whether no instance of the other site is open and its newest is kept in
    /// replay by lost history: it holds in the buffer, at or below the mark of its stream, a change that waits for a missing dependency.
    /// Whether that replay is right is the invariant's to judge ("a restore left replaying"), not the ledger's.
    /// </summary>
    private bool PeerKeptInReplayByLostHistory(SiteRef site, HashSet<SiteRef> newest) =>
        !_seen.Any(kv => kv.Key.Name != site.Name && kv.Value.Replication.Mode is SiteMode.Open or SiteMode.OpenDegraded)
        && newest.FirstOrDefault(s => s.Name != site.Name) is { } peer && _seen.TryGetValue(peer, out var held)
        && held.Replication is { Mode: SiteMode.Maintenance, RestoreStep: RestoreStep.Replaying } state
        && state.Buffer.Any(b => b.Reason is BufferReason.MissingDependencies
            && state.HighWaterMark.TryGetValue(b.Change.Coordinates.Stream, out var mark) && b.Change.Coordinates.Sequence.Value <= mark.Value);

    /// <summary>
    /// Seed 103,109 under decision 106 (the lead's ruling; I-7, K-1): whether no holder that answers would serve the instance judged. At
    /// least one instance of the other site answers, and every one that does, holder or not, turns the instance judged away for
    /// pruned history (<see cref="TurnsAway"/>), with the alert naming that site shown there. A holder of the judged instance's own
    /// site exchanges with no instance of that site: what it holds comes only through those same instances, so it may be the only one.
    /// </summary>
    private bool NobodyServes(SiteRef site, Seen judged, HashSet<SiteRef> newest, IReadOnlySet<SiteId>? prunedNamed)
    {
        var others = _seen.Where(kv => kv.Key.Name != site.Name && kv.Value.Replication.Mode is SiteMode.Open or SiteMode.OpenDegraded).ToList();
        return prunedNamed is not null && others.Count > 0
            && others.All(kv => prunedNamed.Contains(kv.Value.Replication.Site) && TurnsAway(kv.Value, newest.Contains(kv.Key), judged.Replication));
    }

    /// <summary>
    /// I-7, K-1: whether an instance has pruned what the instance judged needs of any stream: it holds the stream further than the
    /// instance judged has received it, its lowest row is above the next one needed, and that next one is at or below the fence the
    /// instance judged knows, if any (nothing above it is needed). Never the judged instance's current stream. What an older instance
    /// has pruned of a stream of the judged instance's own site is not counted: it may not be asked for that (I-10, decision 100).
    /// </summary>
    private static bool TurnsAway(Seen holder, bool isNewest, ReplicationState judged)
    {
        foreach (var rows in holder.Log?.Changes.GroupBy(r => r.Envelope.Coordinates.Stream) ?? [])
        {
            var stream = rows.Key;
            if (stream == new OriginStream(judged.Site, judged.CurrentIncarnation) || (stream.Site == judged.Site && !isNewest))
            {
                continue;
            }

            var next = (judged.Cursors.TryGetValue(stream, out var cursor) ? cursor.Received.Value : 0) + 1;
            var fence = judged.Incarnations.FirstOrDefault(i => i.Site == stream.Site && i.Incarnation == stream.Incarnation)?.Fence;
            if (rows.Min(r => r.Envelope.Coordinates.Sequence.Value) > next && (fence is null || next <= fence.Value.Value))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// I-10 (decision 98): whether the newest instance of the stream's site, which does not write under it, asks an older instance of
    /// its peer nothing of it: it has received of the stream at least what the newest instance of the other site has (whose report
    /// counts as the peer's current incarnation's), both open, and the writer's newest holding no row at the change's sequence (a
    /// seed holds none), so that no identifiers are compared there. The newest of the other site never exchanges with an older instance of
    /// its own site, so then nobody is given what only such an older instance holds.
    /// </summary>
    private bool NotAskedOf(Coordinates at, string writerSite, HashSet<SiteRef> newest)
    {
        var stream = at.Stream;
        if (newest.FirstOrDefault(s => s.Name == writerSite) is not { } own || newest.FirstOrDefault(s => s.Name != writerSite) is not { } peer
            || !_seen.TryGetValue(own, out var mine) || !_seen.TryGetValue(peer, out var theirs)
            || mine.Replication.Mode is not (SiteMode.Open or SiteMode.OpenDegraded) || theirs.Replication.Mode is not (SiteMode.Open or SiteMode.OpenDegraded)
            || stream == new OriginStream(mine.Replication.Site, mine.Replication.CurrentIncarnation))
        {
            return false;
        }

        static long ReceivedOf(ReplicationState state, OriginStream stream) =>
            state.Cursors.TryGetValue(stream, out var cursor) ? cursor.Received.Value : 0;

        // Where the newest of the writer's site holds a row at that sequence, the two identifiers are compared once either asks the
        // other, and a stream that parted is reported by StreamParted (decision 98, C-140; c136-older-peer-instance): not this.
        return ReceivedOf(mine.Replication, stream) >= ReceivedOf(theirs.Replication, stream)
            && mine.Log?.Changes.Any(r => r.Envelope.Coordinates == at) != true;
    }

    /// <summary>
    /// Decision 102 (1): whether the change, not written after going back and above what the instance judged has received of its
    /// stream, is of the stream its writer still writes under, the writer is an instance of the other
    /// site that answers (open or degraded), the instance judged knows that incarnation as retired with a fence at or above the
    /// change (so it needs it, I-7), the writer no longer holds the change's row or holds it only past a gap it pruned (K-1: a
    /// stream is never served across one), and no other instance holds the change.
    /// </summary>
    private bool WriterPrunedItsOwnStream(Noted noted, ReplicationState judged)
    {
        var at = noted.Envelope.Coordinates;
        var writer = noted.Writer;
        if (at.Origin == judged.Site || noted.AfterGoingBack || !_seen.TryGetValue(writer, out var w) || w.Log is null
            || (judged.Cursors.TryGetValue(at.Stream, out var cursor) && cursor.Received >= at.Sequence)
            || w.Replication.Mode is not (SiteMode.Open or SiteMode.OpenDegraded) || w.Replication.CurrentIncarnation != at.Incarnation
            || judged.Incarnations.FirstOrDefault(i => i.Site == at.Origin && i.Incarnation == at.Incarnation && !i.IsCurrent) is not { Fence: { } fence }
            || fence < at.Sequence)
        {
            return false;
        }

        if (_instances.Any(kv => kv.Key != writer && kv.Value.Has.Contains(noted.Envelope.Id)))
        {
            return false;
        }

        // Seeds 100,561, 101,596 and 102,205: pruned, not lost. A writer put back to a state before the change no longer holds
        // it by this record (the put back replaced its holding), and the change was lost with its instance, not pruned (K-1);
        // only a writer that still holds it and shows no row, or only past a gap, has pruned it.
        if (!_instances.TryGetValue(writer, out var written) || !written.Has.Contains(noted.Envelope.Id))
        {
            return false;
        }

        return !w.Log.Changes.Any(r => r.Envelope.Id == noted.Envelope.Id) || !CanServe(w, judged, at);
    }

    /// <summary>
    /// Whether an instance that holds a change's row could serve it to the instance judged (I-7, K-1: a stream is served only from
    /// where it is held without a gap). The instance judged asks for its stream from one past its received cursor; an instance
    /// whose lowest row of that stream is above that has pruned what is needed and turns the request away. A change of the judged
    /// instance's own stream is not asked this way: nothing is requested for it.
    /// </summary>
    private static bool CanServe(Seen holder, ReplicationState judged, Coordinates at)
    {
        if (at.Stream == new OriginStream(judged.Site, judged.CurrentIncarnation))
        {
            return true;
        }

        var next = (judged.Cursors.TryGetValue(at.Stream, out var cursor) ? cursor.Received.Value : 0) + 1;
        var lowest = holder.Log!.Changes.Where(r => r.Envelope.Coordinates.Stream == at.Stream).Select(r => r.Envelope.Coordinates.Sequence.Value).DefaultIfEmpty(long.MaxValue).Min();
        return lowest <= next;
    }

    /// <summary>
    /// Whether a change held as a stub has a purge of one of the entities of its scope that is itself a noted change this
    /// instance does not hold, which the ledger names lost with its instance or above a fence: the purge nobody can give.
    /// </summary>
    /// <summary>Whether a purge of an entity of the stub's scope waits in the instance's own buffer (seed 101,259).</summary>
    private bool PurgeWaitsInTheBuffer(ChangeEnvelope stub, Seen seen) =>
        seen.Replication.Buffer.Any(b => _noted.TryGetValue(b.Change.Id, out var purge) && purge.Envelope.Operation == OperationKind.Purge
            && stub.PurgeScope.Entities.Any(e => e.Id == purge.Envelope.EntityId));

    /// <remarks>
    /// With <paramref name="pastAGap"/> (seed 103,109, the ruling on it; K-1): also a purge that instances still taking part in
    /// exchanges hold, where they cannot between them serve its stream without a gap from just above the instance judged's cursor
    /// up to the purge (<see cref="ServableBetween"/>): a site "serves a stream only from where it holds it without a gap".
    /// </remarks>
    private bool PurgeIsLost(ChangeEnvelope stub, SiteRef site, Seen seen, Holding holding, HashSet<SiteRef> newest, bool anyEntity = false, bool pastAGap = false) =>
        _noted.Values.Any(p => p.Envelope.Operation == OperationKind.Purge
            && (anyEntity || stub.PurgeScope.Entities.Any(e => e.Id == p.Envelope.EntityId))
            && !holding.Has.Contains(p.Envelope.Id)
            && (p.Envelope.Coordinates.Stream == new OriginStream(seen.Replication.Site, seen.Replication.CurrentIncarnation)
                || !seen.Replication.Cursors.TryGetValue(p.Envelope.Coordinates.Stream, out var cursor)
                || cursor.Received < p.Envelope.Coordinates.Sequence)
            && (Classify(p, site, seen, holding, newest, []).Kind is Gone.AboveAFence or Gone.Lost or Gone.LostAtOrBelowAFence
                || (pastAGap && !ServableBetween(site, seen, p.Envelope.Coordinates))));

    /// <summary>
    /// Seed 103,109 (the ruling on it; K-1): whether instances other than <paramref name="asker"/> that still take part in
    /// exchanges (neither stopped nor gone back) between them hold a row of the change's stream at every sequence from just above
    /// what the asker has received of it up to the change: what a site serves only from where it holds a stream without a gap. One
    /// instance alone is the simple case; a second may bridge another's gap.
    /// </summary>
    private bool ServableBetween(SiteRef asker, Seen seen, Coordinates at)
    {
        var from = (seen.Replication.Cursors.TryGetValue(at.Stream, out var cursor) ? cursor.Received.Value : 0) + 1;
        var held = new HashSet<long>();
        foreach (var (instance, other) in _seen)
        {
            if (instance == asker || other.Log is null || other.Replication.Mode is SiteMode.Stopped or SiteMode.GoneBack)
            {
                continue;
            }

            held.UnionWith(other.Log.Changes.Where(r => r.Envelope.Coordinates.Stream == at.Stream).Select(r => r.Envelope.Coordinates.Sequence.Value));
        }

        for (var sequence = from; sequence <= at.Sequence.Value; sequence++)
        {
            if (!held.Contains(sequence))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Decision 104 (2): whether the change is of a retired stream of the site of the instance that raised StreamParted for it, above
    /// the fence that instance holds, the alert names exactly the first sequence above that fence, and the older instance that holds
    /// the change does not know its incarnation.
    /// </summary>
    private bool AboveTheFenceAsReported(Dictionary<OriginStream, (long Sequence, SiteRef At)> parted, Seen older, Coordinates at)
    {
        if (!parted.TryGetValue(at.Stream, out var alert) || !_seen.TryGetValue(alert.At, out var alerting)
            || alerting.Replication.Site != at.Origin
            || older.Replication.Incarnations.Any(i => i.Site == at.Origin && i.Incarnation == at.Incarnation))
        {
            return false;
        }

        return alerting.Replication.Incarnations.FirstOrDefault(i => i.Site == at.Origin && i.Incarnation == at.Incarnation && !i.IsCurrent) is { Fence: { } fence }
            && fence < at.Sequence && alert.Sequence == fence.Value + 1;
    }

    /// <summary>
    /// Whether an alert StreamParted names the change's stream at or below its sequence, or above it where, at every sequence from the
    /// change's up to the alert's, <paramref name="older"/> holds a noted change the alerting instance does not hold: the older
    /// instance's divergence begins at or below the change, and the alert names the first sequence it was told of (decision 98).
    /// </summary>
    private bool PartedAsReported(Dictionary<OriginStream, (long Sequence, SiteRef At)> parted, Holding older, Coordinates at)
    {
        if (!parted.TryGetValue(at.Stream, out var alert))
        {
            return false;
        }

        if (alert.Sequence <= at.Sequence.Value)
        {
            return true;
        }

        var alerting = HoldingOf(alert.At);
        for (var sequence = at.Sequence.Value; sequence <= alert.Sequence; sequence++)
        {
            var coordinates = new Coordinates(at.Stream.Site, at.Stream.Incarnation, new Sequence(sequence));
            if (!_at.TryGetValue(coordinates, out var ids) || !ids.Any(id => older.Has.Contains(id) && !alerting.Has.Contains(id)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>What differs between a change as committed and as stored, or null. A form other than whole is judged apart.</summary>
    private static string? Differs(ChangeEnvelope committed, ChangeEnvelope stored, StoredForm form)
    {
        var parts = new StringBuilder();
        if (committed.Coordinates != stored.Coordinates)
        {
            parts.Append("coordinates ").Append(stored.Coordinates).Append(", committed at ").Append(committed.Coordinates).Append("; ");
        }

        if (committed.Hlc != stored.Hlc || committed.EntityType != stored.EntityType || committed.EntityId != stored.EntityId || committed.Operation != stored.Operation)
        {
            parts.Append(CultureInfo.InvariantCulture, $"HLC, entity or operation {stored.Hlc} {stored.EntityType} {stored.Operation}, committed {committed.Hlc} {committed.EntityType} {committed.Operation}; ");
        }

        if (form == StoredForm.Whole && !stored.IsStub && !committed.IsStub && !string.Equals(committed.Payload, stored.Payload, StringComparison.Ordinal))
        {
            parts.Append("the payload; ");
        }

        return parts.Length == 0 ? null : parts.ToString().TrimEnd(' ', ';');
    }

    private static string Describe(ChangeEnvelope change) =>
        $"{change.EntityType} {change.Operation} at {change.Coordinates.Origin.Value.ToString()[..8]}/{change.Coordinates.Incarnation.Value.ToString()[..8]}#{change.Coordinates.Sequence.Value.ToString(CultureInfo.InvariantCulture)}";
}
