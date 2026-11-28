using Alexandria.Simulation.Product;

namespace Alexandria.Replication.Tests.Engine;

// The switch of the proofs' changes (P0-19, part 2; the second review's 23). It names no rule and no case.
public class MutationsTests
{
    [Fact]
    public void A_name_that_is_no_change_fails_and_no_name_is_no_change()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Mutations.Interceptors("counter-locks-nothin"));
        Assert.Contains(Mutations.Variable, error.Message, StringComparison.Ordinal);
        Assert.Empty(Mutations.Interceptors(null));
        Assert.Empty(Mutations.Interceptors(" "));
        Assert.Empty(Mutations.Interceptors(Mutations.Script));
    }

    // The guard on a writer's order is off only under a change that itself sends a statement before the counter's.
    [Fact]
    public void The_guard_on_a_writers_order_is_off_only_under_a_change_that_needs_it_off()
    {
        Assert.True(Mutations.ChecksWriterOrderUnder(null));
        Assert.True(Mutations.ChecksWriterOrderUnder(Mutations.CounterLocksNothing));
        Assert.True(Mutations.ChecksWriterOrderUnder(Mutations.PurgeCheckDropped));
        Assert.True(Mutations.ChecksWriterOrderUnder(Mutations.ConsistentReadAtReadCommitted));
        Assert.False(Mutations.ChecksWriterOrderUnder(Mutations.ReadsBeforeTheExclusion));
        Assert.False(Mutations.ChecksWriterOrderUnder(Mutations.Script));
    }
}
