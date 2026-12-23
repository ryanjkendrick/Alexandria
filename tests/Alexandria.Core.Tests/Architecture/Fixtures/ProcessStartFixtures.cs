using System.Diagnostics;
using System.Runtime.InteropServices;
using Alexandria.Core.Extraction;
using Microsoft.Win32.SafeHandles;

namespace Alexandria.Core.Tests.Architecture.Fixtures;

// Compiled code that starts processes, for ProcessStartTests to scan. Nothing here runs: the scan reads the IL.

public static class StartsProcess
{
    public static Process? Run() => Process.Start(new ProcessStartInfo("program"));
}

public static class RunsProcess
{
    public static async Task Run() => await Process.RunAsync("program");
}

public static class StartsAndForgets
{
    public static int Run() => Process.StartAndForget("program");
}

public static class StartsHandle
{
    public static SafeProcessHandle Run(ProcessStartInfo info) => SafeProcessHandle.Start(info);
}

public static class LooksAtProcess
{
    public static string Run()
    {
        using var process = Process.GetCurrentProcess();
        return process.StartTime + process.ProcessName;
    }
}

public static class ImportsCreateProcess
{
    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", ExactSpelling = true)]
    private static extern int Create(nint application);

    public static int Run() => Create(0);
}

public static class ImportsExec
{
    [DllImport("libc", EntryPoint = "execve")]
    private static extern int Replace(nint path);

    public static int Run() => Replace(0);
}

public static class ImportsSpawn
{
    [DllImport("libc", EntryPoint = "posix_spawnp")]
    private static extern int Spawn(nint path);

    public static int Run() => Spawn(0);
}

public static class ImportsSpawnWithDescriptor
{
    [DllImport("libc", EntryPoint = "pidfd_spawnp")]
    private static extern int Spawn(nint path);

    public static int Run() => Spawn(0);
}

public static class ImportsSystemCall
{
    [DllImport("libc", EntryPoint = "syscall")]
    private static extern nint Call(nint number);

    public static nint Run() => Call(0);
}

public static class ImportsNative
{
    [DllImport("ntdll.dll", EntryPoint = "NtCreateUserProcess", ExactSpelling = true)]
    private static extern int Create(nint handle);

    public static int Run() => Create(0);
}

public static class UsesVisualBasic
{
    public static int Run() => Microsoft.VisualBasic.Interaction.Shell("program");
}

public static class ImportsWideSystem
{
    [DllImport("ucrtbase.dll", EntryPoint = "_wsystem")]
    private static extern int Run(nint command);

    public static int Run() => Run(0);
}

public static class ImportsUnderscoredSpawn
{
    [DllImport("ucrtbase.dll", EntryPoint = "_spawnv")]
    private static extern nint Spawn(int mode, nint path);

    public static nint Run() => Spawn(0, 0);
}

public static class ImportsWideSpawn
{
    [DllImport("ucrtbase.dll", EntryPoint = "_wspawnvpe")]
    private static extern nint Spawn(int mode, nint path);

    public static nint Run() => Spawn(0, 0);
}

public static class ImportsWideExec
{
    [DllImport("ucrtbase.dll", EntryPoint = "_wexecve")]
    private static extern nint Replace(nint path);

    public static nint Run() => Replace(0);
}

public static class ImportsWidePipe
{
    [DllImport("ucrtbase.dll", EntryPoint = "_wpopen")]
    private static extern nint Open(nint command);

    public static nint Run() => Open(0);
}

public static class ImportsByNumber
{
    [DllImport("shell32.dll", EntryPoint = "#61")]
    private static extern int Unnamed(nint window);

    public static int Run() => Unnamed(0);
}

internal static class FixtureConfiguration
{
    public static SandboxConfiguration Value => new()
    {
        Launcher = "fixture",
        SettingsDigest = SandboxConfiguration.DigestOf("fixture"),
        SystemVersion = "fixture",
        MemoryBytes = 1,
        Processes = 1,
        ScratchBytes = 1,
        Identities = SandboxIdentities.OneForEachJob,
        MostSetAside = SetAsideScratch.None,
    };
}

public sealed class FixtureSandbox : IExtractionSandbox
{
    public SandboxConfiguration Configuration => FixtureConfiguration.Value;

    public Task<SandboxReadiness> PrepareAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ExtractionOutcome> RunAsync(ExtractionJob job, CancellationToken cancellationToken) => throw new NotSupportedException();
}

public abstract class AbstractSandbox : IExtractionSandbox
{
    public SandboxConfiguration Configuration => FixtureConfiguration.Value;

    public Task<SandboxReadiness> PrepareAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

    public abstract Task<ExtractionOutcome> RunAsync(ExtractionJob job, CancellationToken cancellationToken);
}

public class DerivedSandbox : AbstractSandbox
{
    public override Task<ExtractionOutcome> RunAsync(ExtractionJob job, CancellationToken cancellationToken) => throw new NotSupportedException();
}

public class GenericSandbox<T> : AbstractSandbox
{
    public override Task<ExtractionOutcome> RunAsync(ExtractionJob job, CancellationToken cancellationToken) => throw new NotSupportedException();
}

public sealed class GenericallyDerivedSandbox : GenericSandbox<int>;

public interface ISandboxOfItsOwn : IExtractionSandbox;

public abstract class SandboxOfItsOwn : ISandboxOfItsOwn
{
    public abstract SandboxConfiguration Configuration { get; }

    public abstract Task<SandboxReadiness> PrepareAsync(CancellationToken cancellationToken);

    public abstract Task<ExtractionOutcome> RunAsync(ExtractionJob job, CancellationToken cancellationToken);
}

public static class RunsJobOnADerivedSandbox
{
    public static Task<ExtractionOutcome> Run(DerivedSandbox sandbox, ExtractionJob job) => sandbox.RunAsync(job, CancellationToken.None);
}

public static class RunsJobOnAGenericSandbox
{
    public static Task<ExtractionOutcome> Run(GenericSandbox<int> sandbox, ExtractionJob job) => sandbox.RunAsync(job, CancellationToken.None);
}

public static class RunsJobPastTheGate
{
    public static Task<ExtractionOutcome> Run(IExtractionSandbox sandbox, ExtractionJob job) => sandbox.RunAsync(job, CancellationToken.None);
}

public static class RunsJobOnTheSandboxItself
{
    public static Task<ExtractionOutcome> Run(FixtureSandbox sandbox, ExtractionJob job) => sandbox.RunAsync(job, CancellationToken.None);
}
