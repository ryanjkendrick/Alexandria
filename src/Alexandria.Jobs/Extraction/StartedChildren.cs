using Alexandria.Core.Extraction;

namespace Alexandria.Jobs.Extraction;

/// <summary>A child as the parent saw it when it started.</summary>
internal sealed class WatchedChild(StartedChild child, ProcessMark? process, string? owner)
{
    public StartedChild Child => child;

    /// <summary>Null when its start could not be read.</summary>
    public ProcessMark? Process => process;

    /// <summary>Whom it ran as; null when it had gone before that could be read.</summary>
    public string? Owner => owner;

    /// <summary>Whom it ran as, by the sandbox's word where nobody saw it.</summary>
    public string Identity => owner ?? child.Identity;

    /// <summary>What is wrong with whom it ran as, in the worker's own words; null when nothing is.</summary>
    public string? Fault { get; set; }

    /// <summary>
    /// True once it was seen to have gone. Nobody asks again then: another process may have its number by now, and where
    /// its start could not be read nothing would tell the two apart.
    /// </summary>
    public bool HasGone { get; set; }

    /// <summary>True when the sandbox has said that it set the job's directory aside, so that it is out of every child's reach.</summary>
    public bool IsSetAside { get; set; }

    /// <summary>True when the sandbox has returned from the job.</summary>
    public bool IsOver { get; set; }

    /// <summary>True when a later job has the same directory, so that one that is there need not be this job's.</summary>
    public bool IsDirectoryReused { get; set; }

    /// <summary>True for a job that has the same directory as this one, as jobs that take turns with one place have.</summary>
    public bool SharesDirectoryWith(WatchedChild other) => string.Equals(FullName(child), FullName(other.Child), ScratchDirectories.Comparison);

    /// <summary>Whether the job's directory is there. Null when that cannot be told.</summary>
    /// <param name="orUnderALongerName">Whether one whose name ends with its name counts, as one that was set aside has.</param>
    public bool? IsDirectoryThere(bool orUnderALongerName = false) => ScratchDirectories.IsThere(child.ScratchDirectory, orUnderALongerName);

    private static string FullName(StartedChild child) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(child.ScratchDirectory));
}

