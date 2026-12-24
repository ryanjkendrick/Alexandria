using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Alexandria.Core.Extraction;

namespace Alexandria.Jobs.Extraction;

/// <summary>Whether a process is there.</summary>
public enum ProcessPresence
{
    /// <summary>It cannot be told, which is no evidence that the process has gone.</summary>
    Unknown = 0,
    Gone,
    Running,
}

/// <summary>What the worker sees of the processes of the machine, for the self-test to judge by.</summary>
public interface IProcessTable
{
    /// <summary>The number and the start of a process; null when there is none or it cannot be read.</summary>
    ProcessMark? Mark(int id);

    /// <summary>
    /// Whom a process runs as, in the system's own terms: on Linux the number of its user, on Windows the
    /// identifier of its container or, without one, of its user. Null when it cannot be read.
    /// </summary>
    string? OwnerOf(int id);

    /// <summary>Whether the process of this number and start is there.</summary>
    ProcessPresence Find(ProcessMark process);

    /// <summary>Whether any process has this number, when it is not known when the one that is meant started.</summary>
    ProcessPresence Find(int id);

    /// <summary>
    /// Whether a process of this program and start is there, for one whose number is only known as it was inside a
    /// sandbox: on Linux under any number. Windows numbers a process alike for everybody, so there the number
    /// has to be the same, and any other process is a stranger's.
    /// </summary>
    ProcessPresence FindByStart(ExtractionProgram program, ProcessMark process);

    /// <summary>Ends the process of this program, number and start, if it is there and can be ended.</summary>
    void End(ExtractionProgram program, ProcessMark process);
}

/// <summary>The processes as the operating system gives them.</summary>
public sealed partial class SystemProcessTable : IProcessTable
{
    public ProcessMark? Mark(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return ProcessMark.StartOf(process) is { } started ? new ProcessMark(id, started) : null;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }

    public string? OwnerOf(int id)
    {
        try
        {
            return OperatingSystem.IsWindows() ? ContainerOrUser(id) : UserNumber(id);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public ProcessPresence Find(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return HasEnded(process) ? ProcessPresence.Gone : ProcessPresence.Running;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return ProcessPresence.Gone;
        }
        catch (Win32Exception)
        {
            return ProcessPresence.Unknown;
        }
    }

    public ProcessPresence Find(ProcessMark process)
    {
        ArgumentNullException.ThrowIfNull(process);
        try
        {
            using var candidate = Process.GetProcessById(process.Id);
            return Look(candidate, process);
        }
        catch (ArgumentException)
        {
            return ProcessPresence.Gone;
        }
    }

    public ProcessPresence FindByStart(ExtractionProgram program, ProcessMark process)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(process);
        if (OperatingSystem.IsWindows())
        {
            return Find(process);
        }

        var found = ProcessPresence.Gone;
        foreach (var candidate in Process.GetProcessesByName(NameOf(program)))
        {
            using (candidate)
            {
                switch (Look(candidate, process))
                {
                    case ProcessPresence.Running:
                        return ProcessPresence.Running;
                    case ProcessPresence.Unknown:
                        found = ProcessPresence.Unknown;
                        break;
                }
            }
        }

        return found;
    }

    public void End(ExtractionProgram program, ProcessMark process)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(process);
        try
        {
            using var candidate = Process.GetProcessById(process.Id);
            if (candidate.ProcessName == NameOf(program) && Look(candidate, process) == ProcessPresence.Running)
            {
                candidate.Kill();
            }
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // It ended meanwhile, or it is another account's. What the self-test starts ends by itself.
        }
    }

    /// <summary>
    /// The name under which a program's processes are listed. Only the ending of a Windows program is taken
    /// off: elsewhere a dot is a part of the name.
    /// </summary>
    public static string NameOf(ExtractionProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        var name = Path.GetFileName(program.FileName);
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    private static ProcessPresence Look(Process candidate, ProcessMark process)
    {
        try
        {
            return ProcessMark.StartOf(candidate) is { } started
                ? started == process.Started && !HasEnded(candidate) ? ProcessPresence.Running : ProcessPresence.Gone

                // On Linux a process may be there and not be shown.
                : HasEnded(candidate) ? ProcessPresence.Gone : ProcessPresence.Unknown;
        }
        catch (InvalidOperationException)
        {
            return ProcessPresence.Gone;
        }
        catch (Win32Exception)
        {
            return ProcessPresence.Unknown;
        }
    }

    // On Linux a process that has ended stays listed until its parent has asked for its end.
    private static bool HasEnded(Process process) => process.HasExited || ProcessMark.IsOnlyListed(process.Id);

    // The second of the four numbers of the line "Uid:" is the one that counts for what the process may do.
    private static string? UserNumber(int id)
    {
        const string label = "Uid:";
        return File.ReadLines(string.Create(CultureInfo.InvariantCulture, $"/proc/{id}/status"))
            .FirstOrDefault(l => l.StartsWith(label, StringComparison.Ordinal))?[label.Length..]
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1);
    }
}
