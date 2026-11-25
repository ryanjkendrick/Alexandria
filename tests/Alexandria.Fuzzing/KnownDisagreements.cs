using System.Text.RegularExpressions;

namespace Alexandria.Fuzzing;

/// <summary>
/// One known disagreement between the product and the reference model, excused by name so that the
/// search can go on past it while the lead rules and the owner of the wrong side fixes it. Each is in
/// docs/implementation/fuzzer.md with its reduced history, the rule sentence and the side thought
/// wrong; each comes out when its fix lands. It excuses differing lines only of the exact shape it
/// was reduced to: a product line and a model line cancel when the excuse maps both to the same
/// text, and a line on one side alone is dropped only where the excuse says that side may stand
/// alone. Every other line of a finding is still reported.
/// </summary>
public sealed record KnownDisagreement(string Name, Func<string, string?> Product, Func<string, string?> Model)
{
    public bool ProductAlone { get; init; }

    public bool ModelAlone { get; init; }

    /// <summary>The lines left once this excuse has cancelled what it covers, and how many it cancelled.</summary>
    public (List<string> Product, List<string> Model, int Excused) Apply(IReadOnlyList<string> product, IReadOnlyList<string> model)
    {
        var leftP = new List<string>();
        var leftM = new List<string>();
        var pending = new Dictionary<string, Queue<string>>(StringComparer.Ordinal);
        var excused = 0;
        foreach (var line in model)
        {
            if (Model(line) is { } key)
            {
                if (!pending.TryGetValue(key, out var queue))
                {
                    pending[key] = queue = new Queue<string>();
                }

                queue.Enqueue(line);
            }
            else
            {
                leftM.Add(line);
            }
        }

        foreach (var line in product)
        {
            if (Product(line) is { } key && pending.TryGetValue(key, out var queue) && queue.Count > 0)
            {
                queue.Dequeue();
                excused++;
            }
            else if (ProductAlone && Product(line) is not null)
            {
                excused++;
            }
            else
            {
                leftP.Add(line);
            }
        }

        foreach (var queue in pending.Values)
        {
            foreach (var line in queue)
            {
                if (ModelAlone)
                {
                    excused++;
                }
                else
                {
                    leftM.Add(line);
                }
            }
        }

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
        line => LagKey(line),
        line => line.EndsWith("= 00:00:00", StringComparison.Ordinal) ? LagKey(line) : null);

    /// <summary>
    /// Disagreement 4 (T-7): a stream whose change at the applied watermark has no log row at the
    /// receiver (seeded, or pruned). The product reports its lag from the creation time the cursor
    /// keeps; the model reports no lag for the stream. Covers a product lag the model does not have.
    /// </summary>
    public static KnownDisagreement LagWithNoLogRow { get; } = new(
        "D4-lag-with-no-log-row",
        line => LagKey(line),
        _ => null)
    {
        ProductAlone = true,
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
    /// names the policy as the target of its audit event; the model leaves the register not written with
    /// a zero HLC and names the project. Covers a policy row or its audit event differing only so.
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

    public static IReadOnlyList<KnownDisagreement> All { get; } =
    [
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

        if (line.Contains("Action=\"PermissionChanged\"", StringComparison.Ordinal) && line.Contains("Target=ProjectModelPolicy:", StringComparison.Ordinal) == product)
        {
            return line.Replace("Target=ProjectModelPolicy:", "Target=Project:", StringComparison.Ordinal);
        }

        return null;
    }

    [GeneratedRegex(@"@[0-9t][^,}]*")]
    private static partial Regex RegisterClock();

    private static string? LagKey(string line) =>
        line.StartsWith("Report.Lag[", StringComparison.Ordinal) ? line[..line.IndexOf('=', StringComparison.Ordinal)] : null;

    [GeneratedRegex("Content=\"[^\"]*\"")]
    private static partial Regex QuotedContent();
}
