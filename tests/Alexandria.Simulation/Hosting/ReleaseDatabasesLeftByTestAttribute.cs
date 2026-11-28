using System.Collections.Concurrent;
using System.Reflection;
using Xunit;
using Xunit.v3;

namespace Alexandria.Simulation.Hosting;

/// <summary>
/// Applied to a test assembly, gives back after every test whatever PostgreSQL databases the test was
/// given and did not dispose (<see cref="PostgreSqlDatabaseProvider.ReleaseLeftBy"/>), however the test
/// ended: a test that failed before its <c>await using</c>, or left work running, does not keep its
/// connections and its admission for the rest of the run. With no server in use it does nothing.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class ReleaseDatabasesLeftByTestAttribute : BeforeAfterTestAttribute
{
    private static readonly ConcurrentDictionary<object, byte> s_begun = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether the framework ran this attribute before <paramref name="test"/>: that it is in force where the test runs.</summary>
    public static bool Began(object test) => s_begun.ContainsKey(test);

    public override void Before(MethodInfo methodUnderTest, IXunitTest test) => s_begun.TryAdd((object?)TestContext.Current.Test ?? test, 0);

    public override void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        var owner = (object?)TestContext.Current.Test ?? test;
        s_begun.TryRemove(owner, out _);
        PostgreSqlDatabaseProvider.ReleaseLeftBy(owner).GetAwaiter().GetResult();
    }
}
