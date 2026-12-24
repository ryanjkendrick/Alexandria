using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Alexandria.Core.Logging;
using Alexandria.Core.Tests.Architecture.Fixtures;

namespace Alexandria.Core.Tests.Architecture;

/// <summary>
/// The logging conventions (docs/implementation/logging.md), read from the compiled assemblies of
/// src: nothing logs but through the one way; events and routes are declared in the static
/// initialisation of one class for each project, with identifiers of their own; and no value of an
/// event and no recorded path can be made from content.
/// </summary>
/// <remarks>
/// Known gaps, which review must cover: writing content to a file; a call made by reflection; an
/// exception whose message holds content and reaches a host that records it; the logging settings of
/// a host (levels, scopes, providers), and what the framework and the libraries log themselves; an
/// <c>EventListener</c> or a raw standard stream opened and written as any stream is; and a template
/// built in an events class's static initialisation from something that class can reach there.
/// </remarks>
public class LoggingRulesTests
{
    // The one type that calls the framework's logging.
    private const string Adapter = "Alexandria.Infrastructure.Logging.LoggerProductLog";

    // The program of the sandbox self-test is exempt from the rule on the console, and from that alone. It is the
    // fixture that a sandbox confines, and no part of the running product: it has no log, and reports to its parent by its
    // streams and its exit code, which are what it is there to try (ADR-0015).
    private const string SelfTestProgram = "Alexandria.SandboxSelfTest";

    // What a value of an event may be made from. A string is not among them: text is content.
    private static readonly Type[] ValueSources =
    [
        typeof(SiteId), typeof(IncarnationId), typeof(EntityId), typeof(ChangeId), typeof(BootId),
        typeof(RecordedPath), typeof(long), typeof(TimeSpan), typeof(Exception),
    ];

    private static bool Writes(string type, string member) =>
        type == "System.Console"
        || (type == "System.Environment" && member == "FailFast")
        || type.EndsWith(".IHttpMetricsTagsFeature", StringComparison.Ordinal)
        || (type.StartsWith("Microsoft.Extensions.Logging.", StringComparison.Ordinal)
            && (member.StartsWith("Log", StringComparison.Ordinal) || member.StartsWith("Define", StringComparison.Ordinal) || member == "BeginScope"))
        || (type is "System.Diagnostics.Trace" or "System.Diagnostics.Debug"
            && (member.StartsWith("Write", StringComparison.Ordinal) || member.StartsWith("Trace", StringComparison.Ordinal) || member is "Print" or "Fail" or "Assert"))
        || type is "System.Diagnostics.TraceSource" or "System.Diagnostics.EventLog" or "System.Diagnostics.DiagnosticListener" or "System.Diagnostics.DiagnosticSource"
        || type is "System.Diagnostics.ActivitySource" or "System.Diagnostics.Activity"
        || type == "System.Diagnostics.Tracing.EventSource"
        || type == "System.Diagnostics.Metrics.Meter"
        || member is "LogTo" or "UseLoggerFactory" or "EnableSensitiveDataLogging" or "EnableDetailedErrors" or "UseHttpLogging" or "UseW3CLogging";

    private static bool Declares(string type, string member) =>
        member == ".ctor" && type is "Alexandria.Core.Logging.ProductEvent" or "Alexandria.Core.Logging.RecordedRoute";

    private static bool IsOfTheSelfTest(CallSite call) => call.Assembly == SelfTestProgram && call.Declaring == "System.Console";

    [Fact]
    public void Nothing_under_src_logs_but_through_the_one_way()
    {
        var outside = SourceAssemblies.AllOrFail()
            .SelectMany(a => IlScanner.CallSites(a.Path, Writes))
            .Where(c => c.Type != Adapter)
            .Where(c => !IsOfTheSelfTest(c))
            .Select(c => $"{c.Assembly}: {c.Type} ({c.Method}) calls {c.Declaring}::{c.Member}; declare an event and write it to IProductLog.");

        Assert.Empty(outside);
    }

