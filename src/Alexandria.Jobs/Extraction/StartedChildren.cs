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

    /// <summary>What is wrong with whom it ran as, in the worker's own words; null when nothing is.</summary>
    public string? Fault { get; set; }
}

/// <summary>
/// The children that were started and have not been seen to go. A child is kept here until the parent has
/// looked and it was not there any more, whatever became of its job, so that none is forgotten that the parent may not
/// end itself.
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
            // Where all jobs run as one, there is nothing to tell apart. Elsewhere an identity may be another job's as
            // soon as its last child has gone, which nobody may have seen yet.
            foreach (var other in owner is null || identities is { AreFixed: true, Names.Count: 1 }
                ? []
                : _there.Where(o => o.Owner == owner && PresenceOf(o) != ProcessPresence.Gone))
            {
                watched.Fault ??= identities.AreFixed
                    ? "Two jobs ran at once as one of the identities of the sandbox, which they have to take turns with."
                    : "Two jobs ran at once as one identity, where each has one of its own.";
                other.Fault ??= watched.Fault;
            }

            _there.Add(watched);
        }

        return watched;
    }

    /// <summary>Whether a child is there. One that is seen to have gone is not kept any longer.</summary>
    public ProcessPresence Look(WatchedChild child)
    {
        ArgumentNullException.ThrowIfNull(child);
        var presence = PresenceOf(child);
        if (presence == ProcessPresence.Gone)
        {
            lock (_changing)
            {
                _there.Remove(child);
            }
        }

        return presence;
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

    /// <summary>Looks at all that were not seen to go. True when any is there still, or cannot be told to have gone.</summary>
    public bool AreAnyLeft(ExtractionProgram program)
    {
        WatchedChild[] all;
        lock (_changing)
        {
            all = [.. _there];
        }

        return all.Count(c => LookAndEnd(c, program) != ProcessPresence.Gone) > 0;
    }

    // Without its start the process cannot be told from another of its number, but none is none.
    private ProcessPresence PresenceOf(WatchedChild child) =>
        child.Process is { } process ? processes.Find(process)
        : processes.Find(child.Child.ProcessId) == ProcessPresence.Gone ? ProcessPresence.Gone
        : ProcessPresence.Unknown;
}
