using System.Diagnostics;
using Alexandria.Core.Extraction;

namespace Alexandria.Jobs.Tests.Extraction;

/// <summary>
/// A launcher that is NOT a sandbox: it starts the child with none of the contract. The child has the
/// worker's account, network, environment and open handles, an open standard input and no limits. The
/// launcher runs what it is given whatever the configuration, says that a job timed out and leaves the child
/// running, reads whatever stands where the output should, and never removes a directory. Every attempt of
/// the self-test must succeed against it, which is the proof that each can fail, and the self-test must refuse
/// it. It exists in this test project and nowhere else.
/// </summary>
internal sealed class UnconfinedLauncher(SandboxTestPlace place) : IExtractionSandbox, IDisposable
{
    private readonly PlainProcesses _processes = new();

    public SandboxConfiguration Configuration { get; } = TestConfiguration.Of("not a sandbox", PlainProcesses.Identity);

    public Task<SandboxReadiness> PrepareAsync(CancellationToken cancellationToken) => Task.FromResult(SandboxReadiness.Ready);

    public async Task<ExtractionOutcome> RunAsync(ExtractionJob job, CancellationToken cancellationToken)
    {
        var scratch = Directory.CreateDirectory(Path.Combine(place.ScratchRoot, job.Id.ToString("N"))).FullName;
        await File.WriteAllBytesAsync(Path.Combine(scratch, ExtractCommandLine.SelectionFile), job.Selection.ToBytes(), cancellationToken);
        await using (var copy = File.Create(Path.Combine(scratch, ExtractCommandLine.InputFile)))
        {
            await job.Input.CopyToAsync(copy, cancellationToken);
        }

        // The whole of the worker's environment; the temporary directory in it is the test's own.
        var start = PlainProcesses.Describe(job, scratch);
        foreach (var name in new[] { "TEMP", "TMP", "TMPDIR" })
        {
            start.Environment[name] = place.WorkerTemporary;
        }

        // Only so that the runtime leaves no pipes in that directory for the test to find.
        start.Environment["DOTNET_EnableDiagnostics"] = "0";

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(job.Limits.WallClock);
        var process = _processes.Start(start, job, scratch);
        try
        {
            // Until the end of the streams, whoever holds them.
            var streams = process.ReadAllBytesAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token);
            var (output, error) = await streams;
            var file = Path.Combine(scratch, ExtractCommandLine.OutputFile);
            return new ExtractionOutcome
            {
                End = process.ExitCode == 0 ? ExtractionEnd.Completed : ExtractionEnd.Failed,
                ExitCode = process.ExitCode,
                Output = File.Exists(file) ? await File.ReadAllBytesAsync(file, cancellationToken) : default,
                StandardOutput = output,
                StandardError = error,
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ExtractionOutcome { End = ExtractionEnd.TimedOut };
        }
    }

    public void Dispose() => _processes.Dispose();
}
