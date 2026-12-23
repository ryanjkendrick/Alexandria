using System.Reflection;
using Alexandria.Core.Logging;
using Alexandria.Core.Tests.Architecture.Fixtures;

namespace Alexandria.Core.Tests.Architecture;

/// <summary>
/// The logging conventions (docs/implementation/logging.md), read from the compiled assemblies of
/// src: nothing logs but through the one way; events and routes are declared in one class for each
/// project, with identifiers of their own; and no value of an event can be made from content.
/// </summary>
public class LoggingRulesTests
{
    private const string Fixtures = "Alexandria.Core.Tests.Architecture.Fixtures.";

    // The one type that calls the framework's logging.
    private const string Adapter = "Alexandria.Infrastructure.Logging.LoggerProductLog";

    // What a value of an event may be made from. A string is not among them: text is content.
    private static readonly Type[] ValueSources =
    [
        typeof(SiteId), typeof(IncarnationId), typeof(EntityId), typeof(ChangeId), typeof(BootId),
        typeof(RecordedPath), typeof(long), typeof(TimeSpan), typeof(Exception),
    ];

    private static bool Writes(string type, string member) =>
        type == "System.Console"
        || (type.StartsWith("Microsoft.Extensions.Logging.", StringComparison.Ordinal)
            && (member.StartsWith("Log", StringComparison.Ordinal) || member.StartsWith("Define", StringComparison.Ordinal) || member == "BeginScope"))
        || (type is "System.Diagnostics.Trace" or "System.Diagnostics.Debug"
            && (member.StartsWith("Write", StringComparison.Ordinal) || member.StartsWith("Trace", StringComparison.Ordinal) || member is "Print" or "Fail"))
        || type is "System.Diagnostics.TraceSource" or "System.Diagnostics.EventLog" or "System.Diagnostics.DiagnosticListener" or "System.Diagnostics.DiagnosticSource"
        || type is "System.Diagnostics.ActivitySource" or "System.Diagnostics.Activity"
        || type == "System.Diagnostics.Tracing.EventSource"
        || type == "System.Diagnostics.Metrics.Meter"
        || member is "LogTo" or "UseLoggerFactory" or "EnableSensitiveDataLogging" or "EnableDetailedErrors" or "UseHttpLogging" or "UseW3CLogging";

    private static bool Declares(string type, string member) =>
        member == ".ctor" && type is "Alexandria.Core.Logging.ProductEvent" or "Alexandria.Core.Logging.RecordedRoute";

    [Fact]
    public void Nothing_under_src_logs_but_through_the_one_way()
    {
        var outside = SourceAssemblies.AllOrFail()
            .SelectMany(a => IlScanner.CallSites(a.Path, Writes))
            .Where(c => c.Type != Adapter)
            .Select(c => $"{c.Assembly}: {c.Type} ({c.Method}) calls {c.Declaring}::{c.Member}; declare an event and write it to IProductLog.");

        Assert.Empty(outside);
    }

    [Fact]
    public void Events_and_routes_are_declared_in_one_events_class_for_each_project()
    {
        var declaring = SourceAssemblies.AllOrFail()
            .SelectMany(a => IlScanner.CallSites(a.Path, Declares))
            .Select(c => (c.Assembly, c.Type))
            .Distinct()
            .ToList();

        Assert.All(declaring, d => Assert.EndsWith("Events", d.Type, StringComparison.Ordinal));
        Assert.Equal(declaring.Count, declaring.DistinctBy(d => d.Assembly).Count());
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

        var factories = typeof(LogValue).GetMethods(BindingFlags.Public | BindingFlags.Static)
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
    public void The_rule_finds_each_way_of_logging_outside_the_one_way(Type fixture)
    {
        var found = IlScanner.CallSites(typeof(LogsThroughTheFramework).Assembly.Location, Writes);

        Assert.Contains(found, c => c.Type == fixture.FullName);
    }

    [Fact]
    public void The_rule_finds_an_event_declared_outside_an_events_class()
    {
        var found = IlScanner.CallSites(typeof(LogsThroughTheFramework).Assembly.Location, Declares);

        Assert.Contains(found, c => c.Type == Fixtures + nameof(DeclaresAnEventElsewhere));
    }
}
