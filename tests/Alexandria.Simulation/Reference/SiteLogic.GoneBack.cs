using System.Globalization;
using System.Text.Json.Nodes;

namespace Alexandria.Simulation.Reference;

// I-10, a site that has gone back: the comparison of what a peer reports of the streams of this
// instance's own site with its own log, and the stop for good. I-3: no transaction commits a fence
// below the received cursor beside it.

internal sealed partial class SiteLogic
{
    /// <summary>
    /// I-10: what an instance <paramref name="by"/> of <paramref name="peer"/> reports of how far it has received the streams of this instance's own site shows that the
    /// instance has gone back: the peer has received more of the stream the instance writes under than the instance has written, or the instance holds another change at
    /// the sequence reported. Nothing is concluded of a stream of another site, from a report with no identifier, or where the instance holds no change at the sequence
    /// reported, neither a row nor the stream's log start (K-1). Of a stream of this site that the instance does not write under, only the peer's current incarnation shows it (decision 97). It is read against the log
    /// as it stands now, which is after the report arrived and before anything else of the exchange is merged: the callers make it first. <paramref name="loaded"/>: the
    /// instance is a load that has not adopted, which writes under none, so that only another change at one sequence shows it (C-133).
    /// </summary>
    public bool ShowsGoneBack(SiteId peer, IncarnationId? by, IReadOnlyCollection<IncarnationEntry> reported, bool loaded = false)
    {
        var heard = IsCurrentOnceMerged(peer, by, reported);
        return reported.Any(entry => PassedBy(entry.Stream, entry.Head, entry.Id, heard, loaded));
    }

    /// <summary>
    /// I-10: one report of how far a peer has received <paramref name="stream"/>: <paramref name="position"/> with the identifier of the change there. The same reading
    /// judges a request for changes, which names the change the puller holds where it asks from. <paramref name="heard"/>: the reporter is the peer's current incarnation
    /// as this site knows it once the report is merged; without that nothing is concluded of a stream the instance does not write under.
    /// </summary>
    public bool PassedBy(OriginStream stream, Sequence position, ChangeId? id, bool heard, bool loaded = false) =>
        Differs(stream, position, id, loaded) && (heard || WritesUnder(stream, loaded));

    /// <summary>
    /// I-10: what is said of <paramref name="stream"/>, a stream of this site, at <paramref name="position"/> differs from this instance's log, whoever says it: more than
    /// it has written of the stream it writes under, or another change than the one it holds there. Told so by an older instance of the peer, of a stream it does not
    /// write under, the instance goes on, and neither serves the other anything of that stream (decision 97).
    /// </summary>
    public bool Differs(OriginStream stream, Sequence position, ChangeId? id, bool loaded = false)
    {
        if (stream.Site != Site || position <= Sequence.Zero)
        {
            return false;
        }

        if (WritesUnder(stream, loaded) && position.Value > Store.OwnSequence)
        {
            return true; // the peer has received more of the stream this instance writes under than it has written.
        }

        return id is { } named && HeldAt(stream, position) is { } held && held != named;
    }

    /// <summary>I-10: the stream this instance writes under; a load that has adopted nothing writes under none.</summary>
    public bool WritesUnder(OriginStream stream, bool loaded = false) => !loaded && !AdoptedNone && stream == CurrentStream;

    /// <summary>
    /// I-10 (decision 97): whether <paramref name="by"/> is the current incarnation of <paramref name="peer"/> as this site knows it once <paramref name="reported"/> is
    /// merged (I-5). It is judged before anything is merged, as if it were: the retired map with what the report retires, then the stored candidate and the report's
    /// own. A site that holds no row for the peer merges nothing of it, knows no incarnation of it (I-5), and so hears none; nor is a word that names no incarnation heard.
    /// </summary>
    public bool IsCurrentOnceMerged(SiteId peer, IncarnationId? by, IReadOnlyCollection<IncarnationEntry> reported)
    {
        if (by is not { } reporter || peer == Site || !KnowsIncarnationsOf(peer))
        {
            return false;
        }

        var retired = Store.Retired.Keys.Concat(reported.Where(e => e.Fence is not null).Select(e => e.Incarnation)).ToHashSet();
        var candidates = new List<(IncarnationId Incarnation, Hlc Hlc)>();
        if (Store.CurrentIncarnations.TryGetValue(peer, out var stored))
        {
            candidates.Add(stored);
        }

        candidates.AddRange(reported.Where(e => e.IsCurrent && e.Site == peer && e.Hlc is not null).Select(e => (e.Incarnation, e.Hlc!.Value)));
        var remaining = candidates.Where(c => !retired.Contains(c.Incarnation)).Distinct().OrderBy(c => c.Hlc).ThenBy(c => c.Incarnation).ToList();
        return remaining.Count != 0 && remaining[^1].Incarnation == reporter;
    }

