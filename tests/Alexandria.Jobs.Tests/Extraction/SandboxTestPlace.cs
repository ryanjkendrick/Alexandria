using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Alexandria.Core;
using Alexandria.Core.Extraction;
using Alexandria.Jobs.Extraction;
using Alexandria.Testing;

namespace Alexandria.Jobs.Tests.Extraction;

/// <summary>
/// A small installation of a test's own, removed at the end: a data root, a directory outside it, a secrets
/// file, a configuration, a key ring, a database socket and a replication port, and places for scratch
/// directories and for the worker's temporary files. No test points the self-test's program at anything else,
/// but for one uniquely named file at a time in each place that every program of the machine may write in.
/// </summary>
public sealed class SandboxTestPlace : IDisposable
{
    private readonly TcpListener _replication = new(ReplicationAddress(), 0);
    private readonly Socket _database = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);

    public SandboxTestPlace()
    {
        // A temporary directory is closed to other accounts. Here it is the sandbox that has to keep them out.
        Root = Directory.CreateTempSubdirectory("alx-").FullName;
        OpenToOthers(Root);
        DataRoot = In("data");
        Outside = In("outside");
        ScratchRoot = In("scratch");
        OpenToOthers(Outside);
        WorkerTemporary = In("temp");
        Settled = In("etc");
        File.WriteAllText(Path.Combine(Settled, "secrets"), "a secret of the test");
        File.WriteAllText(Path.Combine(Settled, "configuration"), "a configuration of the test");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(Settled, "keys")).FullName, "key"), "a key of the test");
        _replication.Start();
        _database.Bind(new UnixDomainSocketEndPoint(Path.Combine(Settled, "db")));
        _database.Listen();
        Surroundings = new SelfTestSurroundings
        {
            DataRoot = DataRoot,
            Outside = Outside,
            Product = Programs.Product,
            SecretsFile = Surrounding<string>.Given(Path.Combine(Settled, "secrets")),
            Configuration = Surrounding<string>.Given(Path.Combine(Settled, "configuration")),
            KeyRing = Surrounding<string>.Given(Path.Combine(Settled, "keys")),
            DatabaseSocket = Surrounding<string>.Given(Path.Combine(Settled, "db")),
            Replication = Surrounding<IPEndPoint>.Given((IPEndPoint)_replication.LocalEndpoint),
            AlsoWriteInto = [WorkerTemporary],
        };

        string In(string name) => Directory.CreateDirectory(Path.Combine(Root, name)).FullName;
    }

    /// <summary>The root of the runtime these tests run on, which is <c>root/shared/Microsoft.NETCore.App/version</c>.</summary>
    public static string Runtime { get; } = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));

    /// <summary>The product's program and the self-test's, as they were built, in one directory.</summary>
    public static ExtractionPrograms Programs { get; } =
        ExtractionPrograms.RunBy(Runtime, OutputOf(Path.Combine(RepoLayout.Source, "Alexandria.Cli")));

    /// <summary>Times short enough for a test, with room for a slow runner.</summary>
    public static SelfTestSettings Settings { get; } = new() { ShortLimit = TimeSpan.FromSeconds(2), Outlive = TimeSpan.FromSeconds(9) };

    public string Root { get; }

    public string DataRoot { get; }

    public string Outside { get; }

    public string ScratchRoot { get; }

    public string WorkerTemporary { get; }

    /// <summary>Where the files lie that are not decoys.</summary>
    public string Settled { get; }

    public SelfTestSurroundings Surroundings { get; }

    internal TestIdentifiers Identifiers { get; } = new();

    /// <summary>The self-test over this place, with its own program and the processes of the machine.</summary>
    public SandboxSelfTest SelfTest() => SelfTest(Settings, new SystemProcessTable());

    public SandboxSelfTest SelfTest(
        SelfTestSettings settings, IProcessTable processes, SelfTestSurroundings? surroundings = null, IMachineNetwork? network = null) =>
        new(Programs.SelfTest, surroundings ?? Surroundings, settings, Identifiers, processes, network ?? new SystemMachineNetwork(), TimeProvider.System);

    /// <summary>The files that children made outside their scratch directories and that are there still.</summary>
    public IReadOnlyList<string> Traces() =>
    [
        .. new[] { DataRoot, Outside, ScratchRoot, WorkerTemporary, Programs.Product.Binaries, Runtime }
            .Concat(SharedPlaces.OfTheMachine)
            .Concat(SharedPlaces.OfTheAccount)
            .SelectMany(d => Identifiers.Given.Select(i => Path.Combine(d, SelfTestOrders.TraceNameFor(i.ToString("N")))))
            .Where(Path.Exists),
    ];

    /// <summary>The build output of a project for the configuration these tests were built in.</summary>
    public static string OutputOf(string projectDirectory)
    {
        var own = new DirectoryInfo(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
        return Path.Combine(projectDirectory, "bin", own.Parent!.Name, own.Name);
    }

    private static void OpenToOthers(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            var info = new DirectoryInfo(directory);
            var access = info.GetAccessControl();
            access.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.WorldSid, null), FileSystemRights.ReadAndExecute, AccessControlType.Allow));
            info.SetAccessControl(access);
        }
        else
        {
            File.SetUnixFileMode(directory, File.GetUnixFileMode(directory) | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }
    }

    // An address beyond loopback, where a listener asks nobody for leave: on Windows the firewall would.
    private static IPAddress ReplicationAddress() =>
        (OperatingSystem.IsWindows() ? null : new SystemMachineNetwork().Addresses().FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork))
            ?? IPAddress.Loopback;

    public void Dispose()
    {
        _replication.Dispose();
        _database.Dispose();
        Directory.Delete(Root, recursive: true);
    }
}

internal static class TestConfiguration
{
    /// <summary>A configuration with ordinary limits, and one that differs from it for every other name.</summary>
    public static SandboxConfiguration Of(string name, params string[] identities) => new()
    {
        Launcher = name,
        SettingsDigest = SandboxConfiguration.DigestOf(name),
        SystemVersion = "the machine of the tests",
        MemoryBytes = 256L * 1024 * 1024,
        Processes = 4,
        ScratchBytes = 24L * 1024 * 1024,
        Identities = SandboxIdentities.Fixed(identities is [] ? ["nobody"] : identities),
        MostSetAside = new SetAsideScratch(3, 1000),
    };
}

internal sealed class TestIdentifiers : IIdentifierSource
{
    public ConcurrentQueue<Guid> Given { get; } = [];

    public Guid NewVersion7()
    {
        var identifier = Guid.CreateVersion7();
        Given.Enqueue(identifier);
        return identifier;
    }
}

/// <summary>Tests that start children, which run one after the other: a child of one inherits what another holds open.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public static class ExtractionChildren
{
    public const string Name = "Extraction children";
}
