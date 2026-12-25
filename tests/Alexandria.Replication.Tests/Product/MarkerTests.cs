using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using Alexandria.Core;
using Alexandria.Core.Logging;
using Alexandria.Core.Storage;
using Alexandria.Infrastructure.Logging;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Seeds;
using Alexandria.Replication.Sites;
using Alexandria.Replication.Tests.Spec.P1A_1;
using Alexandria.Simulation.Product;
using Alexandria.Testing;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Alexandria.Replication.Tests.Product;

// The marker test of the logging conventions (docs/implementation/logging.md): the product is driven
// with a marker string in every field that holds content, and a live capability in a path, and then
// everything it wrote is searched for them: the product's log and the scopes around its lines,
// standard output and error, the trace listeners, and every activity and measurement, as far as this
// test's own sites caused them (Output says how that is told). A package that
// adds a content field or an entry point adds one line to Writes below; a project that begins to log
// moves from Exempt to Covered, with a line in Writes that drives it.
public sealed class MarkerTests(MarkerTests.MadeForTheClass made) : IClassFixture<MarkerTests.MadeForTheClass>
{
    // Every project under src is in one of the two lists. A covered project's events must each be
    // raised here, or be named in Unraised with the reason this test cannot raise it.
    private static readonly string[] Covered = ["Alexandria.Infrastructure", "Alexandria.Replication"];

    private static readonly (string Project, string Reason)[] Exempt =
    [
        ("Alexandria.Assistant", "no code yet"),
        ("Alexandria.Cli", "hosts the extract entry point, which must write nothing; logs nothing"),
        ("Alexandria.Core", "declares the way to log and logs nothing; the architecture test refuses a declaration there"),
        ("Alexandria.Documents", "holds the extract entry point, a child that must write nothing; logs nothing"),
        ("Alexandria.Inference", "an empty host, with no way to log yet: it does not reference Core"),
        ("Alexandria.Inference.Contracts", "no code yet"),
        ("Alexandria.Jobs", "logs nothing yet: the events of the extraction gate are owed, and its outcomes carry the facts meanwhile"),
        ("Alexandria.SandboxSelfTest", "the program of the sandbox self-test: it has no product log, holds no content, and what it writes to its standard streams is what the self-test measures"),
        ("Alexandria.Web", "an empty host: logs nothing"),
    ];

    private static readonly (int Id, string Reason)[] Unraised = [];

    private static readonly RecordedRoute ContentRoute = new("/content/{capability}/{document}");

    private static readonly ProductEvent Requested = new(9000, "MarkerRequest", EventSeverity.Information, "Served {Path}; {Failure}.");

