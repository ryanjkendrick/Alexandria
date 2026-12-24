using System.Globalization;
using System.Text;
using Alexandria.Simulation;

namespace Alexandria.Fuzzing;

/// <summary>
/// Coverage counters, read only from what the contract observes (deliverable 5): the step of D-4 at
/// which a set ends, every case of D-7, every reason for buffering entered and left, every branch
/// of X-2, every refusal and every alert kind, every restore step, every exchange result. Each is a
/// named count; <see cref="Floors"/> says how often the fixed seeds must reach each.
/// </summary>
public sealed class Coverage
{
    private readonly SortedDictionary<string, int> _counts = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, int> Counts => _counts;

    public void Count(string counter, int by = 1) => _counts[counter] = _counts.GetValueOrDefault(counter) + by;

    public int this[string counter] => _counts.GetValueOrDefault(counter);

    public void Clear() => _counts.Clear();

    public void Add(Coverage other)
    {
        foreach (var (key, value) in other._counts)
        {
            Count(key, value);
        }
    }

    /// <summary>Counts what one exchange did with every change it brought or released.</summary>
    public void Exchange(DeliveryReport report)
    {
        Count("Exchange " + report.Result);
        if (report.ResponderFenced)
        {
            Count("I-8 responder fenced in the exchange");
        }

        if (report.PullerFenced)
        {
            Count("I-8 puller fenced in the exchange");
        }

        if (report.ChunkSetsObtained.Count > 0)
        {
            Count("G-8 chunk set obtained");
        }

        foreach (var delivered in report.Delivered)
        {
            Delivered(delivered, fromBuffer: false);
        }

        foreach (var released in report.FromBuffer)
        {
            Delivered(released, fromBuffer: true);
        }
    }

    private void Delivered(DeliveredChange change, bool fromBuffer)
    {
        var isSet = change.Type.Entity == EntityKind.EmbeddingSet;
        var isPurge = change.Type.Operation == OperationKind.Purge;
        if (change.Buffered is { } reason)
        {
            Count("D-7 buffered " + reason);
            if (isSet)
            {
                Count(reason switch
                {
                    BufferReason.MissingDependencies => "D-4 step 2 buffered",
                    BufferReason.AwaitingGeneration => "D-4 step 9 buffered",
                    _ => "D-4 deferred before judgement (" + reason + ")",
                });
            }

            return;
        }

        if (change.Disposition is not { } disposition)
        {
            return;
        }

        Count("D-7 " + disposition + (fromBuffer ? " (from the buffer)" : string.Empty));
        if (change.MovedClock)
        {
            Count("T-3 moved the clock");
        }

        switch (disposition.Kind)
        {
            case DispositionKind.NoOpPurged:
                Count(fromBuffer ? "X-2 buffered change became a stub" : "X-2 whole change with a purged scope");
                break;
            case DispositionKind.NoOpStub:
                Count("X-2 stub received");
                break;
            case DispositionKind.Applied or DispositionKind.Merged when isPurge:
                Count("X-2 purge " + disposition.Kind);
                break;
        }

        if (isSet)
        {
            Count(disposition.Kind switch
            {
                DispositionKind.NoOpPurged => "D-4 step 1 no-op",
                DispositionKind.NoOpStub => "D-4 stub",
                DispositionKind.Discarded => "D-4 step " + disposition.DiscardStep!.Value.ToString(CultureInfo.InvariantCulture) + " discarded",
                DispositionKind.Applied => "D-4 step 6 applied",
                _ => "D-4 " + disposition,
            });
        }
    }