    // The constructions of an event or a route anywhere but in the static initialisation of a class
    // named ...Events: in a method or a property, its template could be built from what it is given.
    private static List<CallSite> DeclaredElsewhere(string assembly) =>
        [.. IlScanner.CallSites(assembly, Declares)
            .Where(c => !c.Type.EndsWith("Events", StringComparison.Ordinal) || c.Method != c.Type + "..cctor")];

    // The calls of a constructor that the assembly itself declares, which CallSites does not resolve.
    private static List<string> OwnConstructions(string assembly, params string[] types)
    {
        using var stream = File.OpenRead(assembly);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        var found = new List<string>();
        foreach (var handle in reader.MethodDefinitions)
        {
            var method = reader.GetMethodDefinition(handle);
            if (method.RelativeVirtualAddress == 0)
            {
                continue;
            }

            var il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes() ?? [];
            foreach (var (kind, token) in IlScanner.Instructions(il))
            {
                // A string's token is not an entity's.
                if (kind != System.Reflection.Emit.OperandType.InlineMethod || MetadataTokens.EntityHandle(token) is not { Kind: HandleKind.MethodDefinition } operand)
                {
                    continue;
                }

                var called = reader.GetMethodDefinition((MethodDefinitionHandle)operand);
                var type = reader.GetString(reader.GetTypeDefinition(called.GetDeclaringType()).Name);
                if (reader.GetString(called.Name) == ".ctor" && types.Contains(type))
                {
                    found.Add($"{reader.GetString(reader.GetTypeDefinition(method.GetDeclaringType()).Name)}.{reader.GetString(method.Name)} constructs a {type}");
                }
            }
        }

        return found;
    }

    private static List<string> Implementations(string assembly)
    {
        using var stream = File.OpenRead(assembly);
        using var pe = new PEReader(stream);
        var reader = pe.GetMetadataReader();
        var found = new List<string>();
        foreach (var handle in reader.TypeDefinitions)
        {
            var type = reader.GetTypeDefinition(handle);
            foreach (var implementation in type.GetInterfaceImplementations())
            {
                var implemented = reader.GetInterfaceImplementation(implementation).Interface;
                if (implemented.Kind == HandleKind.TypeReference
                    && reader.GetString(reader.GetTypeReference((TypeReferenceHandle)implemented).Name) == nameof(IProductLog))
                {
                    found.Add($"{reader.GetString(type.Namespace)}.{reader.GetString(type.Name)}");
                }
            }
        }

        return found;
    }

    [Fact]
    public void Events_and_routes_are_declared_in_one_events_class_for_each_project()
    {
        var assemblies = SourceAssemblies.AllOrFail();

        Assert.Empty(assemblies.SelectMany(a => DeclaredElsewhere(a.Path)).Select(c => $"{c.Assembly}: {c.Method} constructs a {c.Declaring}."));

        var declaring = assemblies
            .SelectMany(a => IlScanner.CallSites(a.Path, Declares))
            .Select(c => (c.Assembly, c.Type))
            .Distinct()
            .ToList();
        Assert.Equal(declaring.Count, declaring.DistinctBy(d => d.Assembly).Count());
    }

    // Core declares the types, so a construction there is of its own assembly and is read apart. It
    // declares no event and no route: a project that logs from Core would need this changed.
    [Fact]
    public void Core_declares_no_event_and_no_route()
    {
        var core = SourceAssemblies.AllOrFail().Single(a => a.Name == "Alexandria.Core").Path;

        Assert.Empty(OwnConstructions(core, nameof(ProductEvent), nameof(RecordedRoute)));

        // The reading finds a construction that is there.
        Assert.NotEmpty(OwnConstructions(core, nameof(RecordedPath), "Silent"));
    }

    [Fact]
    public void The_product_has_one_implementation_of_its_log()
    {
        var implementations = SourceAssemblies.AllOrFail()
            .Where(a => a.Name != "Alexandria.Core")
            .SelectMany(a => Implementations(a.Path));

        Assert.Equal([Adapter], implementations);
    }

