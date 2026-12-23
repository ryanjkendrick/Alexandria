using Alexandria.Core.Tests.Architecture.Fixtures;
using Alexandria.Testing;

namespace Alexandria.Core.Tests.Architecture;

/// <summary>
/// No production path starts an extraction child except through the sandbox interface of ADR-0015, and
/// nothing asks a sandbox to run a job but the gate and the self-test that opens it.
/// </summary>
public class ProcessStartTests
{
    private const string Fixtures = "Alexandria.Core.Tests.Architecture.Fixtures.";

    private static readonly string OwnAssembly = typeof(StartsProcess).Assembly.Location;

    [Fact]
    public void Production_code_starts_no_process_outside_a_sandbox_and_the_exceptions()
    {
        var assemblies = SourceAssemblies.AllOrFail();
        var sandboxes = ProcessStarts.SandboxesIn(assemblies.Select(a => a.Path));
        var permitted = Listed("sandbox-exceptions.txt", 3).Select(e => e[1]).ToHashSet();
        Assert.True(
            sandboxes.IsSubsetOf(permitted),
            string.Join(Environment.NewLine, sandboxes.Except(permitted).Select(s => $"{s} is an IExtractionSandbox that sandbox-exceptions.txt does not name. What it starts is confined by nothing but itself (ADR-0015): it is listed when it passes the contract's tests.")));
        Assert.True(
            permitted.IsSubsetOf(sandboxes),
            string.Join(Environment.NewLine, permitted.Except(sandboxes).Select(s => $"sandbox-exceptions.txt lists {s}, which is no sandbox.")));

        var starts = assemblies.SelectMany(a => ProcessStarts.In(a.Path))
            .Where(s => !ProcessStarts.IsOrLiesIn(s.Type, permitted))
            .ToList();
        var exceptions = Listed("process-start-exceptions.txt", 4);

        var unexcused = starts.Where(s => !exceptions.Any(e => Covers(e, s))).ToList();
        Assert.True(
            unexcused.Count == 0,
            string.Join(Environment.NewLine, unexcused.Select(s => $"{s.Assembly}: {s.Type} uses {s.Member}; an extraction child is started by an IExtractionSandbox alone (ADR-0015). List any other process in process-start-exceptions.txt with a reason.")));

        var stale = exceptions.Where(e => !starts.Any(s => Covers(e, s))).ToList();
        Assert.True(
            stale.Count == 0,
            string.Join(Environment.NewLine, stale.Select(e => $"process-start-exceptions.txt lists {e[0]} | {e[1]} | {e[2]}, which no longer occurs.")));
    }

    [Fact]
    public void Only_the_gate_and_the_self_test_run_a_job_in_a_sandbox()
    {
        var assemblies = SourceAssemblies.AllOrFail();
        var sandboxes = ProcessStarts.SandboxesIn(assemblies.Select(a => a.Path));

        var elsewhere = assemblies.SelectMany(a => ProcessStarts.JobsRunElsewhere(a.Path, sandboxes)).ToList();

        Assert.True(
            elsewhere.Count == 0,
            string.Join(Environment.NewLine, elsewhere.Select(c => $"{c.Assembly}: {c.Type} ({c.Method}) runs a job in a sandbox; only ExtractionGate may, once the self-test has passed.")));

        // The two that may are there, so the scan knows the call it looks for.
        var calls = assemblies.SelectMany(a => IlScanner.CallSites(a.Path, (t, m) => t == ProcessStarts.Sandbox && m == "RunAsync"));
        Assert.Equal(ProcessStarts.MayRunJobs.Order(), calls.Select(c => c.Type.Split('+')[0]).Distinct().Order());
    }

    [Theory]
    [InlineData("StartsProcess", "System.Diagnostics.Process::Start")]
    [InlineData("StartsProcess", "System.Diagnostics.ProcessStartInfo::.ctor")]
    [InlineData("RunsProcess", "System.Diagnostics.Process::RunAsync")]
    [InlineData("StartsAndForgets", "System.Diagnostics.Process::StartAndForget")]
    [InlineData("StartsHandle", "Microsoft.Win32.SafeHandles.SafeProcessHandle::Start")]
    [InlineData("ImportsCreateProcess", "import::CreateProcessW")]
    [InlineData("ImportsExec", "import::execve")]
    [InlineData("ImportsSpawn", "import::posix_spawnp")]
    [InlineData("ImportsSpawnWithDescriptor", "import::pidfd_spawnp")]
    [InlineData("ImportsSystemCall", "import::syscall")]
    [InlineData("ImportsNative", "import::NtCreateUserProcess")]
    [InlineData("ImportsWideSystem", "import::_wsystem")]
    [InlineData("ImportsUnderscoredSpawn", "import::_spawnv")]
    [InlineData("ImportsWideSpawn", "import::_wspawnvpe")]
    [InlineData("ImportsWideExec", "import::_wexecve")]
    [InlineData("ImportsWidePipe", "import::_wpopen")]
    [InlineData("ImportsByNumber", "import::#61")]
    [InlineData("UsesVisualBasic", "Microsoft.VisualBasic.Interaction::Shell")]
    public void Each_way_of_starting_a_process_is_found(string fixture, string member) =>
        Assert.Contains(ProcessStarts.In(OwnAssembly), s => s.Type == Fixtures + fixture && s.Member == member);

    [Fact]
    public void Looking_at_a_process_is_not_starting_one() =>
        Assert.DoesNotContain(ProcessStarts.In(OwnAssembly), s => s.Type == Fixtures + "LooksAtProcess");

    [Fact]
    public void A_job_run_past_the_gate_is_found_through_the_interface_and_on_the_sandbox_itself()
    {
        var sandboxes = ProcessStarts.SandboxesIn([OwnAssembly]);
        Assert.Equal(
            new[] { "AbstractSandbox", "DerivedSandbox", "FixtureSandbox", "GenericSandbox`1", "GenericallyDerivedSandbox", "ISandboxOfItsOwn", "SandboxOfItsOwn" }.Select(n => Fixtures + n),
            sandboxes.Order(StringComparer.Ordinal));

        var types = ProcessStarts.JobsRunElsewhere(OwnAssembly, sandboxes).Select(c => c.Type).ToList();

        Assert.Contains(Fixtures + "RunsJobPastTheGate", types);
        Assert.Contains(Fixtures + "RunsJobOnTheSandboxItself", types);
        Assert.Contains(Fixtures + "RunsJobOnADerivedSandbox", types);
        Assert.Contains(Fixtures + "RunsJobOnAGenericSandbox", types);
    }

    private static IReadOnlyList<IReadOnlyList<string>> Listed(string file, int parts) =>
        [.. ExceptionList.Parse(File.ReadAllText(Path.Combine(RepoLayout.Tests, "Alexandria.Core.Tests", "Architecture", file)), parts, file)];

    private static bool Covers(IReadOnlyList<string> exception, ProcessStart start) =>
        exception[0] == start.Assembly && exception[1] == start.Type && exception[2] == start.Member;
}
