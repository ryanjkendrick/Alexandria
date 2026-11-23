using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Changes;

namespace Alexandria.Replication.Apply;

/// <summary>
/// What a purge does to the change log and the buffer (X-5), in the transaction that applies it,
/// after its rule has merged it into the purge set and removed the entity's rows. Every change row
/// with the purged entity in its purge scope, the purge's own and every other purge excepted (X-2),
/// is replaced by its stub, so that sequences stay gap-free (T-1) and neither a peer nor a seed is
/// sent the content again; one that was buffered becomes a stub and leaves the buffer, recorded as
/// a no-op of a purged entity since it arrived whole, so that the applied watermark of its stream is
/// not held back (D-5). The payload of every message change with a citation of the entity loses
/// that citation's quoted text.
/// </summary>
internal static class PurgeLog
{
    /// <summary>Carries out X-5 on the log and the buffer for <paramref name="purge"/>; returns the buffered changes that left.</summary>
    public static async Task<IReadOnlyList<ReceivedChange>> Apply(ISiteWriter data, ChangeEnvelope purge, CancellationToken cancellationToken)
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

        foreach (var row in await data.MessageChangesNaming(entity, cancellationToken))
        {
            if (PurgeForms.BlankedPayload(row.ToEnvelope(), c => c.Source == entity || c.Root == entity) is { } blanked)
            {
                data.ReplaceChange(row with { Payload = blanked });
            }
        }

        await data.Flush(cancellationToken);
        return left;
    }
}

/// <summary>
/// The form a change is stored in at a site, and applied from, under X-5: a message whose citation's
/// source, or the page or document the source belongs to, is in the purge set here has that
/// citation's quoted text blank, in its row and in the payload of its change, whenever it arrives.
/// The form is decided under the exclusion, with the purge set as it stands, so no purge commits
/// between the decision and the write (X-2).
/// </summary>
internal static class PurgeForms
{
    /// <summary>The change in the form this site stores and applies it.</summary>
    public static async Task<ChangeEnvelope> Stored(ISiteReader reader, ChangeEnvelope change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(change);
        if (!IsMessage(change) || !PayloadReader.CanRead<MessagePayload>(change))
        {
            return change;
        }

        var purged = new HashSet<EntityRef>();
        foreach (var named in PayloadReader.Read<MessagePayload>(change).Citations.SelectMany(c => new[] { c.Source, c.Root }).Distinct())
        {
            if (await reader.Find<PurgedEntityRow>(named.Id, cancellationToken) is not null)
            {
                purged.Add(named);
            }
        }

        return purged.Count != 0 && BlankedPayload(change, c => purged.Contains(c.Source) || purged.Contains(c.Root)) is { } blanked
            ? change.WithPayload(blanked)
            : change;
    }

    /// <summary>
    /// The payload of a message change with the quoted text of the citations <paramref name="blank"/>
    /// names made blank, or null when none of them has any quoted text left to lose or the payload
    /// cannot be read as a message's.
    /// </summary>
    public static string? BlankedPayload(ChangeEnvelope change, Func<CitationRecord, bool> blank)
    {
        if (!IsMessage(change) || !PayloadReader.CanRead<MessagePayload>(change))
        {
            return null;
        }

        var payload = PayloadReader.Read<MessagePayload>(change);
        var citations = Blank(payload.Citations, blank);
        return citations.Equals(payload.Citations) ? null : CoreJson.Serialize(payload with { Citations = citations });
    }

    /// <summary>The citations with the quoted text of those <paramref name="blank"/> names made blank.</summary>
    public static ValueList<CitationRecord> Blank(ValueList<CitationRecord> citations, Func<CitationRecord, bool> blank)
    {
        ArgumentNullException.ThrowIfNull(citations);
        return new ValueList<CitationRecord>(citations.Select(c => blank(c) && c.QuotedText.Length != 0 ? c with { QuotedText = string.Empty } : c));
    }

    /// <summary>
    /// Whether some citation of a stored message change has a purged source or root, so that its
    /// quoted text is blank by X-5 (the form <c>QuotedTextBlanked</c> of the log's observation).
    /// </summary>
    public static bool CitesPurged(ChangeEnvelope change, IReadOnlySet<EntityId> purgeSet)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(purgeSet);
        return IsMessage(change)
            && PayloadReader.CanRead<MessagePayload>(change)
            && PayloadReader.Read<MessagePayload>(change).Citations.Any(c => purgeSet.Contains(c.Source.Id) || purgeSet.Contains(c.Root.Id));
    }

    private static bool IsMessage(ChangeEnvelope change) =>
        !change.IsStub && change.EntityType == EntityKind.Message && change.Operation == OperationKind.Create && change.Payload is not null;
}

/// <summary>
/// The applied watermark of a stream (D-5): the highest sequence below which nothing is buffered,
/// never past the received cursor, with the creation time of the change at it, from which lag is
/// read (T-7).
/// </summary>
internal static class Watermarks
{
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

            var lowest = await data.LowestBuffered(stream, cancellationToken);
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
