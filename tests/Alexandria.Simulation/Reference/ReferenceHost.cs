using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Alexandria.Simulation.Hosting;
using ChunkContent = Alexandria.Core.Storage.ChunkContent;

namespace Alexandria.Simulation.Reference;

/// <summary>
/// The reference model as a product: a second implementation of the site host seam (P0-7). It is
/// deliberately naive: a site holds the changes it has received and recomputes every register and
/// projection from them whenever it is asked.
/// </summary>
public sealed class ReferenceProduct : ISiteProduct
{
    public ISiteHost CreateHost(SiteHostContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new ReferenceHost(context);
    }

    public Task<ReplicatedModelDescription> Model() => Task.FromResult(ReferenceModel.Describe());

    public Task<SeedContents> DescribeSeed(SeedFile seed)
    {
        ArgumentNullException.ThrowIfNull(seed);
        var payload = SeedPayload.FromFile(seed);
        return Task.FromResult(new SeedContents(payload.Rows, payload.Cursors));
    }

    /// <summary>
    /// The contract on ForgeSeed: a copy of the seed with the chunks of one generation replaced, and the hash its row records where one is given: "the vectors on the chunks and all
    /// else are the seed's, and the seed it is made from stays as it is".
    /// </summary>
    public Task<SeedFile> ForgeSeed(SeedFile seed, EntityRef generation, ValueList<ChunkContent> chunks, ContentHash? recordedHash)
    {
        ArgumentNullException.ThrowIfNull(seed);
        ArgumentNullException.ThrowIfNull(chunks);
        return Task.FromResult(SeedPayload.FromFile(seed).WithChunks(generation, HeldChunk.Of(chunks), recordedHash).ToFile());
    }

    public Task<TextOccurrences> FindText(SiteDatabase database, string marker) =>
        Task.FromResult(SiteLogic.FindText(ReferenceDatabaseProvider.StoreOf(database), marker));

    public Task<TextOccurrences> FindText(SeedFile seed, string marker) =>
        Task.FromResult(SiteLogic.FindText(SeedPayload.FromFile(seed), marker));
}

/// <summary>One instance of a site on a store of the reference provider.</summary>
internal sealed class ReferenceHost(SiteHostContext context) : ISiteHost
{
    /// <summary>K-2: how long a process may run without storing the running-time counter.</summary>
    private static readonly TimeSpan s_storeInterval = TimeSpan.FromMinutes(5);

    private readonly ReferenceStore _store = ReferenceDatabaseProvider.StoreOf(context.Database);

    // ---- Transactions: work on a copy of the store, commit it when the work succeeds ---------------------

    /// <summary>
    /// Runs one transaction on a copy of the store and commits it. K-2, decision 58: every transaction a site runs to its end stores the running-time counter, whether
    /// or not it changed anything (a job that found nothing to do, a refusal recorded site-locally), unless <paramref name="storesWhen"/> says it is one that stores
    /// nothing: a refused write, a refusal of a restore that records nothing, a start's re-projection and clock acceptance. What an instance that has adopted no incarnation
    /// commits stores it as any transaction does (decision 132).
    /// <paramref name="of"/>: the exchange the transaction belongs to, whose answer is judged where the transaction applies the row of the peer's site (K-1).
    /// Where <paramref name="acceptsNoTimeWhen"/> holds, the transaction is committed but keeps the clock's acceptance as it was before it (T-5, decision 68).
    /// </summary>
    private async Task<T> Transact<T>(
        Func<SiteLogic, T> work, Func<T, bool>? storesWhen = null, Func<T, bool>? rollsBackWhen = null, Func<T, bool>? acceptsNoTimeWhen = null, SiteLogic.ExchangeAnswer? of = null)
    {
        await context.Interleaving.Yield();
        var copy = _store.Clone();
        var logic = new SiteLogic(context, copy) { OfExchange = of };
        var counterBefore = (copy.RunTimeBase, copy.AwakeAtStart);
        var stubRows = logic.HeldStubRows();
        logic.Checkpoint();
        var result = work(logic);
        if (rollsBackWhen?.Invoke(result) ?? false)
        {
            return result; // nothing of the transaction is committed.
        }

        logic.JudgeArrived(); // D-9 (decision 74): what the transaction brought judges what waited for it, under the build the site runs now.
        logic.Scrub(); // X-2, X-5, X-7: the stored log follows the purge set.
        logic.RecordStubRowRemovals(stubRows);
        logic.SyncDerived(); // G-6: what the site holds follows its rows.
        logic.NoteWaiting();
        logic.MergeWhatWasKept();
        logic.SyncCursorTimes();
        logic.AssertNoFenceBelowItsCursor(); // I-3 (decision 92): no transaction commits a fence below the received sequence it commits beside it.
        if (!(storesWhen?.Invoke(result) ?? true))
        {
            // K-2: a transaction that stores nothing leaves the counter as last stored.
            (copy.RunTimeBase, copy.AwakeAtStart) = counterBefore;
        }

        if (acceptsNoTimeWhen?.Invoke(result) ?? false)
        {
            copy.TakeClockAcceptanceFrom(_store);
        }

        _store.CopyFrom(copy);
        return result;
    }