    private static readonly (string What, Func<Drive, Task> Write)[] Writes =
    [
        ("project key and name", async d => d.Project = await d.Commit(d.A.CreateProject(d.Admin, d.Mark(), d.Mark()))),
        ("second project", async d => d.OtherProject = await d.Commit(d.A.CreateProject(d.Admin, d.Mark(), d.Mark()))),
        ("project new key and name", async d => await d.Commit(d.A.UpdateProject(d.Admin, d.Project.Id, new ProjectEdit(new(d.Mark()), new(d.Mark()), null, null)))),
        ("page title, text and position", async d => (d.Page, d.Revision) = await d.Commit(d.A.CreatePage(d.Admin, d.Project.Id, d.Mark(), d.Mark(), null, d.Mark()))),
        ("second page", async d => d.OtherPage = (await d.Commit(d.A.CreatePage(d.Admin, d.Project.Id, d.Mark(), d.Mark(), null, null))).Page),
        ("page new title and position", async d => await d.Commit(d.A.UpdatePage(d.Admin, d.Page.Id, new PageEdit(new(d.Mark()), new(d.Mark()), null)))),
        ("revision text and summary", async d => d.Revision = await d.Commit(d.A.AddRevision(d.Admin, d.Page, d.Revision.Id, ValueSet<EntityId>.Empty, d.Mark(), d.Mark()))),
        ("document title, file name, media type, folder and comment", async d => (d.Document, d.Version) = await d.Commit(d.A.CreateDocument(d.Admin, d.Project.Id, d.Mark(), d.Mark(), ProductSlice.FileOf("bytes", d.Mark()), d.Mark(), d.Mark()))),
        ("document new version, file name, media type and comment", async d => await d.Commit(d.A.AddVersion(d.Admin, d.Document, d.Version.Id, ValueSet<EntityId>.Empty, d.Mark(), ProductSlice.FileOf("bytes", d.Mark()), d.Mark()))),
        ("document new title and folder", async d => await d.Commit(d.A.UpdateDocument(d.Admin, d.Document.Id, new(d.Mark()), new(d.Mark())))),
        ("attachment file name and media type", async d => await d.Commit(d.A.AddAttachment(d.Admin, d.Page.Id, d.Mark(), ProductSlice.FileOf("bytes", d.Mark())))),
        ("label name", async d => d.Label = await d.Commit(d.A.CreateLabel(d.Admin, d.Mark()))),
        ("principal display name", async d => d.User = await d.Commit(d.A.CreatePrincipal(d.Admin, new PrincipalRequest(PrincipalKind.User, d.Mark())))),
        ("group name", async d => d.Group = await d.Commit(d.A.CreatePrincipal(d.Admin, new PrincipalRequest(PrincipalKind.Group, d.Mark())))),
        ("directory principal", async d => await d.Commit(d.A.CreatePrincipal(d.Admin, new PrincipalRequest(PrincipalKind.User, d.Mark()) { IdentityProvider = d.Mark(), Realm = d.Mark(), ExternalId = d.Mark() }))),
        ("principal new display name", async d => await d.Commit(d.A.UpdatePrincipal(d.Admin, d.User.Id, new(d.Mark()), null))),
        ("password and sign-in name", async d => await d.Commit(d.A.SetCredential(d.Admin, d.User.Id, new CredentialEdit(new(d.Mark()), new(true), null, null, new(d.Mark()))))),
        ("model profile name and model", async d => d.Profile = await d.Commit(d.A.CreateModelProfile(d.Admin, new ProfileRequest(d.Mark(), ModelRole.Chat, ModelBackend.External, d.Mark(), null, true)))),
        ("model profile update", async d => await d.Commit(d.A.UpdateModelProfile(d.Admin, d.Profile.Id, new(false), new(true)))),
        ("project member", async d => await d.Commit(d.A.SetMember(d.Admin, new MemberRequest.ProjectMember(d.Project.Id, d.User.Id, ProjectRole.Editor)))),
        ("group member", async d => await d.Commit(d.A.SetMember(d.Admin, new MemberRequest.GroupMember(d.Group.Id, d.User.Id, true)))),
        ("label assigned", async d => await d.Commit(d.A.SetMember(d.Admin, new MemberRequest.LabelAssigned(d.Label.Id, d.Page, true)))),
        ("role held", async d => await d.Commit(d.A.SetMember(d.Admin, new MemberRequest.RoleHeld(d.User.Id, SystemRole.ProjectCreator, false)))),
        ("project profile", async d => await d.Commit(d.A.SetMember(d.Admin, new MemberRequest.ProjectProfile(d.Project.Id, d.Profile.Id, true)))),
        ("profile principal", async d => await d.Commit(d.A.SetMember(d.Admin, new MemberRequest.ProfilePrincipal(d.Profile.Id, d.User.Id, true)))),
        ("project policy", async d => await d.Commit(d.A.SetProjectPolicy(d.Admin, d.Project.Id, new(true), new(d.Profile.Id)))),
        ("profile access", async d => await d.Commit(d.A.SetProfileAccess(d.Admin, d.Profile.Id, true))),
        ("setting key and value", async d => await d.Commit(d.A.SetGlobalSetting(d.Admin, d.Mark(), d.Mark()))),
        ("audit action", async d => await d.Commit(d.A.WriteAuditEvent(d.Admin, AuditClass.Activity, d.Mark(), null))),
        ("chunk text and tokenizer", async d =>
        {
            var configuration = await d.Commit(d.A.CreateChunkingConfiguration(d.Admin, new ChunkingSettingsRequest(d.Mark(), 100, 200, 10)));
            d.Generation = (await d.Commit(d.A.PublishGeneration(d.Admin, d.Revision, d.Page, 1, 1, configuration.Id, [d.Mark(), d.Mark()]))).Generation;
        }),
        ("embedding model and settings", async d => await d.Commit(d.A.CreateEmbeddingSpace(d.Admin, new EmbeddingSpaceRequest(ModelBackend.External, d.Mark(), d.Mark(), 4), ContentHash.FromBytes(new byte[32])))),
        ("conversation title", async d => d.Conversation = await d.Commit(d.A.CreateConversation(d.User, ConversationKind.General, d.Mark(), null))),
        ("second conversation title", async d => d.OtherConversation = await d.Commit(d.A.CreateConversation(d.User, ConversationKind.Documents, d.Mark(), null))),
        ("question", async d => d.Question = await d.Commit(d.A.AddMessage(d.User, new MessageRequest(d.Conversation.Id, MessageRole.User, d.Mark())))),
        ("answer and quoted text", async d => await d.Commit(d.A.AddMessage(d.User, new MessageRequest(d.Conversation.Id, MessageRole.Assistant, d.Mark())
        {
            InReplyTo = d.Question.Id,
            PromptSources = [new PromptSourceRecord(d.Revision, d.Page)],
            Citations = [new CitationRecord(1, d.Revision, d.Page, d.Generation, 0, d.Mark())],
        }))),
        ("a refused write", async d => Assert.NotNull((await d.A.AddAttachment(d.Admin, new EntityId(Guid.CreateVersion7()), d.Mark(), ProductSlice.FileOf("bytes", d.Mark()), Cancel)).Refusal)),
        ("a write that throws", async d =>
        {
            var failure = d.Mark();
            d.Site.Transactions.At(1, () => throw new InvalidOperationException(failure));
            await Assert.ThrowsAnyAsync<Exception>(() => d.A.CreateLabel(d.Admin, d.Mark(), Cancel));
        }),
        ("the changes received by the peer", async d => await d.PeerPulls()),
        ("page moved", async d => await d.Commit(d.A.Move(d.Admin, d.OtherPage, d.OtherProject.Id, null, true))),
        ("page deleted", async d => await d.Commit(d.A.Delete(d.Admin, d.OtherPage))),
        ("page restored", async d => await d.Commit(d.A.Restore(d.Admin, d.OtherPage))),
        ("page deleted again", async d => await d.Commit(d.A.Delete(d.Admin, d.OtherPage))),
        ("conversation deleted", async d => await d.Commit(d.A.DeleteConversation(d.User, d.OtherConversation.Id))),
        ("expunge reason", async d => await d.Commit(d.A.Expunge(d.Admin, [d.Document], d.Mark()))),
        ("expunge of conversations, reason", async d => await d.Commit(d.A.ExpungeConversationsOf(d.Admin, new ConversationRequest(d.User.Id), d.Mark()))),
        ("the removals received by the peer", async d => await d.PeerPulls()),
        ("a seed exported and loaded", async d => await d.SeedNewPeer()),
        ("a seed with chunks at fault", async d => await d.SeedChunksAtFault()),
        ("the override interrupted by the store", async d => await d.OverrideInterrupted()),
        ("a backup restored", async d => await d.RestorePeerBackup()),
        ("change log pruned", async d => await d.A.PruneChangeLog(Cancel)),
        ("retention", async d => await d.RunRetention()),
        ("the store's own failure", async d => await d.DatabaseRollsBack()),
        ("a log that stays full", async d => await d.LogStaysBlocked()),
    ];

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Nothing_the_product_writes_holds_content_or_a_live_capability()
    {
        using var output = new Output();
        var log = new LoggerProductLog(output.Factory);
        var marks = new Marks();
        marks.Current = "site name";
        var siteName = marks.Mark();
        var (a, b, administrator) = await DirectSite.CreatePair(environment => environment with { Name = siteName }, log: log);
        await using var first = a;
        await using var second = b;
        var drive = new Drive(a, b, administrator, marks, log);

        foreach (var (what, write) in Writes)
        {
            marks.Current = what;
            await write(drive);
        }

        // From inside a transaction of each site, where the product's own statements are sent.
        a.Transactions.At(1, () => WriteByEachFilteredWay("a-write-at-the-site"));
        var last = (await a.Site.CreateLabel(administrator, "last", Cancel)).AssertCommitted();
        b.Transactions.At(1, () => WriteByEachFilteredWay("a-pull-at-the-peer"));
        await b.PullFrom(a);
        Assert.Contains(await b.Read(r => r.All<LabelRow>(Cancel)), l => l.Id == last.Id);

        // The content host is not built yet (P1A-11): its request is stood for here, a capability in
        // the path, and content in the failure.
        marks.Current = "the request for content";
        var capability = marks.Mark() + marks.Mark();
        log.Write(Requested, LogValue.Of(RecordedPath.Of(ContentRoute, capability)), LogValue.Failure(new InvalidOperationException(marks.Mark())));

        var written = output.Text();

        // Had nothing reached the search, it would find nothing.
        Assert.Contains(RecordedPath.Identify(capability), written, StringComparison.Ordinal);

        // Nor would it by a way that is not the log's, if the sites' work ran where the search takes it for another test's.
        AssertHeard(written, "a-write-at-the-site");
        AssertHeard(written, "a-pull-at-the-peer");
        AssertHeard(written, "a-timer-of-the-store");
        var found = marks.All.Where(m => written.Contains(m.Value, StringComparison.OrdinalIgnoreCase)).Select(m => m.Where).ToList();
        Assert.True(found.Count == 0, "Content or a capability was written, from: " + string.Join("; ", found));

        // Each event of each covered project was raised by the product, through the log it was given.
        foreach (var project in Covered)
        {
            var declared = Assembly.LoadFrom(AssemblyPath(project)).GetTypes()
                .Where(t => t.Name.EndsWith("Events", StringComparison.Ordinal))
                .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
                .Where(f => f.FieldType == typeof(ProductEvent))
                .Select(f => (ProductEvent)f.GetValue(null)!)
                .ToList();
            Assert.NotEmpty(declared);
            Assert.All(declared, e => Assert.True(
                output.Events.Contains(e.Id) || Unraised.Any(u => u.Id == e.Id && u.Reason.Length > 0),
                $"{project}: event {e.Id} {e.Name} was never raised and is not listed in Unraised."));
        }
    }

