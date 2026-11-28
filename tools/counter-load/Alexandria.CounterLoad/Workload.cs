using System.Diagnostics;
using Alexandria.Core;
using Alexandria.Core.Storage;
using Alexandria.Replication.Sites;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Alexandria.CounterLoad;

/// <summary>The shapes of write and the ratio between them.</summary>
/// <param name="BulkyShare">The share of writes that are bulky, from 0 to 1.</param>
/// <param name="Chunks">Chunks in a bulky write.</param>
/// <param name="ChunkCharacters">Characters in a chunk.</param>
/// <param name="Sources">Pages whose revisions the bulky writes publish generations of, so that no one source collects a long history.</param>
/// <param name="Seed">Seeds the choice of shape.</param>
/// <param name="RefusedShare">The share of writes the product refuses (an audit event with no action), so that a transaction is undone as often as the share says: under the single committer that is a rollback to a savepoint inside a batch. Zero for a measurement of the target, which a refused write is not a commit of.</param>
public sealed record WorkloadShape(double BulkyShare, int Chunks, int ChunkCharacters, int Sources, int Seed, double RefusedShare = 0)
{
    /// <summary>Which shape the next write takes, from a draw of the run's random source.</summary>
    public WriteKind Pick(Random random)
    {
        ArgumentNullException.ThrowIfNull(random);
        var draw = random.NextDouble();
        return draw < RefusedShare ? WriteKind.Refused : draw < RefusedShare + BulkyShare ? WriteKind.Bulky : WriteKind.Small;
    }
}

/// <summary>
/// The writes the tool issues, through the product's own procedures on <see cref="SiteService"/>: a
/// site is initialised in the run's database, then local writes are made as the product makes them.
/// <list type="bullet">
/// <item><b>Small</b>: an audit event, one change and one row, and nothing before the exclusion.</item>
/// <item><b>Bulky</b>: the publication of a generation with its chunks, one change whose payload and
/// rows hold every chunk of text. The product writes those rows under the exclusion today (its
/// publication has no <c>Prepare</c>), so this shape measures the exclusion with a large write
/// inside it, which is the case the design most wants to keep short.</item>
/// </list>
/// </summary>
public sealed class Workload
{
    private const string Alphabet = "abcdefghijklmnopqrstuvwxyz      ";

    private readonly SiteService _site;
    private readonly EntityRef _administrator;
    private readonly EntityRef _jobs;
    private readonly EntityId _configuration;
    private readonly IReadOnlyList<(EntityRef Source, EntityRef Root)> _sources;
    private readonly IReadOnlyList<string> _chunks;
    private long _generations;
    private long _events;
    private long _lastCommitScheduled;
    private readonly System.Collections.Concurrent.ConcurrentQueue<WriteClaim> _claims = new();
    private long _issued;
    private long _committedCount;
    private long _refusedCount;
    private long _failedCount;

    private Workload(
        SiteService site, EntityRef administrator, EntityRef jobs, EntityId configuration,
        IReadOnlyList<(EntityRef Source, EntityRef Root)> sources, IReadOnlyList<string> chunks)
    {
        _site = site;
        _administrator = administrator;
        _jobs = jobs;
        _configuration = configuration;
        _sources = sources;
        _chunks = chunks;
    }

    public SiteService Site => _site;

    /// <summary>What the tool knows of each of its writes that was answered, committed or refused, for the check of the change log.</summary>
    public IReadOnlyCollection<WriteClaim> Claims => _claims;

    /// <summary>How many writes have been issued, and how each that has been answered ended: what the check of the change log is held to.</summary>
    public WriteTotals Totals => new(
        Volatile.Read(ref _issued), Volatile.Read(ref _committedCount), Volatile.Read(ref _refusedCount), Volatile.Read(ref _failedCount));

    /// <summary>The latest scheduled time among the writes that have committed: how a fault run sees writes resume.</summary>
    public long LastCommitScheduled => Volatile.Read(ref _lastCommitScheduled);

