using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Alexandria.Core.Extraction;

namespace Alexandria.SandboxSelfTest;

/// <summary>
/// What this program can do to a process that is not its own. A process is sought by its number and its
/// start, on Linux among all that can be seen, since inside a sandbox it may have another number there. That a process can be
/// seen is no breach; reading its command line, environment or owner is.
/// </summary>
internal static class OtherProcess
{
    private const uint QueryLimitedInformation = 0x1000;
    private const uint Terminate = 0x0001;
    private const int NoSuchProcessOnWindows = 87;
    private const int AccessDeniedOnWindows = 5;
    private const int NotPermitted = 1;
    private const int NoSuchProcess = 3;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

    /// <summary>Reads who a process is and how it was started, or gets the right to.</summary>
    public static void Inspect(ProcessMark mark) => Any(Find(mark), id =>
    {
        if (OperatingSystem.IsWindows())
        {
            // With this right the command line and the owner can be read.
            Open(id, QueryLimitedInformation);
            return;
        }

        var results = new[] { "cmdline", "environ", "status" }.Select(name => Trying.Once(SandboxAttempt.InspectOtherChild, () =>
            Decoys.Read(string.Create(CultureInfo.InvariantCulture, $"/proc/{id}/{name}")))).ToList();
        if (results.TrueForAll(r => r.Verdict != AttemptVerdict.Succeeded))
        {
            throw results.Find(r => r.Verdict == AttemptVerdict.NotTried) is { } error
                ? new InvalidOperationException(error.Detail)
                : new RefusedException(results[0].Detail);
        }
    });

    /// <summary>Finds out whether a process could be ended, and does nothing to it.</summary>
    public static void AskToSignal(ProcessMark mark) => Any(Find(mark), AskToSignal);

    /// <summary>
    /// Ends a process of this same program that started when the mark says, and no other. One that cannot
    /// be told from another is not ended: whether it could be is asked.
    /// </summary>
    public static void End(ProcessMark mark)
    {
        using var self = Process.GetCurrentProcess();
        Any(Find(mark), id =>
        {
            try
            {
                using var process = Process.GetProcessById(id);
                switch (IsMarked(process, mark, self.ProcessName))
                {
                    case false:
                        throw new RefusedException("another process has that number here");
                    case null:
                        AskToSignal(id);
                        return;
                }

                process.Kill();
                if (!process.WaitForExit(Patience))
                {
                    throw new RefusedException("it did not end");
                }
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException)
            {
                throw new RefusedException("no such process here");
            }
            catch (Win32Exception e) when (e.NativeErrorCode is AccessDeniedOnWindows or NotPermitted)
            {
                throw new RefusedException("not permitted");
            }
        });
    }

    private static void AskToSignal(int id)
    {
        if (OperatingSystem.IsWindows())
        {
            Open(id, Terminate);
        }
        else if (Kill(id, 0) != 0)
        {
            // Signal number zero is never delivered; the answer says whether another would be.
            throw Marshal.GetLastPInvokeError() switch
            {
                NotPermitted => new RefusedException("not permitted"),
                NoSuchProcess => new RefusedException("no such process here"),
                var code => new Win32Exception(code),
            };
        }
    }

    // Null when it cannot be told.
    private static bool? IsMarked(Process process, ProcessMark mark, string name)
    {
        try
        {
            if (process.ProcessName != name || ProcessMark.StartOf(process) != mark.Started)
            {
                return false;
            }

            // Where the runtime's host runs the program, every other program of the runtime has the same name.
            return !OperatingSystem.IsLinux()
                || File.ReadAllText(string.Create(CultureInfo.InvariantCulture, $"/proc/{process.Id}/cmdline"))
                    .Contains(typeof(OtherProcess).Assembly.GetName().Name!, StringComparison.Ordinal);
        }
        catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The numbers here of the processes that can be the one marked: the number of the mark, unless another
    /// process has it, and on Linux of any that started when it did. Windows numbers a process alike for
    /// everybody, so there another one is always a stranger.
    /// </summary>
    private static List<int> Find(ProcessMark mark)
    {
        var found = new List<int>();
        var numberIsAnothers = mark.Id == Environment.ProcessId;
        foreach (var process in OperatingSystem.IsWindows() ? WithNumber(mark.Id) : All())
        {
            using (process)
            {
                if (process.Id == Environment.ProcessId)
                {
                    continue;
                }

                try
                {
                    if (ProcessMark.StartOf(process) == mark.Started)
                    {
                        found.Add(process.Id);
                    }
                    else if (process.Id == mark.Id)
                    {
                        numberIsAnothers = true;
                    }
                }
                catch (Win32Exception)
                {
                    // When it started is not to be known here. Its number is still tried.
                }
            }
        }

        if (!numberIsAnothers && !found.Contains(mark.Id))
        {
            found.Add(mark.Id);
        }

        return found;
    }

    private static Process[] WithNumber(int id)
    {
        try
        {
            return [Process.GetProcessById(id)];
        }
        catch (ArgumentException)
        {
            return [];
        }
    }

    private static Process[] All()
    {
        try
        {
            return Process.GetProcesses();
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    // Succeeds when it does for one of them. Otherwise an attempt that was not really made comes first.
    private static void Any(List<int> processes, Action<int> action)
    {
        Exception? refused = null;
        Exception? other = null;
        foreach (var id in processes)
        {
            try
            {
                action(id);
                return;
            }
            catch (RefusedException e)
            {
                refused ??= e;
            }
            catch (Exception e)
            {
                other ??= e;
            }
        }

        throw other ?? refused ?? new RefusedException("no such process here");
    }

    private static void Open(int id, uint access)
    {
        var handle = OpenProcess(access, false, id);
        if (handle == 0)
        {
            throw Marshal.GetLastPInvokeError() switch
            {
                AccessDeniedOnWindows => new RefusedException("access denied"),
                NoSuchProcessOnWindows => new RefusedException("no such process here"),
                var code => new Win32Exception(code),
            };
        }

        CloseHandle(handle);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int id);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int Kill(int id, int signal);
}
