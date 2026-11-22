namespace Alexandria.Core;

/// <summary>
/// The names of the audit events the rules and the data model require (<c>AuditEvent.Action</c>).
/// An audit event's details hold identifiers and enumerated values only; the typed reason of an
/// expunge is the one free text (X-9).
/// </summary>
public static class AuditActions
{
    /// <summary>T-6: the accept-skew override was run. Administrative.</summary>
    public const string SkewAccepted = "SkewAccepted";

    /// <summary>T-5: a site with no peer accepted an uncorroborated time after a reboot. Administrative.</summary>
    public const string ClockAcceptedWithoutPeer = "ClockAcceptedWithoutPeer";

    /// <summary>A first site of a mesh was initialised, with its first incarnation and bootstrap administrator. Administrative.</summary>
    public const string SiteInitialised = "SiteInitialised";

    /// <summary>A restored or seeded site adopted a new incarnation (I-1, I-8). Administrative.</summary>
    public const string IncarnationAdopted = "IncarnationAdopted";

    /// <summary>K-4 and the replication document: a peer registered, enabled, disabled or deregistered. Administrative.</summary>
    public const string PeerChanged = "PeerChanged";

    /// <summary>A membership, role, policy or allow-list entry was written. Administrative.</summary>
    public const string PermissionChanged = "PermissionChanged";

    /// <summary>A cut-over to an embedding space, or its retirement, at a site (G-7). Administrative.</summary>
    public const string EmbeddingRoleChanged = "EmbeddingRoleChanged";

    /// <summary>X-7: an expunge, with its typed reason. Administrative.</summary>
    public const string Expunge = "Expunge";

    /// <summary>X-3: a retention purge. Administrative.</summary>
    public const string RetentionPurge = "RetentionPurge";

    /// <summary>X-8: an owner deleted their own conversation. Activity.</summary>
    public const string ConversationDeleted = "ConversationDeleted";

    /// <summary>X-8: an expunge of every conversation of a principal, with its limits, written after its purges. Administrative.</summary>
    public const string ConversationsOfExpunged = "ConversationsOfExpunged";

    /// <summary>X-8: an administrator dismissed a conversation's flag for one request. Administrative.</summary>
    public const string ConversationFlagDismissed = "ConversationFlagDismissed";

    /// <summary>The restore's reset of local credentials (backup document, step 1). Administrative.</summary>
    public const string CredentialsReset = "CredentialsReset";

    /// <summary>A local password set at the console after a restore. Administrative.</summary>
    public const string PasswordSet = "PasswordSet";
}
