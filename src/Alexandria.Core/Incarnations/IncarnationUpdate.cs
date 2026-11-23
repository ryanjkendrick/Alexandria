namespace Alexandria.Core;

/// <summary>An incarnation that may be a site's current one, with its adoption HLC (I-4).</summary>
public readonly record struct IncarnationCandidate(IncarnationId Incarnation, Hlc AdoptionHlc);

/// <summary>
/// What a site holds of another site's incarnations after an update: the incarnation its row
/// shows, with its adoption HLC, whether that one is current, and the retired map with its fences.
/// </summary>
public sealed record IncarnationOutcome(IncarnationCandidate Shown, bool ShownIsCurrent, ValueMap<IncarnationId, Sequence> Retired);

/// <summary>
/// The incarnation update in its fixed order (I-5), as a function of what the site holds, what
/// arrives and the site's received sequences, so that both sites reach the same outcome from the
/// same inputs: (1) the incoming retired map is merged into the local one, each fence the maximum
/// of the fences reported and held and of this site's own received sequence for that incarnation
/// (I-3); (2) every key of the merged map is removed from the candidates; (3) the highest remaining
/// candidate by adoption HLC, then identifier, is current, and every other remaining candidate is
/// retired with a fence equal to the received sequence for it. When no candidate remains, none is
/// current and the row goes on showing the incarnation it showed last, which the map holds.
/// <paramref name="receivedSequence"/> is asked for every incarnation of the map and of the candidates.
/// The incoming candidate is absent when what arrives names no current incarnation of the site, as
/// an exchange does whose other side holds none current (I-5); at least one candidate is given.
/// </summary>
public static class IncarnationUpdate
{
    public static IncarnationOutcome Evaluate(
        IncarnationCandidate? stored,
        ValueMap<IncarnationId, Sequence> storedRetired,
        IncarnationCandidate? incoming,
        ValueMap<IncarnationId, Sequence> incomingRetired,
        Func<IncarnationId, Sequence> receivedSequence)
    {
        ArgumentNullException.ThrowIfNull(storedRetired);
        ArgumentNullException.ThrowIfNull(incomingRetired);
        ArgumentNullException.ThrowIfNull(receivedSequence);
        if (stored is null && incoming is null)
        {
            throw new ArgumentException("An incarnation update has a stored or an incoming candidate.", nameof(incoming));
        }

        var retired = new Dictionary<IncarnationId, Sequence>();
        foreach (var (incarnation, fence) in storedRetired.Concat(incomingRetired))
        {
            retired[incarnation] = retired.TryGetValue(incarnation, out var known) && known > fence ? known : fence;
        }

        foreach (var incarnation in retired.Keys.ToList())
        {
            var received = receivedSequence(incarnation);
            if (received > retired[incarnation])
            {
                retired[incarnation] = received;
            }
        }

        var candidates = new List<IncarnationCandidate>();
        if (incoming is { } arriving)
        {
            candidates.Add(arriving);
        }

        if (stored is { } held && candidates.All(c => c.Incarnation != held.Incarnation))
        {
            candidates.Add(held);
        }

        var remaining = candidates.Where(c => !retired.ContainsKey(c.Incarnation)).ToList();
        if (remaining.Count == 0)
        {
            return new IncarnationOutcome((stored ?? incoming)!.Value, false, new ValueMap<IncarnationId, Sequence>(retired));
        }

        var current = remaining.Aggregate((a, b) => Higher(a, b) ? a : b);
        foreach (var other in remaining.Where(c => c.Incarnation != current.Incarnation))
        {
            retired[other.Incarnation] = receivedSequence(other.Incarnation);
        }

        return new IncarnationOutcome(current, true, new ValueMap<IncarnationId, Sequence>(retired));
    }

    private static bool Higher(IncarnationCandidate a, IncarnationCandidate b)
    {
        var byHlc = a.AdoptionHlc.CompareTo(b.AdoptionHlc);
        return byHlc != 0 ? byHlc > 0 : a.Incarnation.CompareTo(b.Incarnation) > 0;
    }
}
