using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Alexandria.CounterLoad;

/// <summary>
/// An open loop: arrivals are scheduled at the offered rate whatever the system does, and each write's
/// latency is measured from the time it was scheduled, not from the time it was issued. A stall then
/// counts against every write it delayed, and cannot be hidden by a tool that waits for the system
/// before it offers the next one (the error known as coordinated omission). A write the tool cannot
/// issue on time is issued as soon as it can, and the delay is in its latency.
/// </summary>
public static class OpenLoop
{
    /// <summary>
    /// Offers writes until <paramref name="arrivals"/> have been scheduled or <paramref name="stop"/> is
    /// cancelled, then waits up to <paramref name="drain"/> for the answers. Returns every write offered
    /// and the tick at which the schedule began.
    /// </summary>
    public static async Task<(IReadOnlyList<WriteRecord> Records, long Start)> Run(
        Workload workload,
        double ratePerSecond,
        long? arrivals,
        WorkloadShape shape,
        TimeSpan drain,
        long start,
        CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(workload);
        var records = new List<WriteRecord>();
        var tasks = new List<Task>();
        var random = new Random(shape.Seed);

        // The schedule is kept by a thread of its own, which sleeps while the next arrival is far off
        // and spins for the last twenty milliseconds, so that arrivals are as punctual as the machine
        // allows and wait on neither the thread pool nor a timer that fires every 15 milliseconds. It
        // occupies one processor while a run lasts.
        await Task.Factory.StartNew(
            () =>
            {
                for (long i = 0; arrivals is null || i < arrivals; i++)
                {
                    var due = start + ArrivalSchedule.OffsetTicks(i, ratePerSecond, Stopwatch.Frequency);
                    if (!WaitUntil(due, stop))
                    {
                        break;
                    }

                    var record = new WriteRecord
                    {
                        Kind = random.NextDouble() < shape.BulkyShare ? WriteKind.Bulky : WriteKind.Small,
                        Scheduled = due,
                    };
                    records.Add(record);
                    tasks.Add(workload.Issue(record, CancellationToken.None));
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        try
        {
            await Task.WhenAll(tasks).WaitAsync(drain);
        }
        catch (TimeoutException)
        {
            // What is still running when the drain ends stays unanswered in the report.
        }

        return (records, start);
    }

    /// <summary>A start a little way ahead, so that the first arrival is not already late.</summary>
    public static long StartAhead() => Stopwatch.GetTimestamp() + (Stopwatch.Frequency / 20);

    private static bool WaitUntil(long due, CancellationToken stop)
    {
        while (true)
        {
            var remaining = due - Stopwatch.GetTimestamp();
            if (remaining <= 0)
            {
                return true;
            }

            if (stop.IsCancellationRequested)
            {
                return false;
            }

            var milliseconds = remaining * 1000.0 / Stopwatch.Frequency;
            if (milliseconds > 20)
            {
                // Far enough off to sleep through, whatever the timer's resolution: on current Windows a
                // sleep of a millisecond can last fifteen, and the process cannot ask for better.
                Thread.Sleep(1);
            }
            else
            {
                Thread.SpinWait(20);
            }
        }
    }
}

/// <summary>A closed loop: a fixed number of writers, each issuing its next write as soon as the last is answered.</summary>
public static class ClosedLoop
{
    public static async Task<IReadOnlyList<WriteRecord>> Run(
        Workload workload, int writers, WorkloadShape shape, TimeSpan duration, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(workload);
        var records = new ConcurrentQueue<WriteRecord>();
        var end = Stopwatch.GetTimestamp() + (long)(duration.TotalSeconds * Stopwatch.Frequency);
        var tasks = Enumerable.Range(0, writers).Select(w => Task.Run(async () =>
        {
            var random = new Random(shape.Seed + w);
            while (Stopwatch.GetTimestamp() < end && !stop.IsCancellationRequested)
            {
                var record = new WriteRecord
                {
                    Kind = random.NextDouble() < shape.BulkyShare ? WriteKind.Bulky : WriteKind.Small,
                    Scheduled = Stopwatch.GetTimestamp(),
                };
                records.Enqueue(record);
                await workload.Issue(record, CancellationToken.None);
            }
        }));
        await Task.WhenAll(tasks);
        return [.. records];
    }
}

/// <summary>
/// On Windows a timer fires about every 15 milliseconds unless the process asks for finer ones, which
/// would make arrivals bunch in threes. The request lasts as long as the process.
/// </summary>
public static class TimerResolution
{
    public static void Request()
    {
        if (OperatingSystem.IsWindows())
        {
            _ = TimeBeginPeriod(1);
        }
    }

    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint milliseconds);
}