    /// <summary>Counts what any outcome of the contract shows.</summary>
    public void Outcome(object? outcome)
    {
        switch (outcome)
        {
            case DeliveryReport report:
                Exchange(report);
                break;
            case ValueList<DeliveryReport> reports:
                foreach (var report in reports)
                {
                    Exchange(report);
                }

                break;
            case RestoreReport restore:
                Count("Restore " + restore.Step + (restore.Refusal is { } r ? " refused " + Refusal(r) : string.Empty));
                break;
            case JobReport job:
                Count("Job " + job.Job);
                if (job.PurgesIssued.Count > 0)
                {
                    Count("X-3 retention purged");
                }

                if (job.ChangesPruned.Count > 0)
                {
                    Count("K-1 pruned");
                }

                if (job.GenerationsCollected.Count > 0)
                {
                    Count("G-6 chunks collected");
                }

                if (job.VectorsRemoved.Count > 0)
                {
                    Count("G-5 vectors removed");
                }

                if (job.QueuedForLocalEmbedding.Count > 0)
                {
                    Count("G-7 queued for local embedding");
                }

                break;
            default:
                if (outcome?.GetType() is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(WriteOutcome<>))
                {
                    var refusal = (Refusal?)type.GetProperty("Refusal")!.GetValue(outcome);
                    var changes = (ValueList<ChangeRef>)type.GetProperty("Changes")!.GetValue(outcome)!;
                    if (refusal is null)
                    {
                        Count("Write committed");
                    }
                    else
                    {
                        Count("Refusal " + Refusal(refusal));
                        if (refusal.Kind == RefusalKind.Purged)
                        {
                            Count("X-2 local write refused as purged");
                        }

                        if (changes.Count > 0)
                        {
                            Count("X-7 expunge stopped part-way kept its purges");
                        }
                    }
                }

                break;
        }
    }

    /// <summary>
    /// Counts what a step gave of the fields of P1A-1, where its write was committed: a line about a version or a revision, a media
    /// type, a file of no bytes, a sign-in name. A name refused as invalid counts apart, and a race's steps are not counted.
    /// </summary>
    public void Fields(Step step, object? outcome)
    {
        if (outcome?.GetType() is not { IsGenericType: true } type || type.GetGenericTypeDefinition() != typeof(WriteOutcome<>))
        {
            return;
        }

        var refusal = (Refusal?)type.GetProperty("Refusal")!.GetValue(outcome);
        if (step is SetCredentialStep { SignInName: { Length: > 0 } } && refusal?.Kind == RefusalKind.Invalid)
        {
            Count("Field sign-in name refused");
        }

        if (refusal is not null)
        {
            return;
        }

        switch (step)
        {
            case SetCredentialStep { SignInName: { } name }:
                Count(name.Length > 0 ? "Field sign-in name given" : "Field sign-in name cleared");
                break;
            case CreateDocumentStep document:
                Line(document.Line, "comment");
                File(document.Content, document.MediaType);
                break;
            case AddRevisionStep version when version.Target.StartsWith('d'):
                Line(version.Line, "comment");
                File(version.Content, version.MediaType);
                break;
            case AddRevisionStep revision:
                Line(revision.Line, "summary");
                break;
            case AddAttachmentStep attachment:
                File(attachment.Content, attachment.MediaType);
                break;
        }

        void Line(string? line, string what)
        {
            if (line is not null)
            {
                Count($"Field {what} " + (string.IsNullOrWhiteSpace(line) ? "blank" : "given"));
            }
        }

        void File(string content, string? mediaType)
        {
            Count("Field media type " + (mediaType is null ? "not given" : "given"));
            if (content.Length == 0)
            {
                Count("Field file of no bytes");
            }
        }
    }

    private static string Refusal(Refusal refusal) => refusal.Kind + (refusal.ReadOnlyReason is { } why ? "/" + why : string.Empty);

    /// <summary>The counters as lines, with their floors where they have one.</summary>
    public string Describe(IReadOnlyDictionary<string, int>? floors = null)
    {
        var text = new StringBuilder();
        var keys = _counts.Keys.Concat(floors?.Keys ?? []).Distinct().Order(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            text.Append(CultureInfo.InvariantCulture, $"{this[key],7}  {key}");
            if (floors is not null && floors.TryGetValue(key, out var floor))
            {
                text.Append(CultureInfo.InvariantCulture, $"  (floor {floor}{(this[key] < floor ? ", BELOW" : string.Empty)})");
            }

            text.AppendLine();
        }

        return text.ToString();
    }
}
