using System.Diagnostics;
using Clock = System.DateTime;
using static System.Guid;

namespace Alexandria.Core.Tests.Architecture.Fixtures;

// Compiled code that uses banned members in every way C# offers. IlScannerTests scans this assembly
// and expects each type below to be reported for the member it names, and the clean type for nothing.

public static class DirectCall
{
    public static object Run() => DateTime.UtcNow;
}

public static class QualifiedCall
{
    public static object Run() => System.Guid.NewGuid();
}

public static class UsingStaticCall
{
    public static object Run() => NewGuid();
}

public static class AliasCall
{
    public static object Run() => Clock.Now;
}

public static class LineBreakCall
{
    public static object Run() =>
        DateTimeOffset
            .UtcNow;
}

public static class TargetTypedNew
{
    public static object Run()
    {
        Random random = new();
        return random;
    }
}

public static class MethodGroup
{
    public static Func<Guid> Run() => System.Guid.CreateVersion7;
}

public static class LambdaCall
{
    public static Func<DateTime> Run() => () => DateTime.Today;
}

public static class AsyncCall
{
    public static async Task Run()
    {
        await Task.Delay(1);
    }
}

public static class LocalFunctionCall
{
    public static object Run()
    {
        static long Local() => Stopwatch.GetTimestamp();
        return Local();
    }
}

public static class TickCall
{
    public static long Run() => Environment.TickCount64;
}

public static class RandomSources
{
    public static object Run() => new object[] { Random.Shared, System.Security.Cryptography.RandomNumberGenerator.GetInt32(5), Path.GetRandomFileName() };
}

public static class TimerCalls
{
    public static void Run(CancellationTokenSource source, TimeSpan delay)
    {
        Thread.Sleep(1);
        _ = new PeriodicTimer(delay);
        _ = new CancellationTokenSource(delay);
        _ = new Timer(_ => { });
        _ = new System.Timers.Timer();
        source.CancelAfter(delay);
    }
}

public static class SystemProvider
{
    public static TimeProvider Run() => TimeProvider.System;
}

public static class Clean
{
    public static object Run(TimeProvider provider, TimeSpan delay, CancellationToken token)
    {
        _ = Task.Delay(delay, provider, token);
        _ = new PeriodicTimer(delay, provider);
        _ = new CancellationTokenSource(delay, provider);
        _ = new CancellationTokenSource();
        return new object[] { provider.GetUtcNow(), provider.GetTimestamp(), Parse("00000000-0000-0000-0000-000000000000"), Empty, new DateTime(2020, 1, 1) };
    }
}
