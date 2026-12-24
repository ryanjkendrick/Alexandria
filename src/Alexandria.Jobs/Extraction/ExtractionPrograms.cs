using Alexandria.Core.Extraction;

namespace Alexandria.Jobs.Extraction;

/// <summary>
/// The two programs that run as an extraction child: the product's own, and the self-test's. They lie in one
/// directory, so that one grant of access covers both.
/// </summary>
public sealed record ExtractionPrograms(ExtractionProgram Product, ExtractionProgram SelfTest)
{
    private const string ProductName = "Alexandria.Cli";
    private const string SelfTestName = "Alexandria.SandboxSelfTest";

    /// <summary>The programs of an installation that carries its own runtime.</summary>
    public static ExtractionPrograms WithTheirRuntimeIn(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        return new(Program(ProductName), Program(SelfTestName));

        ExtractionProgram Program(string name) =>
            new(Path.Combine(directory, OperatingSystem.IsWindows() ? name + ".exe" : name), [], directory, null);
    }

    /// <summary>The programs of an installation that uses a runtime of the machine.</summary>
    /// <param name="directory">Where the programs lie.</param>
    /// <param name="runtime">The runtime's root directory, with its host in it.</param>
    public static ExtractionPrograms RunBy(string runtime, string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runtime);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        return new(Program(ProductName), Program(SelfTestName));

        ExtractionProgram Program(string name) =>
            new(Path.Combine(runtime, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"), [Path.Combine(directory, name + ".dll")], directory, runtime);
    }
}