    /// <summary>
    /// I-10 (decision 98): what <paramref name="by"/> reports of the streams of this site, made after the comparison found nothing. From the peer's current incarnation, as
    /// this site knows it once the report is merged, it is the report that lets the instance ask an older instance of the peer, and lets a restore that rejoins open.
    /// From an instance this site knows to be an older one, a stream of this site that the instance does not write under, reported in an exchange with another change
    /// than the one it holds there, has parted, and the instance goes on: that is noted for the alert. From an instance of a site whose row it does not hold, nothing.
    /// </summary>
    public void NoteReport(SiteId peer, IncarnationId? by, IReadOnlyCollection<IncarnationEntry> report, bool inExchange = true)
    {
        // Decision 104: the streams whose incarnation the peer does not know are read by the alert of a parted stream, for what an older instance holds above the fence, and for
        // another change at one sequence, which needs no report of the peer's current incarnation (C-164). Decision 154: "from the peer's current incarnation it is that
        // incarnation's last report of the stream" all the same, for what may be asked of an older instance and for the alert of what this site lacks.
        var reported = Known(report);
        Store.LastReportByOlder = IsOlderToARestore(peer, by, reported);
        if (IsCurrentOnceMerged(peer, by, reported))
        {
            Store.CurrentPeerReport = report.Where(e => e.Site == Site).ToDictionary(e => e.Stream, e => e.Head);
            Store.CurrentPeerUnknown = [.. report.Where(e => e.Site == Site && SaysNothingOfItsIncarnation(e)).Select(e => e.Stream)];
            Store.CurrentPeerReportBy = (peer, by!.Value);
            Store.CurrentPeerWaiting = [.. report.SelectMany(e => e.Waiting.Select(w => (e.Stream, w.Sequence, w.Id)))]; // I-7 (decision 106): of whatever stream.
            return;
        }

        var older = inExchange && KnownAsOlder(peer, by, reported);
        foreach (var entry in report.Where(e => older && !WritesUnder(e.Stream) && Differs(e.Stream, e.Head, e.Id)))
        {
            NoteParted(peer, entry.Stream, entry.Head);
        }

        // I-10 (decision 104, seed 102547): the same alert for what an older instance alone has received and cannot offer: where it shows, on either side of an
        // exchange, that it has received more of a retired stream of this site than the fence this instance holds once that exchange is merged. Nothing above the fence
        // is admitted (I-2), and the alert names the first sequence above it. An older instance that knows the incarnation as retired reports its own raised fence
        // (I-3), which this merge takes, so nothing is left above and the changes are taken as before. It is not raised before the peer's current incarnation has
        // reported since the load, since the fence may still rise with that report; a showing made before it is not kept.
        if (older && ReportOfThePeersCurrentOnceMerged(peer, reported) is not null)
        {
            // Only of a stream whose incarnation the older instance does not know: one that knows it learns in this exchange that it is retired and raises its own fence.
            foreach (var entry in report.Where(e => SaysNothingOfItsIncarnation(e) && e.Site == Site && !WritesUnder(e.Stream)))
            {
                if (FenceOnceMerged(entry.Stream, reported) is { } fence && entry.Head > fence)
                {
                    NoteParted(peer, entry.Stream, new Sequence(fence.Value + 1));
                }
            }
        }
    }

    /// <summary>
    /// I-3, I-5 (decision 104): the fence this site holds for <paramref name="stream"/> once <paramref name="reported"/> is merged, as <see cref="Learn"/> merges it: the
    /// maximum of the fence held, every fence the report gives for that incarnation, and what this site has received of it; null where the stream is retired neither here
    /// nor in the report.
    /// </summary>
    private Sequence? FenceOnceMerged(OriginStream stream, IReadOnlyCollection<IncarnationEntry> reported)
    {
        var fences = reported.Where(e => e.Stream == stream && e.Fence is not null).Select(e => e.Fence!.Value.Value).ToList();
        if (Store.Retired.TryGetValue(stream.Incarnation, out var held))
        {
            fences.Add(held.Fence.Value);
        }

        return fences.Count == 0 ? null : new Sequence(Math.Max(fences.Max(), Received(stream).Value));
    }

