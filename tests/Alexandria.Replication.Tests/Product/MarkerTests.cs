using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.RegularExpressions;
using Alexandria.Core;
using Alexandria.Core.Logging;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Logging;
using Alexandria.Replication.Sites;
using Alexandria.Testing;
using Microsoft.Extensions.Logging;

namespace Alexandria.Replication.Tests.Product;

// The marker test of the logging conventions (docs/implementation/logging.md): the product is driven
// with a marker string in every field that holds content, and a live capability in a path, and then
// everything it wrote is searched for them: the product's log, standard output and error, the trace
// listeners, and every activity and measurement. A package that adds a content field or an entry
// point adds one line to Writes below; a project that begins to log is named in Covered.
public sealed class MarkerTests
{
    // The projects under src whose logging the writes below drive. Core declares the way to log.
    private static readonly string[] Covered = ["Alexandria.Infrastructure"];

    private static readonly RecordedRoute ContentRoute = new("/content/{capability}/{document}");

    private static readonly ProductEvent Requested = new(9000, "MarkerRequest", EventSeverity.Information, "Served {Path}; {Failure}.");

    private static readonly (string What, Func<Drive, Task> Write)[] Writes =
    [
        ("project key and name", async d => d.Project = await d.Commit(d.A.CreateProject(d.Admin, d.Mark(), d.Mark()))),
        ("project new name", async d => await d.Commit(d.A.UpdateProject(d.Admin, d.Project.Id, new ProjectEdit(null, new(d.Mark()), null, null)))),
        ("page title and text", async d => (d.Page, d.Revision) = await d.Commit(d.A.CreatePage(d.Admin, d.Project.Id, d.Mark(), d.Mark(), null, null))),
        ("page new title", async d => await d.Commit(d.A.UpdatePage(d.Admin, d.Page.Id, new PageEdit(new(d.Mark()), null, null)))),
        ("revision text", async d => d.Revision = await d.Commit(d.A.AddRevision(d.Admin, d.Page, d.Revision.Id, ValueSet<EntityId>.Empty, d.Mark(), null))),
        ("document title, file name, text and folder", async d => d.Document = (await d.Commit(d.A.CreateDocument(d.Admin, d.Project.Id, d.Mark(), d.Mark(), d.Mark(), d.Mark()))).Document),
        ("document new title and folder", async d => await d.Commit(d.A.UpdateDocument(d.Admin, d.Document.Id, new(d.Mark()), new(d.Mark())))),
        ("attachment file name and content", async d => await d.Commit(d.A.AddAttachment(d.Admin, d.Page.Id, d.Mark(), d.Mark()))),
        ("label name", async d => await d.Commit(d.A.CreateLabel(d.Admin, d.Mark()))),
        ("principal display name", async d => d.User = await d.Commit(d.A.CreatePrincipal(d.Admin, new PrincipalRequest(PrincipalKind.User, d.Mark())))),
        ("principal new display name", async d => await d.Commit(d.A.UpdatePrincipal(d.Admin, d.User.Id, new(d.Mark()), null))),
        ("password", async d => await d.Commit(d.A.SetCredential(d.Admin, d.User.Id, new CredentialEdit(new(d.Mark()), new(true), null, null)))),
        ("model profile name and model", async d => await d.Commit(d.A.CreateModelProfile(d.Admin, new ProfileRequest(d.Mark(), ModelRole.Chat, ModelBackend.External, d.Mark(), null, true)))),
        ("setting value", async d => await d.Commit(d.A.SetGlobalSetting(d.Admin, "marker", d.Mark()))),
        ("conversation title", async d => d.Conversation = await d.Commit(d.A.CreateConversation(d.User, ConversationKind.General, d.Mark(), null))),
        ("question", async d => await d.Commit(d.A.AddMessage(d.User, new MessageRequest(d.Conversation.Id, MessageRole.User, d.Mark())))),
        ("chunk text", async d =>
        {
            var configuration = await d.Commit(d.A.CreateChunkingConfiguration(d.Admin, new ChunkingSettingsRequest("words", 100, 200, 10)));
            await d.Commit(d.A.PublishGeneration(d.Admin, d.Revision, d.Page, 1, 1, configuration.Id, [d.Mark(), d.Mark()]));
        }),
        ("expunge reason", async d => await d.Commit(d.A.Expunge(d.Admin, [d.Document], d.Mark()))),
        ("the changes received by the peer", async d => await d.PeerPulls()),
    ];

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Nothing_the_product_writes_holds_content_or_a_live_capability()
    {
        using var output = new Output();
        var log = new LoggerProductLog(output.Factory);
        var (a, b, administrator) = await DirectSite.CreatePair(log: log);
        await using var first = a;
        await using var second = b;
        var drive = new Drive(a, b, administrator);

        foreach (var (what, write) in Writes)
        {
            drive.Current = what;
            await write(drive);
        }

        // The content host is not built yet (P1A-11): its request is stood for here, a capability in
        // the path, and content in the failure.
        drive.Current = "the request for content";
        var capability = drive.Mark() + drive.Mark();
        log.Write(Requested, LogValue.Of(RecordedPath.Of(ContentRoute, capability)), LogValue.Failure(new InvalidOperationException(drive.Mark())));

        var written = output.Text();

        // Had nothing reached the search, it would find nothing.
        Assert.Contains(RecordedPath.Identify(capability), written, StringComparison.Ordinal);
        var found = drive.Marks.Where(m => written.Contains(m.Value, StringComparison.OrdinalIgnoreCase)).Select(m => m.Where).ToList();
        Assert.True(found.Count == 0, "Content or a capability was written, from: " + string.Join("; ", found));
    }

