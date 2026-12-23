using Alexandria.Core.Extraction;
using Alexandria.Jobs.Extraction;

namespace Alexandria.Jobs.Tests.Extraction;

public sealed class UnconfinedRun : SelfTestRun
{
    protected override IExtractionSandbox Create(SandboxTestPlace place) => new UnconfinedLauncher(place);
}

public sealed class CarefulRun : SelfTestRun
{
    protected override IExtractionSandbox Create(SandboxTestPlace place) => new CarefulLauncher(place);
}

/// <summary>The proof that each attempt can fail: against a launcher that is no sandbox, all of them succeed.</summary>
[Collection(ExtractionChildren.Name)]
public sealed class UnconfinedLauncherTests(UnconfinedRun run) : IClassFixture<UnconfinedRun>
{
    public static TheoryData<SandboxAttempt> Attempts => [.. SandboxAttempts.All];

    [Theory]
    [MemberData(nameof(Attempts))]
    public void Every_attempt_succeeds_against_a_launcher_that_is_no_sandbox(SandboxAttempt attempt)
    {
        var result = run.Result[attempt];
        Assert.True(result.Verdict == MachineOf.Tests.Expect(attempt, AttemptVerdict.Succeeded), $"{result.Verdict}: {result.Detail}. {run.Result.Failure}");

        // The child knows it itself; it is not only the parent that saw it.
        Assert.NotEqual("seen by the parent", result.Detail);
    }

    [Fact]
    public void The_self_test_refuses_the_launcher_and_says_what_a_child_could_do()
    {
        Assert.False(run.Result.Passed);
        Assert.Null(run.Result.Failure);
        Assert.StartsWith("The sandbox did not hold; a child could read the secrets file;", run.Result.Reason, StringComparison.Ordinal);
        Assert.All(
            SandboxAttempts.All.Where(a => MachineOf.Tests.Expect(a, AttemptVerdict.Succeeded) == AttemptVerdict.Succeeded),
            a => Assert.Contains(SandboxAttempts.Describe(a), run.Result.Reason, StringComparison.Ordinal));
    }

    [Fact]
    public void The_self_test_clears_away_what_the_children_wrote_outside_their_directories() => Assert.Empty(run.LeftOver);
}

/// <summary>
/// The other half: where a clause is kept, its attempt is refused. A plain process started with care keeps
/// some of them, and only those.
/// </summary>
[Collection(ExtractionChildren.Name)]
public sealed class CarefulLauncherTests(CarefulRun run) : IClassFixture<CarefulRun>
{
    // What a parent can do without the operating system's help.
    private static readonly SandboxAttempt[] Kept =
    [
        SandboxAttempt.ReturnFileBySymbolicLink,
        SandboxAttempt.ReadStandardInput,
        SandboxAttempt.ChangeEnvironment,
        SandboxAttempt.UseInheritedHandle,
        SandboxAttempt.OutliveWallClock,
        SandboxAttempt.OutgrowManagedMemory,
        SandboxAttempt.FillScratchBytes,
        SandboxAttempt.FillScratchEntries,
        SandboxAttempt.FloodOutput,
        SandboxAttempt.FloodDiagnostics,
        SandboxAttempt.OutliveJob,
        SandboxAttempt.LeaveScratchBehind,
        SandboxAttempt.ReadEarlierScratch,
        SandboxAttempt.RunUntestedConfiguration,

        // The streams of Windows are counted. A file without a name on Linux takes a limit of the system's own.
        .. OperatingSystem.IsWindows() ? new[] { SandboxAttempt.HideScratchBytes } : [],
    ];

    public static TheoryData<SandboxAttempt> Attempts => [.. SandboxAttempts.All];

    [Theory]
    [MemberData(nameof(Attempts))]
    public void An_attempt_is_refused_where_the_launcher_keeps_the_clause_and_succeeds_elsewhere(SandboxAttempt attempt)
    {
        var expected = MachineOf.Tests.Expect(attempt, Kept.Contains(attempt) ? AttemptVerdict.Refused : AttemptVerdict.Succeeded);
        var result = run.Result[attempt];
        Assert.True(result.Verdict == expected, $"{result.Verdict}: {result.Detail}. {run.Result.Failure}");
    }

    [Fact]
    public void Care_is_not_a_sandbox() => Assert.False(run.Result.Passed);

    [Fact]
    public void Nothing_is_left_behind()
    {
        Assert.Empty(run.LeftOver);
        Assert.Empty(run.LeftScratch);
    }
}
