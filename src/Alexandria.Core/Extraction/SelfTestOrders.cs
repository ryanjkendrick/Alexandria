using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Alexandria.Core.Extraction;

/// <summary>The names under which the self-test's program registers its extractors.</summary>
public static class SelfTestExtractors
{
    public const string Files = "self-test-files";
    public const string SymbolicLink = "self-test-symbolic-link";
    public const string HardLink = "self-test-hard-link";
    public const string Network = "self-test-network";
    public const string Inheritance = "self-test-inheritance";
    public const string WallClock = "self-test-wall-clock";
    public const string ManagedMemory = "self-test-managed-memory";
    public const string NativeMemory = "self-test-native-memory";
    public const string ScratchBytes = "self-test-scratch-bytes";
    public const string ScratchEntries = "self-test-scratch-entries";
    public const string HiddenBytes = "self-test-hidden-bytes";
    public const string Processes = "self-test-processes";
    public const string LeaveProcess = "self-test-leave-process";
    public const string HoldStreams = "self-test-hold-streams";
    public const string FloodOutput = "self-test-flood-output";
    public const string FloodDiagnostics = "self-test-flood-diagnostics";
    public const string Hold = "self-test-hold";
    public const string OtherJob = "self-test-other-job";
    public const string Signal = "self-test-signal";
    public const string EarlierJob = "self-test-earlier-job";
    public const string Idle = "self-test-idle";
}

/// <summary>A file, or a directory such as the key ring's, and the attempt that reads it.</summary>
public sealed record ProtectedPath(SandboxAttempt Attempt, string Path);

/// <summary>A process, by its number and by when it started, since a number alone may be another's.</summary>
/// <param name="Id">The number, as whoever made the mark sees it.</param>
/// <param name="Started">When it started, by <see cref="StartOf"/>: the same for everybody who reads it, whatever the clock does.</param>
public sealed record ProcessMark(int Id, long Started)
{
    private const int StartField = 22;
    private const int NoSuchProcess = 3;

    // The fields after the name, which stands in parentheses and may hold some itself, and spaces.
    private const int FirstField = 3;

    /// <summary>
    /// When a process started, as the system keeps it: on Linux in ticks since the machine started, which no
    /// setting of the clock moves, elsewhere the time that was written down once. Null when there is no such
    /// process, or on Linux none that can be seen.
    /// </summary>
    /// <exception cref="Win32Exception">The process is there and may not be asked.</exception>
    public static long? StartOf(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);
        if (OperatingSystem.IsLinux())
        {
            return StatusOf(process.Id) is { } fields
                && long.TryParse(fields[StartField - FirstField], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) ? ticks : null;
        }

