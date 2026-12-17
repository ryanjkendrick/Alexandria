using Alexandria.Testing;

namespace Alexandria.Fuzzing;

/// <summary>
/// Tests that compare the product with the model where the model already follows a rule the product does
/// not yet: decision 98. A restore that rejoins opens only after the peer's current incarnation has reported
/// to it (I-10), so one whose rows hold no row of its peer needs one exchange more, and one that only an older
/// instance answers waits; and an isolated restore waits for the peer it was pointed at (K-4). The two differ
/// from there on. Each test named here was seen to fail for that difference alone. They wait on the pending
/// list with C-139 and run again when the product takes it off the list.
/// </summary>
internal static class WaitsForTheProduct
{
    /// <summary>The fixed histories in which the two part for that.</summary>
    public static readonly IReadOnlySet<string> Histories =
        new HashSet<string>(StringComparer.Ordinal) { "m66", "m73", "m77", "m81", "m86", "m88", "mark-q4", "mark-q5", "mark-s4", "replays-waiting-older-peer-open", "x7" };

    /// <summary>Those of them whose stated facts are the old rule's: their facts are to be stated again.</summary>
    public static readonly IReadOnlySet<string> Facts =
        new HashSet<string>(StringComparer.Ordinal) { "m73", "m77", "mark-s4", "x7" };

    /// <summary>Skips the running test as pending while the product does not pass C-139.</summary>
    public static void Skip(bool waits = true)
    {
        if (waits && PendingSkip.ForCurrent("C-139", "1A") is { } reason)
        {
            Assert.Skip(reason);
        }
    }
}
