using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;

namespace Alexandria.Replication.Apply;

/// <summary>
/// What a purge does to the change log and the buffer (X-5, X-7, X-8), in the transaction that
/// applies it, after its rule has merged it into the purge set and removed the entity's rows. Every
/// change row with the purged entity in its purge scope, the purge's own and every other purge
/// excepted (X-2), is replaced by its stub, so that sequences stay gap-free (T-1) and neither a peer
/// nor a seed is sent the content again; one that was buffered becomes a stub and leaves the buffer,
/// recorded as a no-op of a purged entity since it arrived whole, so that the applied watermark of
/// its stream is not held back (D-5). The payload of every message change with a citation of the
/// entity loses that citation's quoted text; and once the entity's purge row carries the expunged
/// flag, the payload of every message change with a prompt source that is the entity or belongs to
/// it is replaced by its redacted form, a buffered one included, so that the site serves, seeds and
/// applies the message redacted. A message change is any change of a message that carries a message's
/// payload, whatever its operation and whatever became of it: a second write that was rejected (R-5) stays
/// in the log and is served from it (decision 144). Each is judged by the sources and citations it names
/// itself, and keeps its disposition.
/// </summary>
internal static class PurgeLog
{
    /// <summary>
    /// Carries out X-5 and X-7 on the log and the buffer for <paramref name="purge"/>; returns the
    /// buffered changes that left. A message change waiting in the buffer as one <paramref name="build"/>
    /// cannot read (D-9) is not rewritten: its form is derived when it is judged again. Every other
    /// message change is, one already judged whether or not the build knows its type.
    /// </summary>
    public static async Task<IReadOnlyList<ReceivedChange>> Apply(ISiteWriter data, ChangeEnvelope purge, BuildProfile build, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(purge);
        var entity = purge.Entity;
        var left = new List<ReceivedChange>();
        foreach (var row in await data.ChangesInScope(entity, cancellationToken))
        {
            if (row.Operation == OperationKind.Purge)
            {
                continue;
            }

            var buffered = await data.BufferedEntry(row.Id, cancellationToken);
            if (row.IsStub && buffered is null)
            {
                continue;
            }

            var stub = row.AsStub();
            if (buffered is not null)
            {
                await data.Unbuffer(row.Id, cancellationToken);
                stub = stub.WithDisposition(ChangeDisposition.NoOpPurged);
                left.Add(new ReceivedChange(row.Id, row.Coordinates, row.Hlc, new ChangeType(row.EntityType, row.Operation))
                {
                    Disposition = ChangeDisposition.NoOpPurged,
                });
            }

            data.ReplaceChange(stub);
        }

        // Written before the messages are read: a change whose scope and payload both name the entity is a
        // stub by now, and is to stay one.
        await data.Flush(cancellationToken);

        // The flag as the purge row holds it now, after the rule merged this purge in: whichever
        // purge of the entity set it, its effects follow it (X-7).
        var expunged = (await data.Find<PurgedEntityRow>(entity.Id, cancellationToken))?.Expunged == true;
        foreach (var row in await data.MessageChangesNaming(entity, cancellationToken))
        {
            var change = row.ToEnvelope();
            if (!PurgeForms.Readable(build, change) && await data.BufferedEntry(row.Id, cancellationToken) is not null)
            {
                // Waiting as a change this build cannot read: its form is derived when it is
                // judged again by a build that can (D-9).
                continue;
            }

            if (PurgeForms.RewrittenPayload(change, entity, expunged) is { } rewritten)
            {
                data.ReplaceChange(row with { Payload = rewritten });
            }
        }

        await data.Flush(cancellationToken);
        return left;
    }
}

