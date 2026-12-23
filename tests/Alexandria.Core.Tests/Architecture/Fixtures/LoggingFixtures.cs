using System.Diagnostics;
using System.Diagnostics.Metrics;
using Alexandria.Core.Logging;
using Microsoft.Extensions.Logging;

namespace Alexandria.Core.Tests.Architecture.Fixtures;

// Compiled code that logs outside the one way, and declares an event outside an events class.
// LoggingRulesTests scans this assembly and expects each type below to be reported.

public static class LogsThroughTheFramework
{
    public static void Run(ILogger logger) => logger.LogInformation("{Title}", "a title");
}

public static class OpensAScope
{
    public static void Run(ILogger logger) => logger.BeginScope("a title")?.Dispose();
}

public static class WritesToTheConsole
{
    public static void Run() => Console.Error.WriteLine("a title");
}

public static class WritesToTheTrace
{
    public static void Run() => Trace.WriteLine("a title");
}

public static class StartsAnActivity
{
    public static void Run() => new ActivitySource("a").StartActivity("a title")?.Dispose();
}

public static class CreatesAMeter
{
    public static void Run() => new Meter("a").Dispose();
}

public static class DeclaresAnEventElsewhere
{
    public static object Run() => new ProductEvent(1, "Elsewhere", EventSeverity.Error, "Lost.");
}
