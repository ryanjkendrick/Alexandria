using System.Diagnostics;
using Alexandria.Core.Extraction;
using Alexandria.Jobs.Extraction;

namespace Alexandria.Jobs.Tests.Extraction;

/// <summary>
/// Also NOT a sandbox: an ordinary process started with all the care a parent can take without the
/// operating system's help, and with the product's own parts for the parent's side. It shows two things: that
/// an attempt is refused, and not only ever successful, where its clause is kept; and that care is not
/// enough, since the self-test refuses this launcher too.
/// </summary>
internal sealed class CarefulLauncher(SandboxTestPlace place) : IExtractionSandbox, IDisposable
{
    private static readonly TimeSpan BetweenCounts = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan ForTheStreams = TimeSpan.FromSeconds(1);

    private readonly PlainProcesses _processes = new();

    public SandboxConfiguration Configuration { get; } = TestConfiguration.Of("careful, and not a sandbox", PlainProcesses.Identity);

    public Task<SandboxReadiness> PrepareAsync(CancellationToken cancellationToken) =>
        Task.FromResult(SandboxReadiness.Ready with { SetAside = ExtractionScratch.ClearLeftOver(place.ScratchRoot) });

    public async Task<ExtractionOutcome> RunAsync(ExtractionJob job, CancellationToken cancellationToken)
    {
        if (job.Configuration != Configuration)
        {
            return ExtractionOutcome.NotRun("The configuration is another.");
        }

        var scratch = ExtractionScratch.Create(place.ScratchRoot, job.Id);
        ExtractionOutcome? outcome = null;
        try
        {
            outcome = await RunInAsync(scratch, job, cancellationToken);
        }
        finally
        {
            var left = scratch.Remove();
            outcome = outcome is null ? null : outcome with { SetAside = left };
        }

        return outcome!;
    }

    public void Dispose() => _processes.Dispose();

    private async Task<ExtractionOutcome> RunInAsync(ExtractionScratch scratch, ExtractionJob job, CancellationToken cancellationToken)
    {
        if (!await scratch.FillAsync(job.Selection, job.Input, job.Limits.InputBytes, cancellationToken))
        {
            return new ExtractionOutcome { End = ExtractionEnd.InputTooLarge };
        }

        // The limit of the configuration holds as well, by the only means there are here.
        var limits = job.Limits with { ScratchBytes = Math.Min(job.Limits.ScratchBytes, Configuration.ScratchBytes) };
        var start = PlainProcesses.Describe(job, scratch.Directory);
        start.InheritedHandles = [];
        start.Environment.Clear();
        foreach (var (name, value) in ExtractionEnvironment.For(Configuration, scratch.Directory))
        {
            start.Environment[name] = value;
        }

        var process = _processes.Start(start, job, scratch.Directory);
        process.StandardInput.Close();
        using var abandon = new CancellationTokenSource();
        var output = BoundedCapture.ReadAsync(process.StandardOutput.BaseStream, job.Limits.DiagnosticBytes, abandon.Token);
        var error = BoundedCapture.ReadAsync(process.StandardError.BaseStream, job.Limits.DiagnosticBytes, abandon.Token);
        var endedAt = await UntilEndedAsync(process, scratch, limits, cancellationToken);

        // Not for as long as somebody else holds them.
        await ((Task)Task.WhenAll(output, error)).WaitAsync(ForTheStreams, CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await abandon.CancelAsync();
        var outcome = new ExtractionOutcome
        {
            End = ExtractionEnd.Failed,
            ExitCode = process.ExitCode,
            StandardOutput = output.IsCompletedSuccessfully ? await output : default,
            StandardError = error.IsCompletedSuccessfully ? await error : default,
        };
        if (endedAt is not null || process.ExitCode != 0)
        {
            return outcome with { End = endedAt ?? ExtractionEnd.Failed };
        }

        if (scratch.Exceeds(limits, childHasGone: true))
        {
            return outcome with { End = ExtractionEnd.ScratchExceeded };
        }

        var read = scratch.ReadOutput(job.Limits.OutputBytes);
        return read.Kind switch
        {
            ScratchFileKind.Read => outcome with { End = ExtractionEnd.Completed, Output = read.Content },
            ScratchFileKind.TooLarge => outcome with { End = ExtractionEnd.OutputTooLarge },
            _ => outcome,
        };
    }

    /// <summary>Waits for the child, and ends it at a limit, which it returns.</summary>
    private static async Task<ExtractionEnd?> UntilEndedAsync(
        Process process, ExtractionScratch scratch, ExtractionLimits limits, CancellationToken cancellationToken)
    {
        var from = Stopwatch.StartNew();
        var ended = process.WaitForExitAsync(CancellationToken.None);
        while (await Task.WhenAny(ended, Task.Delay(BetweenCounts, CancellationToken.None)) != ended)
        {
            ExtractionEnd? limit = from.Elapsed > limits.WallClock ? ExtractionEnd.TimedOut
                : scratch.Exceeds(limits, childHasGone: false) ? ExtractionEnd.ScratchExceeded
                : null;
            if (limit is not null || cancellationToken.IsCancellationRequested)
            {
                process.Kill(entireProcessTree: true);
                await ended;
                cancellationToken.ThrowIfCancellationRequested();
                return limit;
            }
        }

        return null;
    }
}