/// <summary>
/// The form a change of a message is stored in at a site, and judged from, whenever it arrives, whoever
/// writes it, whatever its operation and whatever becomes of it (decision 144); it goes by the sources and
/// citations the change names itself, and not by the message. Under X-7, a message with a prompt source whose purge row here carries the
/// expunged flag, or whose source's page or document does, is in the redacted form: no content and
/// no quoted text, everything else kept; and a change received already in the redacted form, as a
/// restored or seeded site receives one before the purge, is taken as it is and never undone. Under
/// X-5, a message whose citation's source, or the page or document the source belongs to, is in the
/// purge set here has that citation's quoted text blank. The form is decided under the exclusion,
/// with the purge set as it stands, so no purge commits between the decision and the write (X-2).
/// Only a build that can read the change decides its form: one it cannot read (D-9) is kept as it
/// came until it is judged again by a build that can, which derives its form then, from the purge
/// set as it stands then. A change whose form is decided is stored as this build writes its payload,
/// whatever spelling it came in, so that a purge finds it by the identifiers it names (X-5, X-7).
/// </summary>
internal static class PurgeForms
{
    /// <summary>
    /// The change in the form this site stores and applies it. <paramref name="build"/> is the build
    /// that judges it, null for a change this site writes itself, which its own build reads.
    /// </summary>
    public static async Task<ChangeEnvelope> Stored(ISiteReader reader, ChangeEnvelope change, BuildProfile? build, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(change);
        if (!IsMessage(change) || (build is not null && !Readable(build, change)) || !PayloadReader.CanRead<MessagePayload>(change))
        {
            return change;
        }

        var payload = PayloadReader.Read<MessagePayload>(change);
        var purged = new Dictionary<EntityRef, bool>();
        var named = payload.PromptSources.SelectMany(s => new[] { s.Source, s.Root })
            .Concat(payload.Citations.SelectMany(c => new[] { c.Source, c.Root }))
            .Distinct();
        foreach (var entity in named)
        {
            if (await reader.Find<PurgedEntityRow>(entity.Id, cancellationToken) is { } row)
            {
                purged[entity] = row.Expunged;
            }
        }

        // Written again even where the purge set changes nothing of it: the reader takes other spellings of
        // an identifier than the one this build writes (capitals, another form of the UUID, an escape), and a
        // later purge finds the changes that name its entity by that one spelling (MessageChangesNaming).
        var stored = payload.IsRedacted || Redaction.DrawsOnAny(payload.PromptSources, e => purged.GetValueOrDefault(e))
            ? payload.AsRedacted()
            : payload with { Citations = Blank(payload.Citations, c => purged.ContainsKey(c.Source) || purged.ContainsKey(c.Root)) };
        var written = CoreJson.Serialize(stored);
        return written == change.Payload ? change : change.WithPayload(written);
    }

    /// <summary>
    /// The payload of a stored message change after a purge of <paramref name="purged"/>: the quoted
    /// text of the citations of it blank (X-5) or, where the entity's purge row carries the expunged
    /// flag and a prompt source is the entity or belongs to it, the redacted form (X-7); null when
    /// nothing changes or the payload cannot be read as a message's.
    /// </summary>
    public static string? RewrittenPayload(ChangeEnvelope change, EntityRef purged, bool expunged)
    {
        if (!IsMessage(change) || !PayloadReader.CanRead<MessagePayload>(change))
        {
            return null;
        }

        var payload = PayloadReader.Read<MessagePayload>(change);
        var rewritten = expunged && Redaction.DrawsOn(payload.PromptSources, purged)
            ? payload.AsRedacted()
            : payload with { Citations = Blank(payload.Citations, c => c.Source == purged || c.Root == purged) };
        return rewritten.Equals(payload) ? null : CoreJson.Serialize(rewritten);
    }

    /// <summary>
    /// Whether <paramref name="build"/> can read the change as its rule needs it: it knows the change's
    /// type and removal version, and the payload reads (D-9). Nothing else of the change is read by a
    /// build that cannot.
    /// </summary>
    public static bool Readable(BuildProfile build, ChangeEnvelope change)
    {
        ArgumentNullException.ThrowIfNull(build);
        return build.RuleOf(change) is { } rule && rule.CanRead(change);
    }

    /// <summary>Whether a stored message change is in the redacted form of X-7 (the form <c>Redacted</c> of the log's observation).</summary>
    public static bool IsRedacted(ChangeEnvelope change)
    {
        ArgumentNullException.ThrowIfNull(change);
        return IsMessage(change) && PayloadReader.CanRead<MessagePayload>(change) && PayloadReader.Read<MessagePayload>(change).IsRedacted;
    }