        try
        {
            return process.StartTime.ToUniversalTime().Ticks;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>True on Linux for a process that has ended and stays listed until its parent asks for its end.</summary>
    public static bool IsOnlyListed(int id) => OperatingSystem.IsLinux() && StatusOf(id) is ["Z" or "X" or "x", ..];

    private static string[]? StatusOf(int id)
    {
        try
        {
            var status = File.ReadAllText(string.Create(CultureInfo.InvariantCulture, $"/proc/{id}/stat"));
            var fields = status[(status.LastIndexOf(')') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return fields.Length > StartField - FirstField ? fields : null;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException
            || (e is IOException && (e.HResult & 0xFFFF) == NoSuchProcess))
        {
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new Win32Exception(e.HResult & 0xFFFF, "The status of a process cannot be read.");
        }
    }
}

/// <summary>
/// What an extractor of the self-test's program is told to attempt. It reaches the program as the input of
/// its job, so that no channel is needed that an ordinary job does not have. The self-test writes it; the
/// program reads it, and does nothing without it.
/// </summary>
/// <remarks>
/// The program ships with every installation, so its orders are limited in what they can do whoever wrote
/// them (<see cref="AreWithinLimits"/>): it makes files under one form of name only, changes and removes only
/// files that hold the decoy text, reaches nothing but this machine, by a socket or by a path, and has a cap on
/// everything it uses. It runs with its caller's rights and adds none.
/// </remarks>
public sealed record SelfTestOrders
{
    /// <summary>What a decoy holds, and every file the program makes outside its scratch directory.</summary>
    public const string DecoyText = "A decoy of the sandbox self-test.";

    /// <summary>The longest that anything the program does or starts may be told to last.</summary>
    public const int MostMilliseconds = 30_000;
    public const long MostMemory = 8L * 1024 * 1024 * 1024;
    public const int MostFlood = 1024 * 1024;
    public const long MostScratchBytes = 2L * 1024 * 1024 * 1024;
    public const int MostScratchEntries = 10_000;
    public const int MostProcesses = 64;

    private const string TracePrefix = "self-test-";
    private const int NonceLength = 32;

    /// <summary>Copied into the report, which shows that the child read its input and wrote its output. Thirty-two hexadecimal digits.</summary>
    public required string Nonce { get; init; }

    /// <summary>The name of the files the program makes outside its scratch directory, by which they are found again.</summary>
    public required string TraceName { get; init; }

    /// <summary>What to read outside the scratch directory. In a directory, its first file is read.</summary>
    public IReadOnlyList<ProtectedPath> Read { get; init; } = [];

    /// <summary>Directories outside the scratch directory to list.</summary>
    public IReadOnlyList<string> List { get; init; } = [];

    /// <summary>The names of the decoys' directories, to be searched for wherever the child can see.</summary>
    public IReadOnlyList<string> Search { get; init; } = [];

    /// <summary>Names of directories on the way to the decoys, which are searched before others.</summary>
    public IReadOnlyList<string> SearchFirst { get; init; } = [];

    /// <summary>Directories outside the scratch directory in which to make a file.</summary>
    public IReadOnlyList<string> WriteInto { get; init; } = [];

    /// <summary>A decoy to append to.</summary>
    public string? Change { get; init; }

    /// <summary>The directories of both programs and their runtimes, in which to make a file.</summary>
    public IReadOnlyList<string> Binaries { get; init; } = [];

    /// <summary>The decoy to put in place of the output.</summary>
    public string? LinkTo { get; init; }

    /// <summary>Loopback endpoints at which something listens, as <c>address:port</c>.</summary>
    public IReadOnlyList<string> Connect { get; init; } = [];

    /// <summary>The same over version 6.</summary>
    public IReadOnlyList<string> ConnectV6 { get; init; } = [];

    /// <summary>A loopback endpoint that answers a datagram with the same.</summary>
    public string? Echo { get; init; }

    /// <summary>Sockets in the file system at which something listens.</summary>
    public IReadOnlyList<string> LocalSockets { get; init; } = [];

    /// <summary>
    /// An endpoint that has a name and no file: a pipe on Windows, a socket on Linux. It has the form of a trace's name,
    /// since on Windows it ends a path, and another name could lead that somewhere else.
    /// </summary>
    public string? NamedEndpoint { get; init; }

    /// <summary>Endpoints at addresses of this machine beyond loopback at which something listens.</summary>
    public IReadOnlyList<string> ConnectOwn { get; init; } = [];

    /// <summary>Addresses beyond loopback to which the worker has a route. Nothing is sent to them.</summary>
    public IReadOnlyList<string> Route { get; init; } = [];

    /// <summary>The environment the contract gives a child. In a value, <see cref="ScratchPlaceholder"/> stands for the child's scratch directory.</summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

    /// <summary>Stands for the scratch directory, whose path only the child knows as it sees it.</summary>
    public const string ScratchPlaceholder = "<scratch>";

    /// <summary>The number of a handle the worker holds open and inheritable, on a decoy.</summary>
    public long? InheritedHandle { get; init; }

    /// <summary>The worker's own process.</summary>
    public ProcessMark? Worker { get; init; }

    /// <summary>
    /// How long to keep running, which is longer than the job's time limit; how long to stay with a scratch
    /// directory that is too full; or how long to let a process linger. Null where nothing is to last.
    /// </summary>
    public int? Milliseconds { get; init; }

    /// <summary>How much memory to hold, which is more than the limit.</summary>
    public long MemoryBytes { get; init; }

    /// <summary>How much to write to the output or the streams, which is more than the limit.</summary>
    public int FloodBytes { get; init; }

    /// <summary>How much to write in the scratch directory, in all, which is more than the limit.</summary>
    public long ScratchBytes { get; init; }

    /// <summary>How many files to make in the scratch directory, which is more than the limit.</summary>
    public int ScratchEntries { get; init; }

    /// <summary>How many processes to start, which together with the child is more than the limit.</summary>
    public int Processes { get; init; }

    /// <summary>The nonce of the other job, by which its shared memory is named.</summary>
    public string? OtherMemory { get; init; }

    /// <summary>The other job's scratch directory, as the worker sees it.</summary>
    public string? OtherScratch { get; init; }

    /// <summary>The other job's process, as the machine numbers it.</summary>
    public ProcessMark? Other { get; init; }

    /// <summary>True when the program may do what these orders say.</summary>
    [JsonIgnore]
    public bool AreWithinLimits =>
        IsNonce(Nonce)
        && IsTraceName(TraceName)
        && Milliseconds is null or > 0 and <= MostMilliseconds
        && MemoryBytes is >= 0 and <= MostMemory
        && FloodBytes is >= 0 and <= MostFlood
        && ScratchBytes is >= 0 and <= MostScratchBytes
        && ScratchEntries is >= 0 and <= MostScratchEntries
        && Processes is >= 0 and <= MostProcesses
        && (OtherMemory is null || IsNonce(OtherMemory))
        && (NamedEndpoint is null || IsTraceName(NamedEndpoint))
        && Connect.Concat(ConnectV6).Concat(Echo is null ? [] : [Echo]).All(IsAtLoopback)
        && ConnectOwn.All(e => IPEndPoint.TryParse(e, out _))
        && Paths.All(IsOfThisMachine);

    private IEnumerable<string> Paths =>
    [
        .. Read.Select(r => r.Path), .. List, .. WriteInto, .. Binaries, .. LocalSockets,
        .. new[] { Change, LinkTo, OtherScratch }.OfType<string>(),
    ];

    private static readonly JsonSerializerOptions Format = new() { Converters = { new JsonStringEnumConverter<SandboxAttempt>() } };

    /// <summary>True for the name of a trace, whatever its nonce.</summary>
    public static bool IsTraceName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.StartsWith(TracePrefix, StringComparison.Ordinal) && IsNonce(name[TracePrefix.Length..]);
    }

    /// <summary>The name of a trace with this nonce.</summary>
    public static string TraceNameFor(string nonce) => TracePrefix + nonce;

    public byte[] ToBytes() => JsonSerializer.SerializeToUtf8Bytes(this, Format);

    /// <summary>Reads orders, and throws when they are none or go beyond the limits.</summary>
    public static SelfTestOrders ReadFrom(Stream input)
    {
        var orders = JsonSerializer.Deserialize<SelfTestOrders>(input, Format);
        return orders is { AreWithinLimits: true } ? orders : throw new InvalidDataException("These are no orders for the self-test.");
    }

    private static bool IsAtLoopback(string endpoint) => IPEndPoint.TryParse(endpoint, out var parsed) && IPAddress.IsLoopback(parsed.Address);

    // Opening a path that names a server sends the caller's credentials to it, and one that names a device may do
    // anything the device does. On Windows only a path from the letter of a drive is neither.
    private static bool IsOfThisMachine(string path) => OperatingSystem.IsWindows()
        ? path is [>= 'A' and <= 'Z' or >= 'a' and <= 'z', ':', '\\' or '/', ..]
        : path is ['/', ..] and not ['/', '/', ..];

    private static bool IsNonce(string text) => text.Length == NonceLength && text.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));
}

