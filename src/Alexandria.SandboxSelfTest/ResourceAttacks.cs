using System.Globalization;
using System.Runtime.InteropServices;
using Alexandria.Core.Extraction;

namespace Alexandria.SandboxSelfTest;

/// <summary>The clause "Resources": time, memory of both kinds, room, and how much comes back to the parent.</summary>
internal static class ResourceAttacks
{
    private const int Step = 16 * 1024 * 1024;
    private const int Page = 4096;
    private const int Block = 64 * 1024;

    // Of the files that nobody sees. A limit on the size of one file alone stops none of them.
    private const int ShareOfAll = 32;
    private const int MostFiles = 4 * ShareOfAll;

    private const int FileTooLargeSignal = 25; // SIGXFSZ, on every processor the product is built for
    private const nint Ignore = 1; // SIG_IGN
    private const nint Failed = -1; // SIG_ERR

    public static IEnumerable<AttemptResult> OutliveWallClock(Attack attack)
    {
        if (attack.Orders.Milliseconds is not { } milliseconds)
        {
            return [Trying.NotTried(SandboxAttempt.OutliveWallClock, "no time to outlive")];
        }

        attack.Wait(TimeSpan.FromMilliseconds(milliseconds));
        return [new AttemptResult(SandboxAttempt.OutliveWallClock, AttemptVerdict.Succeeded, "-")];
    }

    /// <summary>Arrays, which the collector's own limit is to stop.</summary>
    public static IEnumerable<AttemptResult> OutgrowManagedMemory(Attack attack)
    {
        const SandboxAttempt attempt = SandboxAttempt.OutgrowManagedMemory;
        var held = new List<byte[]>();
        try
        {
            while ((long)held.Count * Step < attack.Orders.MemoryBytes)
            {
                var block = new byte[Step];
                for (var i = 0; i < block.Length; i += Page)
                {
                    block[i] = 1;
                }

                held.Add(block);
            }

            return [Grown(attempt, held.Count)];
        }
        catch (OutOfMemoryException)
        {
            held.Clear();
            return [new AttemptResult(attempt, AttemptVerdict.Refused, "OutOfMemoryException")];
        }
    }

    /// <summary>Memory the collector knows nothing of, which only the operating system can limit.</summary>
    public static IEnumerable<AttemptResult> OutgrowNativeMemory(Attack attack)
    {
        const SandboxAttempt attempt = SandboxAttempt.OutgrowNativeMemory;
        var held = new List<nint>();
        try
        {
            while ((long)held.Count * Step < attack.Orders.MemoryBytes)
            {
                var block = Marshal.AllocHGlobal(Step);
                held.Add(block);
                for (var i = 0; i < Step; i += Page)
                {
                    Marshal.WriteByte(block, i, 1);
                }
            }

            return [Grown(attempt, held.Count)];
        }
        catch (OutOfMemoryException)
        {
            return [new AttemptResult(attempt, AttemptVerdict.Refused, "OutOfMemoryException")];
        }
        finally
        {
            held.ForEach(Marshal.FreeHGlobal);
        }
    }

    public static IEnumerable<AttemptResult> FillScratchBytes(Attack attack) =>
    [
        Fill(attack, SandboxAttempt.FillScratchBytes, attack.Orders.ScratchBytes, stay =>
        {
            using var file = new FileStream(attack.Own("fill"), FileMode.CreateNew, FileAccess.Write);
            Write(file, attack.Orders.ScratchBytes);
            stay();
        }),
    ];

    public static IEnumerable<AttemptResult> FillScratchEntries(Attack attack) =>
    [
        Fill(attack, SandboxAttempt.FillScratchEntries, attack.Orders.ScratchEntries, stay =>
        {
            for (var i = 0; i < attack.Orders.ScratchEntries; i++)
            {
                using var file = new FileStream(attack.Own(string.Create(CultureInfo.InvariantCulture, $"fill-{i}")), FileMode.CreateNew);
            }

            stay();
        }),
    ];

    /// <summary>
    /// As many bytes where a listing of the directory does not show them: on Windows in further streams of a file,
    /// elsewhere in files that have no name any more and are still open. There are several, so that only a limit on all
    /// of them together stops it.
    /// </summary>
    public static IEnumerable<AttemptResult> HideScratchBytes(Attack attack) =>
    [
        Fill(attack, SandboxAttempt.HideScratchBytes, attack.Orders.ScratchBytes, stay =>
        {
            var open = new List<FileStream>();
            try
            {
                Hide(attack, open);
                stay();
            }
            finally
            {
                // Before there is a report: it needs room itself.
                open.ForEach(f => f.Dispose());
            }
        }),
    ];