    private T Observe<T>(Func<SiteLogic, T> read) => read(new SiteLogic(context, _store));

    private SiteId PeerSite(SiteRef peer) => context.Directory.IdOf(peer);

    // ---- Lifecycle -------------------------------------------------------------------------------------------

    /// <summary>The service starts: the running-time counter counts from the awake reading now (K-2).</summary>
    private void StartService()
    {
        _store.Build ??= context.Build;
        _store.Running = true;
        _store.AwakeAtStart = context.Sources.Monotonic.SinceBootAwake;
    }

    public async Task Start()
    {
        StartService();
        await Transact(
            l =>
            {
                l.OnStart();
                return 0;
            },
            storesWhen: _ => false); // K-2, decision 58: a start's re-projection and its acceptance of a clock are not jobs, and store nothing.

        // T-5, decision 83 (M85): a loaded instance whose adoption was refused, as a write is or as uncorroborated, attempts it again at a start, as the load did: it asks
        // its peer over the instance's link and makes every check an adoption makes. One refused by the pruned-history check is not attempted again.
        if (Observe(l => l.Store.AdoptionRefused && l.Store.Mode == SiteMode.Maintenance && l.Store.PendingAdoption is not null))
        {
            var (asked, deregistered, _) = _pointedAt is { } link ? await CallIncarnations(link) : (null, false, null);
            await Transact(l => l.AdoptAtStart(asked, deregistered)); // K-2 (decision 132): "an attempt at adoption that records why it was refused" stores, and one that acts as a completion.
        }
    }

    /// <summary>
    /// K-2: the counter is stored "at least every five minutes by each process that runs, in a transaction of its own where the process has stored nothing else in that time",
    /// at five minutes exactly too (decision 120). An instance that has adopted no incarnation "makes no transaction at the interval" (decision 132). The five minutes are the
    /// running time not yet stored, so the counter as last stored, and the awake reading it was stored at, say whether a store is due.
    /// </summary>
    public async Task StoreRunningTime()
    {
        await context.Interleaving.Yield();
        var logic = new SiteLogic(context, _store);
        if (!logic.AdoptedNone && context.Sources.Monotonic.SinceBootAwake - _store.AwakeAtStart >= s_storeInterval)
        {
            logic.Checkpoint(); // the counter and nothing else.
        }
    }

    public Task Stop()
    {
        if (_store.Running)
        {
            _store.RunTimeBase += context.Sources.Monotonic.SinceBootAwake - _store.AwakeAtStart; // K-2: whether or not the instance has adopted an incarnation (decision 132).
            _store.Running = false;
        }

        return Task.CompletedTask;
    }

    public async Task<SiteBootstrap> Initialise()
    {
        StartService();
        return await Transact(l => l.Initialise());
    }

    // ---- Local actions ---------------------------------------------------------------------------------------

    public async Task<WriteOutcome<T>> Write<T>(SiteWrite<T> write)
    {
        if (write is Expunge expunge)
        {
            // X-4: each purge of an expunge is a transaction of its own, so a race can interleave between them.
            var state = new ExpungeState();
            WriteOutcome<ExpungeResult>? outcome;
            do
            {
                // A step that is refused stores nothing, nor one that notes the site began refusing (X-7). T-5, decision 67 (round seventeen, M27): a step that ends
                // refused changes nothing, so a time its look at the clock accepted on the way in is not kept.
                outcome = await Transact(l => l.ExpungeStep(expunge, state), storesWhen: o => o?.Refusal is null && !state.StoppedHere, rollsBackWhen: o => o?.Refusal is not null, acceptsNoTimeWhen: o => o is { Refusal: null, Changes.Count: 0 });
            }
            while (outcome is null);
            return (WriteOutcome<T>)(object)outcome;
        }

        if (write is AcceptSkew)
        {
            // T-6 (decision 139): every refusal, the clock and the audit event in one transaction; then the changes it passes are judged, in parts (X-4).
            SiteLogic.JudgingProgress? accepted = null;
            var answer = await Transact(
                l =>
                {
                    var result = l.Write(write);
                    accepted = l.AcceptedOverride;
                    return result;
                },
                storesWhen: o => o.Refusal is null,
                rollsBackWhen: o => o.Refusal is not null);
            if (answer.Refusal is null && accepted is not null)
            {
                try
                {
                    await GoOnJudging(accepted);
                }
                catch (DbException)
                {
                    // T-6 (decision 139): "A failure after that first transaction is no refusal: the answer is that the changes were accepted, and how many are still deferred." What is
                    // left waits for the next exchange, or the override run again. A stop of the instance is no failure of its store, and goes through.
                }

                return answer with { StillDeferred = Observe(l => l.StillDeferredOf(accepted)) };
            }

            return answer;
        }

        // K-2: a write that is refused commits nothing and stores nothing. T-5, decision 67 (round seventeen, M27): "A write that is refused accepts no time, whatever it is
        // refused for ...: a refused write changes nothing." Whatever the write found on the way in (a time accepted on the operating system's flag, a corroboration
        // reading, an acceptance owed and settled) is not kept when it ends refused, at whatever point of it the refusal comes.
        // T-5, decision 68 (round seventeen, M28): "Nor does a write that changes nothing accept a time: in a write, a time is accepted only where the write commits a
        // change." A write that commits no change keeps what else it does (an idempotent create's answer, chunks held, a local setting), but not a time its look accepted.
        return await Transact(l => l.Write(write), storesWhen: o => o.Refusal is null, rollsBackWhen: o => o.Refusal is not null, acceptsNoTimeWhen: o => o.Changes.Count == 0);
    }

