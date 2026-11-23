using Alexandria.Core.Tests.Architecture.Fixtures;

namespace Alexandria.Core.Tests.Architecture;

public class BulkWriteTests
{
    private const string Fixtures = "Alexandria.Core.Tests.Architecture.Fixtures.";

    private static readonly IReadOnlySet<string> FixtureReplicated = new HashSet<string> { typeof(ReplicatedThing).FullName! };
    private static readonly IReadOnlySet<string> FixtureLocal = new HashSet<string> { typeof(LocalThing).FullName! };

    private static readonly Lazy<IReadOnlyList<BulkWrite>> FixtureUses = new(() =>
        BulkWrites.NotProvablySiteLocal(BulkWrites.Sites(typeof(DirectCall).Assembly.Location), FixtureReplicated, FixtureLocal));

    private static IReadOnlyList<BulkWrite> UsesBy(string fixture) =>
        [.. FixtureUses.Value.Where(u => u.Type == Fixtures + fixture)];

    [Fact]
    public void Production_code_never_changes_a_replicated_row_by_bulk_or_raw_write_outside_the_exceptions()
    {
        var (replicated, siteLocal) = BulkWrites.ModelEntityTypes();
        Assert.NotEmpty(replicated);
        Assert.NotEmpty(siteLocal);

        var sites = SourceAssemblies.AllOrFail().SelectMany(a => BulkWrites.Sites(a.Path)).ToList();
        var uses = BulkWrites.NotProvablySiteLocal(sites, replicated, siteLocal);
        var exceptions = BulkWriteExceptions.Load();

        var unexcused = BulkWriteExceptions.Unexcused(uses, exceptions);
        Assert.True(
            unexcused.Count == 0,
            string.Join(
                Environment.NewLine,
                unexcused.Select(u => $"{u.Assembly}: {u.Type} ({u.Method}) uses {u.Member} ({u.Kind}); a replicated row may leave a site, or change, only through SaveChanges, which records it (K-3). Use the context, or list it in bulk-write-exceptions.txt with a reason.")));

        var stale = BulkWriteExceptions.Stale(uses, exceptions);
        Assert.True(
            stale.Count == 0,
            string.Join(Environment.NewLine, stale.Select(e => $"bulk-write-exceptions.txt lists {e.Assembly} | {e.Type} | {e.Member}, which no longer occurs.")));
    }

    [Fact]
    public void The_model_says_which_entity_types_are_replicated()
    {
        var (replicated, siteLocal) = BulkWrites.ModelEntityTypes();

        Assert.Contains("Alexandria.Core.Storage.PageRow", replicated);
        Assert.Contains("Alexandria.Core.Storage.SiteCounter", siteLocal);
        Assert.Empty(replicated.Intersect(siteLocal));
    }

    [Fact]
    public void A_bulk_delete_or_update_of_a_replicated_entity_is_caught()
    {
        var delete = Assert.Single(UsesBy("BulkDeleteReplicated"));
        var update = Assert.Single(UsesBy("BulkUpdateReplicatedAsync"));

        Assert.Equal(BulkWriteKind.ReplicatedEntity, delete.Kind);
        Assert.Contains("ExecuteDelete<" + Fixtures + "ReplicatedThing>", delete.Member, StringComparison.Ordinal);
        Assert.Equal(BulkWriteKind.ReplicatedEntity, update.Kind);
        Assert.Contains("ExecuteUpdateAsync<" + Fixtures + "ReplicatedThing>", update.Member, StringComparison.Ordinal);
    }

    [Fact]
    public void A_bulk_write_of_a_site_local_entity_is_not_reported()
    {
        Assert.Empty(UsesBy("BulkDeleteLocal"));
        Assert.Empty(UsesBy("BulkUpdateLocal"));
        Assert.Empty(UsesBy("OrdinaryQueries"));
    }

    [Fact]
    public void A_bulk_write_whose_entity_type_the_call_site_does_not_fix_fails_closed()
    {
        var use = Assert.Single(UsesBy("BulkDeleteUnresolved"));

        Assert.Equal(BulkWriteKind.UnresolvedEntity, use.Kind);
        Assert.EndsWith("::ExecuteDelete<?>", use.Member, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("RawSqlOnFacade", "ExecuteSqlRaw")]
    [InlineData("RawSqlInterpolated", "ExecuteSqlAsync")]
    [InlineData("RawSqlQuery", "FromSqlRaw")]
    [InlineData("HandBuiltCommand", "CreateCommand")]
    [InlineData("ProviderCommand", ".ctor")]
    public void Raw_sql_and_hand_built_commands_are_caught(string fixture, string member)
    {
        var uses = UsesBy(fixture);

        Assert.All(uses, u => Assert.Equal(BulkWriteKind.RawSql, u.Kind));
        Assert.Contains(uses, u => u.Member.EndsWith("::" + member, StringComparison.Ordinal));
    }

    [Fact]
    public void An_exception_excuses_one_types_use_of_one_member_and_a_stale_one_is_found()
    {
        var uses = UsesBy("RawSqlOnFacade");
        var use = Assert.Single(uses);
        var matching = BulkWriteExceptions.Parse($"{use.Assembly} | {use.Type} | {use.Member} | a reason\n");
        var other = BulkWriteExceptions.Parse($"{use.Assembly} | {use.Type}X | {use.Member} | a reason\n");
        var dead = BulkWriteExceptions.Parse("A | T | Some.Type::Member | a reason\n");

        Assert.Empty(BulkWriteExceptions.Unexcused(uses, matching));
        Assert.Single(BulkWriteExceptions.Unexcused(uses, other));
        Assert.Empty(BulkWriteExceptions.Stale(uses, matching));
        Assert.Single(BulkWriteExceptions.Stale(uses, dead));
        Assert.Throws<Alexandria.Testing.CatalogueException>(() => BulkWriteExceptions.Parse("A | T | M\n"));
    }
}
