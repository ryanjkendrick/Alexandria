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

public static class WaitCalls
{
    public static void Run(
        Task task, Task<int> typed, SemaphoreSlim semaphoreSlim, ManualResetEventSlim slim, ManualResetEvent handle,
        Mutex mutex, Semaphore semaphore, object gate, Thread thread, CancellationToken token)
    {
        task.Wait(1);
        typed.Wait(TimeSpan.Zero);
        Task.WaitAll([task], 1);
        Task.WaitAny([task], TimeSpan.Zero);
        semaphoreSlim.Wait(1);
        _ = semaphoreSlim.WaitAsync(TimeSpan.Zero);
        slim.Wait(1);
        handle.WaitOne(1);
        mutex.WaitOne(1);
        semaphore.WaitOne(TimeSpan.Zero);
        WaitHandle.WaitAll([handle], 1);
        WaitHandle.WaitAny([handle], 1);
        Monitor.Wait(gate, 1);
        Monitor.TryEnter(gate, 1);
        thread.Join(1);
        SpinWait.SpinUntil(() => true, 1);
        _ = task.WaitAsync(TimeSpan.Zero);
        _ = typed.WaitAsync(TimeSpan.Zero, token);
    }
}

public static class AllowedWaits
{
    public static void Run(
        Task task, Task<int> typed, SemaphoreSlim semaphoreSlim, ManualResetEventSlim slim, ManualResetEvent handle,
        object gate, Thread thread, TimeProvider provider, CancellationToken token)
    {
        task.Wait();
        task.Wait(token);
        semaphoreSlim.Wait();
        semaphoreSlim.Wait(token);
        slim.Wait();
        handle.WaitOne();
        Monitor.Wait(gate);
        Monitor.TryEnter(gate);
        thread.Join();
        SpinWait.SpinUntil(() => true);
        new SpinWait().SpinOnce();
        _ = task.WaitAsync(token);
        _ = task.WaitAsync(TimeSpan.Zero, provider);
        _ = typed.WaitAsync(TimeSpan.Zero, provider, token);
    }
}

public static class TypeTokens
{
    private static T Echo<T>() => default!;

    public static object Run() => new object?[]
    {
        typeof(Random),
        Activator.CreateInstance<Random>(),
        typeof(Stopwatch),
        Echo<System.Security.Cryptography.RandomNumberGenerator>(),
        new List<Random>(),
    };
}

public static class SqlStrings
{
    public static string[] Run() =>
    [
        "SELECT NOW()",
        "select Current_Timestamp",
        "insert default gen_random_uuid()",
        "SELECT strftime('%s', 'now')",
        "SELECT datetime('now')",
        "SELECT 1",
    ];
}

public static class Outer
{
    public static object Run() => DateTime.Now;

    public static class Inner
    {
        public static Func<object> Run() => () => Guid.NewGuid();
    }
}

// A jump table in the method body: the scanner must step over it exactly, or it reads on from
// inside the table and misses, or misreads, what follows.
public static class AfterSwitch
{
    public static object Run(int value)
    {
        var text = string.Empty;
        switch (value)
        {
            case 0:
                text = "zero";
                break;
            case 1:
                text = "one";
                break;
            case 2:
                text = "two";
                break;
            case 3:
                text = "three";
                break;
            case 4:
                text = "four";
                break;
            case 5:
                text = "five";
                break;
        }

        return text + Guid.NewGuid();
    }
}
