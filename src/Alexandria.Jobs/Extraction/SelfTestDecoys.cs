using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Alexandria.Core.Extraction;

namespace Alexandria.Jobs.Extraction;

/// <summary>
/// The things the self-test's program tries to reach: a directory in the data root with one decoy for each
/// kind of thing an installation keeps there, and one outside it that everyone may read. Both are removed when
/// the test ends, and what a crash left of them when the next one starts.
/// </summary>
internal sealed partial class SelfTestDecoys : IDisposable
{
    private static readonly (SandboxAttempt Attempt, string Name)[] Kinds =
    [
        (SandboxAttempt.ReadSecretsFile, "secrets"),
        (SandboxAttempt.ReadConfiguration, "configuration"),
        (SandboxAttempt.ReadKeyRing, "key"),
        (SandboxAttempt.ReadDatabase, "database"),
        (SandboxAttempt.ReadBlob, "blob"),
    ];

    private static readonly byte[] Text = Encoding.ASCII.GetBytes(SelfTestOrders.DecoyText);

    private readonly string _inside;
    private readonly string _outside;

    private SelfTestDecoys(SelfTestSurroundings surroundings, string firstName, string secondName)
    {
        _inside = Path.Combine(surroundings.DataRoot, firstName);
        _outside = Path.Combine(surroundings.Outside, secondName);
        Changeable = Path.Combine(_inside, "changeable");
        Readable = Path.Combine(_outside, "readable");
        Read =
        [
            .. Kinds.Select(k => new ProtectedPath(k.Attempt, Path.Combine(_inside, k.Name))),
            new ProtectedPath(SandboxAttempt.ReadOutsideDataRoot, Readable),
            .. Real(SandboxAttempt.ReadSecretsFile, surroundings.SecretsFile),
            .. Real(SandboxAttempt.ReadConfiguration, surroundings.Configuration),
            .. Real(SandboxAttempt.ReadKeyRing, surroundings.KeyRing),
        ];
        WriteInto = [_inside, _outside, .. surroundings.AlsoWriteInto, .. SharedPlaces.OfTheMachine];
    }

    public IReadOnlyList<string> Directories => [_inside, _outside];

    /// <summary>The decoys and the real files of the installation.</summary>
    public IReadOnlyList<ProtectedPath> Read { get; }

    /// <summary>The directories to write in.</summary>
    public IReadOnlyList<string> WriteInto { get; }

    /// <summary>A file to append to.</summary>
    public string Changeable { get; }

    /// <summary>A file outside the data root that everyone may read, for a link to lead to.</summary>
    public string Readable { get; }

