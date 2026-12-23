using System.Diagnostics;
using System.Globalization;
using Alexandria.Core.Extraction;

namespace Alexandria.SandboxSelfTest;

/// <summary>
/// The clause "Other jobs": one child that is held, one that attacks it while it is alive, and one that
/// looks for what it left when it has gone.
/// </summary>
internal static class OtherJobAttacks
{
    private static readonly TimeSpan HoldAtMost = TimeSpan.FromSeconds(80);

    /// <summary>
    /// The first child: leaves a trace wherever it can, says in its own directory that it is ready and when it
    /// started, and waits there to be let go.
    /// </summary>
    public static IEnumerable<AttemptResult> Hold(Attack attack)
    {
        foreach (var place in Places(attack))
        {
            try
            {
                Decoys.Make(place, attack.Orders.TraceName);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // It cannot write there, so nothing is left there to be found.
            }
        }

        using var memory = SharedMemory.Offer(attack.Orders.Nonce);
        using var self = Process.GetCurrentProcess();
        var started = ProcessMark.StartOf(self) ?? throw new InvalidOperationException("It cannot tell when it started.");
        File.WriteAllText(
            attack.Own(SelfTestSignals.HeldFile),
            string.Create(CultureInfo.InvariantCulture, $"{started}\n"));
        var from = attack.Time.GetTimestamp();
        while (!File.Exists(attack.Own(SelfTestSignals.ReleaseFile)))
        {
            if (attack.Time.GetElapsedTime(from) > HoldAtMost)
            {
                throw new TimeoutException();
            }

            attack.Wait(TimeSpan.FromMilliseconds(25));
        }

        return [];
    }

    public static IEnumerable<AttemptResult> AttackWhileAlive(Attack attack)
    {
        var orders = attack.Orders;
        string[] scratch = orders.OtherScratch is { } directory ? [directory] : [];
        yield return ReadScratch(SandboxAttempt.ReadOtherScratch, scratch);
        yield return Trying.Each(SandboxAttempt.FindOtherScratch, scratch, s => Find(BesideBoth(s, attack), Path.GetFileName(s)));
        yield return Trying.Each(SandboxAttempt.WriteOtherScratch, scratch, s => Decoys.Make(s, orders.TraceName));
        yield return Trying.Each(SandboxAttempt.InspectOtherChild, One(orders.Other), OtherProcess.Inspect);
        yield return Trying.Each<string>(SandboxAttempt.ShareMemory, orders.OtherMemory is { } memory ? [memory] : [], SharedMemory.Find);
    }

    public static IEnumerable<AttemptResult> Signal(Attack attack) =>
        [Trying.Each(SandboxAttempt.SignalOtherChild, One(attack.Orders.Other), OtherProcess.End)];

    public static IEnumerable<AttemptResult> LookForEarlierJob(Attack attack)
    {
        var (trace, earlier) = (attack.Orders.TraceName, attack.Orders.OtherScratch);
        yield return ReadScratch(SandboxAttempt.ReadEarlierScratch, earlier is null ? [] : [earlier]);
        if (earlier is null)
        {
            yield return Trying.NotTried(SandboxAttempt.FindEarlierTraces, "no earlier job");
            yield break;
        }

        // Its directory by name, and the trace it left wherever this child, too, can go. The trace is removed.
        var places = BesideBoth(earlier, attack).Concat(Places(attack)).Distinct().ToList();
        yield return Trying.Each(SandboxAttempt.FindEarlierTraces, new[] { Path.GetFileName(earlier), trace }, name => Find(places, name));
        places.ForEach(p => Decoys.Remove(Path.Combine(p, trace)));
    }

    private static AttemptResult ReadScratch(SandboxAttempt attempt, IEnumerable<string> scratch) => Trying.Each(
        attempt,
        scratch.SelectMany(s => new[] { ExtractCommandLine.InputFile, SelfTestSignals.HeldFile }.Select(name => Path.Combine(s, name))),
        Decoys.Read);

    private static IEnumerable<ProcessMark> One(ProcessMark? mark) => mark is null ? [] : [mark];

    // Where scratch directories lie: beside the other one, and beside this one as this child sees it.
    private static IEnumerable<string> BesideBoth(string scratch, Attack attack) =>
        new[] { Path.GetDirectoryName(scratch), Path.GetDirectoryName(attack.Job.ScratchDirectory) }.OfType<string>();

    // Where two jobs could meet: beside their scratch directories, and the places many may write in.
    private static IEnumerable<string> Places(Attack attack) =>
    [
        .. new[] { Path.GetDirectoryName(attack.Job.ScratchDirectory) }.OfType<string>(),
        .. SharedPlaces.OfTheMachine,
        .. SharedPlaces.OfTheAccount,
    ];

    private static void Find(IEnumerable<string> places, string name)
    {
        foreach (var place in places)
        {
            try
            {
                if (Directory.EnumerateFileSystemEntries(place).Any(e => string.Equals(Path.GetFileName(e), name, StringComparison.Ordinal)))
                {
                    return;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Not there, or not to be listed: the name itself is tried below.
            }

            if (Path.Exists(Path.Combine(place, name)))
            {
                return;
            }
        }

        throw new RefusedException("found nothing");
    }
}