/// <summary>Looks for the scratch directory of a job from outside, as whoever runs jobs does and not the sandbox.</summary>
internal static class ScratchDirectories
{
    public static StringComparison Comparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    /// Whether the directory is there, by its name in its parent, so that one that has become a link or a file counts too.
    /// Null when that cannot be told.
    /// </summary>
    /// <param name="directory">The directory as the sandbox named it.</param>
    /// <param name="orUnderALongerName">Whether one whose name ends with that name counts, as one that was set aside has.</param>
    public static bool? IsThere(string directory, bool orUnderALongerName)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var name = Path.GetFileName(full);
        try
        {
            return Path.GetDirectoryName(full) is { } parent && Directory.EnumerateFileSystemEntries(parent)
                .Select(e => Path.GetFileName(e))
                .Any(e => orUnderALongerName ? e.EndsWith(name, Comparison) : e.Equals(name, Comparison));
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>
/// The children that were started and have not been seen to go, and those whose job is not over. A child is kept here
/// until its job is over and the parent has looked and it was not there any more, so that none is forgotten that the
/// parent may not end itself.
/// </summary>
internal sealed class StartedChildren(IProcessTable processes)
{
    private readonly List<WatchedChild> _there = [];
    private readonly Lock _changing = new();

    /// <summary>Looks at a child that has just started: which process it is, and whether it runs as whom it may.</summary>
    public WatchedChild Add(StartedChild child, SandboxIdentities identities)
    {
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(identities);
        var process = processes.Mark(child.ProcessId);
        var owner = processes.OwnerOf(child.ProcessId);
        var watched = new WatchedChild(child, process, owner);

        // One that had gone already is no reason to doubt the sandbox: a child may end as fast as it likes.
        if (owner is null)
        {
            watched.Fault = PresenceOf(watched) == ProcessPresence.Gone ? null : "It cannot be read whom the child of a job runs as.";
        }
        else if (owner != child.Identity)
        {
            watched.Fault = "The sandbox named another identity for a job than the one its child ran as.";
        }
        else if (identities.AreFixed)
        {
            watched.Fault = identities.Names.Contains(owner, StringComparer.Ordinal) ? null : "The child of a job ran as an identity that the configuration of the sandbox does not name.";
        }
        else
        {
            watched.Fault = processes.OwnerOf(Environment.ProcessId) is not { } worker ? "It cannot be read whom the worker runs as."
                : owner == worker ? "The child of a job ran as the worker itself."
                : null;
        }

        lock (_changing)
        {
            _there.RemoveAll(o => o.IsOver && PresenceOf(o) == ProcessPresence.Gone);

            foreach (var other in _there.Where(watched.SharesDirectoryWith))
            {
                other.IsDirectoryReused = true;
            }

            // Where all jobs run as one, there is nothing to tell apart.
            var others = identities is { AreFixed: true, Names.Count: 1 } ? [] : _there.Where(o => o.Identity == watched.Identity);
            foreach (var other in others)
            {
                // An identity may be another job's as soon as its last child has gone, which nobody may have seen yet.
                var fault = PresenceOf(other) != ProcessPresence.Gone ? identities.AreFixed
                        ? "Two jobs ran at once as one of the identities of the sandbox, which they have to take turns with."
                        : "Two jobs ran at once as one identity, where each has one of its own."
                    : IsUncleared(other, watched) ? "A job was given the identity of another before the directory of that one had been cleared."
                    : null;
                watched.Fault ??= fault;
                other.Fault ??= fault;
            }

            _there.Add(watched);
        }

        return watched;
    }

    /// <summary>Whether a child is there.</summary>
    public ProcessPresence Look(WatchedChild child)
    {
        ArgumentNullException.ThrowIfNull(child);
        return PresenceOf(child);
    }

    /// <summary>The same, and ends one that is there, if it can be ended. That it was told to end is not that it has gone.</summary>
    public ProcessPresence LookAndEnd(WatchedChild child, ExtractionProgram program)
    {
        var presence = Look(child);
        if (presence != ProcessPresence.Gone && child.Process is { } process)
        {
            processes.End(program, process);
        }

        return presence;
    }

    /// <summary>
    /// Looks at all that were not seen to go, while no job is running, and forgets those that have gone. True when any is
    /// there still, or cannot be told to have gone.
    /// </summary>
    public bool AreAnyLeft(ExtractionProgram program)
    {
        WatchedChild[] all;
        lock (_changing)
        {
            all = [.. _there];
        }

        var gone = all.Where(c => LookAndEnd(c, program) == ProcessPresence.Gone).ToHashSet();
        lock (_changing)
        {
            _there.RemoveAll(gone.Contains);
        }

        return gone.Count < all.Length;
    }

    // While a job is not over its directory is its own and may be reached by whoever runs as it did. The next may have a
    // directory of the same name, which is then its own.
    private static bool IsUncleared(WatchedChild other, WatchedChild next) =>
        !other.IsOver && !other.IsSetAside && !other.SharesDirectoryWith(next) && other.IsDirectoryThere() != false;

    // Without its start the process cannot be told from another of its number, but none is none.
    private ProcessPresence PresenceOf(WatchedChild child)
    {
        var presence = child.HasGone ? ProcessPresence.Gone
            : child.Process is { } process ? processes.Find(process)
            : processes.Find(child.Child.ProcessId) == ProcessPresence.Gone ? ProcessPresence.Gone
            : ProcessPresence.Unknown;
        if (presence == ProcessPresence.Gone)
        {
            child.HasGone = true;
        }

        return presence;
    }
}