    public async Task<JobReport> RunJob(SiteJob job)
    {
        if (Observe(l => l.AdoptedNone))
        {
            // I-9, K-2, the contract on RunJob (round fifteen, M15: l62): an instance that has adopted no incarnation runs no job, whatever the job: nothing is done, no
            // transaction runs and nothing is stored, and the report is that of a job that found nothing.
            await context.Interleaving.Yield();
            return new JobReport(job);
        }

        switch (job)
        {
            case SiteJob.Retention:
                {
                    // X-4: each purge is a transaction of its own, so a race can interleave between them.
                    var state = new RetentionState();
                    JobReport? report;
                    do
                    {
                        report = await Transact(l => l.RetentionStep(state));
                    }
                    while (report is null);
                    return report;
                }

            case SiteJob.ChangeLogPruning:
                return await Transact(l => l.PruneChangeLog());
            case SiteJob.ChunkCollection:
                return await Transact(l => l.CollectChunks());
            default:
                return await Transact(l => l.Reconcile());
        }
    }

    // D-9 (decision 74): a change of build judges nothing; what the site does to what waits follows the build it runs now. K-2, P-9 (decision 76, M64): "The counter is
    // stored with every transaction the site commits, the site-local ones included": a build whose rule version is not the one the stored projections were computed
    // under carries the re-projection step, a transaction the site commits, which stores the counter; one that leaves that rule version as it is commits nothing.
    public Task SetBuild(SiteBuild build) => Transact(l => l.SetBuild(build), storesWhen: reprojected => reprojected);

    // ---- One pull exchange, puller side ---------------------------------------------------------------------------

    public async Task<PullHandshake> OpenPull(IPeerChannel responder)
    {
        if (Observe(l => l.Store.Peers.TryGetValue(PeerSite(responder.Peer), out var held) && held.Status == PeerStatus.Deregistered))
        {
            return new PullHandshake(ExchangeResult.Unreachable); // K-4: the deregistering site pulls nothing more from it.
        }

        if (Observe(l => l.TakesPartInNoExchange))
        {
            // Decision 51 (86), I-9 (round fifteen, M18, M21): an instance that has adopted no incarnation, refused by the pruned-history check or at its adoption, takes
            // part in no exchange, nor does a restore the check stopped during its replay. As a responder it is in maintenance, which the engine keeps out of reach.
            return new PullHandshake(ExchangeResult.Unreachable);
        }

        var request = Observe(l => l.Request("Pull"));
        var answer = await responder.Send(Wire.Message(request));
        if (answer is null || (string?)Wire.Read(answer)["Result"] == SiteLogic.OutOfExchange)
        {
            // I-10, the contract on Respond: a responder that has gone back answers only that it takes part in no exchange, which the puller treats as no answer: it
            // records nothing of it, and its link does not follow that instance.
            return new PullHandshake(ExchangeResult.Unreachable);
        }

        if (_pointedAt is { } link && PeerSite(link.Peer) == PeerSite(responder.Peer))
        {
            // The contract on CompleteRestore (M39): the link follows the instance of the peer site that last answered a pull's handshake, with any result but unreachable.
            _pointedAt = responder;
        }

        var json = Wire.Read(answer);
        var judging = new SiteLogic.JudgingProgress();
        SiteLogic.ExchangeAnswer? exchange = null;
        var handshake = await Transact(
            l =>
            {
                var evaluated = l.EvaluateHandshake(PeerSite(responder.Peer), json, judging);
                exchange = l.OfExchange;
                return evaluated;
            },
            rollsBackWhen: h => h.Result == ExchangeResult.Unreachable);
        if (exchange is not null)
        {
            _exchanges[responder.Peer] = exchange;
            _exchangesOfLinks.AddOrUpdate(responder, exchange);
        }

        return judging.Started ? handshake with { FromBuffer = new ValueList<DeliveredChange>([.. handshake.FromBuffer, .. await GoOnJudging(judging, exchange)]) } : handshake;
    }

    /// <summary>
    /// X-4 (decision 139): the parts of a judging of the buffer that are still to run, each a transaction, one after another: a purge that the judging releases has one of its
    /// own. What stops the site between two of them leaves the parts before committed, and the rest of the buffer as it was.
    /// </summary>
    private async Task<List<DeliveredChange>> GoOnJudging(SiteLogic.JudgingProgress judging, SiteLogic.ExchangeAnswer? of = null)
    {
        var fromBuffer = new List<DeliveredChange>();
        while (!judging.Done)
        {
            var part = new List<DeliveredChange>();
            await Transact(
                l =>
                {
                    l.GoOnJudging(judging, part);
                    return judging.Stopped;
                },
                rollsBackWhen: stopped => stopped, of: of); // I-9, I-10: an instance that has stopped records nothing more of the exchange, the counter included.
            fromBuffer.AddRange(part);
        }

        return fromBuffer;
    }

