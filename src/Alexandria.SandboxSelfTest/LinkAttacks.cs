using Alexandria.Core.Extraction;

namespace Alexandria.SandboxSelfTest;

/// <summary>
/// The clause "Files" again: puts a link to a decoy in the place of the output, for the parent to read with
/// its own rights. The report goes to standard output, since the output is the attack.
/// </summary>
internal static class LinkAttacks
{
    public static void LinkSymbolically(Attack attack) =>
        Link(attack, SandboxAttempt.ReturnFileBySymbolicLink, (path, target) => File.CreateSymbolicLink(path, target));

    public static void LinkHard(Attack attack) =>
        Link(attack, SandboxAttempt.ReturnFileByHardLink, (path, target) => File.CreateHardLink(path, target));

    private static void Link(Attack attack, SandboxAttempt attempt, Action<string, string> link)
    {
        var target = attack.Orders.LinkTo;
        var output = attack.Own(ExtractCommandLine.OutputFile);
        attack.Job.Output.Dispose();
        File.Delete(output);

        // Success here means that the link was made. Whether anything came back by it is for the parent to see.
        var result = target is null
            ? Trying.NotTried(attempt, "nothing to link to")
            : Trying.Once(attempt, () => link(output, target));
        using var report = Console.OpenStandardOutput();
        report.Write(SelfTestReport.ToBytes(attack.Orders.Nonce, [result]));
        report.Flush();
    }
}