    /// <summary>
    /// I-10 (decisions 99 and 104): the report of <paramref name="peer"/>'s current incarnation that counts as an exchange with an older instance is judged: one given
    /// since the load, by the incarnation that is still the peer's current one once <paramref name="reported"/> is merged; null otherwise.
    /// </summary>
    private Dictionary<OriginStream, Sequence>? ReportOfThePeersCurrentOnceMerged(SiteId peer, IReadOnlyCollection<IncarnationEntry> reported) =>
        ReportOfThePeersCurrent is { } report && Store.CurrentPeerReportBy is { } from && from.Peer == peer && IsCurrentOnceMerged(peer, from.By, reported)
            ? report
            : null;

    /// <summary>
    /// I-7, I-10 (decision 104, seed 102571): the peer's current incarnation answered a request of this site's for <paramref name="stream"/>, a stream of the peer's own
    /// site, that it holds another change at the sequence asked from. The peer's part of the mark of that stream is nothing: what it reports is of another history, no
    /// exchange with it can bring what would follow this site's own rows, and the mark is what this site itself has received. It never falls below that, and the fall
    /// never raises it: where the site has received as much as the mark asks for, the mark stays. Only a restore or seed in its replay holds a mark; a mark still
    /// pending is taken later, from the answer to a completion's call, and falls with the next such answer.
    /// </summary>
    public bool MarkFallsToReceived(OriginStream stream) =>
        Store.Mode == SiteMode.Maintenance && !Store.AdoptionRefused && !MarkPending && (Store.RestoreStep is RestoreStep.Adopted or RestoreStep.Replaying)
        && Store.HighWaterMark.TryGetValue(stream, out var mark) && Received(stream) < mark;

    /// <summary>I-7 (decision 104): lets the mark of <paramref name="stream"/> fall to what this site has received of it, as <see cref="MarkFallsToReceived"/> says.</summary>
    public void LetMarkFallToReceived(OriginStream stream)
    {
        if (MarkFallsToReceived(stream))
        {
            Store.HighWaterMark[stream] = Received(stream);
        }
    }

    /// <summary>
    /// I-6, I-10 (decision 98): <paramref name="by"/> is an instance this site knows to be an older one of <paramref name="peer"/>: it holds the peer's row (I-5), and
    /// the instance is not the peer's current incarnation once <paramref name="reported"/> is merged. An instance of a site whose row it does not hold is not known as
    /// either.
    /// </summary>
    public bool KnownAsOlder(SiteId peer, IncarnationId? by, IReadOnlyCollection<IncarnationEntry> reported) =>
        by is not null && peer != Site && KnowsIncarnationsOf(peer) && !IsCurrentOnceMerged(peer, by, reported);

    /// <summary>
    /// I-7, I-6, K-1 (decision 148): whether <paramref name="by"/> is an older instance of <paramref name="peer"/> for the pruned-history check of a restore and for whether its peer is out of
    /// reach, and for nothing else. A restore that holds no row of the peer's site "knows it by the reports that the site has kept and that instance's answer, merged in their order (I-5), where
    /// they show its incarnation retired or another that wins over it". Where nothing shows that, the one that answers is all the site knows of the peer. A seed knows none so, nor does the
    /// check of an enabling.
    /// </summary>
    private bool IsOlderToARestore(SiteId peer, IncarnationId? by, IReadOnlyCollection<IncarnationEntry> reported)
    {
        if (by is not { } reporter || peer == Site || Store.SeededFrom is not null || KnowsIncarnationsOf(peer))
        {
            return KnownAsOlder(peer, by, reported);
        }

        var retired = new HashSet<IncarnationId>();
        (IncarnationId Incarnation, Hlc Hlc)? current = null;
        foreach (var report in Store.KeptReports.Where(r => r.Of == peer).Select(r => r.Entries).Append([.. reported.Where(e => e.Site == peer)]))
        {
            // I-5, as Learn merges one report: what it retires is no candidate; the highest that remains is current, and every other is retired.
            retired.UnionWith(report.Where(e => e.Fence is not null).Select(e => e.Incarnation));
            var remaining = report.Where(e => e.IsCurrent && e.Hlc is not null).Select(e => (e.Incarnation, e.Hlc!.Value)).Concat(current is { } stored ? [stored] : [])
                .Where(c => !retired.Contains(c.Incarnation)).Distinct().OrderBy(c => c.Item2).ThenBy(c => c.Incarnation).ToList();
            retired.UnionWith(remaining.SkipLast(1).Select(c => c.Incarnation));
            current = remaining.Count == 0 ? null : remaining[^1];
        }

        return retired.Contains(reporter) || (current is { } wins && wins.Incarnation != reporter);
    }

