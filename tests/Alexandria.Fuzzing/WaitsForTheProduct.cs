using Alexandria.Testing;

namespace Alexandria.Fuzzing;

/// <summary>
/// Tests that compare the product with the model where the model already follows a rule the product does
/// not yet: decision 102. A site that needs what an older instance of its peer pruned of the stream it writes under
/// itself raises the alert of pruned history naming the peer (K-1, C-142), and the answer that shows a site it has
/// gone back ends the alert of a refusal (K-4). The two differ from there on. Each test named here was seen to fail
/// for that difference alone. They wait on the pending list with C-142 and run again when the product takes it off
/// the list.
/// </summary>
internal static class WaitsForTheProduct
{
    /// <summary>The fixed histories in which the two part for that.</summary>
    public static readonly IReadOnlySet<string> Histories =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "c142-retired-instance-pruned-its-own-stream",
            "k1-holder-pruned-past-the-cursor",
            "k4-refusal-alert-ended-by-the-gone-back-answer",
        };

    /// <summary>Those of them whose stated facts the product does not reach yet.</summary>
    public static readonly IReadOnlySet<string> Facts =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "c142-retired-instance-pruned-its-own-stream",
            "k4-refusal-alert-ended-by-the-gone-back-answer",
        };

    /// <summary>Skips the running test as pending while the product does not pass C-142.</summary>
    public static void Skip(bool waits = true)
    {
        if (waits && PendingSkip.ForCurrent("C-142", "1A") is { } reason)
        {
            Assert.Skip(reason);
        }
    }
}