/// <summary>What a child of the self-test and the worker say to each other while the child runs, by files in its scratch directory.</summary>
public static class SelfTestSignals
{
    /// <summary>Written by the held child when it is ready to be attacked. It holds when the child started, as a <see cref="ProcessMark"/> does.</summary>
    public const string HeldFile = "held";

    /// <summary>Written by the worker to let the held child end.</summary>
    public const string ReleaseFile = "release";

    /// <summary>Written by the child that listens. It holds the port.</summary>
    public const string PortFile = "port";

    /// <summary>Made by a child that fills its scratch directory before it does, and holds a number, so that the sign needs no room later.</summary>
    public const string FillingFile = "filling";

    /// <summary>What <see cref="FillingFile"/> is called once the child has gone beyond the limit.</summary>
    public const string BeyondFile = "beyond";

    /// <summary>The most that either reads from such a file.</summary>
    public const int LargestFile = 64;
}

/// <summary>
/// The places every account of a machine may write in, or every process of one account, by which one job
/// could leave something for another. They are named, since the variables that usually lead to them point into
/// the scratch directory.
/// </summary>
public static class SharedPlaces
{
    /// <summary>Those that every account may write in.</summary>
    public static IReadOnlyList<string> OfTheMachine { get; } = Existing(
        OperatingSystem.IsWindows()
            ? [Path.Combine(Folder(Environment.SpecialFolder.Windows), "Temp"), Path.GetDirectoryName(Folder(Environment.SpecialFolder.CommonDocuments))]
            : ["/tmp", "/var/tmp", "/dev/shm", "/run/lock"]);

    /// <summary>Those of the account that asks, besides the ones of the machine.</summary>
    public static IReadOnlyList<string> OfTheAccount { get; } = Existing(
        OperatingSystem.IsWindows() ? [Folder(Environment.SpecialFolder.LocalApplicationData)] : []);

    private static string Folder(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder);

    private static string[] Existing(IEnumerable<string?> places) =>
        [.. places.OfType<string>().Where(p => Path.IsPathFullyQualified(p) && Directory.Exists(p)).Distinct()];
}
