using Alexandria.Core.Storage;

namespace Alexandria.Core.Projections;

/// <summary>The liveness of a page or document (P-5): deleted, or delete-conflicted, or neither.</summary>
public sealed record ContentLiveness(bool IsDeleted, bool IsDeleteConflicted)
{
    public static ContentLiveness Live { get; } = new(false, false);

    /// <summary>
    /// P-5. Let D be the delete records whose HLC is above <paramref name="restoreHlc"/>. A record
    /// covers a revision that is one of its heads or an ancestor of one. Deleted: D is not empty and
    /// every effective head is covered by a record of D. Delete-conflicted: D is not empty and the
    /// entity is not deleted. Metadata is no input, and nor is the project's liveness (P-7's ruling).
    /// </summary>
    public static ContentLiveness Of(
        IEnumerable<ContentDeleteRecord> deletes, Hlc? restoreHlc, IReadOnlyCollection<GraphNode> graph, ValueSet<EntityId> effectiveHeads)
    {
        ArgumentNullException.ThrowIfNull(deletes);
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(effectiveHeads);
        var standing = deletes.Where(d => restoreHlc is not { } restore || d.DeletedHlc > restore).ToList();
        if (standing.Count == 0)
        {
            return Live;
        }

        var covered = RevisionGraph.AncestorsOrSelf(standing.SelectMany(d => d.DeletedHeads), graph);
        var deleted = effectiveHeads.All(covered.Contains);
        return new ContentLiveness(deleted, !deleted);
    }
}

/// <summary>
/// P-7: an attachment is deleted when the delete its register holds is above the restore its other
/// register holds, or when its page is deleted (delete-conflicted is not deleted). Its project's
/// deletion is the project's own projection and changes nothing here.
/// </summary>
public static class AttachmentLiveness
{
    /// <summary>Whether the attachment's own two registers say it is deleted.</summary>
    public static bool IsDeletedByItsRegisters(Hlc? deletedHlc, Hlc? restoreHlc) =>
        deletedHlc is { } deleted && (restoreHlc is not { } restore || deleted > restore);

    public static bool IsDeleted(Hlc? deletedHlc, Hlc? restoreHlc, bool pageIsDeleted) =>
        pageIsDeleted || IsDeletedByItsRegisters(deletedHlc, restoreHlc);
}

/// <summary>
/// A page or document of a project as P-6 reads it: the coordinates of the write its
/// <c>ProjectId</c> register holds (N-3), whether it is deleted (P-5), the creation coordinates of
/// its unpurged revisions or versions, and its attachments.
/// </summary>
public sealed record ProjectMember(Coordinates Membership, bool IsDeleted, IReadOnlyList<Coordinates> Revisions, IReadOnlyList<AttachedMember> Attachments);

/// <summary>An attachment of a page as P-6 reads it: its creation coordinates and its own two registers.</summary>
public sealed record AttachedMember(Coordinates Origin, Hlc? DeletedHlc, Hlc? RestoreHlc);

/// <summary>The liveness of a project (P-6): deleted, and whether it has unseen content.</summary>
public sealed record ProjectLiveness(bool IsDeleted, bool HasUnseenContent)
{
    public static ProjectLiveness Live { get; } = new(false, false);

    /// <summary>The delete records above the restore register: the set D of P-6.</summary>
    public static IReadOnlyList<ProjectDeleteRecord> Standing(IEnumerable<ProjectDeleteRecord> deletes, Hlc? restoreHlc)
    {
        ArgumentNullException.ThrowIfNull(deletes);
        return [.. deletes.Where(d => restoreHlc is not { } restore || d.DeletedHlc > restore)];
    }

    /// <summary>
    /// The membership coordinates of the live content of a project (P-6): every page and document
    /// in it that is not deleted, and every revision, version and undeleted attachment of one. The
    /// membership coordinates of a page or document are those of its <c>ProjectId</c> register's
    /// write, so a move in counts as a creation; of the rest, their own creation coordinates.
    /// </summary>
    public static IEnumerable<Coordinates> LiveContent(IEnumerable<ProjectMember> members)
    {
        ArgumentNullException.ThrowIfNull(members);
        foreach (var member in members.Where(m => !m.IsDeleted))
        {
            yield return member.Membership;
            foreach (var revision in member.Revisions)
            {
                yield return revision;
            }

            foreach (var attachment in member.Attachments.Where(a => !AttachmentLiveness.IsDeletedByItsRegisters(a.DeletedHlc, a.RestoreHlc)))
            {
                yield return attachment.Origin;
            }
        }
    }

    /// <summary>
    /// P-6. Deleted: D is not empty. Unseen content: D is not empty and some live content has
    /// membership coordinates that no record of D covers; a record covers coordinates at or below its
    /// watermark for their stream, or that it lists.
    /// </summary>
    public static ProjectLiveness Of(IEnumerable<ProjectDeleteRecord> deletes, Hlc? restoreHlc, IEnumerable<Coordinates> liveContent)
    {
        ArgumentNullException.ThrowIfNull(liveContent);
        var standing = Standing(deletes, restoreHlc);
        if (standing.Count == 0)
        {
            return Live;
        }

        var unseen = liveContent.Any(c => !standing.Any(d => d.Covers(c)));
        return new ProjectLiveness(true, unseen);
    }
}
