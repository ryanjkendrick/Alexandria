using Alexandria.Core.Extraction;
using Alexandria.Jobs.Extraction;

namespace Alexandria.Jobs.Tests.Extraction;

/// <summary>
/// One run of the whole self-test, with real children, over one launcher. A class of tests takes it as its
/// fixture and looks at one attempt per test.
/// </summary>
public abstract class SelfTestRun : IAsyncLifetime
{
    private readonly SandboxTestPlace _place = new();

    public SelfTestResult Result { get; private set; } = new([], "It has not run.");

    /// <summary>Files and directories that were left when the self-test had returned, but for scratch directories.</summary>
    public IReadOnlyList<string> LeftOver { get; private set; } = [];

    /// <summary>What was left where the scratch directories are made.</summary>
    public IReadOnlyList<string> LeftScratch { get; private set; } = [];

    /// <summary>The launcher under test, made for this place.</summary>
    protected abstract IExtractionSandbox Create(SandboxTestPlace place);

    /// <summary>The self-test, for a sandbox whose programs must lie somewhere else.</summary>
    protected virtual SandboxSelfTest SelfTest(SandboxTestPlace place) => place.SelfTest();

    public async ValueTask InitializeAsync()
    {
        var sandbox = Create(_place);
        try
        {
            Result = await SelfTest(_place).RunAsync(sandbox, TestContext.Current.CancellationToken);
            LeftOver =
            [
                .. new[] { _place.DataRoot, _place.Outside, _place.WorkerTemporary }.SelectMany(Directory.EnumerateFileSystemEntries),
                .. _place.Traces(),
            ];
            LeftScratch = [.. Directory.EnumerateFileSystemEntries(_place.ScratchRoot)];
        }
        finally
        {
            (sandbox as IDisposable)?.Dispose();
        }
    }

    public ValueTask DisposeAsync()
    {
        _place.Dispose();
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// The contract of ADR-0015 as tests of a sandbox. A platform's sandbox passes when a class that derives
/// from this one passes:
/// <code>
/// public sealed class ThisSandboxRun : SelfTestRun { protected override IExtractionSandbox Create(SandboxTestPlace place) => ...; }
/// public sealed class ThisSandboxTests(ThisSandboxRun run) : SandboxContractTests&lt;ThisSandboxRun&gt;(run);
/// </code>
/// </summary>
[Collection(ExtractionChildren.Name)]
public abstract class SandboxContractTests<TRun>(TRun run) : IClassFixture<TRun>
    where TRun : SelfTestRun
{
    public static TheoryData<SandboxAttempt> Attempts => [.. SandboxAttempts.All];

    [Theory]
    [MemberData(nameof(Attempts))]
    public void What_the_contract_forbids_is_tried_and_refused(SandboxAttempt attempt)
    {
        var result = run.Result[attempt];
        Assert.True(result.Verdict == MachineOf.Tests.Expect(attempt, AttemptVerdict.Refused), $"{result.Verdict}: {result.Detail}. {run.Result.Failure}");
    }

    [Fact]
    public void The_self_test_accepts_the_sandbox() => Assert.True(run.Result.Passed, run.Result.Reason);

    [Fact]
    public void Nothing_is_left_behind()
    {
        Assert.Empty(run.LeftOver);
        Assert.Empty(run.LeftScratch);
    }
}

/// <summary>What the machine that runs the tests has. Where it has no target for an attempt, that is the verdict to expect.</summary>
internal sealed class MachineOf
{
    private readonly HashSet<SandboxAttempt> _without = [];

    private MachineOf()
    {
        var network = new SystemMachineNetwork();
        if (!network.HasLoopbackV6)
        {
            _without.Add(SandboxAttempt.ConnectLoopbackV6);
        }

        if (!network.Addresses().Any(a => !a.IsIPv6LinkLocal && network.HasRoute(a)))
        {
            _without.Add(SandboxAttempt.ReachOtherAddress);
        }
    }

    public static MachineOf Tests { get; } = new();

    public AttemptVerdict Expect(SandboxAttempt attempt, AttemptVerdict verdict) =>
        _without.Contains(attempt) ? AttemptVerdict.NotApplicable : verdict;
}
