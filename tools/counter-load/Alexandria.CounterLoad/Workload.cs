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
public sealed record WorkloadShape(double BulkyShare, int Chunks, int ChunkCharacters, int Sources, int Seed);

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
        Probe.Current = record;
        try
        {
            var refusal = record.Kind == WriteKind.Small ? await Small(cancellationToken) : await Bulky(cancellationToken);
            record.Completed = Stopwatch.GetTimestamp();
            if (refusal is null)
            {
                record.Outcome = WriteOutcome.Committed;
                long seen;
                while ((seen = Volatile.Read(ref _lastCommitScheduled)) < record.Scheduled
                    && Interlocked.CompareExchange(ref _lastCommitScheduled, record.Scheduled, seen) != seen)
                {
                }
            }
            else
            {
                record.Outcome = WriteOutcome.Refused;
                record.Detail = refusal.Kind + (refusal.ReadOnly is { } cause ? ":" + cause : string.Empty);
            }
        }
        catch (Exception e)
        {
            record.Completed = Stopwatch.GetTimestamp();
            record.Outcome = WriteOutcome.Failed;
            record.Detail = ErrorKind.Of(e);
        }
        finally
        {
            Probe.Current = null;
        }
    }

    private async Task<WriteRefusal?> Small(CancellationToken cancellationToken)
    {
        var number = Interlocked.Increment(ref _events);
        var outcome = await _site.WriteAuditEvent(_administrator, AuditClass.Activity, "load.event." + (number % 8), null, cancellationToken);
        return outcome.Refusal;
    }

    private async Task<WriteRefusal?> Bulky(CancellationToken cancellationToken)
    {
        var number = Interlocked.Increment(ref _generations);
        var (source, root) = _sources[(int)(number % _sources.Count)];

        // A new generation each time: the chunker version is the count, so no write finds its generation held.
        var outcome = await _site.PublishGeneration(_jobs, source, root, 1, (int)(number % int.MaxValue), _configuration, _chunks, cancellationToken);
        return outcome.Refusal;
    }

    private static T Committed<T>(LocalWriteOutcome<T> outcome) =>
        outcome.IsCommitted && outcome.Result is { } result
            ? result
            : throw new InvalidOperationException($"A write of the setup was refused: {outcome.Refusal?.Kind}. The run's database is not as a new one should be.");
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