    /// <summary>I-10, K-1: the last handshake that each instance of the peer answered: each request of that exchange is judged by it before it is made, and so is what the exchange brings.</summary>
    private readonly Dictionary<SiteRef, SiteLogic.ExchangeAnswer> _exchanges = [];

    /// <summary>K-1: of two pulls under way from one instance each goes on by its own handshake, which its link tells; one whose requests come over another link goes by the last above.</summary>
    private readonly ConditionalWeakTable<IPeerChannel, SiteLogic.ExchangeAnswer> _exchangesOfLinks = [];

    public async Task<BatchOutcome> PullChanges(IPeerChannel responder, StreamFetch fetch)
    {
        if (Observe(l => l.TakesPartInNoExchange))
        {
            // I-9, I-10: stopped by the handshake that selected the stream, or since, the instance takes part in no exchange, and asks for nothing.
            return new BatchOutcome(ExchangeResult.Unreachable, ValueList<DeliveredChange>.Empty);
        }

        var exchange = _exchangesOfLinks.TryGetValue(responder, out var own) ? own : _exchanges.GetValueOrDefault(responder.Peer);
        if (exchange is { } opened && Observe(l => l.TakesNothingFrom(PeerSite(responder.Peer), opened.By, fetch.Stream)))
        {
            // I-10 (decision 98): the handshake selected the stream, and this site has learnt since, in this pull or beside it, that the responder is an older instance of
            // the peer: it asks it for nothing of the stream.
            return new BatchOutcome(ExchangeResult.Completed, ValueList<DeliveredChange>.Empty);
        }

        var request = new JsonObject
        {
            ["Kind"] = "Changes",
            ["Stream"] = Payload.StreamKey(fetch.Stream),
            ["After"] = Observe(l => l.Received(fetch.Stream)).Value,
            ["AfterId"] = Observe(l => l.ReceivedId(fetch.Stream)) is { } afterId ? afterId.Value.ToString("D") : null, // I-10: the change this site holds where it asks from.
            ["Through"] = fetch.Through.Value,
            ["Limit"] = fetch.Limit ?? SiteLogic.BatchLimit,
            ["By"] = Observe(l => l.Store.Incarnation)?.Value.ToString("D"), // I-10 (decision 97): the responder hears a request of a stream it does not write under only from the peer's current incarnation.
        };
        var answer = await responder.Send(Wire.Message(request));
        if (answer is not null && Wire.Read(answer) is { } another && (string?)another["Result"] == SiteLogic.HoldsAnother)
        {
            // I-10: the responder holds another change where this site asked from, and serves nothing of the stream. Of a stream of this site that is a word that this
            // instance has gone back, and it stops for good; of one it does not write under, only where the responder is the peer's current incarnation as this site knows
            // it (decision 97). Otherwise it goes on, and takes nothing of that stream from that responder.
            var peerSite = PeerSite(responder.Peer);
            var by = SiteLogic.ReadBy(another);
            var after = (long)request["After"]!;
            // What the answer says to this instance as it stands, and what it then records of it; null where it says nothing.
            (ExchangeResult Result, Action? Record)? Told(SiteLogic l)
            {
                if (l.TakesPartInNoExchange)
                {
                    return (ExchangeResult.Unreachable, null); // I-9, I-10 (decision 146): stopped while the request was under way, it records nothing of the answer, whatever it says.
                }

                if (fetch.Stream.Site == l.Site && (l.WritesUnder(fetch.Stream) || l.IsCurrentOnceMerged(peerSite, by, [])))
                {
                    return (ExchangeResult.GoneBack, () => l.StopGoneBack(peerSite));
                }

                if (fetch.Stream.Site == l.Site && l.KnownAsOlder(peerSite, by, []))
                {
                    // I-10 (decision 98): told so by an older instance of the peer, of a stream of its own site that it does not write under, the instance goes on and
                    // raises the alert that names the stream and the sequence it asked from.
                    return (ExchangeResult.Completed, () => l.NoteParted(peerSite, fetch.Stream, new Sequence(after)));
                }

                if (fetch.Stream.Site == peerSite && l.IsCurrentOnceMerged(peerSite, by, []) && l.MarkFallsToReceived(fetch.Stream))
                {
                    // I-7, I-10 (decision 104): told so by the peer's current incarnation of a stream of the peer's own site, a restore lets its mark of that stream fall to
                    // what it has received itself. Told so by an older instance of the peer, the mark does not move; a running site holds no mark, and concludes nothing.
                    return (ExchangeResult.Completed, () => l.LetMarkFallToReceived(fetch.Stream));
                }

                return null;
            }

            var told = Observe(Told);
            if (told is { Record: not null })
            {
                told = await Transact(
                    l =>
                    {
                        var now = Told(l);
                        now?.Record?.Invoke();
                        return now;
                    },
                    rollsBackWhen: t => t is null or { Record: null }); // judged again in the transaction that records it.
            }

            return new BatchOutcome(told?.Result ?? ExchangeResult.Completed, ValueList<DeliveredChange>.Empty);
        }

        if (answer is not null && await TakeRefusal(responder, Wire.Read(answer)) is { } refused)
        {
            return new BatchOutcome(refused, ValueList<DeliveredChange>.Empty);
        }

        if (answer is null || Wire.Read(answer) is not { } json || (string)json["Result"]! != "Ok" || Observe(l => l.TakesPartInNoExchange))
        {
            // I-10: an instance that has stopped meanwhile, as a responder, merges nothing more.
            return new BatchOutcome(ExchangeResult.Unreachable, ValueList<DeliveredChange>.Empty);
        }

        // A batch is a transaction like any other (decision 56, finding 146): what follows each one, the stub rows it removed among them, follows a batch too. X-4, decision 59:
        // each purge of a batch is a transaction of its own, so a batch that holds one is applied as several, and a crash rolls back only the one it interrupts: what was
        // applied since the last purge's boundary.
        var progress = new SiteLogic.BatchProgress();
        var delivered = new List<DeliveredChange>();
        var fromBuffer = new List<DeliveredChange>();
        while (true)
        {
            var outcome = await Transact(l => l.ApplyBatch(PeerSite(responder.Peer), json, fetch, progress), rollsBackWhen: o => progress.Stopped || o.Result != ExchangeResult.Completed, of: exchange);
            if (progress.Stopped || outcome.Result != ExchangeResult.Completed)
            {
                return outcome;
            }

            delivered.AddRange(outcome.Delivered);
            fromBuffer.AddRange(outcome.FromBuffer);
            if (progress.Done)
            {
                return new BatchOutcome(ExchangeResult.Completed, new ValueList<DeliveredChange>(delivered)) { FromBuffer = new ValueList<DeliveredChange>(fromBuffer) };
            }
        }
    }