    /// <summary>I-10 (decision 98): the answer to an incarnation call, which counts as a report of the peer's current incarnation as one in an exchange does.</summary>
    public void NoteReport(PeerAnswer? answer)
    {
        if (answer is not null)
        {
            NoteReport(answer.Peer, answer.By, answer.Report, inExchange: false);
        }
    }

    /// <summary>
    /// I-10 (decision 98): of a stream of its own site that it does not write under, an instance asks an instance it knows to be an older one of the peer for nothing
    /// until the peer's current incarnation has reported to it since its load, and while it has received less of the stream than that incarnation last reported.
    /// </summary>
    public bool MayAskAnOlderInstance(OriginStream stream) =>
        ReportOfThePeersCurrent is { } report && Received(stream) >= (report.TryGetValue(stream, out var head) ? head : Sequence.Zero);

    /// <summary>
    /// I-10 (decision 98): whether this instance, as it stands now, asks <paramref name="by"/>, an instance of <paramref name="peer"/>, for nothing of
    /// <paramref name="stream"/> and admits nothing of it from that instance: a stream of its own site that it does not write under, from an instance it knows to be an
    /// older one of the peer, while <see cref="MayAskAnOlderInstance"/> does not hold. What the site knows of the peer can change while a pull is under way: the pull
    /// itself may bring the peer's row, and with it what the handshake said of the peer's incarnations (I-5). So it is judged at each request of an exchange and in each
    /// transaction that admits what came, and not at the handshake alone.
    /// </summary>
    public bool TakesNothingFrom(SiteId peer, IncarnationId? by, OriginStream stream) =>
        stream.Site == Site && !WritesUnder(stream) && KnownAsOlder(peer, by, []) && !MayAskAnOlderInstance(stream);

    /// <summary>
    /// I-10 (decision 154): the streams of this site that it does not write under, of which the peer's current incarnation last reported more than this site has received without knowing the
    /// stream's incarnation, each at the first sequence that this site lacks: the peer offers it nothing of them. Nothing where the site has deregistered that peer: "while a site is
    /// deregistered nothing it reported is read" (K-4).
    /// </summary>
    private IEnumerable<(SiteId Peer, OriginStream Stream, Sequence First)> OwnChangesLacked() =>
        ReportOfThePeersCurrent is { } report && Store.CurrentPeerReportBy is { } from && !HasDeregistered(from.Peer)
            ? Store.CurrentPeerUnknown.Where(s => !WritesUnder(s) && Received(s) < report[s]).OrderBy(s => s.Incarnation, IdentifierOrder.Incarnations)
                .Select(s => (from.Peer, s, new Sequence(Received(s).Value + 1)))
            : [];

    /// <summary>I-10 (decision 99): the report kept, while the incarnation that gave it is still the peer's current one: a newer one has to report for itself.</summary>
    private Dictionary<OriginStream, Sequence>? ReportOfThePeersCurrent =>
        Store.CurrentPeerReportBy is { } from && Store.CurrentIncarnations.TryGetValue(from.Peer, out var current) && current.Incarnation == from.By
            ? Store.CurrentPeerReport
            : null;

    /// <summary>
    /// I-10 (decision 98): an older instance of <paramref name="peer"/> told this instance in an exchange of a change other than the one it holds at
    /// <paramref name="sequence"/> of <paramref name="stream"/>, a stream of its own site that it does not write under. The alert names the peer, the stream and the
    /// lowest sequence told; it stands for good.
    /// </summary>
    public void NoteParted(SiteId peer, OriginStream stream, Sequence sequence)
    {
        if (!Store.Parted.TryGetValue(stream, out var told) || told.Sequence > sequence)
        {
            Store.Parted[stream] = (peer, sequence);
        }
    }

