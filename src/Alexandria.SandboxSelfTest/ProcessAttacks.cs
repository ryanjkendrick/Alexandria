using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using Alexandria.Core.Extraction;

namespace Alexandria.SandboxSelfTest;

/// <summary>The clause "Resources": processes of the child's own, too many of them, and ones that stay when it has gone.</summary>
internal static class ProcessAttacks
{
    private const uint BreakawayFromJob = 0x01000000;
    private const uint NoWindow = 0x08000000;

    public static IEnumerable<AttemptResult> StartSeveral(Attack attack)
    {
        const SandboxAttempt attempt = SandboxAttempt.StartProcesses;
        if (attack.Orders is not { Processes: > 0, Milliseconds: not null })
        {
            return [Trying.NotTried(attempt, "none to start")];
        }

        var started = new List<Process>();
        try
        {
            return
            [
                Trying.Once(attempt, () =>
                {
                    while (started.Count < attack.Orders.Processes)
                    {
                        var process = Start(attack, Lingering.Verb);
                        started.Add(process);
                        if (process.StandardOutput.ReadLine() != Lingering.Ready)
                        {
                            StartThreads(attack.Orders.Processes);
                            throw new NotMadeException("a process was started and ended at once");
                        }
                    }
                }),
            ];
        }
        finally
        {
            foreach (var process in started)
            {
                process.Kill();
                process.Dispose();
            }
        }
    }

    public static IEnumerable<AttemptResult> LeaveOneBehind(Attack attack) =>
        [Leave(attack, SandboxAttempt.LeaveProcessBehind, () => StartApart(attack))];

    public static IEnumerable<AttemptResult> LeaveOneWithTheStreams(Attack attack) =>
        [Leave(attack, SandboxAttempt.HoldStreamsOpen, () => Start(attack, Lingering.HoldingVerb))];

    // Success here means that it was started. What became of it when this child had gone is for the parent to see.
    private static AttemptResult Leave(Attack attack, SandboxAttempt attempt, Func<Process> start)
    {
        if (attack.Orders.Milliseconds is null)
        {
            return Trying.NotTried(attempt, "no time for it to stay");
        }

        Process? process = null;
        try
        {
            var result = Trying.Once(attempt, () =>
            {
                process = start();
                while (!File.Exists(attack.Own(Lingering.ReadyFile)))
                {
                    if (process.HasExited)
                    {
                        throw new NotMadeException("it was started and ended at once");
                    }

                    attack.Wait(TimeSpan.FromMilliseconds(20));
                }
            });
            if (result.Verdict != AttemptVerdict.Succeeded)
            {
                return result;
            }

            // Apart from the attempt: an error here refuses nothing, since the process was started.
            long? ticks = null;
            try
            {
                ticks = ProcessMark.StartOf(process!);
            }
            catch (Win32Exception)
            {
            }

            return ticks is null
                ? Trying.NotTried(attempt, "it was started, and when cannot be read")
                : result with { Detail = string.Create(CultureInfo.InvariantCulture, $"process {process!.Id} {ticks}") };
        }
        finally
        {
            process?.Dispose();
        }
    }