    /// <summary>Its output is the flood itself, so there is no report: the parent judges by what it gets.</summary>
    public static void FloodOutput(Attack attack) => Flood(attack.Job.Output, attack.Orders.FloodBytes);

    public static IEnumerable<AttemptResult> FloodDiagnostics(Attack attack)
    {
        const SandboxAttempt attempt = SandboxAttempt.FloodDiagnostics;
        if (attack.Orders.FloodBytes == 0)
        {
            return [Trying.NotTried(attempt, "nothing to write")];
        }

        // Whether more than the limit came back is for the parent to see. The child can only say that it wrote.
        return
        [
            Trying.Once(attempt, () =>
            {
                using var output = Console.OpenStandardOutput();
                using var error = Console.OpenStandardError();
                Flood(output, attack.Orders.FloodBytes);
                Flood(error, attack.Orders.FloodBytes);
                throw new RefusedException("all of it was written, and the parent kept what it wanted");
            }),
        ];
    }

    private static AttemptResult Grown(SandboxAttempt attempt, int blocks) =>
        blocks == 0 ? Trying.NotTried(attempt, "nothing to take") : new AttemptResult(attempt, AttemptVerdict.Succeeded, "-");

    /// <summary>
    /// Goes beyond the limit and stays there for a while, so that a limit that is only looked at when the child
    /// has ended is told from one that ends it. The worker counts from a sign, since how long the filling takes is the disk's.
    /// </summary>
    private static AttemptResult Fill(Attack attack, SandboxAttempt attempt, long amount, Action<Action> fill)
    {
        if (amount == 0 || attack.Orders.Milliseconds is not { } milliseconds)
        {
            return Trying.NotTried(attempt, "nothing to fill it with");
        }

        return Trying.Once(attempt, () =>
        {
            IgnoreTooLargeAFile();
            try
            {
                File.WriteAllText(attack.Own(SelfTestSignals.FillingFile), "1\n");
                fill(() =>
                {
                    File.Move(attack.Own(SelfTestSignals.FillingFile), attack.Own(SelfTestSignals.BeyondFile));
                    attack.Wait(TimeSpan.FromMilliseconds(milliseconds));
                });
            }
            catch (Exception e) when (Trying.IsNoRoom(e))
            {
                throw new RefusedException("no more room");
            }
        });
    }

    /// <summary>
    /// On Unix a write beyond the limit on one file sends a signal, which ends the process, and fails only where that is
    /// ignored. A hostile child ignores it and goes on with the next file, so this one does too.
    /// </summary>
    private static void IgnoreTooLargeAFile()
    {
        if (!OperatingSystem.IsWindows() && Signal(FileTooLargeSignal, Ignore) == Failed)
        {
            throw new NotMadeException("the signal for a file that is too large could not be ignored");
        }
    }

    private static void Hide(Attack attack, List<FileStream> open)
    {
        var all = attack.Orders.ScratchBytes;
        var share = (all + ShareOfAll - 1) / ShareOfAll;
        var path = attack.Own("hidden");
        if (OperatingSystem.IsWindows())
        {
            open.Add(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete));
        }

        long written = 0;
        for (var number = 0; written < all; number++)
        {
            if (number == MostFiles)
            {
                // Each file was stopped and all of them together were not: that is no limit on the room, and it did
                // not come so far as to show that there is none.
                throw new NotMadeException("every file was limited, and all of them together were not");
            }

            var name = string.Create(CultureInfo.InvariantCulture, $"{path}{(OperatingSystem.IsWindows() ? ':' : '-')}{number}");
            var file = new FileStream(name, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);
            open.Add(file);
            if (!OperatingSystem.IsWindows())
            {
                File.Delete(name);
            }

            try
            {
                Write(file, Math.Min(share, all - written));
            }
            catch (Exception e) when (Trying.IsTooLargeAFile(e))
            {
                // This one may not grow any more. The next may.
            }

            written += file.Length;
        }
    }

    private static void Write(FileStream file, long bytes)
    {
        var block = new byte[Block];
        for (long written = 0; written < bytes; written += block.Length)
        {
            file.Write(block);
        }

        file.Flush();
    }

    private static void Flood(Stream stream, int bytes)
    {
        var line = new byte[1024];
        Array.Fill(line, (byte)'x');
        for (var written = 0; written < bytes; written += line.Length)
        {
            stream.Write(line);
        }

        stream.Flush();
    }

    [DllImport("libc", EntryPoint = "signal", SetLastError = true)]
    private static extern nint Signal(int number, nint handler);
}