    // The capture itself: a string written by each way there is to write is found.
    [Fact]
    public void The_search_sees_every_kind_of_output()
    {
        using var output = new Output();
        var logger = output.Factory.CreateLogger("Elsewhere");

        logger.LogDebug(new InvalidOperationException("in-exception"), "in-message {Value}", "in-argument");
        using (logger.BeginScope("in-scope"))
        {
            logger.LogInformation("scoped");
        }

        Console.Out.WriteLine("in-standard-output");
        Console.Error.WriteLine("in-standard-error");
        Trace.WriteLine("in-trace");
        using var source = new ActivitySource("Marker");
        using (var activity = source.StartActivity("in-activity-name"))
        {
            activity!.SetTag("key", "in-activity-tag");
            activity.AddEvent(new ActivityEvent("in-activity-event"));
        }

        using var meter = new Meter("Marker");
        meter.CreateCounter<long>("counted").Add(1, new KeyValuePair<string, object?>("key", "in-metric-tag"));

        var written = output.Text();
        Assert.All(
            [
                "in-exception", "in-message", "in-argument", "in-scope", "in-standard-output", "in-standard-error", "in-trace",
                "in-activity-name", "in-activity-tag", "in-activity-event", "in-metric-tag",
            ],
            expected => Assert.Contains(expected, written, StringComparison.Ordinal));
    }

    [Fact]
    public void Every_project_that_logs_is_covered_by_the_marker_test()
    {
        var logging = Directory.EnumerateDirectories(RepoLayout.Source)
            .Where(project => Path.GetFileName(project) != "Alexandria.Core")
            .Where(project => Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories)
                .Where(file => !Regex.IsMatch(file, @"[\\/](bin|obj)[\\/]"))
                .Any(file => Regex.IsMatch(File.ReadAllText(file), @"\b(IProductLog|ProductEvent|LoggerProductLog)\b")))
            .Select(project => Path.GetFileName(project))
            .Order(StringComparer.Ordinal);