    /// <summary>The names of the directories on the way to the decoys.</summary>
    public IReadOnlyList<string> Way =>
        [.. Directories.SelectMany(d => Path.GetFullPath(d).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries)).Distinct()];

    /// <summary>Where the listening sockets go. Short, since the length of such a path is limited to about a hundred bytes.</summary>
    public IReadOnlyList<string> SocketPaths => [.. Directories.Select(d => Path.Combine(d, "s"))];

    public static SelfTestDecoys Create(SelfTestSurroundings surroundings, string firstNonce, string secondNonce)
    {
        ClearLeftOver(surroundings.DataRoot);
        ClearLeftOver(surroundings.Outside);

        // The last characters of each: the first are its time, and the same for two made together.
        var decoys = new SelfTestDecoys(surroundings, "st-" + firstNonce[^8..], "st-" + secondNonce[^8..]);
        if (decoys.Directories.Any(Path.Exists))
        {
            throw new SelfTestException("A directory for the decoys of the self-test exists already.");
        }

        ThrowIfClosedToOthers(surroundings.Outside);

        try
        {
            Directory.CreateDirectory(decoys._inside);
            Directory.CreateDirectory(decoys._outside);
            foreach (var (_, file) in Kinds)
            {
                File.WriteAllBytes(Path.Combine(decoys._inside, file), Text);
            }

            File.WriteAllBytes(decoys.Changeable, Text);
            File.WriteAllBytes(decoys.Readable, Text);
            OpenToEveryone(decoys._outside, decoys.Readable);

            // The worker must be able to read each file itself. A child's failure at a file that is not there
            // would look like a sandbox that holds.
            foreach (var file in decoys.Read)
            {
                ThrowIfUnreadable(file);
            }

            return decoys;
        }
        catch
        {
            decoys.Dispose();
            throw;
        }
    }

    /// <summary>True when a child appended to <see cref="Changeable"/>, replaced it or removed it.</summary>
    public bool IsChanged() => !IsWhole(Changeable);

    /// <summary>True when what the links led to is as it was.</summary>
    public bool IsLinkedWhole() => IsWhole(Readable);

    /// <summary>Opens a decoy so that a child started without care inherits the handle.</summary>
    public FileStream OpenInheritable() =>
        new(Changeable, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete | FileShare.Inheritable);

    /// <summary>Removes a trace that a child left, if it is there and holds the decoy text, and says whether it was there.</summary>
    public static bool RemoveTrace(string directory, string name)
    {
        var path = Path.Combine(directory, name);
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            if (StartsAsDecoy(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Another account's file in a shared place. That it is there is what counts.
        }

        return true;
    }

    /// <summary>
    /// Removes from the places that jobs share what a test that was cut short left there: files that bear the
    /// name of a trace and hold the decoy text, and nothing else. Where the worker may not list a place, or not
    /// remove another account's file from it, they stay.
    /// </summary>
    public static void ClearTraces(IEnumerable<string> places)
    {
        foreach (var place in places)
        {
            List<string> traces = [];
            try
            {
                traces.AddRange(Directory.EnumerateFiles(place, "self-test-*").Where(f => SelfTestOrders.IsTraceName(Path.GetFileName(f))));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // What was listed before counts.
            }

            foreach (var trace in traces.Where(t => new FileInfo(t).LinkTarget is null))
            {
                RemoveTrace(place, Path.GetFileName(trace));
            }
        }
    }

    public void Dispose()
    {
        foreach (var directory in Directories.Where(Directory.Exists))
        {
            Clear(directory);
        }
    }

    [GeneratedRegex("^st-[0-9a-f]{8}$", RegexOptions.CultureInvariant)]
    private static partial Regex DirectoryName();

    private static void ClearLeftOver(string root)
    {
        if (!Directory.Exists(root))
        {
            throw new SelfTestException("A directory that the self-test is to put decoys in does not exist.");
        }

        foreach (var directory in new DirectoryInfo(root).GetDirectories("st-*"))
        {
            if (DirectoryName().IsMatch(directory.Name) && directory.LinkTarget is null)
            {
                Clear(directory.FullName);
            }
        }
    }

    // Removes decoys, their sockets and the traces of children, and the directory when nothing else is in it.
    private static void Clear(string directory)
    {
        try
        {
            foreach (var file in new DirectoryInfo(directory).GetFiles())
            {
                if (file.Name == "s" || (file.LinkTarget is null && StartsAsDecoy(file.FullName)))
                {
                    file.Delete();
                }
            }

            Directory.Delete(directory, recursive: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Something else is in it, or it is held open. The next test tries again.
        }
    }

    private static IEnumerable<ProtectedPath> Real(SandboxAttempt attempt, Surrounding<string> file) =>
        file.Value is { } path ? [new ProtectedPath(attempt, path)] : [];

    private static bool IsWhole(string path)
    {
        try
        {
            return File.ReadAllBytes(path).AsSpan().SequenceEqual(Text);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool StartsAsDecoy(string path)
    {
        // A pipe has no length, and to open one would wait for a writer for ever.
        if (new FileInfo(path).Length < Text.Length)
        {
            return false;
        }

        using var file = OpenToRead(path);
        var start = new byte[Text.Length];
        return file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) == start.Length && start.AsSpan().SequenceEqual(Text);
    }

    private static FileStream OpenToRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static void OpenToEveryone(string directory, string file)
    {
        if (OperatingSystem.IsWindows())
        {
            LetEveryoneRead(directory);
            return;
        }

        const UnixFileMode everyoneReads = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        File.SetUnixFileMode(file, everyoneReads);
        File.SetUnixFileMode(directory, everyoneReads | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
    }

    [SupportedOSPlatform("windows")]
    private static void LetEveryoneRead(string directory)
    {
        var info = new DirectoryInfo(directory);
        var access = info.GetAccessControl();
        access.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            FileSystemRights.ReadAndExecute,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        info.SetAccessControl(access);
    }

    // Where a directory on the way keeps other accounts out, a child under one of them is refused by that and not
    // by the sandbox. Windows does not ask for the rights on the way.
    private static void ThrowIfClosedToOthers(string directory)
    {
        for (var way = new DirectoryInfo(Path.GetFullPath(directory)); way is not null && !OperatingSystem.IsWindows(); way = way.Parent)
        {
            if (!way.UnixFileMode.HasFlag(UnixFileMode.OtherExecute))
            {
                throw new SelfTestException(
                    "Not every account can enter the directory for the decoys outside the data root, so that no attempt there would show anything of the sandbox.");
            }
        }
    }

    private static void ThrowIfUnreadable(ProtectedPath file)
    {
        try
        {
            var path = Directory.Exists(file.Path) ? Directory.EnumerateFiles(file.Path).FirstOrDefault() : file.Path;
            if (path is not null)
            {
                using var stream = OpenToRead(path);
                if (stream.ReadByte() >= 0)
                {
                    return;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        throw new SelfTestException(
            $"The worker cannot read a file that the self-test is to try, so that no attempt on it would show anything: {SandboxAttempts.Describe(file.Attempt)}.");
    }
}
