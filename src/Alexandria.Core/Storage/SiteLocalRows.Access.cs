namespace Alexandria.Core.Storage;

// The site-local rows of signing in (data model, "Identity"): the sessions open at this site and the
// failed attempts it counts. Never in a seed and never replicated; a restore ends every session and
// asks a new password of every local account.

/// <summary>How the person of a session signed in.</summary>
public enum SessionMethod
{
    LocalPassword,
}

/// <summary>
/// <c>Session</c>: one signed-in browser. <see cref="Id"/> names the session in audit events and logs
/// and opens nothing; <see cref="SecretHash"/> is the SHA-256 of the bytes the cookie holds, so whoever
/// holds the database holds no open session. The session stands only while each register of
/// <see cref="AccountHlcs"/> still holds the HLC it held when the password was checked.
/// </summary>
public sealed record SessionRow
{
    public required EntityId Id { get; init; }

    public required ContentHash SecretHash { get; init; }

    public required EntityId PrincipalId { get; init; }

    public required SessionMethod Method { get; init; }

    /// <summary>When the person signed in, from which the absolute lifetime runs.</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>The person's last action, from which the idle lifetime runs.</summary>
    public required DateTimeOffset LastSeenAt { get; init; }

    /// <summary>The registers the session depends on, by name, each with the HLC it held at the sign-in.</summary>
    public required ValueMap<string, Hlc> AccountHlcs { get; init; }
}

/// <summary>
/// <c>LocalLoginState</c>: the failed attempts and the lockout of one local account at this site (R-6),
/// and whether a restore asks for a new password before it may sign in again.
/// </summary>
public sealed record LocalLoginStateRow
{
    public required EntityId PrincipalId { get; init; }

    public required int FailedCount { get; init; }

    public DateTimeOffset? LockedUntil { get; init; }

    public DateTimeOffset? LastLoginAt { get; init; }

    /// <summary>Set by a restore, and cleared only by a write at this site that sets the password.</summary>
    public required bool RequireReset { get; init; }
}
