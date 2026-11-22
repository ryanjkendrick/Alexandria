using Alexandria.Replication.Tests.Spec.Support;
using Alexandria.Simulation;
using Alexandria.Testing;

namespace Alexandria.Replication.Tests.Spec.P0_8;

// Rule R-6 (counters do not replicate), attached to case C-059, the schema check that lists it.
public sealed class CounterTests
{
    [CaseFact("C-059", "R-6")]
    public async Task R6_no_column_of_a_replicated_table_is_a_count()
    {
        await using var w = await SpecWorld.TwoSites();
        var model = await w.Model();

        var replicated = model.Tables.Where(t => t.IsReplicated).ToList();
        Assert.NotEmpty(replicated);

        // An undeclared column could be a count that nobody declared (finding M13), so it fails too.
        var offending = replicated
            .SelectMany(t => t.Columns
                .Where(c => c.Role is ColumnRole.Count or ColumnRole.Undeclared)
                .Select(c => $"{t.Name}.{c.Name} ({c.Role})"))
            .ToList();
        Assert.Empty(offending);
    }
}
