namespace Alexandria.Simulation.Reference;

// I-10, a site that has gone back: the comparison of what a peer reports of the streams of this
// instance's own site with its own log, and the stop for good. I-3: no transaction commits a fence
// below the received cursor beside it.

internal sealed partial class SiteLogic
{
    /// <summary>
    /// I-10: what a peer reports of how far it has received the streams of this instance's own site shows that the instance has gone back: the peer has received more of
    /// the stream the instance writes under than the instance has written, or the instance holds another change at the sequence reported. Nothing is concluded of a stream
    /// of another site, from a report with no identifier, or where the instance holds no row at the sequence reported. It is read against the log as it stands now, which is
    /// after the report arrived and before anything else of the exchange is merged: the callers make it first. <paramref name="loaded"/>: the instance is a load that has
    /// not adopted, whose rows are compared by identifier alone, since a peer that holds more of a stream than a backup is no evidence (C-133).
    /// </summary>
    public bool ShowsGoneBack(IEnumerable<IncarnationEntry> reported, bool loaded = false) =>
        reported.Any(entry => PassedBy(entry.Stream, entry.Head, entry.Id, loaded));

    /// <summary>
    /// I-10: one report of how far a peer has received <paramref name="stream"/>: <paramref name="position"/> with the identifier of the change there. The same reading
    /// judges a request for changes, which names the change the puller holds where it asks from.
    /// </summary>
    public bool PassedBy(OriginStream stream, Sequence position, ChangeId? id, bool loaded = false)
    {
        if (stream.Site != Site || position <= Sequence.Zero)
        {
            return false;
        }

        if (!loaded && !AdoptedNone && stream == CurrentStream && position.Value > Store.OwnSequence)
        {
            return true; // the peer has received more of the stream this instance writes under than it has written.
        }

        return id is { } named && HeldAt(stream, position) is { } held && held != named;
    }

    /// <summary>
    /// I-10: a responder says that it holds another change at the sequence this instance asked from: true where the responder holds a row there, not forged, whose
    /// identifier is not the one the request named. Only for a stream of the requesting site; nothing is concluded without an identifier or without a row.
    /// </summary>
    public bool HoldsAnotherAt(OriginStream stream, Sequence position, ChangeId? id) =>
        position > Sequence.Zero && id is { } named && HeldAt(stream, position) is { } held && held != named;

    /// <summary>
    /// I-10: the instance has gone back and stops for good: it refuses every write as read-only (not adopted first, where it adopted nothing), takes part in no exchange,
    /// purges and prunes nothing, and raises an alert that names <paramref name="peer"/>. It tells the peer nothing, and its incarnation is not retired by this. A restore
    /// that stops for it shows its own step: before its adoption (<paramref name="beforeAdoption"/>, decision 94) it has adopted nothing, and in its replay it has.
    /// </summary>
    public void StopGoneBack(SiteId peer, bool beforeAdoption = false)
    {
        var restoring = beforeAdoption || Store.Mode == SiteMode.Maintenance;
        if (beforeAdoption)
        {
            Store.NotAdopted = true; // I-9: it adopts nothing, and refuses writes as not adopted, before any other refusal.
            Store.AdoptionRefused = false;
            Store.PendingAdoption = null;
        }

        Store.Mode = SiteMode.GoneBack;
        Store.GoneBackFrom ??= peer;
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
        Store.Peers[pointed] = new PeerRecord();
        var tx = new Transaction(this, Stamp(), new EntityRef(EntityKind.Principal, NewId())) { NoActor = true, PaysAcceptance = true }; // the site registers, not a principal.
        AddAudit(tx, AuditClass.Administrative, AuditActions.PeerChanged, new EntityRef(EntityKind.Site, new EntityId(pointed.Value)));
        return true;
    }
}
