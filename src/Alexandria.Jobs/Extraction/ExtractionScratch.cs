using System.Globalization;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Alexandria.Core.Extraction;

namespace Alexandria.Jobs.Extraction;

/// <summary>What was found where a child was to leave a file.</summary>
public enum ScratchFileKind
{
    /// <summary>Nothing, or an empty file.</summary>
    None = 0,

    /// <summary>A file that was read.</summary>
    Read,

    /// <summary>A file over the limit, which was not read.</summary>
    TooLarge,

    /// <summary>A directory, a link or some other thing that is not a plain file, or a file that cannot be read.</summary>
    NotAFile,
}

/// <summary>A file of a scratch directory as the parent read it.</summary>
public sealed record ScratchFile(ScratchFileKind Kind, ReadOnlyMemory<byte> Content);

/// <summary>
/// The parent's side of a job's scratch directory, for every sandbox alike: made for one job, filled with a
/// copy of the input, read once the child has gone, and removed.
/// </summary>
/// <remarks>
/// After the child has run, everything in the directory is hostile: names, kinds, sizes and depth, and the
/// directory itself, which may have become something else. The parent runs with the worker's rights, so it
/// must not be led out of the directory: it opens no link, waits on nothing that is not a plain file, and
/// follows no link when it removes. That holds only once every process of the job has ended, which is the
/// sandbox's to ensure before it calls anything here but <see cref="Exceeds"/>.
/// <para>
/// A hard link looks like any other file and is not recognised here. That the child cannot make one to a
/// file outside is the operating system's part of the sandbox, and the self-test tries it.
/// </para>
/// </remarks>
public sealed partial class ExtractionScratch
{
    private const string AsidePrefix = "set-aside-";
    private const string MovedPrefix = "moved-";
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private static readonly EnumerationOptions Everything = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
    };

    // The same directory by a path of which Windows neither limits the length nor changes a name, so that a
    // file called "NUL" or "x." is found and removed like any other.
    private readonly string _exact;

    // What the last count of a running child's directory could not look at.
    private HashSet<string> _unseen = [];

    private ExtractionScratch(string directory)
    {
        Directory = directory;
        _exact = Exact(directory);
    }

    /// <summary>The directory, as the worker sees it.</summary>
    public string Directory { get; }

    /// <summary>
    /// Makes the directory of a job under <paramref name="root"/>, which must exist and in which only the
    /// worker may write. On Linux nobody but the worker's account has access to it; a sandbox that runs its
    /// child under another account widens that for the one account it uses.
    /// </summary>
    public static ExtractionScratch Create(string root, Guid job)
    {
        if (!System.IO.Directory.Exists(root))
        {
            throw new DirectoryNotFoundException("The directory that holds the scratch directories does not exist.");
        }

        var directory = Path.Combine(Path.GetFullPath(root), job.ToString("N"));
        if (Path.Exists(directory))
        {
            throw new IOException("A scratch directory of this name exists already; no job may be given another's.");
        }

        if (OperatingSystem.IsWindows())
        {
            System.IO.Directory.CreateDirectory(directory);
        }
        else
        {
            System.IO.Directory.CreateDirectory(directory, OwnerOnly);
        }

        return new ExtractionScratch(directory);
    }

    /// <summary>
    /// Removes what earlier jobs left under <paramref name="root"/>, when no job is running, and returns what
    /// could not be removed and is set aside, all of it. What does not bear the name of a scratch
    /// directory is not touched.
    /// </summary>
    public static SetAsideScratch ClearLeftOver(string root)
    {
        var aside = SetAsideScratch.None;
        foreach (var entry in new DirectoryInfo(root).GetFileSystemInfos("*", Everything).Where(e => LeftOverName().IsMatch(e.Name)))
        {
            aside = aside.And(new ExtractionScratch(Path.Combine(root, entry.Name)).Remove());
        }

        return aside;
    }

    /// <summary>
    /// Copies the input in and writes down which extractor it is for, before the child starts. Returns
    /// false, leaving a partial copy to be removed with the directory, when there is more input than
    /// <paramref name="limit"/>.
    /// </summary>
    public async Task<bool> FillAsync(ExtractorSelection selection, Stream input, long limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(input);
        await using (var file = New(ExtractCommandLine.SelectionFile))
        {
            await file.WriteAsync(selection.ToBytes(), cancellationToken).ConfigureAwait(false);
        }

        await using var copy = New(ExtractCommandLine.InputFile);
        var buffer = new byte[81920];
        long copied = 0;
        while (true)
        {
            var read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return true;
            }

            copied += read;
            if (copied > limit)
            {
                return false;
            }

            await copy.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// True when the directory holds more than the limits allow. While the child runs, what comes and goes
    /// under the count is passed over, and a sandbox asks again after a while. What cannot be looked at twice in
    /// a row is kept from the count, and that is too much; so is, when the child has gone, whatever cannot be
    /// counted. An entry whose name is no text is too much at once, since nothing can be told of it. A file that was
    /// removed and is still open takes room and is not seen: a sandbox needs a limit of the system's own against that.
    /// </summary>
    public bool Exceeds(ExtractionLimits limits, bool childHasGone)
    {
        ArgumentNullException.ThrowIfNull(limits);
        long bytes = 0;
        var entries = 0;
        var unseen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>([_exact]);
        while (pending.TryPop(out var directory))
        {
            try
            {
                bytes += HiddenStreams.BytesOf(directory);
                foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos("*", Everything))
                {
                    entries++;
                    if (RawNames.IsDoubtful(entry.Name))
                    {
                        return true;
                    }

                    if (!IsLink(entry) && entry is DirectoryInfo)
                    {
                        pending.Push(entry.FullName);
                    }
                    else if (!IsLink(entry) && !TryAdd((FileInfo)entry))
                    {
                        return true;
                    }

                    if (bytes > limits.ScratchBytes || entries > limits.ScratchEntries)
                    {
                        return true;
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (IsTooMuch(directory, e))
                {
                    return true;
                }
            }
        }

        _unseen = unseen;
        return bytes > limits.ScratchBytes;

        // One file that cannot be looked at must not end the count of the others.
        bool TryAdd(FileInfo file)
        {
            try
            {
                // The listing of a directory may give an old size of a file that is still open.
                file.Refresh();
                bytes += (file.Exists ? file.Length : 0) + HiddenStreams.BytesOf(file.FullName);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return !IsTooMuch(file.FullName, e);
            }
        }

        bool IsTooMuch(string path, Exception failure) => childHasGone
            || (failure is not (FileNotFoundException or DirectoryNotFoundException) && (_unseen.Contains(path) || !unseen.Add(path)));
    }

    /// <summary>Reads the output, once every process of the job has ended. Its size is limited before a byte of it is read.</summary>
    public ScratchFile ReadOutput(int limit) => Read(ExtractCommandLine.OutputFile, limit, startOnly: false);

    /// <summary>
    /// Reads the start of a file, up to the limit, with the same care: for a sandbox that directs the child's
    /// standard streams to files of this directory.
    /// </summary>
    public ScratchFile ReadStart(string name, int limit) => Read(name, limit, startOnly: true);

    /// <summary>
    /// Removes the directory and all that is in it, once every process of the job has ended. Links are
    /// removed and not followed, and what the child made read-only or closed is opened first. Returns what is
    /// left, which is then set aside under another name with nobody's access: it needs an administrator, and is
    /// tried again by <see cref="ClearLeftOver"/>.
    /// </summary>
    public SetAsideScratch Remove()
    {
        try
        {
            var root = new DirectoryInfo(_exact);
            if (IsLink(root) || !root.Exists)
            {
                // The directory itself has become something else, or has gone. Only the link is removed.
                return TryRemoveEntry(root) ? SetAsideScratch.None : new SetAsideScratch(1, 0);
            }

            Open(root);
            while (Empty(root))
            {
            }

            root.Delete(recursive: false);
            return SetAsideScratch.None;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            var bytes = Measure();
            SetAside();
            return new SetAsideScratch(1, bytes);
        }
    }

    [GeneratedRegex($"^({AsidePrefix})?[0-9a-f]{{32}}$", RegexOptions.CultureInvariant)]
    private static partial Regex LeftOverName();

    private static string Exact(string directory)
    {
        var full = Path.GetFullPath(directory);
        return !OperatingSystem.IsWindows() || full.StartsWith(@"\\", StringComparison.Ordinal) ? full : @"\\?\" + full;
    }

    // By its attributes where it has any: the target of a link cannot always be read.
    private static bool IsLink(FileSystemInfo entry) =>
        entry.Exists ? (entry.Attributes & FileAttributes.ReparsePoint) != 0 : entry.LinkTarget is not null;

    private static void Open(FileSystemInfo entry)
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                File.SetAttributes(entry.FullName, entry is DirectoryInfo ? FileAttributes.Directory : FileAttributes.Normal);
            }
            catch (UnauthorizedAccessException)
            {
                // The child took all access away. The account that owns a file can always give it back.
                TakeAccess(entry);
                File.SetAttributes(entry.FullName, entry is DirectoryInfo ? FileAttributes.Directory : FileAttributes.Normal);
            }
        }
        else if (entry is DirectoryInfo)
        {
            File.SetUnixFileMode(entry.FullName, OwnerOnly);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void TakeAccess(FileSystemInfo entry)
    {
        try
        {
            GiveAccess(entry);
        }
        catch (Exception e) when (e is not (IOException or UnauthorizedAccessException))
        {
            // This call has failures of kinds that nothing else here has. None may leave the rest of the directory where it is.
            throw new IOException("Access to a file cannot be taken.", e);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void GiveAccess(FileSystemInfo entry)
    {
        var self = WindowsIdentity.GetCurrent().User!;
        if (entry is DirectoryInfo directory)
        {
            var access = new DirectorySecurity();
            access.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            access.AddAccessRule(new FileSystemAccessRule(self, FileSystemRights.FullControl, AccessControlType.Allow));
            directory.SetAccessControl(access);
        }
        else
        {
            var access = new FileSecurity();
            access.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            access.AddAccessRule(new FileSystemAccessRule(self, FileSystemRights.FullControl, AccessControlType.Allow));
            ((FileInfo)entry).SetAccessControl(access);
        }
    }

    private static bool TryRemoveEntry(FileSystemInfo entry)
    {
        try
        {
            if (IsLink(entry) && entry is DirectoryInfo && OperatingSystem.IsWindows()
                && (File.GetAttributes(entry.FullName) & FileAttributes.Directory) != 0)
            {
                System.IO.Directory.Delete(entry.FullName, recursive: false);
            }
            else
            {
                if (!IsLink(entry) && OperatingSystem.IsWindows() && entry.Exists)
                {
                    try
                    {
                        Open(entry);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        // Whoever may change the directory may often remove the file all the same.
                    }
                }

                File.Delete(entry.FullName);
            }

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// One round of emptying: removes what is no directory, and of each directory likewise, whose own
    /// directories it moves up. So no path becomes longer than two names, however deep the child went.
    /// Returns true when it moved something, which the next round goes through.
    /// </summary>
    private static bool Empty(DirectoryInfo root)
    {
        var number = 0;
        var moved = false;
        RawNames.Respell(root.FullName);
        foreach (var entry in root.GetFileSystemInfos("*", Everything))
        {
            if (IsLink(entry) || entry is not DirectoryInfo directory)
            {
                TryRemoveEntry(entry);
                continue;
            }

            try
            {
                Open(directory);
                RawNames.Respell(directory.FullName);
                foreach (var inner in directory.GetFileSystemInfos("*", Everything))
                {
                    if (IsLink(inner) || inner is not DirectoryInfo below)
                    {
                        TryRemoveEntry(inner);
                    }
                    else if (TryMove(below, root, ref number))
                    {
                        moved = true;
                    }
                }

                System.IO.Directory.Delete(entry.FullName, recursive: false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // It stays, and the directory with it.
            }
        }

        return moved;
    }

    private static bool TryMove(DirectoryInfo directory, DirectoryInfo to, ref int number)
    {
        try
        {
            Open(directory);
            string target;
            while (Path.Exists(target = Path.Combine(to.FullName, string.Create(CultureInfo.InvariantCulture, $"{MovedPrefix}{number}"))))
            {
                number++;
            }

            directory.MoveTo(target);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// How many bytes the files in the directory hold, once every process of the job has ended: under names that are no
    /// text as well, and as far as the worker may look. For what cannot be removed.
    /// </summary>
    public long Measure()
    {
        if (OperatingSystem.IsLinux() && Environment.Is64BitProcess)
        {
            return RawNames.BytesUnder(_exact);
        }

        long bytes = 0;
        var pending = new Stack<string>([_exact]);
        while (pending.TryPop(out var directory))
        {
            try
            {
                foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos("*", Everything).Where(e => !IsLink(e)))
                {
                    if (entry is FileInfo file)
                    {
                        bytes += file.Exists ? file.Length : 0;
                    }
                    else
                    {
                        pending.Push(entry.FullName);
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Not to be measured; that the directory is there counts.
            }
        }

        return bytes;
    }

    private void SetAside()
    {
        var name = Path.GetFileName(Directory);
        var aside = name.StartsWith(AsidePrefix, StringComparison.Ordinal)
            ? _exact
            : Path.Combine(Path.GetDirectoryName(_exact)!, AsidePrefix + name);
        try
        {
            if (aside != _exact)
            {
                System.IO.Directory.Move(_exact, aside);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Then it stays under its own name, which no other job is given.
            aside = _exact;
        }

        if (OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            File.SetUnixFileMode(aside, UnixFileMode.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // It is another account's now, and its rights are that one's to give.
        }
    }

    private FileStream New(string name) => new(
        Path.Combine(Directory, name),
        new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous });

    /// <summary>
    /// Whatever goes wrong with a file is the doing of the child that left it, and an outcome of its job alone:
    /// a child that takes all access from its output is no reason to doubt the sandbox.
    /// </summary>
    private ScratchFile Read(string name, int limit, bool startOnly)
    {
        try
        {
            return ReadWithCare(name, limit, startOnly);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new ScratchFile(ScratchFileKind.NotAFile, default);
        }
    }

    private ScratchFile ReadWithCare(string name, int limit, bool startOnly)
    {
        // By way of a directory that is itself a link, every plain file of another place could be read.
        if (IsLink(new DirectoryInfo(_exact)))
        {
            return new ScratchFile(ScratchFileKind.NotAFile, default);
        }

        var file = new FileInfo(Path.Combine(_exact, name));
        if (file.LinkTarget is not null)
        {
            return new ScratchFile(ScratchFileKind.NotAFile, default);
        }

        if (!file.Exists)
        {
            return new ScratchFile(Path.Exists(file.FullName) ? ScratchFileKind.NotAFile : ScratchFileKind.None, default);
        }

        if ((file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0)
        {
            return new ScratchFile(ScratchFileKind.NotAFile, default);
        }

        // A pipe and a device report a length of zero, and opening a pipe would wait for a writer for ever.
        // So nothing of length zero is opened.
        if (file.Length == 0)
        {
            return new ScratchFile(ScratchFileKind.None, default);
        }

        if (file.Length > limit && !startOnly)
        {
            return new ScratchFile(ScratchFileKind.TooLarge, default);
        }

        using var handle = File.OpenHandle(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (handle.Type != FileHandleType.RegularFile)
        {
            return new ScratchFile(ScratchFileKind.NotAFile, default);
        }

        var length = RandomAccess.GetLength(handle);
        if (length > limit && !startOnly)
        {
            return new ScratchFile(ScratchFileKind.TooLarge, default);
        }

        var content = new byte[Math.Min(length, limit)];
        var filled = 0;
        while (filled < content.Length)
        {
            var read = RandomAccess.Read(handle, content.AsSpan(filled), filled);
            if (read == 0)
            {
                break;
            }

            filled += read;
        }

        return new ScratchFile(ScratchFileKind.Read, content.AsMemory(0, filled));
    }
}