    /// <summary>The citations with the quoted text of those <paramref name="blank"/> names made blank.</summary>
    public static ValueList<CitationRecord> Blank(ValueList<CitationRecord> citations, Func<CitationRecord, bool> blank)
    {
        ArgumentNullException.ThrowIfNull(citations);
        return new ValueList<CitationRecord>(citations.Select(c => blank(c) && c.QuotedText.Length != 0 ? c with { QuotedText = string.Empty } : c));
    }

    /// <summary>
    /// Whether some citation of a stored message change has a purged source or root and every such
    /// citation's quoted text is blank by X-5 (the form <c>QuotedTextBlanked</c> of the log's
    /// observation). A change waiting as one this site's build cannot read keeps the quoted text it
    /// came with until it is judged again (D-9), and is not in that form meanwhile.
    /// </summary>
    public static bool CitesPurged(ChangeEnvelope change, IReadOnlySet<EntityId> purgeSet)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(purgeSet);
        if (!IsMessage(change) || !PayloadReader.CanRead<MessagePayload>(change))
        {
            return false;
        }

        var cited = PayloadReader.Read<MessagePayload>(change).Citations.Where(c => purgeSet.Contains(c.Source.Id) || purgeSet.Contains(c.Root.Id)).ToList();
        return cited.Count != 0 && cited.All(c => c.QuotedText.Length == 0);
    }

    /// <summary>
    /// Whether the change is one of a message, with a payload that may be a message's: its creation, or any
    /// other, a second write among them (R-5), which carries the text as the creation does. The reports of D-10
    /// and the hold of K-1 ask for the creation that the message's row records, and for no other
    /// (<see cref="LostHistory.UnaccountedRedaction"/>).
    /// </summary>
    private static bool IsMessage(ChangeEnvelope change) =>
        !change.IsStub && change.EntityType == EntityKind.Message && change.Operation != OperationKind.Purge && change.Payload is not null;
}

/// <summary>
/// The applied watermark of a stream (D-5): the highest sequence below which nothing is buffered
/// that holds it, never past the received cursor, with the creation time of the change at it, from
/// which lag is read (T-7). Everything that reads whether a stream is caught up reads this: the
/// restore's open check, lag, the positions a pull acknowledges, a project delete's record, a seed's
/// starting cursors.
/// </summary>
internal static class Watermarks
{
    /// <summary>
    /// The reasons for which a buffered change holds the applied watermark of its stream below it:
    /// every reason but step 9 of D-4. A set waiting for a generation waits for derived data, which
    /// converges by selection: it stays buffered and is judged again as any waiting set is, and the
    /// watermark passes it (D-4, D-5).
    /// </summary>
    public static IReadOnlyCollection<BufferReason> HoldingTheWatermark { get; } =
        [.. Enum.GetValues<BufferReason>().Where(r => r != BufferReason.AwaitingGeneration)];

    public static async Task Update(ISiteWriter data, IEnumerable<OriginStream> streams, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(streams);
        foreach (var stream in streams.Distinct())
        {
            var cursor = await data.Cursor(stream, cancellationToken);
            if (cursor is null)
            {
                continue;
            }

            var lowest = await data.LowestBuffered(stream, HoldingTheWatermark, cancellationToken);
            var applied = lowest is { } buffered && buffered <= cursor.ReceivedSequence
                ? new Sequence(buffered.Value - 1)
                : cursor.ReceivedSequence;
            if (applied == cursor.AppliedWatermark)
            {
                continue;
            }

            var createdAt = applied == Sequence.Zero
                ? null
                : (await data.ChangeAt(new Coordinates(stream.Site, stream.Incarnation, applied), cancellationToken))?.CreatedAt ?? cursor.AppliedCreatedAt;
            await data.Put(cursor with { AppliedWatermark = applied, AppliedCreatedAt = createdAt }, cancellationToken);
        }

        await data.Flush(cancellationToken);
    }
}
