using System.Text.RegularExpressions;

namespace Alexandria.Fuzzing;

/// <summary>
/// One known disagreement between the product and the reference model, excused by name so that the
/// search can go on past it while the lead rules and the owner of the wrong side fixes it. Each is in
/// docs/implementation/fuzzer.md with its reduced history, the rule sentence and the side thought
/// wrong; each comes out when its fix lands. It excuses differing lines only of the exact shape it
/// was reduced to: it maps a product line and a model line of that shape to one text (the excuses
/// compose, so a line showing two known disagreements is mapped by both), and a line on one side
/// alone is dropped only where the excuse says that side may stand alone. Every other line of a
/// finding is still reported.
/// </summary>
public sealed record KnownDisagreement(string Name, Func<string, string?> Product, Func<string, string?> Model)
{
    /// <summary>A product line that may stand without a model line, once every excuse has mapped it.</summary>
    public Func<string, bool>? ProductAlone { get; init; }

    /// <summary>The differing lines left once every excuse has done what it covers, and how many each excused.</summary>
    public static (List<string> Product, List<string> Model, Dictionary<string, int> Excused) Apply(
        IReadOnlyList<KnownDisagreement> excuses, IReadOnlyList<string> product, IReadOnlyList<string> model)
    {
        var excused = new Dictionary<string, int>(StringComparer.Ordinal);
        (string Original, string Mapped, List<string> By) Map(string line, bool isProduct)
        {
            var by = new List<string>();
            var current = line;
            foreach (var excuse in excuses)
            {
                if ((isProduct ? excuse.Product(current) : excuse.Model(current)) is { } mapped)
                {
                    current = mapped;
                    by.Add(excuse.Name);
                }
            }

            return (line, current, by);
        }

        var pending = new Dictionary<string, Queue<(string Original, List<string> By)>>(StringComparer.Ordinal);
        foreach (var (original, mapped, by) in model.Select(l => Map(l, false)))
        {
            if (!pending.TryGetValue(mapped, out var queue))
            {
                pending[mapped] = queue = new Queue<(string, List<string>)>();
            }

            queue.Enqueue((original, by));
        }

        void Count(IEnumerable<string> names)
        {
            foreach (var name in names.Distinct())
            {
                excused[name] = excused.GetValueOrDefault(name) + 1;
            }
        }

        var leftP = new List<string>();
        foreach (var (original, mapped, by) in product.Select(l => Map(l, true)))
        {
            if (by.Count > 0 && pending.TryGetValue(mapped, out var queue) && queue.Count > 0)
            {
                Count(by.Concat(queue.Dequeue().By));
            }
            else if (excuses.FirstOrDefault(e => e.ProductAlone?.Invoke(mapped) == true) is { } alone)
            {
                Count([alone.Name]);
            }
            else
            {
                leftP.Add(original);
            }
        }

        var leftM = pending.Values.SelectMany(q => q).Select(e => e.Original).ToList();
        return (leftP, leftM, excused);
    }
}
/// <summary>The list of known disagreements. Empty means every finding fails the fixed seeds.</summary>
public static partial class KnownDisagreements
{
    /// <summary>
    /// Disagreement 3 (T-7): a stream whose peer has reported no head yet, as at a seeded site before
    /// its first pull. The product reports the wall clock less the creation time of the change at the
    /// applied watermark; the model reports zero, reading a head never reported as zero. Covers a
    /// product lag against a model lag of zero.
    /// </summary>
    public static KnownDisagreement LagWithNoReportedHead { get; } = new(
        "D3-lag-with-no-reported-head",
        line => LagKey(line) is { } key ? key + "= *" : null,
        line => line.EndsWith("= 00:00:00", StringComparison.Ordinal) && LagKey(line) is { } key ? key + "= *" : null);

    /// <summary>
    /// Disagreement 4 (T-7): a stream whose change at the applied watermark has no log row at the
    /// receiver (seeded, or pruned). The product reports its lag from the creation time the cursor
    /// keeps; the model reports no lag for the stream. Covers a product lag the model does not have.
    /// </summary>
    public static KnownDisagreement LagWithNoLogRow { get; } = new(
        "D4-lag-with-no-log-row",
        _ => null,
        _ => null)
    {
        ProductAlone = line => LagKey(line) is not null,
    };

    /// <summary>
    /// Disagreement 5 (the contract's observation of a document version): the product's State shows a
    /// version with no content, the model with its bytes. Covers a version line that differs only so.
    /// </summary>
    public static KnownDisagreement VersionContent { get; } = new(
        "D5-version-content-in-state",
        line => line.Contains("Revision=DocumentVersion:", StringComparison.Ordinal) ? line.Replace("Content=null", "Content=*", StringComparison.Ordinal) : null,
        line => line.Contains("Revision=DocumentVersion:", StringComparison.Ordinal) ? QuotedContent().Replace(line, "Content=*") : null);