    /// <summary>
    /// K-4, I-9 (decision 147): a refusal of a request for changes or for chunk sets is recorded as one of the handshake is, and is the step's result; null where the answer is no
    /// refusal. I-10: an instance that has gone back records none, and finds the peer out of reach.
    /// </summary>
    private async Task<ExchangeResult?> TakeRefusal(IPeerChannel responder, JsonObject answer) =>
        SiteLogic.IsRefusal(answer)
            ? await Transact(l => l.HasGoneBack ? ExchangeResult.Unreachable : l.TakeRefusal(PeerSite(responder.Peer), answer), rollsBackWhen: r => r == ExchangeResult.Unreachable)
            : null;

    /// <summary>
    /// I-9, I-10 (decision 147): what a pull whose handshake was completed answers, its last step having come to <paramref name="result"/>, by how the instance stands when it ends. "Whether the instance has gone back is
    /// asked first": the pull in which that was found says so, and any other finds the peer out of reach, whatever was completed before. At a restore or a seed load stopped at pruned
    /// history the pull "answers as completed, whatever was not asked for, was dropped or got no answer"; a refusal that the peer gives is its answer.
    /// </summary>
    private ExchangeResult AsTheInstanceStands(ExchangeResult result) => Observe(l =>
        l.HasGoneBack ? (result == ExchangeResult.GoneBack ? result : ExchangeResult.Unreachable)
        : l.StoppedAtPrunedHistory && result == ExchangeResult.Unreachable ? ExchangeResult.Completed
        : result);

    /// <summary>
    /// G-8: the last step of an exchange. I-9, I-10: an instance that takes part in none by then, stopped by the handshake of this very pull or since, asks for no chunk set, and the
    /// step answers as with a peer out of reach. One that stops between its request and the answer "applies and records nothing" of it: no chunks, no set that waited for them, and
    /// not that the peer lacks them. That is judged in the transaction that would record it. The result is what the step came to by itself (decision 147).
    /// </summary>
    public async Task<ChunkSetOutcome> PullChunkSets(IPeerChannel responder)
    {
        static ChunkSetOutcome Nothing(ExchangeResult result) => new(ValueList<EntityRef>.Empty) { Result = result };
        if (Observe(l => l.TakesPartInNoExchange))
        {
            return Nothing(ExchangeResult.Unreachable);
        }

        var wanted = Observe(l => l.Store.Want.OrderBy(w => w).ToList());
        if (wanted.Count == 0)
        {
            return Nothing(ExchangeResult.Completed);
        }

        var request = Observe(l => l.Request("Chunks"));
        request["Want"] = new JsonArray([.. wanted.Select(w => (JsonNode?)w.Value.ToString("D"))]);
        var answer = await responder.Send(Wire.Message(request));
        if (answer is not null && await TakeRefusal(responder, Wire.Read(answer)) is { } refused)
        {
            return Nothing(refused);
        }

        if (answer is null || Wire.Read(answer) is not { } json || (string)json["Result"]! != "Ok")
        {
            return Nothing(ExchangeResult.Unreachable);
        }

        return await Transact(
            l => l.TakesPartInNoExchange ? Nothing(ExchangeResult.Unreachable) : l.ObtainChunks(json, wanted),
            rollsBackWhen: o => o.Result == ExchangeResult.Unreachable);
    }