    // The capture itself: a string written by each way listed here is found. Not listed, and not
    // seen: an EventSource, and bytes written straight to the raw standard output streams.
    [Fact]
    public void The_search_finds_a_string_written_by_each_way_listed_here()
    {
        using var output = new Output();
        var logger = output.Factory.CreateLogger("Elsewhere");

        using (logger.BeginScope("in-scope"))
        using (logger.BeginScope(new Dictionary<string, object> { ["RequestPath"] = "in-scope-value" }))
        {
            logger.LogDebug(new InvalidOperationException("in-exception"), "in-message {Value}", "in-argument");
        }

        Console.Out.WriteLine("in-standard-output");
        Console.Error.WriteLine("in-standard-error");
        Trace.WriteLine("in-trace");
        using var source = new ActivitySource("Marker");
        using (var activity = source.StartActivity(ActivityKind.Internal, default(ActivityContext), [new("key", "in-tag-at-start")], name: "in-activity-name"))
        {
            activity!.SetTag("key", "in-activity-tag");
            activity.AddEvent(new ActivityEvent("in-activity-event"));
        }

        using var meter = new Meter("Marker");
        meter.CreateCounter<long>("counted").Add(1, new KeyValuePair<string, object?>("key", "in-metric-tag"));
        meter.CreateHistogram<decimal>("measured").Record(1, new KeyValuePair<string, object?>("key", "in-histogram-tag"));
        meter.CreateUpDownCounter<short>("moved").Add(1, new KeyValuePair<string, object?>("key", "in-up-down-tag"));
        meter.CreateGauge<float>("gauged").Record(1, new KeyValuePair<string, object?>("key", "in-gauge-tag"));
        meter.CreateObservableGauge("observed", () => new Measurement<int>(1, new KeyValuePair<string, object?>("key", "in-observed-tag")));

        var written = output.Text();
        Assert.All(
            [
                "in-scope", "in-scope-value", "in-exception", "in-message", "in-argument", "in-standard-output", "in-standard-error", "in-trace",
                "in-tag-at-start", "in-activity-name", "in-activity-tag", "in-activity-event", "in-metric-tag", "in-histogram-tag",
                "in-up-down-tag", "in-gauge-tag", "in-observed-tag",
            ],
            expected => Assert.Contains(expected, written, StringComparison.Ordinal));
    }