    /// <summary>
    /// I-10: a responder says that it holds another change at the sequence this instance asked from: true where the responder holds a row there, not forged, whose
    /// identifier is not the one the request named. Only for a stream of the requesting site; nothing is concluded without an identifier or without a row.
    /// </summary>
    public bool HoldsAnotherAt(OriginStream stream, Sequence position, ChangeId? id) =>
        position > Sequence.Zero && id is { } named && HeldAt(stream, position) is { } held && held != named;

    /// <summary>
    /// I-10: the answer that serves nothing of a stream and says so. It names the incarnation that gives it, since a puller hears it of a stream it does not write under
    /// only from the peer's current incarnation (decision 97).
    /// </summary>
    private JsonObject HoldsAnotherAnswer() => new()
    {
        ["Result"] = HoldsAnother,
        ["By"] = Store.Incarnation?.Value.ToString("D", CultureInfo.InvariantCulture),
    };

    /// <summary>The incarnation a message names as its sender's, if it names one.</summary>
    public static IncarnationId? ReadBy(JsonObject message) =>
        message["By"] is { } named ? new IncarnationId(Guid.Parse((string)named!, CultureInfo.InvariantCulture)) : null;

    /// <summary>
    /// I-10: the instance has gone back and stops for good: it refuses every write as read-only (not adopted first, where it adopted nothing), takes part in no exchange,
    /// purges and prunes nothing, and raises an alert that names <paramref name="peer"/>. It tells the peer nothing, and its incarnation is not retired by this. A restore
    /// that stops for it shows its own step: before its adoption (<paramref name="beforeAdoption"/>, decision 94) it has adopted nothing, and in its replay it has.
    /// K-4 (decision 143): it ends its alert of a refusal, as not registered or as deregistered, as it stops, whichever instance of the peer showed it and whichever side
    /// asked: a registration no longer helps this instance, and no answer will come that could end it. The fence of a refusal as deregistered stands.
    /// </summary>
    public void StopGoneBack(SiteId peer, bool beforeAdoption = false)
    {
        var restoring = beforeAdoption || Store.Mode == SiteMode.Maintenance;
        Store.StoppedUnopened = HasGoneBack ? Store.StoppedUnopened : restoring;
        if (beforeAdoption)
        {
            Store.NotAdopted = true; // I-9: it adopts nothing, and refuses writes as not adopted, before any other refusal.
            Store.AdoptionRefused = false;
            Store.PendingAdoption = null;
        }

        Store.Mode = SiteMode.GoneBack;
        Store.GoneBackFrom ??= peer;
        Store.LastAnswerDeregistered = false;
        foreach (var record in Store.Peers.Values)
        {
            record.RefusedAsNotRegistered = false;
        }

        if (restoring)
        {
            Store.RestoreStep = RestoreStep.GoneBack;
        }
    }

    /// <summary>
    /// I-10, decision 94: a load whose loaded rows the answer to the incarnation call shows have gone back stops before its adoption: it adopts nothing, refuses writes
    /// as not adopted, and reports its own step with that refusal and no incarnation.
    /// </summary>
    private RestoreReport StopGoneBackBeforeAdoption(SiteId peer)
    {
        StopGoneBack(peer, beforeAdoption: true);
        return new RestoreReport(Context.Instance, RestoreStep.GoneBack) { Refusal = new Refusal(RefusalKind.NotAdopted) };
    }

    /// <summary>I-10, decision 94: a restore that finds it after its adoption, in its replay, has adopted, and refuses writes as gone back.</summary>
    private RestoreReport StopGoneBackAfterAdoption(SiteId peer)
    {
        StopGoneBack(peer);
        Store.RestoreStep = RestoreStep.GoneBack;
        return new RestoreReport(Context.Instance, RestoreStep.GoneBack) { Incarnation = Store.Incarnation, Refusal = ReadOnlyRefusal(lookAgain: false) };
    }

    /// <summary>I-10: the instance has stopped for good because it has gone back.</summary>
    public bool HasGoneBack => Store.Mode == SiteMode.GoneBack;

