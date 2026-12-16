using Alexandria.Testing;

namespace Alexandria.Fuzzing;

/// <summary>
/// Tests that compare the product with the model where the model already follows a rule the product does
/// not yet. A restore that rejoins registers its peer (K-4, decision 91), with an audit event, so the two
/// differ from that restore on. Each test named here was seen to fail for that difference alone. They wait on
/// the pending list with C-135, the case of that rule, and run again when the product takes it off the list.
/// </summary>
internal static class WaitsForTheProduct
{
    /// <summary>The fixed histories in which a site without a row for its peer is restored with rejoin.</summary>
    public static readonly IReadOnlySet<string> Histories =
        new HashSet<string>(StringComparer.Ordinal) { "completion-nopeer", "m66", "m73", "m77", "m81", "m86" };

    /// <summary>Those of them whose stated facts are the old rule's: their facts are to be stated again.</summary>
    public static readonly IReadOnlySet<string> Facts =
        new HashSet<string>(StringComparer.Ordinal) { "completion-nopeer", "m73" };

    /// <summary>Skips the running test as pending while the product does not pass C-135.</summary>
    public static void Skip(bool waits = true)
    {
        if (waits && PendingSkip.ForCurrent("C-135", "1A") is { } reason)
        {
            Assert.Skip(reason);
        }
    }
}