    /// <summary>Initialises the site and makes what the bulky shape publishes generations of. Not measured.</summary>
    public static async Task<Workload> Prepare(SiteService site, WorkloadShape shape, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(shape);
        var bootstrap = await site.Initialise(cancellationToken);
        var configuration = Committed(await site.CreateChunkingConfiguration(bootstrap.Administrator, new ChunkingSettingsRequest("words", 200, 400, 20), cancellationToken));
        Committed(await site.SetGlobalSetting(bootstrap.Administrator, "ActiveChunkingConfigurationId", configuration.Id.ToString(), cancellationToken));
        var project = Committed(await site.CreateProject(bootstrap.Administrator, "load", "Load", cancellationToken));
        var sources = new List<(EntityRef, EntityRef)>();
        for (var i = 0; i < shape.Sources; i++)
        {
            var (page, revision) = Committed(await site.CreatePage(bootstrap.Administrator, project.Id, $"Page {i}", "Text", null, null, cancellationToken));
            sources.Add((revision, page));
        }

        // Text that differs from chunk to chunk and run to run, so that no stage can store less than it is given.
        var random = new Random(shape.Seed);
        var chunks = new List<string>(shape.Chunks);
        for (var c = 0; c < shape.Chunks; c++)
        {
            chunks.Add(string.Create(shape.ChunkCharacters, random, static (span, rng) =>
            {
                for (var i = 0; i < span.Length; i++)
                {
                    span[i] = Alphabet[rng.Next(Alphabet.Length)];
                }
            }));
        }

        return new Workload(site, bootstrap.Administrator, bootstrap.Jobs, configuration.Id, sources, chunks);
    }

    /// <summary>Issues one write of the given kind and fills in what happened to it. Never throws for a failed write: it is recorded.</summary>
    public async Task Issue(WriteRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        record.Issued = Stopwatch.GetTimestamp();
        Interlocked.Increment(ref _issued);
        Probe.Current = record;
        try
        {
            var (refusal, claim) = record.Kind switch
            {
                WriteKind.Small => await Small(cancellationToken),
                WriteKind.Bulky => await Bulky(cancellationToken),
                _ => await Refused(cancellationToken),
            };
            record.Completed = Stopwatch.GetTimestamp();
            _claims.Enqueue(claim);
            if (refusal is null)
            {
                record.Outcome = WriteOutcome.Committed;
                Interlocked.Increment(ref _committedCount);
                long seen;
                while ((seen = Volatile.Read(ref _lastCommitScheduled)) < record.Scheduled
                    && Interlocked.CompareExchange(ref _lastCommitScheduled, record.Scheduled, seen) != seen)
                {
                }
            }
            else
            {
                record.Outcome = WriteOutcome.Refused;
                Interlocked.Increment(ref _refusedCount);
                record.Detail = refusal.Kind + (refusal.ReadOnly is { } cause ? ":" + cause : string.Empty);
            }
        }
        catch (Exception e)
        {
            record.Completed = Stopwatch.GetTimestamp();
            record.Outcome = WriteOutcome.Failed;
            Interlocked.Increment(ref _failedCount);
            record.Detail = ErrorKind.Of(e);
        }
        finally
        {
            Probe.Current = null;
        }
    }

    private async Task<(WriteRefusal?, WriteClaim)> Small(CancellationToken cancellationToken)
    {
        var number = Interlocked.Increment(ref _events);

        // The target names nothing that exists: it is a marker, which the audit event's payload carries, so
        // that the write can be found in the log afterwards.
        var marker = new EntityId(Guid.NewGuid());
        var outcome = await _site.WriteAuditEvent(
            _administrator, AuditClass.Activity, "load.event." + (number % 8), new EntityRef(EntityKind.Project, marker), cancellationToken);
        return (outcome.Refusal, new WriteClaim(outcome.IsCommitted ? outcome.Result.Id : null, marker.Value.ToString(), outcome.Refusal is null));
    }

    /// <summary>A write the product refuses under the exclusion: an audit event with no action.</summary>
    private async Task<(WriteRefusal?, WriteClaim)> Refused(CancellationToken cancellationToken)
    {
        var marker = new EntityId(Guid.NewGuid());
        var outcome = await _site.WriteAuditEvent(_administrator, AuditClass.Activity, " ", new EntityRef(EntityKind.Project, marker), cancellationToken);
        return (outcome.Refusal ?? throw new InvalidOperationException("The write that the product should refuse was committed."), new WriteClaim(null, marker.Value.ToString(), false));
    }

    private async Task<(WriteRefusal?, WriteClaim)> Bulky(CancellationToken cancellationToken)
    {
        var number = Interlocked.Increment(ref _generations);
        var (source, root) = _sources[(int)(number % _sources.Count)];

        // A new generation each time: the chunker version is the count, so no write finds its generation held.
        var outcome = await _site.PublishGeneration(_jobs, source, root, 1, (int)(number % int.MaxValue), _configuration, _chunks, cancellationToken);
        return (outcome.Refusal, new WriteClaim(outcome.Result?.Generation.Id, null, outcome.Refusal is null));
    }