    [Fact]
    public void A_recorded_path_is_made_from_a_route_and_a_capability_and_nothing_else()
    {
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

        var sources = typeof(RecordedPath).GetMethods(All)
            .Where(m => m.ReturnType == typeof(RecordedPath))
            .Select(m => $"{m.Name}({string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name))})")
            .Order(StringComparer.Ordinal);

        Assert.Equal(["Of(RecordedRoute, String)", "get_Unrouted()"], sources);
        Assert.Empty(typeof(RecordedPath).GetFields(All));
        Assert.Empty(typeof(RecordedPath).GetConstructors());
        Assert.All(typeof(RecordedPath).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance), c => Assert.True(c.IsPrivate));
    }

    [Fact]
    public void Each_event_has_an_identifier_of_its_own()
    {
        var events = SourceAssemblies.AllOrFail()
            .SelectMany(a => IlScanner.CallSites(a.Path, Declares).Select(c => (a.Path, c.Type)))
            .Distinct()
            .SelectMany(d => Assembly.LoadFrom(d.Path).GetType(d.Type, throwOnError: true)!.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
            .Where(f => f.FieldType == typeof(ProductEvent))
            .Select(f => (ProductEvent)f.GetValue(null)!)
            .ToList();

        Assert.NotEmpty(events);
        Assert.Equal(events.Count, events.Select(e => e.Id).Distinct().Count());
    }

    [Fact]
    public void No_value_of_an_event_can_be_made_from_content()
    {
        Assert.Empty(typeof(LogValue).GetConstructors());

        Assert.All(typeof(LogValue).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance), c => Assert.True(c.IsPrivate));
        var factories = typeof(LogValue).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .Where(m => m.ReturnType == typeof(LogValue))
            .ToList();
        Assert.NotEmpty(factories);
        Assert.All(factories, factory =>
        {
            var source = Assert.Single(factory.GetParameters()).ParameterType;
            Assert.True(
                ValueSources.Contains(source) || (source.IsGenericMethodParameter && source.GetGenericParameterConstraints().Contains(typeof(Enum))),
                $"LogValue.{factory.Name} takes a {source.Name}, which may hold content.");
        });
    }

    [Theory]
    [InlineData(typeof(LogsThroughTheFramework))]
    [InlineData(typeof(OpensAScope))]
    [InlineData(typeof(WritesToTheConsole))]
    [InlineData(typeof(WritesToTheTrace))]
    [InlineData(typeof(StartsAnActivity))]
    [InlineData(typeof(CreatesAMeter))]
    [InlineData(typeof(AssertsWithAMessage))]
    [InlineData(typeof(EndsTheProcessWithAMessage))]
    public void The_rule_finds_each_way_of_logging_outside_the_one_way(Type fixture)
    {
        var found = IlScanner.CallSites(typeof(LogsThroughTheFramework).Assembly.Location, Writes);

        Assert.Contains(found, c => c.Type == fixture.FullName);
    }

    // What no fixture here can compile: Debug is left out of a release build, and the request
    // metrics belong to ASP.NET, which the tests do not reference.
    [Theory]
    [InlineData("System.Diagnostics.Debug", "Assert")]
    [InlineData("Microsoft.AspNetCore.Http.Features.IHttpMetricsTagsFeature", "get_Tags")]
    public void The_rule_names_the_ways_no_fixture_compiles(string type, string member)
    {
        Assert.True(Writes(type, member));
    }

    [Theory]
    [InlineData(typeof(DeclaresAnEventElsewhere))]
    [InlineData(typeof(BuildsAnEventFromATitleEvents))]
    [InlineData(typeof(BuildsARouteFromATitleEvents))]
    public void The_rule_finds_an_event_or_route_declared_outside_an_events_classs_initialisation(Type fixture)
    {
        var found = DeclaredElsewhere(typeof(LogsThroughTheFramework).Assembly.Location);

        Assert.Contains(found, c => c.Type == fixture.FullName);
    }
}