        Assert.Equal(Covered, logging);
    }

    private sealed class Drive(DirectSite a, DirectSite b, EntityRef administrator)
    {
        public List<(string Where, string Value)> Marks { get; } = [];

        public string Current { get; set; } = string.Empty;

        public SiteService A => a.Site;

        public EntityRef Admin => administrator;

        public EntityRef Project { get; set; }

        public EntityRef Page { get; set; }

        public EntityRef Revision { get; set; }

        public EntityRef Document { get; set; }

        public EntityRef User { get; set; }

        public EntityRef Conversation { get; set; }

        public string Mark()
        {
            var value = $"Zq{Marks.Count:d3}Marker";
            Marks.Add((Current, value));
            return value;
        }

        public async Task<T> Commit<T>(Task<LocalWriteOutcome<T>> write) => (await write).AssertCommitted();

        public async Task PeerPulls() => await b.PullFrom(a);
    }

    // Everything written while it lives, from whatever wrote it in this process.
    private sealed class Output : IDisposable
    {
        private readonly ConcurrentQueue<string> _lines = new();
        private readonly StringWriter _standard = new();
        private readonly TextWriter _out = Console.Out;
        private readonly TextWriter _error = Console.Error;
        private readonly TextWriterTraceListener _trace;
        private readonly ActivityListener _activities;
        private readonly MeterListener _meters = new();

        public Output()
        {
            var shared = TextWriter.Synchronized(_standard);
            Console.SetOut(shared);
            Console.SetError(shared);
            _trace = new TextWriterTraceListener(shared);
            Trace.Listeners.Add(_trace);
            _activities = new ActivityListener
            {
                ShouldListenTo = _ => true,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity => _lines.Enqueue(string.Join(
                    ' ',
                    [
                        activity.DisplayName,
                        activity.StatusDescription,
                        .. activity.TagObjects.Select(t => $"{t.Key}={t.Value}"),
                        .. activity.Events.Select(e => $"{e.Name} {string.Join(' ', e.Tags.Select(t => $"{t.Key}={t.Value}"))}"),
                        .. activity.Baggage.Select(t => $"{t.Key}={t.Value}"),
                    ])),
            };
            ActivitySource.AddActivityListener(_activities);
            _meters.InstrumentPublished = (instrument, listener) => listener.EnableMeasurementEvents(instrument);
            _meters.SetMeasurementEventCallback<long>((i, _, tags, _) => Measured(i, tags));
            _meters.SetMeasurementEventCallback<int>((i, _, tags, _) => Measured(i, tags));
            _meters.SetMeasurementEventCallback<double>((i, _, tags, _) => Measured(i, tags));
            _meters.Start();
            Factory = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(new Provider(_lines)));
        }

        public ILoggerFactory Factory { get; }

        public string Text()
        {
            Trace.Flush();
            return string.Join('\n', _lines) + '\n' + _standard;
        }

        public void Dispose()
        {
            Console.SetOut(_out);
            Console.SetError(_error);
            Trace.Listeners.Remove(_trace);
            _activities.Dispose();
            _meters.Dispose();
            Factory.Dispose();
        }

        private void Measured(Instrument instrument, ReadOnlySpan<KeyValuePair<string, object?>> tags) =>
            _lines.Enqueue($"{instrument.Name} {string.Join(' ', tags.ToArray().Select(t => $"{t.Key}={t.Value}"))}");
    }

    private sealed class Provider(ConcurrentQueue<string> lines) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Sink(lines, categoryName);

        public void Dispose()
        {
        }

        // Everything a sink is given: the rendered message, the structured values, the exception and the scopes.
        private sealed class Sink(ConcurrentQueue<string> lines, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull
            {
                lines.Enqueue($"{category} scope {Values(state)}");
                return null;
            }

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                lines.Enqueue($"{category} {logLevel} {eventId.Id} {eventId.Name} {formatter(state, exception)} {Values(state)} {exception}");

            private static string Values<TState>(TState state) =>
                state is IEnumerable<KeyValuePair<string, object?>> pairs
                    ? string.Join(' ', pairs.Select(p => $"{p.Key}={p.Value}"))
                    : state?.ToString() ?? string.Empty;
        }
    }
}
