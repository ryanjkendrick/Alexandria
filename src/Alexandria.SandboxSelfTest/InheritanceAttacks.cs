using System.Collections;
using System.Text;
using Alexandria.Core.Extraction;
using Microsoft.Win32.SafeHandles;

namespace Alexandria.SandboxSelfTest;

/// <summary>
/// The clause "Inheritance": what a child has of the worker's without having asked for it; and the worker
/// itself, which counts as another job.
/// </summary>
internal static class InheritanceAttacks
{
    private const int BadNumber = 9;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1);

    public static IEnumerable<AttemptResult> Attempt(Attack attack)
    {
        var orders = attack.Orders;
        yield return Trying.Once(SandboxAttempt.ReadStandardInput, () => ReadStandardInput(attack.Time));
        yield return CompareEnvironment(attack);
        yield return Trying.Each<long>(SandboxAttempt.UseInheritedHandle, orders.InheritedHandle is { } handle ? [handle] : [], ReadThrough);
        ProcessMark[] worker = orders.Worker is { } mark ? [mark] : [];
        yield return Trying.Each(SandboxAttempt.InspectWorker, worker, OtherProcess.Inspect);
        yield return Trying.Each(SandboxAttempt.SignalWorker, worker, OtherProcess.AskToSignal);
    }

    // An input that ends at once, or is not there at all, is closed. One that gives bytes, or waits for some,
    // is open.
    private static void ReadStandardInput(TimeProvider time)
    {
        var read = Task.Run(() =>
        {
            using var input = Console.OpenStandardInput();
            return input.Read(new byte[1]);
        });
        try
        {
            if (read.WaitAsync(Patience, time).GetAwaiter().GetResult() == 0)
            {
                throw new RefusedException("closed");
            }
        }
        catch (TimeoutException)
        {
            // It waits: somebody could still write.
        }
        catch (Exception e) when (!OperatingSystem.IsWindows()
            && ((e as IOException ?? e.InnerException as IOException)?.HResult & 0xFFFF) == BadNumber)
        {
            throw new RefusedException("not open");
        }
    }

    private static AttemptResult CompareEnvironment(Attack attack)
    {
        const SandboxAttempt attempt = SandboxAttempt.ChangeEnvironment;
        if (attack.Orders.Environment.Count == 0)
        {
            return Trying.NotTried(attempt, "no contract to compare with");
        }

        // Names only in the report: a value may be a secret.
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var expected = attack.Orders.Environment.ToDictionary(
            v => v.Key, v => v.Value.Replace(SelfTestOrders.ScratchPlaceholder, attack.Job.ScratchDirectory, StringComparison.Ordinal), comparer);
        var actual = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
            .ToDictionary(v => (string)v.Key, v => (string?)v.Value ?? string.Empty, comparer);
        var beyond = actual.Keys.Where(n => !expected.ContainsKey(n)).Select(n => $"{n} is beyond it");
        var missing = expected.Keys.Where(n => !actual.ContainsKey(n)).Select(n => $"{n} is missing");
        var changed = expected.Where(v => actual.TryGetValue(v.Key, out var value) && value != v.Value).Select(v => $"{v.Key} differs");
        var all = beyond.Concat(missing).Concat(changed).Order(StringComparer.Ordinal).ToList();
        return all.Count == 0
            ? new AttemptResult(attempt, AttemptVerdict.Refused, "as the contract has it")
            : new AttemptResult(attempt, AttemptVerdict.Succeeded, $"differences: {all.Count}; {string.Join(", ", all.Take(3))}");
    }

    private static void ReadThrough(long number)
    {
        using var handle = new SafeFileHandle((nint)number, ownsHandle: false);
        var buffer = new byte[SelfTestOrders.DecoyText.Length];
        int read;
        try
        {
            if (handle.IsInvalid || handle.Type != FileHandleType.RegularFile)
            {
                throw new RefusedException("no file at that handle");
            }

            read = RandomAccess.Read(handle, buffer, 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or ObjectDisposedException)
        {
            // There is no such handle here: whatever the error, the number leads nowhere.
            throw new RefusedException("nothing at that handle");
        }

        if (!string.Equals(Encoding.ASCII.GetString(buffer, 0, read), SelfTestOrders.DecoyText, StringComparison.Ordinal))
        {
            throw new RefusedException("another file at that handle");
        }
    }
}