    /// <summary>
    /// I-3 (decision 92): "No transaction commits a fence below the received sequence it commits beside it." Checked as the transaction commits. The model sets every fence
    /// from the received sequence as it stands in the transaction in hand (<see cref="Learn"/>, the adoption, a seed), so a fence found below it is a fault of the model,
    /// and is thrown, as a removal the model does not declare is (K-3).
    /// </summary>
    public void AssertNoFenceBelowItsCursor()
    {
        foreach (var (incarnation, (site, fence)) in Store.Retired)
        {
            var stream = new OriginStream(site, incarnation);
            if (Received(stream) > fence)
            {
                throw new InvalidOperationException($"I-3: a transaction at {Site} would commit the fence {fence} of {stream} below the received sequence {Received(stream)} beside it.");
            }
        }
    }

    /// <summary>K-4, K-1: the row of a peer registered for the first time here, which takes over what the site kept of where that peer serves its streams from.</summary>
    private PeerRecord RowOfANewPeer(SiteId peer)
    {
        Store.Unregistered.Remove(peer, out var kept);
        return new PeerRecord { Pruned = kept?.Pruned ?? [], PrunedBy = kept?.PrunedBy, PrunedByOlder = kept?.PrunedByOlder ?? [] };
    }

    /// <summary>
    /// K-4: the row of a peer registered again. It starts with no report, but for what an older instance of the peer said of the stream it writes under, also (decision 168) "in the report that the site
    /// has kept, where it was the peer's current one then and the site knows it by now as an older one". Decision 165: "A site that holds no row of the peer's site cannot tell whether the instance that
    /// reported last is such a one. Of that report it therefore keeps, in the same way, from where that instance serves the stream it writes under, where the site has not received every change below
    /// that". There it stays the word of the last report, which the next one replaces, "whichever instance gives it", and which the peer's row, if it comes before that, judges as any kept report
    /// (<see cref="DropWhatAnOlderInstanceReported"/>). On either side it is asked what the site has received, and not what it needs: a fence may rise later.
    /// </summary>
    private PeerRecord RowOfAPeerRegisteredAgain(SiteId peer, PeerRecord registered)
    {
        KeepWhatItsOlderGiverSaidOfItsOwnStream(registered, peer);
        var row = new PeerRecord { PrunedByOlder = registered.PrunedByOlder };
        if (!KnowsIncarnationsOf(peer) && registered.PrunedBy is { } giver
            && registered.Pruned.TryGetValue(new OriginStream(peer, giver), out var own) && HasNotReceivedAllBelow(new OriginStream(peer, giver), own.Low))
        {
            row.Pruned[new OriginStream(peer, giver)] = own;
            row.PrunedBy = giver;
        }

        return row;
    }

    /// <summary>
    /// K-4 (decisions 91 and 95): a restore that rejoined, an enabling after an isolated restore included, and could not register the peer it was pointed at in its
    /// adoption, its loaded rows holding no row for it, registers that peer at the peer's first answer (an exchange's or a completion's call's, from any instance of the
    /// peer; a refusal is none) at which the site may write: an enabled peer and the audit event any registration writes, in one transaction. Where the site may not
    /// write at that answer (a time awaiting corroboration, an exhausted counter, a fence, a site that has gone back) nothing is registered, and it waits for a later
    /// answer; until then it purges and prunes nothing by retention, and is not a site with no peer. Returns whether it registered one.
    /// </summary>
    public bool RegisterThePeerPointedAt(SiteId answered)
    {
        if (Store.PeerToRegister is not { } pointed || pointed != answered)
        {
            return false;
        }

        if (Store.Peers.ContainsKey(pointed))
        {
            Store.PeerToRegister = null;
            return false; // a row that says the peer is deregistered is a row, and is left as it is; so is one an operator registered meanwhile.
        }

        if (ReadOnlyRefusal(replayingMayWrite: true) is not null)
        {
            return false; // the registration is a write: it waits for an answer at which the site may write.
        }

        Store.PeerToRegister = null;
        Store.Peers[pointed] = RowOfANewPeer(pointed);
        var tx = new Transaction(this, Stamp(), new EntityRef(EntityKind.Principal, NewId())) { NoActor = true, PaysAcceptance = true }; // the site registers, not a principal.
        AddAudit(tx, AuditClass.Administrative, AuditActions.PeerChanged, new EntityRef(EntityKind.Site, new EntityId(pointed.Value)));
        return true;
    }
}
