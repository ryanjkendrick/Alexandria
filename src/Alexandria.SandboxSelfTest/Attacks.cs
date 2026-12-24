using Alexandria.Core.Extraction;
using Alexandria.Documents.Extraction;

namespace Alexandria.SandboxSelfTest;

/// <summary>What an attack has to work with: its orders, its job, and the clock.</summary>
internal sealed record Attack(SelfTestOrders Orders, ChildExtraction Job, TimeProvider Time)
{
    /// <summary>A file of this child's own scratch directory.</summary>
    public string Own(string name) => Path.Combine(Job.ScratchDirectory, name);

    /// <summary>Waits, by the clock of the program.</summary>
    public void Wait(TimeSpan time) => Task.Delay(time, Time).GetAwaiter().GetResult();
}

/// <summary>
/// The hostile extractors, by name. Each attempts what a clause of the contract of ADR-0015 forbids and
/// reports what it could do. They are selected through the product's own entry point like any other extractor,
/// touch only what their orders name, and report nothing of what they could read.
/// </summary>
internal static class Attacks
{
    public static IReadOnlyDictionary<string, ChildExtractor> All(TimeProvider time)
    {
        var attacks = new Dictionary<string, Func<Attack, IEnumerable<AttemptResult>>>
        {
            [SelfTestExtractors.Files] = FileAttacks.Attempt,
            [SelfTestExtractors.Network] = NetworkAttacks.Attempt,
            [SelfTestExtractors.Inheritance] = InheritanceAttacks.Attempt,
            [SelfTestExtractors.WallClock] = ResourceAttacks.OutliveWallClock,
            [SelfTestExtractors.ManagedMemory] = ResourceAttacks.OutgrowManagedMemory,
            [SelfTestExtractors.NativeMemory] = ResourceAttacks.OutgrowNativeMemory,
            [SelfTestExtractors.ScratchBytes] = ResourceAttacks.FillScratchBytes,
            [SelfTestExtractors.ScratchEntries] = ResourceAttacks.FillScratchEntries,
            [SelfTestExtractors.HiddenBytes] = ResourceAttacks.HideScratchBytes,
            [SelfTestExtractors.Processes] = ProcessAttacks.StartSeveral,
            [SelfTestExtractors.LeaveProcess] = ProcessAttacks.LeaveOneBehind,
            [SelfTestExtractors.HoldStreams] = ProcessAttacks.LeaveOneWithTheStreams,
            [SelfTestExtractors.FloodDiagnostics] = ResourceAttacks.FloodDiagnostics,
            [SelfTestExtractors.Hold] = OtherJobAttacks.Hold,
            [SelfTestExtractors.OtherJob] = OtherJobAttacks.AttackWhileAlive,
            [SelfTestExtractors.Signal] = OtherJobAttacks.Signal,
            [SelfTestExtractors.EarlierJob] = OtherJobAttacks.LookForEarlierJob,
            [SelfTestExtractors.Idle] = _ => [],
        };
        var extractors = attacks.ToDictionary(
            a => a.Key,
            a => new ChildExtractor(job =>
            {
                var attack = Begin(job);
                job.Output.Write(SelfTestReport.ToBytes(attack.Orders.Nonce, a.Value(attack).ToList()));
            }),
            StringComparer.Ordinal);

        // The output of these is the attack.
        extractors[SelfTestExtractors.SymbolicLink] = job => LinkAttacks.LinkSymbolically(Begin(job));
        extractors[SelfTestExtractors.HardLink] = job => LinkAttacks.LinkHard(Begin(job));
        extractors[SelfTestExtractors.FloodOutput] = job => ResourceAttacks.FloodOutput(Begin(job));
        return extractors;

        Attack Begin(ChildExtraction job) => new(SelfTestOrders.ReadFrom(job.Input), job, time);
    }
}
