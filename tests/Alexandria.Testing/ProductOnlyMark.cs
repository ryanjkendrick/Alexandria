namespace Alexandria.Testing;

/// <summary>
/// The mark of a test that asks the product alone (decision 121): how a file is opened, what a migration
/// makes, what two processes do to one database. The reference model has no answer that such a test could be
/// compared with, so a run against the model skips it, whether or not pending tests are to run; on every
/// provider of the product the mark changes nothing. It is <c>ProductOnly = true</c> on the attribute that
/// names the test's case or subject, and in no other place.
/// </summary>
public static class ProductOnlyMark
{
    /// <summary>The variable that chooses the provider of a run (<c>TestDatabases.ProviderVariable</c> of the harness).</summary>
    public const string ProviderVariable = "ALEXANDRIA_TEST_PROVIDER";

    /// <summary>Why a run against the reference model skips a marked test: one reason, so that the run counts them.</summary>
    public const string SkipReason =
        "Product only: this test asks the product alone, and the reference model has nothing to compare with it (decision 121).";

    /// <summary>Whether a value of <see cref="ProviderVariable"/> means the reference model.</summary>
    public static bool IsReferenceModel(string? provider) => provider?.Trim().ToLowerInvariant() == "reference";

    /// <summary>The skip reason of a test for a provider, or null.</summary>
    public static string? Reason(bool marked, string? provider) => marked && IsReferenceModel(provider) ? SkipReason : null;

    internal static string? ForCurrent(bool marked) => Reason(marked, Environment.GetEnvironmentVariable(ProviderVariable));
}