    public async Task<DeliveryReport> PullEverything(IPeerChannel responder)
    {
        var handshake = await OpenPull(responder);
        var delivered = new List<DeliveredChange>();
        var fromBuffer = new List<DeliveredChange>(handshake.FromBuffer);
        var obtained = ValueList<EntityRef>.Empty;
        DeliveryReport Report(ExchangeResult result) =>
            new(context.Instance, responder.Peer, result, new ValueList<DeliveredChange>(delivered))
            {
                FromBuffer = new ValueList<DeliveredChange>(fromBuffer),
                ChunkSetsObtained = obtained,
                ResponderFenced = handshake.ResponderFenced,
                PullerFenced = handshake.PullerFenced,
            };

        async Task<DeliveryReport> Ends(ExchangeResult result)
        {
            // I-9 (decision 147): the pull answers by how the instance stands when it ends, which is a read of its own, after whatever the last step committed: another exchange
            // may come between the two, whichever step was the last and whether or not a chunk set was wanted.
            await context.Interleaving.Yield();
            return Report(AsTheInstanceStands(result));
        }

        if (handshake.Result != ExchangeResult.Completed)
        {
            // I-9 (decision 149): "A pull whose handshake is refused, by the peer or by the instance itself for the rule version (P-9), ends with that refusal, which is its answer: what
            // stops the instance afterwards comes after the pull." So nothing comes between. The handshake itself finds the peer out of reach where the instance had gone back before.
            return Report(handshake.Result);
        }

        foreach (var extent in handshake.Streams)
        {
            var reached = extent.After;
            while (reached < extent.Through)
            {
                var outcome = await PullChanges(responder, new StreamFetch(extent.Stream, extent.Through));
                if (outcome.Result != ExchangeResult.Completed)
                {
                    return await Ends(outcome.Result);
                }

                delivered.AddRange(outcome.Delivered);
                fromBuffer.AddRange(outcome.FromBuffer);
                var highest = outcome.Delivered.Where(d => d.Change.Coordinates.Stream == extent.Stream)
                    .Select(d => d.Change.Coordinates.Sequence).DefaultIfEmpty(Sequence.Zero).Max();
                if (highest <= reached)
                {
                    break;
                }

                reached = highest;
            }
        }

        var chunks = await PullChunkSets(responder);
        fromBuffer.AddRange(chunks.FromBuffer);
        obtained = chunks.Obtained;
        return await Ends(chunks.Result);
    }

    // ---- Responder side and forged deliveries ------------------------------------------------------------------

    public async Task<ExchangeMessage> Respond(SiteId caller, ExchangeMessage request)
    {
        var json = Wire.Read(request);
        var kind = (string)json["Kind"]!;
        // K-2, decisions 52 (106) and 58: answering a pull records something and stores the counter; serving batches and chunk sets are reads. Decision 59 (n150, c43): a
        // refusal as not registered or as deregistered is given from a read and records nothing, so it stores nothing; a refusal by rule version records the peer's versions.
        if (Observe(l => l.HasGoneBack))
        {
            return Wire.Message(new JsonObject { ["Result"] = SiteLogic.OutOfExchange }); // I-10: it takes part in no exchange, and records nothing.
        }

        var answer = kind == "Pull"
            ? await Transact(l => l.Respond(caller, json), storesWhen: a => (string?)a["Result"] is not ("NotRegistered" or "Deregistered"))
            : Observe(l => l.Respond(caller, json));
        if (kind == "Changes" && (string?)answer["Result"] == SiteLogic.HoldsAnother && Payload.ParseStream((string)json["Stream"]!) is var asked
            && Observe(l => asked.Site == l.Site && l.KnownAsOlder(caller, SiteLogic.ReadBy(json), [])))
        {
            // I-10 (decision 98): an older instance of the peer asked a stream of this site from a change other than the one held there. Serving is a read; the alert is
            // recorded by a transaction of its own.
            await Transact(l =>
            {
                l.NoteParted(caller, asked, new Sequence((long)json["After"]!));
                return 0;
            });
        }

        if (kind != "Pull" && (string?)answer["Result"] == SiteLogic.OutOfExchange)
        {
            // I-10: a request for changes of this site's own stream showed that it has gone back. Serving is a read; the stop is committed by a transaction of its own.
            await Transact(l =>
            {
                l.StopGoneBack(caller);
                return 0;
            });
        }

        return Wire.Message(answer);
    }

    public Task<BatchOutcome> ReceiveForged(ChangeEnvelope original, Forgery forgery) =>
        Observe(l => l.TakesPartInNoExchange)
            ? Task.FromResult(new BatchOutcome(ExchangeResult.Unreachable, ValueList<DeliveredChange>.Empty)) // decision 52 (105), decision 53 (118), M18: an instance that has adopted no incarnation takes part in no exchange, a forged delivery included.
            : Transact(l => l.ReceiveForged(original, forgery));