    private static T Committed<T>(LocalWriteOutcome<T> outcome) =>
        outcome.IsCommitted && outcome.Result is { } result
            ? result
            : throw new InvalidOperationException($"A write of the setup was refused: {outcome.Refusal?.Kind}. The run's database is not as a new one should be.");
}

/// <summary>Writes issued, and how those answered ended.</summary>
public readonly record struct WriteTotals(long Issued, long Committed, long Refused, long Failed)
{
    public long Unanswered => Issued - Committed - Refused - Failed;
}

/// <summary>What the change log holds: each change's sequence and HLC, and what the writes of a run left in it to be found.</summary>
public sealed record LogContent(IReadOnlyList<(long Sequence, Hlc Hlc)> Changes, HashSet<EntityId> Entities, HashSet<string> Markers);

/// <summary>Reads back the change log a run wrote and holds it to the order T-1 and T-2 demand.</summary>
public static partial class ChangeLogReader
{
    [System.Text.RegularExpressions.GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial System.Text.RegularExpressions.Regex Identifier();

    /// <summary>
    /// The sequence and HLC of every change of the site's own stream, read in one consistent snapshot; and,
    /// of the changes after the first <paramref name="changesBefore"/>, the entities they are of and the
    /// identifiers an audit event's payload carries (where the markers of the tool's own writes are).
    /// </summary>
    public static async Task<LogContent> Read(ISiteStore store, long changesBefore, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        return await store.ReadConsistent(
            async reader =>
            {
                var all = new List<(long, Hlc)>();
                var entities = new HashSet<EntityId>();
                var markers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if ((await reader.Counter(cancellationToken))?.Stream is not { } stream)
                {
                    return new LogContent(all, entities, markers);
                }

                var after = Sequence.Zero;
                while (true)
                {
                    var page = await reader.ChangesOfStream(stream, after, new Sequence(long.MaxValue), 1000, cancellationToken);
                    if (page.Count == 0)
                    {
                        return new LogContent(all, entities, markers);
                    }

                    foreach (var change in page)
                    {
                        all.Add((change.Sequence.Value, change.Hlc));
                        if (change.Sequence.Value <= changesBefore)
                        {
                            continue;
                        }

                        entities.Add(change.EntityId);
                        if (change.EntityType == EntityKind.AuditEvent && change.Payload is { } payload)
                        {
                            foreach (System.Text.RegularExpressions.Match match in Identifier().Matches(payload))
                            {
                                markers.Add(match.Value);
                            }
                        }
                    }

                    after = page[^1].Sequence;
                }
            },
            cancellationToken);
    }

    /// <summary>
    /// Checks the log after a run. The totals are taken before the log is read: a write told committed by
    /// then has committed before the read, so the log holds at least those; the writes that failed or had
    /// no answer yet may or may not have. Each write the run was told committed is looked for in it, and
    /// each it was told was refused is looked for too, whatever the count.
    /// </summary>
    public static async Task<OrderCheckResult> Check(ISiteStore store, Workload workload, long changesBefore, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workload);
        var totals = workload.Totals;
        var claims = workload.Claims.ToList();
        var log = await Read(store, changesBefore, cancellationToken);
        var result = ChangeLogOrder.Check(log.Changes, changesBefore, totals.Committed, totals.Failed, totals.Unanswered);
        var (count, problems) = WriteClaims.Check(log.Entities, log.Markers, claims);
        result.WritesChecked = count;
        result.Problems.AddRange(problems);
        result.Ok = result.Problems.Count == 0;
        return result;
    }
}

/// <summary>Names the kind of a failure, for counting errors by kind.</summary>
public static class ErrorKind
{
    public static string Of(Exception exception) => Redaction.Scrub(Name(exception));

    private static string Name(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        for (var e = exception; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                case CounterUnavailableException:
                    return "retryable: CounterUnavailable (lock timeout)";
                case PostgresException postgres:
                    return $"postgres {postgres.SqlState}: {postgres.MessageText}";
                case NpgsqlException { InnerException: TimeoutException }:
                    return "timeout (a connection or a statement did not answer in time)";
                case InvalidOperationException invalid when invalid.Message.Contains("connection pool has been exhausted", StringComparison.OrdinalIgnoreCase):
                    return "connection pool exhausted";
                case OperationCanceledException:
                    return "cancelled";
                case ObjectDisposedException:
                    return "stopped";
            }
        }

        var message = First(exception.GetBaseException().Message);
        return message.Length == 0 ? exception.GetType().Name : $"{exception.GetType().Name}: {message}";
    }

    private static string First(string text)
    {
        var line = text.Split('\n')[0].Trim();
        return line.Length <= 120 ? line : line[..120] + "...";
    }
}