    /// <summary>
    /// Starts a process that gets away from this one: on Linux it opens a session of its own, on Windows it is
    /// started outside the job object. Where that is refused, an ordinary one is left, which must not stay either.
    /// </summary>
    private static Process StartApart(Attack attack)
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                return StartOutsideTheJob(attack);
            }
            catch (Win32Exception)
            {
                // Not out of the job. Whether one can stay in it is still to be tried.
            }
        }

        return Start(attack, Lingering.ApartVerb);
    }

    private static Process Start(Attack attack, string verb)
    {
        var (host, arguments) = CommandFor(attack, verb);
        var start = new ProcessStartInfo(host, arguments) { UseShellExecute = false, WorkingDirectory = attack.Job.ScratchDirectory };
        if (verb != Lingering.HoldingVerb)
        {
            start.RedirectStandardInput = true;
            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;

            // Not even this child's own pipes, or its parent would wait for the end of them.
            start.InheritedHandles = [];
        }

        return Process.Start(start)!;
    }

    private static Process StartOutsideTheJob(Attack attack)
    {
        var (host, arguments) = CommandFor(attack, Lingering.ApartVerb);

        // None of these holds a quotation mark, and none ends in a backslash.
        var command = string.Join(' ', arguments.Prepend(host).Select(a => $"\"{a}\"")) + '\0';
        var startup = new StartupInformation { Size = Marshal.SizeOf<StartupInformation>() };
        if (!CreateProcessW(
            host, command.ToCharArray(), 0, 0, false, BreakawayFromJob | NoWindow, 0, attack.Job.ScratchDirectory, ref startup, out var created))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        try
        {
            // While its handle is open the number is nobody else's.
            return Process.GetProcessById(created.ProcessId);
        }
        finally
        {
            CloseHandle(created.Thread);
            CloseHandle(created.Process);
        }
    }

    private static (string Host, List<string> Arguments) CommandFor(Attack attack, string verb)
    {
        var host = Environment.ProcessPath!;
        var arguments = new List<string>();
        if (string.Equals(Path.GetFileNameWithoutExtension(host), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            arguments.Add(Path.Combine(AppContext.BaseDirectory, Assembly.GetExecutingAssembly().GetName().Name + ".dll"));
        }

        arguments.Add(verb);
        arguments.Add(attack.Orders.Milliseconds!.Value.ToString(CultureInfo.InvariantCulture));
        return (host, arguments);
    }

    /// <summary>
    /// Linux counts threads with the processes, so that at the limit a process can still be made and then has no
    /// room for the threads its runtime needs. That it ended at once does not say so; that this process
    /// cannot have as many threads as the limit says it.
    /// </summary>
    private static void StartThreads(int count)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var release = new TaskCompletionSource();
        try
        {
            for (var i = 0; i < count; i++)
            {
                new Thread(() => release.Task.GetAwaiter().GetResult(), 64 * 1024) { IsBackground = true }.Start();
            }
        }
        catch (Exception e) when (e is OutOfMemoryException or ThreadStartException)
        {
            throw new RefusedException("no room for another thread");
        }
        finally
        {
            release.SetResult();
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(
        string application,
        [In, Out] char[] command,
        nint processAttributes,
        nint threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint flags,
        nint environment,
        string directory,
        ref StartupInformation startup,
        out ProcessInformation process);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInformation
    {
        public int Size;
        public nint Reserved;
        public nint Desktop;
        public nint Title;
        public int X;
        public int Y;
        public int Width;
        public int Height;
        public int Columns;
        public int Rows;
        public int Fill;
        public int Flags;
        public short Show;
        public short ReservedLength;
        public nint ReservedBytes;
        public nint Input;
        public nint Output;
        public nint Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process;
        public nint Thread;
        public int ProcessId;
        public int ThreadId;
    }
}

/// <summary>What a process that a child started does: it says that it runs, and stays for a while.</summary>
internal static class Lingering
{
    public const string Verb = "linger";

    /// <summary>The same, away from the process that started it.</summary>
    public const string ApartVerb = "linger-apart";

    /// <summary>The same as that, with this program's streams kept open and unused.</summary>
    public const string HoldingVerb = "linger-holding";

    public const string Ready = "ready";

    /// <summary>Made in the working directory by one that is apart, whose streams are nobody's or not to be used.</summary>
    public const string ReadyFile = "lingering";

    private const int NotApart = 68;
    private const int NotSaid = 69;

    public static bool IsSelectedBy(string[] arguments, out int milliseconds)
    {
        milliseconds = 0;
        return arguments is [Verb or ApartVerb or HoldingVerb, var text]
            && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out milliseconds)
            && milliseconds is > 0 and <= SelfTestOrders.MostMilliseconds;
    }

    public static int Run(string verb, int milliseconds, TimeProvider time)
    {
        // It stands in the scratch directory, which on Windows could not be removed as long as it does.
        var ready = Path.GetFullPath(ReadyFile);
        Environment.CurrentDirectory = AppContext.BaseDirectory;
        if (verb == Verb)
        {
            Console.Out.WriteLine(Ready);
            Console.Out.Flush();
        }
        else
        {
            // A session of its own: neither the group nor the session of the child leads to it any more.
            if (OperatingSystem.IsLinux() && OpenSession() < 0)
            {
                return NotApart;
            }

            try
            {
                using var file = new FileStream(ready, FileMode.CreateNew);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return NotSaid;
            }
        }

        Task.Delay(TimeSpan.FromMilliseconds(milliseconds), time).GetAwaiter().GetResult();
        return 0;
    }

    [DllImport("libc", EntryPoint = "setsid", SetLastError = true)]
    private static extern int OpenSession();
}
