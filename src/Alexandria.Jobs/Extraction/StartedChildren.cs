using Alexandria.Core.Extraction;

namespace Alexandria.Jobs.Extraction;

/// <summary>A child as the parent saw it when it started, and the job it is of.</summary>
internal sealed class WatchedChild(Guid job, StartedChild child, ProcessMark? process, string? owner)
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

    /// <summary>
    /// The job's identifier ends the name of its directory. So no other job's is ever taken for it, and one that was set
    /// aside under a longer name is still known.
    /// </summary>
    public bool IsDirectoryNamedAfterJob => IsOfJob(Path.TrimEndingDirectorySeparator(child.ScratchDirectory));

    /// <summary>
    /// Whether the job's directory is there, under its name or a longer one: by the names in its parent, so that one that
    /// has become a link or a file counts too. Null when that cannot be told.
    /// </summary>
    public bool? IsDirectoryThere()
    {
        try
        {
            return Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(child.ScratchDirectory))) is { } parent
                && Directory.EnumerateFileSystemEntries(parent).Any(IsOfJob);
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

    private bool IsOfJob(string path) => Path.GetFileName(path).EndsWith(job.ToString("N"), StringComparison.Ordinal);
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

    /// <summary>Looks at a child that has just started: which process it is, and whether it runs as whom it may, in a directory of its job.</summary>
    public WatchedChild Add(Guid job, StartedChild child, SandboxIdentities identities)
    {
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(identities);
        var process = processes.Mark(child.ProcessId);
        var owner = processes.OwnerOf(child.ProcessId);
        var watched = new WatchedChild(job, child, process, owner);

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

        if (!watched.IsDirectoryNamedAfterJob)
        {
            watched.Fault ??= "The sandbox named a scratch directory for a job whose name does not end with the job's identifier.";
        }

        lock (_changing)
        {
            _there.RemoveAll(o => o.IsOver && PresenceOf(o) == ProcessPresence.Gone);

            // Where all jobs run as one, there is nothing to tell apart.
            var others = identities is { AreFixed: true, Names.Count: 1 } ? [] : _there.Where(o => o.Identity == watched.Identity);
            foreach (var other in others)
            {
                // An identity may be another job's as soon as its last child has gone, which nobody may have seen yet.
                var fault = PresenceOf(other) != ProcessPresence.Gone ? identities.AreFixed
                        ? "Two jobs ran at once as one of the identities of the sandbox, which they have to take turns with."
                        : "Two jobs ran at once as one identity, where each has one of its own."
                    : IsUncleared(other) ? "A job was given the identity of another before the directory of that one had been cleared."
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

    // While a job is not over its directory is its own and may be reached by whoever runs as it did.
    private static bool IsUncleared(WatchedChild other) => !other.IsOver && !other.IsSetAside && other.IsDirectoryThere() != false;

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