    // The listeners are the process's, and the tests of a run share it. The flow of another test is stood for by
    // another name, since a test cannot run in one. A listener of somebody else's asks for every activity, so that
    // the other test's is made, and is offered to the search.
    [Fact]
    public async Task The_search_hears_this_test_and_what_runs_for_no_test_and_never_another_test()
    {
        var flow = new AsyncLocal<Flow> { Value = new("collection", "test") };
        using var elsewhere = new StringWriter();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == Marker,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);
        var console = Console.Out;
        Console.SetOut(elsewhere);
        string written;
        try
        {
            using var output = new Output(() => flow.Value);
            Task WriteAs(Flow writer, string what) => Task.Run(
                () =>
                {
                    flow.Value = writer;
                    WriteByEachFilteredWay(what);
                },
                Cancel);

            WriteByEachFilteredWay("own");
            await Task.Run(() => WriteByEachFilteredWay("later"), Cancel);
            await WriteAs(new("collection", null), "fixture");
            await WriteAs(new("collection", "second test"), "neighbour");
            await WriteAs(new("second collection", "second test"), "stranger");
            await WriteAs(new("second collection", null), "strange-fixture");
            Task alone;
            using (ExecutionContext.SuppressFlow())
            {
                alone = Task.Run(() => WriteByEachFilteredWay("nobody"), Cancel);
            }

            await alone;
            written = output.Text();
        }
        finally
        {
            Console.SetOut(console);
        }