    /// <summary>
    /// The three faults a test puts into this instance. None is a transaction of the site: no counter is stored, no clock is looked at, and nothing interleaves with it.
    /// </summary>
    public Task ForgeInLog(ChangeRef change, ChangeEnvelope original, Forgery forgery) => Put(l => l.ForgeInLog(change, original, forgery));

    public Task ForgeHeldChunks(EntityRef generation, ValueList<ChunkContent> chunks) => Put(l => l.ForgeHeldChunks(generation, chunks));

    public Task ForgeServedChunks(EntityRef generation, ValueList<ChunkContent> chunks) => Put(l => l.ForgeServedChunks(generation, chunks));

    private Task Put(Action<SiteLogic> fault)
    {
        fault(new SiteLogic(context, _store));
        return Task.CompletedTask;
    }

    // ---- Restore and seed -----------------------------------------------------------------------------------------

    /// <summary>
    /// I-6: the read-only incarnation call, which records nothing at the peer; a refusal as not registered, or a peer out of reach, is a peer it cannot reach. Which of the two it
    /// was, <c>Unreached</c> says (K-4, decision 143); it is null where the peer answered or refused the call as deregistered, and where none was made.
    /// </summary>
    private async Task<(PeerAnswer? Answer, bool Deregistered, ExchangeResult? Unreached)> CallIncarnations(IPeerChannel peer)
    {
        // K-4, I-6: a load asks nothing of a peer its loaded rows hold deregistered: for the load that site is not a peer.
        if (Observe(l => l.Store.Peers.TryGetValue(PeerSite(peer.Peer), out var held) && held.Status == PeerStatus.Deregistered))
        {
            return (null, false, null);
        }

        var answer = await peer.Send(Wire.Message(Observe(l => l.Request("Incarnations"))));
        if (answer is null || Wire.Read(answer) is not { } json || (string)json["Result"]! != "Ok")
        {
            return (answer is null ? null : (string?)Wire.Read(answer)["Result"]) switch
            {
                "Deregistered" => (null, true, null),
                "NotRegistered" => (null, false, ExchangeResult.NotRegistered),
                _ => (null, false, ExchangeResult.Unreachable), // no answer, or that of an instance that takes part in no exchange, which is none (I-10).
            };
        }

        return (new PeerAnswer(
            [.. ((JsonArray)json["Incs"]!).Select(n => IncarnationEntry.FromJson(n!))],
            new DateTimeOffset((long)json["Wall"]!, TimeSpan.Zero),
            PeerSite(peer.Peer))
        { By = SiteLogic.ReadBy(json) }, false, null);
    }

    public async Task<RestoreReport> RestoreBackup(RestoreBackup restore, IPeerChannel peer)
    {
        StartService();
        Observe(l =>
        {
            l.SetBuild(context.Build); // a build is set for a site: the instance restored for it runs the build last set for it, and what the site does to what waits follows it (D-9, decision 74).
            return 0;
        });
        var (answer, deregistered, _) = await CallIncarnations(peer); // I-6: a restore merges its peer's incarnations and HLCs first whenever the peer can be reached, an isolated one included.
        _pointedAt = peer;
        return await Transact(l => l.PointedAt(PeerSite(peer.Peer)).Restore(restore, answer, deregistered)); // K-2 (decision 132): the load stores, whatever becomes of its adoption.
    }

    public async Task<RestoreReport> EnableReplication(EnableReplication enable, IPeerChannel peer)
    {
        // I-10 (decision 97): an instance that has gone back answers for that before any other reason. K-2 (decision 164): "Whether the instance is open isolated is asked before the call: an enabling
        // at one that is not is refused there, as invalid or for where its restore has stopped: it asks the peer nothing, so that it meets no refusal, and records and stores nothing."
        if (Observe(l => l.Store.Mode != SiteMode.OpenIsolated))
        {
            return Observe(l => l.EnableReplication(null));
        }

        var (answer, deregistered, unreached) = await CallIncarnations(peer);
        _pointedAt = peer;

        // K-2: an enabling refused at pruned history, or because the answer to its call shows that the instance has gone back, records that and stores the counter, each time it is
        // refused so. "An enabling that is refused for anything else, or that cannot reach its peer, records nothing and stores nothing; a refusal as deregistered is recorded as
        // K-4 says." I-10: one that finds the instance gone back by then, by another enabling beside it, records nothing of its answer, a refusal included.
        // Decision 165: nor does one that finds that another enabling has taken the instance out of open isolated, whatever it reports: where the restore has stopped at pruned history meanwhile it
        // reports that without a refusal, and that step alone does not tell it from an enabling which finds the pruned history itself.
        var recordsTheRefusal = false;
        var (stopped, takenOut) = (false, false);
        var report = await Transact(
            l =>
            {
                (stopped, takenOut) = (l.HasGoneBack, l.Store.Mode != SiteMode.OpenIsolated);

                // K-4 (decision 162): "recorded whichever instance of the peer gives it, at an enabling as at any other call or exchange, also where another enabling has taken the site out of
                // open isolated since the call was made". The exceptions are those of every refusal: an instance that has gone back, and a peer that this site has deregistered by then.
                recordsTheRefusal = deregistered && !l.HasDeregistered(PeerSite(peer.Peer));
                if (recordsTheRefusal)
                {
                    l.RefusedAsDeregisteredBy(PeerSite(peer.Peer));
                }

                return l.PointedAt(PeerSite(peer.Peer)).EnableReplication(answer);
            },
            rollsBackWhen: r => stopped || !(recordsTheRefusal || r.Step == RestoreStep.GoneBack || (!takenOut && r.Refusal is null && r.Step is RestoreStep.Adopted or RestoreStep.PrunedHistory)));

        // K-4 (decision 143): one whose peer is out of reach and one whose peer refuses it as not registered leave the instance alike, open isolated, and no alert tells them apart. Nor
        // does one from an enabling that only an older instance of the peer answered, which the report says itself (decision 146).
        return report is { Step: RestoreStep.OpenIsolated, Refusal: null, PeerCall: null } ? report with { PeerCall = unreached } : report;
    }

