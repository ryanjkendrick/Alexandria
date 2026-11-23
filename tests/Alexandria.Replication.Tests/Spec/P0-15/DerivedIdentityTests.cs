using Alexandria.Core;
using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_15;

// Rule D-7 for rows with derived identifiers that two sites create (N-2): an independent creation
// is never rejected; the row's own rule decides, and a creation is recorded as applied when it
// altered anything at the receiver and as superseded only when it altered nothing.
// - C-124 (N-2, D-7): the tests of N-2 (one row, the lowest site's coordinates and probe vectors,
//   the register merged) are in Spec/P0-8/IdentifierTests.cs. This file adds the D-7 half: what
//   each site records for the other's creation of the same principal, configuration and space.
public sealed class DerivedIdentityTests
{
    private static readonly ChunkingSettings Settings = new("words", 200, 400, 20);
    private static readonly EmbeddingSpaceSpec Space = new(ModelBackend.Builtin, "model-file-hash", "mean-pooling", 4);

    // Cut off, one site creates a directory principal, a chunking configuration and an embedding
    // space, and a second later the other site creates the same three. When the lower site's
    // creation reaches the higher site it wins the coordinates (and the probe vectors): applied.
    // When the higher site's reaches the lower site it changes no coordinates; a configuration and
    // a space have nothing else to change, so it is superseded; the principal's display name is a
    // register, which the higher site's creation wins exactly when it was the later write: then it
    // is applied, otherwise superseded. Nothing is rejected.
    [CaseTheory("C-124", "D-7")]
    [InlineData("A", true)]
    [InlineData("A", false)]
    [InlineData("B", true)]
    [InlineData("B", false)]
    public async Task C124_the_other_sites_creation_of_the_same_principal_configuration_and_space_is_applied_when_it_wins_anything_and_superseded_otherwise_and_never_rejected(
        string lowerSite, bool firstAtLower)
    {
        await using var w = await SpecWorld.TwoSitesWithLowerIdentifier(lowerSite);
        var (lower, higher) = lowerSite == "A" ? (w.A, w.B) : (w.B, w.A);
        await w.Settle();
        await w.Cut(w.A, w.B);

        var first = firstAtLower ? lower : higher;
        var second = firstAtLower ? higher : lower;
        var firstRows = await CreateRowsAssertCommitted(w, first);
        await w.Elapse(TimeSpan.FromSeconds(1));
        var secondRows = await CreateRowsAssertCommitted(w, second);
        var atLower = firstAtLower ? firstRows : secondRows;
        var atHigher = firstAtLower ? secondRows : firstRows;
        await w.Heal(w.A, w.B);
        await w.Settle();

        (await w.Disposition(higher, atLower.Configuration)).AssertDisposition(ChangeDisposition.Applied, "the lower site's configuration at the higher site");
        (await w.Disposition(higher, atLower.Space)).AssertDisposition(ChangeDisposition.Applied, "the lower site's space at the higher site");
        (await w.Disposition(higher, atLower.Principal)).AssertDisposition(ChangeDisposition.Applied, "the lower site's principal at the higher site");
        (await w.Disposition(lower, atHigher.Configuration)).AssertDisposition(ChangeDisposition.Superseded, "the higher site's configuration at the lower site");
        (await w.Disposition(lower, atHigher.Space)).AssertDisposition(ChangeDisposition.Superseded, "the higher site's space at the lower site");
        (await w.Disposition(lower, atHigher.Principal)).AssertDisposition(
            firstAtLower ? ChangeDisposition.Applied : ChangeDisposition.Superseded,
            firstAtLower ? "the higher site's principal, whose later display name wins the register" : "the higher site's principal, which wins nothing");
        foreach (var site in new[] { w.A, w.B })
        {
            (await w.Report(site)).AssertNoActiveAlert(AlertKind.ChangeRejected);
        }

        await w.AssertFreshOk(w.A, w.B);
    }

    private sealed record Creations(ChangeRef Principal, ChangeRef Configuration, ChangeRef Space);

    private static async Task<Creations> CreateRowsAssertCommitted(SpecWorld w, SiteRef site) =>
        new(
            (await w.ActAssertCommitted(new CreatePrincipal(site, w.Admin, new PrincipalSpec.DirectoryUser("ad", "corp", "g1", $"User at {site}")))).Last(),
            (await w.ActAssertCommitted(new CreateChunkingConfiguration(site, w.Admin, Settings))).Last(),
            (await w.ActAssertCommitted(new CreateEmbeddingSpace(site, w.Admin, Space))).Last());
}