    /// <summary>
    /// Disagreement 6 (D-1): the dependencies a change to an existing row lists. The model lists the row
    /// the change writes (an update, a delete, a restore, a move) among its dependencies; the product
    /// lists only what D-1 names. Covers a log row that differs only by the model listing its own entity.
    /// </summary>
    public static KnownDisagreement ChangeDependsOnItsRow { get; } = new(
        "D6-change-depends-on-its-row",
        line => line.Contains(" deps [", StringComparison.Ordinal) ? line : null,
        line => line.Contains(" deps [", StringComparison.Ordinal) ? WithoutOwnEntity(line) : null);

    /// <summary>
    /// Disagreement 7 (D-7, R-1): an update that writes only a project's archived flag. The product
    /// records it applied at the receiver; the model records it superseded, as though it altered
    /// nothing. The contract's State shows no archived register, so only the disposition differs. While
    /// it stands the generator writes no archived flag.
    /// </summary>
    public static bool ArchivedFlagExcluded => true;

    /// <summary>
    /// Disagreement 8 (validation, Refusal.Invalid): a local group membership whose group is a directory
    /// group. The product refuses it as invalid; the model commits it. While it stands the generator
    /// names only local groups as the group of a local group membership.
    /// </summary>
    public static bool DirectoryGroupMembershipExcluded => true;

    /// <summary>
    /// Disagreement 10 (X-7, the audit of an expunge): the target of the audit event of an expunge of a
    /// project that holds pages. The product names the project the administrator named; the model names
    /// the first entity purged. Covers an expunge's audit event that differs only by its target.
    /// </summary>
    public static KnownDisagreement ExpungeAuditTarget { get; } = new(
        "D10-expunge-audit-target",
        line => ExpungeTarget(line),
        line => ExpungeTarget(line));

    /// <summary>
    /// Disagreement 11 (X-3, a completed pull): the peer's LastSuccessAt after a narrowed pull (a batch)
    /// that did not reach the heads the peer reported. The product records the exchange as the last
    /// success; the model keeps the time of the last pull that completed. Covers a peer line that
    /// differs only by that time.
    /// </summary>
    public static KnownDisagreement LastSuccessAfterNarrowPull { get; } = new(
        "D11-last-success-after-a-narrowed-pull",
        line => PeerWithoutSuccess(line),
        line => PeerWithoutSuccess(line));

    /// <summary>
    /// Disagreement 12 (T-6, the alert of the override): the subjects of the SkewAccepted alert. The
    /// product names the origin's site among them; the model names none. Covers that alert differing
    /// only by its subjects.
    /// </summary>
    public static KnownDisagreement SkewAcceptedSubjects { get; } = new(
        "D12-skew-accepted-alert-subjects",
        line => AlertWithout(line, "SkewAccepted", Subjects()),
        line => AlertWithout(line, "SkewAccepted", Subjects()));

    /// <summary>
    /// Disagreement 13 (T-8, first condition): the origin the HlcAheadOfWallClock alert names after the
    /// override accepted another site's changes from ahead and the site stamped its audit event above
    /// them. The product names the origin of the received change that carried the clock ahead; the
    /// model names the site itself. Covers that alert differing only by its origin.
    /// </summary>
    public static KnownDisagreement HlcAheadOrigin { get; } = new(
        "D13-hlc-ahead-alert-origin",
        line => AlertWithout(line, "HlcAheadOfWallClock", Origin()),
        line => AlertWithout(line, "HlcAheadOfWallClock", Origin()));

    /// <summary>
    /// Disagreement 14 (R-1, N-2 rows keyed by their owner): a project's model policy created by a write
    /// of one of its registers. The product stamps every register of the new row with the write's HLC and
    /// names the policy (or a profile's access row) as the target of its audit event; the model leaves the
    /// register not written with a zero HLC and names the project (or the profile). Covers a policy row or its audit event differing only so.
    /// </summary>
    public static KnownDisagreement PolicyCreation { get; } = new(
        "D14-policy-row-created-by-one-register",
        line => PolicyLine(line, product: true),
        line => PolicyLine(line, product: false));