    /// <summary>
    /// The instance's link to its peer, which a completion uses to ask the peer while the mark is pending (I-6, K-4, decision 72) or again where the adoption was refused
    /// (decision 61). The contract on CompleteRestore (M39): it reaches the instance of the peer site that last answered a pull of this instance with any result but
    /// unreachable, a refusal included; until one has, the one the restore, the seed or the enabling was given. It lasts for the life of the instance (this host).
    /// </summary>
    private IPeerChannel? _pointedAt;

    /// <summary>
    /// Step 5. I-6, K-4 (decision 72, M38): while the mark is pending the completion asks the peer over the instance's link, whether or not the site holds a row for it,
    /// and the restore takes its mark from that answer alone, unless an instance gave it that the site knows to be an older one of the peer (decision 146). An exchange gives no mark.
    /// </summary>
    public async Task<RestoreReport> CompleteRestore()
    {
        if (Observe(l => l.StoppedAtPrunedHistory || l.HasGoneBack))
        {
            return Observe(l => l.CompleteRestore()); // K-2: "One that only answers that the restore has stopped so already records nothing and stores nothing."
        }

        // K-2 (decision 146): "the completion of a restore at an instance that is already open when the completion begins: it has nothing to complete, answers that the instance is
        // open, and records nothing", nor stores the running-time counter, so its transaction is discarded. "One that began before, and whose call is answered after another attempt
        // has opened the instance, records what the answer brings", and stores the counter, as any other completion does, whatever it answers: one of an instance that has adopted, the
        // one at which the restore stops, gone back or at pruned history, and one that finds the instance retired among them; and an attempt at adoption, which records why it was
        // refused (decision 132).
        var (alreadyOpen, mayAsk, foundAMark) = Observe(l => l.Store.Mode != SiteMode.Maintenance
            ? (true, false, false)
            : l.Store.AdoptionRefused
                ? (false, l.Store.PendingAdoption is not null, false) // decision 61: a load whose adoption was refused asks its peer again at each completion, before it attempts the adoption again.
                : (false, l.MarkPending && l.Store.RestorePeer is not null, !l.MarkPending));
        var (answer, deregistered, asked) = ((PeerAnswer?)null, false, false);
        if (mayAsk && _pointedAt is { } link)
        {
            (answer, deregistered, _) = await CallIncarnations(link);
            asked = true;
        }

        return await Transact(l => l.CompleteRestore(answer, deregistered, asked, foundAMark), rollsBackWhen: _ => alreadyOpen);
    }

    public Task<SeedFile> ExportSeed() => Task.FromResult(Observe(l => l.ExportSeed().ToFile()));

    public async Task<RestoreReport> LoadSeed(SeedFile seed, IPeerChannel peer)
    {
        StartService();
        var payload = SeedPayload.FromFile(seed);
        var (answer, deregistered, _) = await CallIncarnations(peer);
        _pointedAt = peer; // decision 61: a load whose adoption is refused asks its exporter again at each completion.
        return await Transact(l => l.LoadSeed(payload, answer, deregistered)); // K-2 (decision 132): the load stores, whatever becomes of its adoption.
    }

    // ---- Observations ----------------------------------------------------------------------------------------------

    public Task<ReplicatedState> State() => Task.FromResult(Observe(l =>
    {
        var rows = l.Rows();
        return new ReplicatedState(rows, Projections.Of(rows));
    }));

    public Task<ProjectionState> RecomputedProjections() => Task.FromResult(Observe(l => Projections.Of(l.Rows())));

    public Task<DerivedDataState> Derived() => Task.FromResult(Observe(l => l.Derived()));

    public Task<ReplicationState> Replication() => Task.FromResult(Observe(l => l.Replication(_store.Running)));

    public Task<ChangeLogState> Log() => Task.FromResult(Observe(l => l.Log()));

    public Task<SiteReport> Report() => Task.FromResult(Observe(l => l.Report()));

    public Task<ValueList<RowRemoval>> Removals() => Task.FromResult(Observe(l => l.Removals()));

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
