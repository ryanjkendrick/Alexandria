using System.Globalization;
using Alexandria.Core.Extraction;

namespace Alexandria.Jobs.Extraction;

/// <summary>
/// The environment block of an extraction child, the whole of it. Every value is worked out here from the
/// sandbox's configuration or asked of the operating system; none is taken from the worker's own environment.
/// </summary>
public static class ExtractionEnvironment
{
    /// <summary>
    /// The block for a job under this configuration, whose child sees its scratch directory at
    /// <paramref name="scratchDirectory"/>. A sandbox passes it as it is and adds nothing. What the platform makes
    /// of it is for <see cref="SandboxConfiguration.PlatformVariables"/> to say.
    /// </summary>
    public static IReadOnlyDictionary<string, string> For(SandboxConfiguration configuration, string scratchDirectory)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(scratchDirectory);
        var block = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // The runtime reads this setting as hexadecimal.
            ["DOTNET_GCHeapHardLimit"] = configuration.ManagedHeapBytes.ToString("X", CultureInfo.InvariantCulture),

            // No diagnostic port: it would be a way in from outside the sandbox.
            ["DOTNET_EnableDiagnostics"] = "0",
        };

        // Temporary files go to the only place the child may write in.
        if (OperatingSystem.IsWindows())
        {
            // Windows cannot open a socket in a process without this variable. A child without it would seem
            // cut off from the network because its environment is broken, and the self-test would prove nothing.
            block["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            block["TEMP"] = scratchDirectory;
            block["TMP"] = scratchDirectory;
        }
        else
        {
            block["TMPDIR"] = scratchDirectory;
        }

        return block;
    }
}