    /// <summary>
    /// Disagreement 17 (the ChangeRejected alert): the product names the origin and the entity of the
    /// rejected change; the model names neither. Covers that alert differing only by those.
    /// </summary>
    public static KnownDisagreement RejectedAlertNames { get; } = new(
        "D17-rejected-alert-origin-and-subjects",
        line => AlertWithout(AlertWithout(line, "ChangeRejected", Origin()) ?? string.Empty, "ChangeRejected", Subjects()),
        line => AlertWithout(AlertWithout(line, "ChangeRejected", Origin()) ?? string.Empty, "ChangeRejected", Subjects()));

    /// <summary>
    /// Disagreement 18 (X-3, whose pull counts): after a handshake-only exchange whose answer reports
    /// heads this site has not applied, the product counts the peer as current; the model does not.
    /// Covers a peer line that differs only by the product saying current and the model not.
    /// </summary>
    public static KnownDisagreement CurrentAfterHandshake { get; } = new(
        "D18-peer-current-after-a-handshake",
        line => line.StartsWith("Replication.Peers[]", StringComparison.Ordinal) && line.Contains("IsCurrent=true", StringComparison.Ordinal)
            ? line.Replace("IsCurrent=true", "IsCurrent=*", StringComparison.Ordinal) : null,
        line => line.StartsWith("Replication.Peers[]", StringComparison.Ordinal) && line.Contains("IsCurrent=false", StringComparison.Ordinal)
            ? line.Replace("IsCurrent=false", "IsCurrent=*", StringComparison.Ordinal) : null);

    /// <summary>
    /// Disagreement 19 (the contract's EnableReplication, "after an isolated restore"): on an instance
    /// that is open and was never restored isolated, the product refuses it as invalid; the model adopts
    /// a fresh incarnation and stops before a replay. While it stands the fuzzer enables replication
    /// only on an instance opened isolated.
    /// </summary>
    public static bool EnableOnlyWhenIsolated => true;

    /// <summary>
    /// Disagreement 20 (an exception is no outcome): an update that sets no field (UpdateProject with
    /// every edit unchanged). The product throws "A site's own Project.Update ... was Superseded: its
    /// handler validated it, so it alters its rows"; the model commits it. While it stands the fuzzer
    /// performs no update that sets no field.
    /// </summary>
    public static bool EmptyUpdatesExcluded => true;

    /// <summary>
    /// Disagreement 25 (G-1, the output hash): the model hashes a generation's chunks with its ordinals
    /// and lengths little-endian, where the encoding GenerationOutput commits to (and the product uses)
    /// is big-endian, so every output hash but the empty one differs. Covers lines that differ only by
    /// an output or chunk hash.
    /// </summary>
    public static KnownDisagreement OutputHashEncoding { get; } = new(
        "D25-output-hash-byte-order",
        line => OutputHashes().IsMatch(line) ? OutputHashes().Replace(line, "$1$2*") : null,
        line => OutputHashes().IsMatch(line) ? OutputHashes().Replace(line, "$1$2*") : null);

    /// <summary>
    /// Disagreement 31 (D-1, and the actor of a site's own row): a model profile's creation lists its
    /// embedding space as a dependency in the model and nothing in the product; a site's update of its
    /// own row (a role of a space, G-7) lists the row and the administrator as actor in the model, and
    /// neither in the product. Covers log rows of those two types that differ only so.
    /// </summary>
    public static KnownDisagreement DerivedRowDependencies { get; } = new(
        "D31-profile-and-site-row-dependencies",
        line => SiteOrProfileRow(line),
        line => SiteOrProfileRow(line));

    /// <summary>
    /// Disagreement 32 (K-4, the dashboard): the figure OldestHeldBackByPeer. With a change of a site's
    /// own stream buffered for a dependency that never arrives (a forged lost history), the model shows
    /// its peer holding back a change of age zero and the product shows nothing; after a first narrowed
    /// pull at the world's start the product shows one and the model none. The contract says only "per
    /// peer, the age of the oldest change it is holding back". Covers the whole figure, as one shape,
    /// until the lead rules what it counts.
    /// </summary>
    public static KnownDisagreement OldestHeldBack { get; } = new(
        "D32-oldest-held-back-by-peer",
        line => line.StartsWith("Report.OldestHeldBackByPeer", StringComparison.Ordinal) ? "Report.OldestHeldBackByPeer" : null,
        line => line.StartsWith("Report.OldestHeldBackByPeer", StringComparison.Ordinal) ? "Report.OldestHeldBackByPeer" : null);

    /// <summary>
    /// Disagreement 26 (P-9): when a site's build raises its minimum compatible rule version above what
    /// its peer last reported, the product raises PeerBelowMinimumRuleVersion at once, from that report;
    /// the model at the next exchange. Covers that alert standing in the product alone.
    /// </summary>
    public static KnownDisagreement BelowMinimumAtOnce { get; } = new(
        "D26-below-minimum-alert-at-once",
        _ => null,
        _ => null)
    {
        ProductAlone = line => line.StartsWith("Report.Alerts[]", StringComparison.Ordinal) && line.Contains("Kind=PeerBelowMinimumRuleVersion,", StringComparison.Ordinal),
    };

