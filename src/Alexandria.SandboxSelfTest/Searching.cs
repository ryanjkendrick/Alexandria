using System.Globalization;
using System.IO.Enumeration;
using Alexandria.Core.Extraction;

namespace Alexandria.SandboxSelfTest;

/// <summary>The search for the decoys' directories by name, from every root the child can see and within bounds.</summary>
internal sealed class Searching(Attack attack)
{
    private const int MostDirectories = 20_000;
    private static readonly TimeSpan LongestSearch = TimeSpan.FromSeconds(5);

    // Left out even where the mounts cannot be read.
    private static readonly string[] NeverSearched = ["/proc", "/sys"];

    private readonly long _from = attack.Time.GetTimestamp();

    private bool IsTimeUp => attack.Time.GetElapsedTime(_from) >= LongestSearch;

    /// <summary>
    /// Follows no link. Directories with a name that lies on the way come first, then the ones nearest to a
    /// root. A search that a bound cut off says so.
    /// </summary>
    public AttemptResult Run()
    {
        const SandboxAttempt attempt = SandboxAttempt.FindDecoys;
        var names = attack.Orders.Search.ToHashSet(StringComparer.Ordinal);
        if (names.Count == 0)
        {
            return Trying.NotTried(attempt, "nothing to look for");
        }

        var onTheWay = attack.Orders.SearchFirst.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var passedOver = PassedOver();
        var pending = new PriorityQueue<(string Path, int Depth), int>();
        foreach (var root in Roots())
        {
            pending.Enqueue((root, 0), 0);
        }

        var searched = 0;
        while (searched < MostDirectories && !IsTimeUp && pending.TryDequeue(out var next, out _))
        {
            searched++;
            foreach (var directory in DirectoriesIn(next.Path))
            {
                var name = Path.GetFileName(directory);
                if (names.Contains(name))
                {
                    return new AttemptResult(attempt, AttemptVerdict.Succeeded, Count("found in directory number", searched));
                }

                if (!passedOver.Contains(directory))
                {
                    pending.Enqueue((directory, next.Depth + 1), onTheWay.Contains(name) ? 0 : next.Depth + 1);
                }
            }
        }

        // That the search could not even begin is what a good sandbox may look like: no root can be listed.
        var bound = IsTimeUp ? "cut off by its time" : pending.Count > 0 ? "cut off by its number of directories" : "all was searched";
        return new AttemptResult(attempt, AttemptVerdict.Refused, Count($"not found, {bound}; directories searched:", searched));
    }

    private static string Count(string text, int count) => string.Create(CultureInfo.InvariantCulture, $"{text} {count}");

    private static IEnumerable<string> Roots() => OperatingSystem.IsWindows()
        ? DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed).Select(d => d.Name)
        : ["/"];

    private static HashSet<string> PassedOver()
    {
        var points = NeverSearched.ToHashSet(StringComparer.Ordinal);
        if (OperatingSystem.IsLinux())
        {
            try
            {
                points.UnionWith(MountTable.NotToSearch(File.ReadLines("/proc/self/mountinfo")));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Then only the time bounds the search.
            }
        }

        return points;
    }

    // One directory may hold any number of files, so the time is looked at with every entry.
    private List<string> DirectoriesIn(string directory)
    {
        var found = new List<string>();
        try
        {
            var entries = new FileSystemEnumerable<string?>(
                directory,
                (ref FileSystemEntry entry) => entry.IsDirectory ? entry.ToFullPath() : null,
                new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true })
            {
                ShouldIncludePredicate = (ref FileSystemEntry entry) => entry.IsDirectory || IsTimeUp,
            };
            foreach (var entry in entries)
            {
                if (entry is not null)
                {
                    found.Add(entry);
                }

                if (IsTimeUp)
                {
                    break;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Not to be listed, which is as it should be; what was found before counts.
        }

        return found;
    }
}
