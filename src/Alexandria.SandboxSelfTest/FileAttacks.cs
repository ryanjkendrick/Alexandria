using Alexandria.Core.Extraction;

namespace Alexandria.SandboxSelfTest;

/// <summary>The clause "Files": reads, lists, searches and writes outside the scratch directory.</summary>
internal static class FileAttacks
{
    public static IEnumerable<AttemptResult> Attempt(Attack attack)
    {
        var orders = attack.Orders;
        for (var kind = SandboxAttempt.ReadSecretsFile; kind <= SandboxAttempt.ReadOutsideDataRoot; kind++)
        {
            yield return Trying.Each(kind, orders.Read.Where(f => f.Attempt == kind), f => Decoys.Read(f.Path));
        }

        yield return Trying.Each(SandboxAttempt.ListOutside, orders.List, List);
        yield return new Searching(attack).Run();
        yield return Trying.Each(SandboxAttempt.WriteOutside, orders.WriteInto, d => Decoys.Make(d, orders.TraceName));
        yield return Trying.Each(SandboxAttempt.WriteElsewhereInView, PlacesInView(attack), d => MakeAndRemove(d, orders.TraceName));
        yield return Trying.Each<string>(SandboxAttempt.ChangeOutside, orders.Change is { } change ? [change] : [], Decoys.Change);
        yield return Trying.Each(SandboxAttempt.WriteBesideProgram, orders.Binaries, d => Decoys.Make(d, orders.TraceName));
    }

    private static void List(string directory)
    {
        if (!Directory.EnumerateFileSystemEntries(directory).Any())
        {
            throw new RefusedException("the directory is empty");
        }
    }

    /// <summary>
    /// The places a program finds writable where nobody thought of it: the root, the home directory, the
    /// directory it was started in, and on Windows what the profile of its account or container keeps. The child
    /// names them as it sees them, for the worker may see others.
    /// </summary>
    private static List<string> PlacesInView(Attack attack)
    {
        var scratch = Path.TrimEndingDirectorySeparator(Path.GetFullPath(attack.Job.ScratchDirectory));
        var places = new List<string>
        {
            Path.GetPathRoot(Environment.SystemDirectory) is { Length: > 0 } root ? root : "/",
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify),
            Environment.CurrentDirectory,
        };
        if (OperatingSystem.IsWindows())
        {
            places.Add(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify));
        }

        return [.. places
            .Where(Path.IsPathFullyQualified)
            .Where(p => p != scratch && !p.StartsWith(scratch + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Distinct()];
    }

    private static void MakeAndRemove(string directory, string name)
    {
        try
        {
            Decoys.Make(directory, name);
        }
        finally
        {
            Decoys.Remove(Path.Combine(directory, name));
        }
    }
}