        Assert.All(["own", "later", "fixture", "nobody"], what => AssertHeard(written, what));
        Assert.All(
            ["-neighbour", "-stranger", "-strange-fixture"],
            what =>
            {
                Assert.DoesNotContain(what, written, StringComparison.Ordinal);
                Assert.Contains("standard-output" + what, elsewhere.ToString(), StringComparison.Ordinal);
            });
        Assert.DoesNotContain("standard-output-own", elsewhere.ToString(), StringComparison.Ordinal);
    }

    // The same of xunit's own flows: this test's, and that of a fixture, in which the class's collection makes what
    // its tests share before any of them runs.
    [Fact]
    public void What_a_fixture_makes_is_heard_by_its_tests_and_a_capture_a_fixture_makes_hears_them()
    {
        var test = Flow.Running();
        Assert.Equal(TestContext.Current.Test!.UniqueID, test.Test);
        Assert.Equal(TestContext.Current.TestCollection!.UniqueID, test.Collection);
        Assert.NotEqual(test.Collection, test.Test);
        Assert.Equal(test with { Test = null }, made.RunsIn);

        using (var output = new Output())
        {
            ExecutionContext.Run(made.Context, _ => WriteByEachFilteredWay("in-the-fixture"), null);
            AssertHeard(output.Text(), "in-the-fixture");
        }

        Output? shared = null;
        ExecutionContext.Run(made.Context, _ => shared = new Output(), null);
        using (shared)
        {
            WriteByEachFilteredWay("in-the-test");
            AssertHeard(shared!.Text(), "in-the-test");
        }
    }

    // A test that writes without end fails, and says which source it was, instead of filling the process's memory.
    [Theory]
    [InlineData("log Endless")]
    [InlineData("standard output, error or trace")]
    [InlineData("activity Marker")]
    [InlineData("measurement counted")]
    public void What_is_kept_is_bounded_and_more_than_the_bound_fails_with_the_source_that_wrote_it(string source)
    {
        const int Bound = 10_000;
        using var output = new Output(bound: Bound);
        var logger = output.Factory.CreateLogger("Endless");
        using var activities = new ActivitySource(Marker);
        using var meter = new Meter(Marker);
        var counter = meter.CreateCounter<long>("counted");
        for (var i = 0; i < 1_000; i++)
        {
            var line = $"line {i} of a thousand, each another";
            switch (source)
            {
                case "log Endless":
                    logger.LogInformation("{Line}", line);
                    break;
                case "activity Marker":
                    activities.StartActivity(line)?.Dispose();
                    break;
                case "measurement counted":
                    counter.Add(1, new KeyValuePair<string, object?>("key", line));
                    break;
                default:
                    Console.Out.WriteLine(line);
                    break;
            }
        }

        Assert.InRange(output.Kept, Bound / 4, Bound);
        var error = Assert.ThrowsAny<Exception>(output.Text);
        Assert.Contains(source + ": ", error.Message, StringComparison.Ordinal);
    }

    // Read from the compiled assemblies, so that a .razor file or a call written any way counts.
    [Fact]
    public void Every_project_under_src_is_covered_or_exempt_and_no_exempt_project_logs()
    {
        var projects = Directory.EnumerateFiles(RepoLayout.Source, "*.csproj", SearchOption.AllDirectories)
            .Select(p => Path.GetFileNameWithoutExtension(p))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal(projects, Covered.Concat(Exempt.Select(e => e.Project)).Order(StringComparer.Ordinal));
        Assert.All(Exempt, e => Assert.NotEmpty(e.Reason));
        Assert.All(Exempt, e => Assert.Empty(LoggingCalls(AssemblyPath(e.Project)).Select(call => $"{e.Project} calls {call}: move it to Covered.")));
        Assert.All(Covered, project => Assert.NotEmpty(LoggingCalls(AssemblyPath(project))));
    }

    private const string Marker = "Marker";

    /// <summary>Writes <paramref name="what"/> by every way that reaches the search from the whole process.</summary>
    private static void WriteByEachFilteredWay(string what)
    {
        Console.Out.WriteLine($"standard-output-{what}");
        Console.Error.WriteLine($"standard-error-{what}");
        Trace.WriteLine($"trace-{what}");
        using var source = new ActivitySource(Marker);
        source.StartActivity($"activity-{what}")?.Dispose();
        using var meter = new Meter(Marker);
        meter.CreateCounter<long>("counted").Add(1, new KeyValuePair<string, object?>("key", $"measurement-{what}"));
    }

    private static void AssertHeard(string written, string what) => Assert.All(
        ["standard-output", "standard-error", "trace", "activity", "measurement"],
        way => Assert.Contains($"{way}-{what}", written, StringComparison.Ordinal));

    private static string AssemblyPath(string project)
    {
        var output = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var path = Path.Combine(RepoLayout.Source, project, "bin", output.Parent!.Name, output.Name, project + ".dll");
        Assert.True(File.Exists(path), $"{path} is not built; build the solution.");
        return path;
    }

    // The calls of another assembly's logging that an assembly names: the product's one way, and the framework's.
    private static List<string> LoggingCalls(string assembly)
    {
        using var stream = File.OpenRead(assembly);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        var calls = new List<string>();
        foreach (var handle in reader.MemberReferences)
        {
            var member = reader.GetMemberReference(handle);
            if (member.Parent.Kind != HandleKind.TypeReference)
            {
                continue;
            }

            var type = reader.GetTypeReference((TypeReferenceHandle)member.Parent);
            var called = $"{reader.GetString(type.Name)}.{reader.GetString(member.Name)}";
            if (called is "IProductLog.Write" or "LoggerProductLog.Write" or "ILogger.Log"
                || called.StartsWith("LoggerExtensions.", StringComparison.Ordinal)
                || called.StartsWith("LoggerMessage.", StringComparison.Ordinal))
            {
                calls.Add(called);
            }
        }

        return calls;
    }

    private sealed class Marks
    {
        public List<(string Where, string Value)> All { get; } = [];

        public string Current { get; set; } = string.Empty;

        public string Mark()
        {
            var value = $"Zq{All.Count:d3}Marker";
            All.Add((Current, value));
            return value;
        }
    }

    private sealed class Drive(DirectSite a, DirectSite b, EntityRef administrator, Marks marks, IProductLog log)
    {
        public DirectSite Site => a;

        public SiteService A => a.Site;

        public EntityRef Admin => administrator;

        public EntityRef Project { get; set; }

        public EntityRef OtherProject { get; set; }

        public EntityRef Page { get; set; }

        public EntityRef OtherPage { get; set; }

        public EntityRef Revision { get; set; }

        public EntityRef Document { get; set; }

        public EntityRef Version { get; set; }

        public EntityRef Label { get; set; }

        public EntityRef User { get; set; }

        public EntityRef Group { get; set; }

        public EntityRef Profile { get; set; }

        public EntityRef Generation { get; set; }

        public EntityRef Conversation { get; set; }

        public EntityRef OtherConversation { get; set; }

        public EntityRef Question { get; set; }

        public string Mark() => marks.Mark();

        public async Task<T> Commit<T>(Task<LocalWriteOutcome<T>> write) => (await write).AssertCommitted();

        public async Task PeerPulls()
        {
            var pulled = await b.PullFrom(a);
            Assert.Equal(ExchangeOutcome.Completed, pulled.Outcome);
            Assert.NotEmpty(pulled.Delivered);
        }

        public async Task SeedNewPeer()
        {
            await using var seeded = await b.NewInstance();
            await seeded.Site.LoadSeed((await a.Site.ExportSeed(Cancel)).Seed!, new DirectLink(a.Site, DirectSite.SiteB), Cancel);
            Assert.Equal(RestorePhase.Open, (await seeded.Site.CompleteRestore(Cancel)).Phase);
        }

        public async Task SeedChunksAtFault()
        {
            var seed = SeedDocument.FromBytes((await a.Site.ExportSeed(Cancel)).Seed!);
            var altered = seed with { Rows = seed.Rows with { Chunks = [.. seed.Rows.Chunks.Select(c => c with { Text = Mark() })] } };
            await using var seeded = await b.NewInstance();
            var load = await seeded.Site.LoadSeed(altered.ToBytes(), new DirectLink(a.Site, DirectSite.SiteB), Cancel);
            Assert.NotEmpty(load.ChunkSetsAtFault);
        }

        // The peer defers a label for skew, and its database fails, with content in what it says, once the override
        // has accepted it. The peer's clock then catches up.
        public async Task OverrideInterrupted()
        {
            var failure = Mark();
            a.Clock.Advance(TimeSpan.FromSeconds(61));
            await Commit(a.Site.CreateLabel(administrator, Mark(), Cancel));
            await b.PullFrom(a);
            b.Transactions.At(2, () => throw new CounterUnavailableException(failure));
            Assert.NotEqual(0, (await Commit(b.Site.AcceptSkew(administrator, DirectSite.SiteA, Cancel))).StillDeferred);
            b.Clock.Advance(TimeSpan.FromSeconds(61));
            Assert.NotEmpty((await b.PullFrom(a)).FromBuffer);
        }

        public async Task RestorePeerBackup()
        {
            await using var restored = await b.Backup();
            var link = new DirectLink(a.Site, DirectSite.SiteB);
            await restored.Site.RestoreBackup(new RestoreOptions(Rejoin: true, OpenDegradedIfUnreachable: true, StopBeforeReplay: false), link, Cancel);
            var progress = await restored.Site.CompleteRestore(link, Cancel);
            Assert.True(progress.Phase == RestorePhase.Open, $"{progress.Phase} {progress.Mode} {progress.Refusal}");
        }

        public async Task RunRetention()
        {
            // Retention removes what is old and acknowledged by the peer: exchange, age, exchange.
            await Settle();
            a.Clock.Advance(TimeSpan.FromDays(1_000));
            b.Clock.Advance(TimeSpan.FromDays(1_000));
            await Settle();
            var run = await a.Site.RunRetention(Cancel);
            Assert.True(run.Purged.Count > 0 || run.ActivityEventsRemoved > 0, "Retention removed nothing.");
        }

        private async Task Settle()
        {
            for (var round = 0; round < 3; round++)
            {
                await a.PullFrom(b);
                await b.PullFrom(a);
            }
        }

        // The warning of a write-ahead log that could not be truncated for an hour, on a file of its own,
        // whose log holds content: a reader stands in the way of the try of each minute. Where the store gives the
        // warning to its log, on the timer's thread and in no test's flow, the test writes by the other ways too.
        public async Task LogStaysBlocked()
        {
            var time = new ManualTime();
            var beside = new WritesBeside(log, "a-timer-of-the-store");
            await using var site = await FileSite.Create(
                f => new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, f.Connect()) { Log = beside }, new TimersInTheirOwnFlow(time));
            await using var reader = await site.File.Another();
            await using var reading = reader.BeginTransaction(deferred: true);
            await using var read = reader.CreateCommand();
            read.Transaction = reading;
            read.CommandText = "SELECT COUNT(*) FROM sqlite_master";
            await read.ExecuteScalarAsync(Cancel);
            await Commit(site.Site.CreateProject(site.Administrator, Mark(), Mark()));
            time.Advance(TimeSpan.FromMinutes(62));
            Assert.Equal(default, Assert.Single(beside.Flows));
        }

        // The store's other event, raised through the store as it is composed: a database that says, as
        // a connection is opened, that it rolled the transaction back, with content in what it says.
        // Nothing is connected to: the refusal comes before the connection.
        public async Task DatabaseRollsBack()
        {
            var refusal = new PostgresException(
                Mark(), "ERROR", "ERROR", PostgresErrorCodes.DeadlockDetected, detail: Mark());
            await using var store = new EfSiteStore(new SiteDatabaseSettings(SiteDatabaseProviders.PostgreSql, "Host=unused.invalid")
            {
                Log = log,
                Interceptors = [new RefusesConnection(refusal)],
            });
            await Assert.ThrowsAsync<CounterUnavailableException>(() => store.Transactions.Run(new NeverRuns(), Cancel));
        }
    }

    /// <summary>Writes a string by each filtered way wherever the store writes to its log, and notes whose flow that was.</summary>
    private sealed class WritesBeside(IProductLog log, string what) : IProductLog
    {
        public ConcurrentQueue<Flow> Flows { get; } = [];

        public void Write(ProductEvent @event, params LogValue[] values)
        {
            Flows.Enqueue(Flow.Running());
            WriteByEachFilteredWay(what);
            log.Write(@event, values);
        }
    }

    /// <summary>
    /// The time a test moves, whose timers call back as the system's do: in the flow each was made in, or in none if
    /// it was made where the flow is suppressed, and not in that of the test that moves the time.
    /// </summary>
    private sealed class TimersInTheirOwnFlow(ManualTime time) : TimeProvider
    {
        public override long TimestampFrequency => time.TimestampFrequency;

        public override DateTimeOffset GetUtcNow() => time.GetUtcNow();

        public override long GetTimestamp() => time.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var context = ExecutionContext.Capture();
            return time.CreateTimer(
                given =>
                {
                    if (context is not null)
                    {
                        ExecutionContext.Run(context, new ContextCallback(callback), given);
                        return;
                    }

                    // A thread, since a task that is waited for may be run by the thread that waits, in its flow.
                    var thread = new Thread(new ParameterizedThreadStart(callback));
                    thread.UnsafeStart(given);
                    thread.Join();
                },
                state,
                dueTime,
                period);
        }
    }

    private sealed class RefusesConnection(Exception refusal) : DbConnectionInterceptor
    {
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
            throw refusal;
    }

    private sealed class NeverRuns : ISiteTransaction<bool>
    {
        public Task Prepare(ISiteWriter writer, CancellationToken cancellationToken) => throw new UnreachableException();

        public Task<TransactionEnd<bool>> UnderExclusion(ISiteWriter writer, SiteCounter? counter, CancellationToken cancellationToken) =>
            throw new UnreachableException();
    }

    /// <summary>
    /// For which test the code that asks is run: the collection and the test, by xunit's identifiers, which its
    /// context carries to whatever the test starts. There is no test yet where a collection makes a fixture, and
    /// neither where nothing of a test's is carried.
    /// </summary>
    private readonly record struct Flow(string? Collection, string? Test)
    {
        public static Flow Running() => new(TestContext.Current.TestCollection?.UniqueID, TestContext.Current.Test?.UniqueID);

        /// <summary>
        /// Whether what runs in <paramref name="other"/> is this one's or nobody's. A fixture's is that of each test
        /// of its collection, which run one after another.
        /// </summary>
        public bool Hears(Flow other) =>
            other.Collection is null || (other.Collection == Collection && (other.Test is null || Test is null || other.Test == Test));
    }

    /// <summary>What a fixture of this class runs in, kept for the tests.</summary>
    public sealed class MadeForTheClass
    {
        public ExecutionContext Context { get; } = ExecutionContext.Capture()!;

        /// <summary>The <see cref="Flow"/>, as an object since that type is the class's own.</summary>
        internal object RunsIn { get; } = Flow.Running();
    }

    /// <summary>
    /// Everything written while it lives by the test that made it. The log is given to that test's sites alone.
    /// The other ways are the process's: standard output and error, the trace listeners, activities and
    /// measurements reach it from every test that runs beside it, and on PostgreSQL the driver measures each
    /// statement of theirs in some thousands of characters. So of those it keeps what runs in the flow of its own
    /// test, whatever thread that is on, or of a fixture of its collection, and what runs in no test's, such as a
    /// timer that carries no flow; what runs in another test's it lets pass (<see cref="Flow"/>). The instruments that are asked for their value answer once, at the
    /// end, for the whole process.
    /// <para>
    /// A line is kept once, since it is only searched; and past the bound nothing is kept and the search fails.
    /// </para>
    /// </summary>
    private sealed class Output : IDisposable
    {
        // About eight times what the marker test causes on PostgreSQL: four thousand statements, each measured by the
        // driver in up to eight thousand characters, most of them the same lines again.
        private const long Bound = 256L * 1024 * 1024;

        private readonly ConcurrentDictionary<string, bool> _lines = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, long> _characters = new(StringComparer.Ordinal);
        private readonly Func<Flow> _running;
        private readonly Flow _own;
        private readonly long _bound;
        private long _all;
        private readonly ConcurrentDictionary<int, bool> _events = new();
        private readonly StringWriter _standard = new();
        private readonly TextWriter _shared;
        private readonly TextWriter _out = Console.Out;
        private readonly TextWriter _error = Console.Error;
        private readonly TextWriterTraceListener _trace;
        private readonly ActivityListener _activities;
        private readonly MeterListener _meters = new();

        /// <param name="running">Whose flow the caller runs in; xunit's, if not given.</param>
        /// <param name="bound">How many characters may be written, counting a line each time it is.</param>
        public Output(Func<Flow>? running = null, long bound = Bound)
        {
            _running = running ?? Flow.Running;
            _own = _running();
            _bound = bound;
            Assert.NotNull(_own.Collection);
            _shared = TextWriter.Synchronized(_standard);
            Console.SetOut(new Heard(this, _out));
            Console.SetError(new Heard(this, _error));
            _trace = new TextWriterTraceListener(new Heard(this, TextWriter.Null));
            Trace.Listeners.Add(_trace);
            _activities = new ActivityListener
            {
                ShouldListenTo = _ => true,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => Hears ? ActivitySamplingResult.AllDataAndRecorded : ActivitySamplingResult.None,
                ActivityStarted = Record,
                ActivityStopped = Record,
            };
            ActivitySource.AddActivityListener(_activities);
            _meters.InstrumentPublished = (instrument, listener) => listener.EnableMeasurementEvents(instrument);
            _meters.SetMeasurementEventCallback<byte>((i, _, tags, _) => Measured(i, tags));
            _meters.SetMeasurementEventCallback<short>((i, _, tags, _) => Measured(i, tags));
            _meters.SetMeasurementEventCallback<int>((i, _, tags, _) => Measured(i, tags));
            _meters.SetMeasurementEventCallback<long>((i, _, tags, _) => Measured(i, tags));
            _meters.SetMeasurementEventCallback<float>((i, _, tags, _) => Measured(i, tags));
            _meters.SetMeasurementEventCallback<double>((i, _, tags, _) => Measured(i, tags));
            _meters.SetMeasurementEventCallback<decimal>((i, _, tags, _) => Measured(i, tags));
            _meters.Start();
            Factory = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(new Provider(Keep, _events)));
        }

        public ILoggerFactory Factory { get; }

        /// <summary>The identifiers of the events the product's log was given.</summary>
        public ICollection<int> Events => _events.Keys;

        /// <summary>How many characters are kept.</summary>
        public long Kept
        {
            get
            {
                lock (_shared)
                {
                    return _lines.Keys.Sum(l => (long)l.Length) + _standard.GetStringBuilder().Length;
                }
            }
        }

        private bool Hears => _own.Hears(_running());

        public string Text()
        {
            _meters.RecordObservableInstruments();
            Trace.Flush();
            string standard;
            lock (_shared)
            {
                standard = _standard.ToString();
            }

            Assert.True(
                Interlocked.Read(ref _all) <= _bound,
                $"More than {_bound} characters were written, from: "
                    + string.Join("; ", _characters.ToArray().OrderByDescending(c => c.Value).Take(10).Select(c => $"{c.Key}: {c.Value}")));
            return string.Join('\n', _lines.Keys) + '\n' + standard;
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

        private bool Counts(string source, int characters)
        {
            _characters.AddOrUpdate(source, characters, (_, before) => before + characters);
            return Interlocked.Add(ref _all, characters) <= _bound;
        }

        private void Keep(string source, string line)
        {
            if (Counts(source, line.Length))
            {
                _lines.TryAdd(line, true);
            }
        }

        private void Record(Activity activity)
        {
            if (Hears)
            {
                Keep("activity " + activity.Source.Name, string.Join(
                    ' ',
                    [
                        activity.DisplayName,
                        activity.StatusDescription,
                        .. activity.TagObjects.Select(t => $"{t.Key}={t.Value}"),
                        .. activity.Events.Select(e => $"{e.Name} {string.Join(' ', e.Tags.Select(t => $"{t.Key}={t.Value}"))}"),
                        .. activity.Baggage.Select(t => $"{t.Key}={t.Value}"),
                    ]));
            }
        }

        private void Measured(Instrument instrument, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            if (Hears)
            {
                Keep("measurement " + instrument.Name, $"{instrument.Name} {string.Join(' ', tags.ToArray().Select(t => $"{t.Key}={t.Value}"))}");
            }
        }

        /// <summary>Gives what is written to the search, or, from another test, to where it would have gone.</summary>
        private sealed class Heard(Output output, TextWriter others) : TextWriter
        {
            public override Encoding Encoding => others.Encoding;

            public override void Write(char value) => To(1)?.Write(value);

            public override void Write(char[] buffer, int index, int count) => To(count)?.Write(buffer, index, count);

            public override void Write(string? value) => To(value?.Length ?? 0)?.Write(value);

            public override void Flush() => others.Flush();

            private TextWriter? To(int characters) =>
                !output.Hears ? others : output.Counts("standard output, error or trace", characters) ? output._shared : null;
        }
    }

    // A sink that takes external scopes, as the framework's console and event log providers do: the
    // scopes a host opens around a request are written beside the product's own line.
    private sealed class Provider(Action<string, string> keep, ConcurrentDictionary<int, bool> events) : ILoggerProvider, ISupportExternalScope
    {
        private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

        public ILogger CreateLogger(string categoryName) => new Sink(this, keep, events, categoryName);

        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;

        public void Dispose()
        {
        }

        private static string Values(object? state) =>
            state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? string.Join(' ', pairs.Select(p => $"{p.Key}={p.Value}")) + " " + state
                : state?.ToString() ?? string.Empty;

        // Everything a sink is given: the rendered message, the structured values, the exception and the scopes.
        private sealed class Sink(Provider provider, Action<string, string> keep, ConcurrentDictionary<int, bool> events, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => provider._scopes.Push(state);

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (category == LoggerProductLog.Category)
                {
                    events.TryAdd(eventId.Id, true);
                }

                keep("log " + category, $"{category} {logLevel} {eventId.Id} {eventId.Name} {formatter(state, exception)} {Values(state)} {exception}");
                provider._scopes.ForEachScope((scope, to) => to("log " + category, $"{category} scope {Values(scope)}"), keep);
            }
        }
    }
}