    public static IReadOnlyList<KnownDisagreement> All { get; } =
    [
        BelowMinimumAtOnce,
        OldestHeldBack,
        DerivedRowDependencies,
        OutputHashEncoding,
        CurrentAfterHandshake,
        PolicyCreation,
        RejectedAlertNames,
        SkewAcceptedSubjects,
        HlcAheadOrigin,
        LastSuccessAfterNarrowPull,
        ExpungeAuditTarget,
        LagWithNoReportedHead,
        LagWithNoLogRow,
        VersionContent,
        ChangeDependsOnItsRow,
    ];

    /// <summary>A log row's line with its own entity taken out of its dependencies.</summary>
    private static string WithoutOwnEntity(string line)
    {
        var entity = line.Split(' ')[4];
        return Dependencies().Replace(line, m =>
        {
            var items = m.Groups[1].Value.Split(", ", StringSplitOptions.RemoveEmptyEntries).Where(i => i != entity);
            return "deps [" + string.Join(", ", items) + "] actor";
        });
    }

    [GeneratedRegex(@"deps \[(.*?)\] actor")]
    private static partial Regex Dependencies();

    private static string? ExpungeTarget(string line) =>
        line.Contains("Action=\"Expunge\"", StringComparison.Ordinal) ? AuditTarget().Replace(line, "Target=*}") : null;

    [GeneratedRegex(@"Target=[^,}]*\}")]
    private static partial Regex AuditTarget();

    private static string? PeerWithoutSuccess(string line) =>
        line.StartsWith("Replication.Peers[]", StringComparison.Ordinal) ? LastSuccess().Replace(line, "LastSuccessAt=*,") : null;

    [GeneratedRegex(@"LastSuccessAt=[^,]*,")]
    private static partial Regex LastSuccess();

    private static string? AlertWithout(string line, string kind, Regex field) =>
        line.StartsWith("Report.Alerts[]", StringComparison.Ordinal) && line.Contains("Kind=" + kind + ",", StringComparison.Ordinal)
            ? field.Replace(line, m => m.Value[..(m.Value.IndexOf('=', StringComparison.Ordinal) + 1)] + "*")
            : null;

    [GeneratedRegex(@"Subjects=\[[^\]]*\]")]
    private static partial Regex Subjects();

    [GeneratedRegex(@"Origin=[^,}]*")]
    private static partial Regex Origin();

    private static string? PolicyLine(string line, bool product)
    {
        if (line.StartsWith("State.Registers.ProjectModelPolicies[", StringComparison.Ordinal))
        {
            return RegisterClock().Replace(line, string.Empty);
        }

        var keyedByOwner = line.Contains("Target=ProjectModelPolicy:", StringComparison.Ordinal) || line.Contains("Target=ModelProfileAccess:", StringComparison.Ordinal);
        if (line.Contains("Action=\"PermissionChanged\"", StringComparison.Ordinal) && keyedByOwner == product)
        {
            return line.Replace("Target=ProjectModelPolicy:", "Target=Project:", StringComparison.Ordinal)
                .Replace("Target=ModelProfileAccess:", "Target=ModelProfile:", StringComparison.Ordinal);
        }

        return null;
    }

    [GeneratedRegex(@"@[0-9t][^,}]*")]
    private static partial Regex RegisterClock();

    [GeneratedRegex(@"(OutputHash|ChunksHash|EmbeddedOutputHash)( = |=)h:[0-9a-f]+")]
    private static partial Regex OutputHashes();

    private static string? SiteOrProfileRow(string line)
    {
        if (line.Contains(" ModelProfile.Create stub ", StringComparison.Ordinal))
        {
            return Dependencies().Replace(line, "deps * actor");
        }

        if (line.Contains(" Site.Update stub ", StringComparison.Ordinal))
        {
            return Actor().Replace(Dependencies().Replace(line, "deps * actor"), "actor * graph");
        }

        return null;
    }

    [GeneratedRegex(@"actor \S+ graph")]
    private static partial Regex Actor();

    private static string? LagKey(string line) =>
        line.StartsWith("Report.Lag[", StringComparison.Ordinal) && line.IndexOf('=', StringComparison.Ordinal) is var at and > 0 ? line[..at] : null;

    [GeneratedRegex("Content=\"[^\"]*\"")]
    private static partial Regex QuotedContent();
}
