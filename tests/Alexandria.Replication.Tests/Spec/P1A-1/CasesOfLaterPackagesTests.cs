using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// C-150 and C-151 need a collector, a backup, a restore and the sign-in, which later packages build. This
// package makes the rows they decide by, and that is all that is held of them here: that what each step of the
// case reads or writes has its place in the schema. The cases stay pending until the packages named have the
// rest; that the columns are there and whether each may be null is held meanwhile by the subject data-model,
// which is not pending once this package is done.
public sealed class CasesOfLaterPackagesTests
{
    // Closed by P1A-5 (the collector, the condemnation without grace, the pins it respects) and P1A-14 (the
    // backup's steps and lease, the backup given up and refused when it resumes).
    [CaseFact("C-150", "K-5", "K-2", "X-7", Phase = "1A", ProductOnly = true)]
    public void C150_the_steps_and_leases_of_a_backup_its_pins_and_a_condemned_blob_have_their_columns_on_both_clocks() =>
        AssertColumns(
            ("BackupRecord", "Step", false),
            ("BackupRecord", "StartedAt", false),
            ("BackupRecord", "StartedRunTime", false),
            ("BackupRecord", "LeaseExpiresRunTime", false),
            ("BlobPin", "ExpiresAt", false),
            ("BlobPin", "ExpiresRunTime", false),
            ("Blob", "CondemnedAt", true),
            ("Blob", "CondemnedRunTime", true),
            ("Blob", "WithoutGrace", false),
            ("Blob", "SweepingAt", true));

    // Closed by P1A-14 (the restore that resets, the adoption's audit event, the console's writes under
    // maintenance, the opening that waits for a password and a name) with P1A-4 (whose name it is).
    [CaseFact("C-151", "I-9", "K-4", "P-10", "T-6", Phase = "1A", ProductOnly = true)]
    public void C151_the_reset_of_a_password_the_name_and_the_operators_choice_have_their_columns() =>
        AssertColumns(
            ("LocalLoginState", "RequireReset", false),
            ("LocalCredential", "SignInName", true),
            ("LocalCredential", "IsBreakGlass", false),
            ("LocalCredential", "IsEnabled", false),
            ("SiteState", "KeepSiteCredentials", false),
            ("SiteState", "RestorePhase", null));

    // Whether a column may be null is asserted where a document says it, and is null here where none does.
    private static void AssertColumns(params (string Table, string Column, bool? Nullable)[] expected)
    {
        foreach (var model in DataModelTests.BothModels())
        {
            foreach (var (table, column, nullable) in expected)
            {
                var property = DataModelTests.Property(model, table, column);
                Assert.Equal(nullable ?? property.IsNullable, property.IsNullable);
            }
        }
    }
}
