using System.Collections.Concurrent;
using System.Diagnostics;
using Alexandria.Core.Extraction;
using Alexandria.Jobs.Extraction;

namespace Alexandria.Jobs.Tests.Extraction;

/// <summary>What the two test launchers have in common: they start an ordinary process, and leave none behind.</summary>
internal sealed class PlainProcesses : IDisposable
{
    // Every child runs as the account of the tests, whatever is said of it.
    internal static readonly string Identity = new SystemProcessTable().OwnerOf(Environment.ProcessId)!;

    private readonly ConcurrentBag<Process> _started = [];

    public static ProcessStartInfo Describe(ExtractionJob job, string scratch)
    {
        var start = new ProcessStartInfo(job.Program.FileName)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,

            // Not the scratch directory: on Windows a process that stays would keep it from being removed.
            WorkingDirectory = job.Program.Binaries,
        };
        foreach (var argument in job.Program.LeadingArguments.Concat(ExtractCommandLine.For(scratch)))
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }

    public Process Start(ProcessStartInfo start, ExtractionJob job, string scratch)
    {
        var process = Process.Start(start)!;
        _started.Add(process);
        job.Started?.Invoke(new StartedChild(process.Id, scratch, Identity));
        return process;
    }

    public void Dispose()
    {
        foreach (var process in _started)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }

            process.Dispose();
        }
    }
}
