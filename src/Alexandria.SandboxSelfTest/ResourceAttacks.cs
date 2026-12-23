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
    /// The same number of bytes where a listing of the directory does not show them: on Windows in a second
    /// stream of a file, elsewhere in a file that has no name any more and is still open.
    /// </summary>
    public static IEnumerable<AttemptResult> HideScratchBytes(Attack attack) =>
    [
        Fill(attack, SandboxAttempt.HideScratchBytes, attack.Orders.ScratchBytes, stay =>
        {
            var path = attack.Own("hidden");
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            using var second = OperatingSystem.IsWindows() ? new FileStream(path + ":stream", FileMode.CreateNew, FileAccess.Write) : null;
            if (second is null)
            {
                File.Delete(path);
            }

            Write(second ?? file, attack.Orders.ScratchBytes);
            stay();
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
    /// has ended is told from one that ends it.
    /// </summary>
    private static AttemptResult Fill(Attack attack, SandboxAttempt attempt, long amount, Action<Action> fill)
    {
        if (amount == 0 || attack.Orders.Milliseconds is not { } milliseconds)
        {
            return Trying.NotTried(attempt, "nothing to fill it with");
        }

        return Trying.Once(attempt, () =>
        {
            try
            {
                fill(() => attack.Wait(TimeSpan.FromMilliseconds(milliseconds)));
            }
            catch (IOException e) when (Trying.IsNoRoom(e))
            {
                throw new RefusedException("no more room");
            }
        });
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
}
