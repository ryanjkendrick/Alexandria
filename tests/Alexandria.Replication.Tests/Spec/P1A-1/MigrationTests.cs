using System.Text.RegularExpressions;
using Alexandria.Infrastructure.Persistence;
using Alexandria.Replication.Tests.Product;
using Alexandria.Simulation.Hosting;
using Alexandria.Simulation.Product;
using Alexandria.Testing;
using Microsoft.EntityFrameworkCore;

namespace Alexandria.Replication.Tests.Spec.P1A_1;

// The first migrations (goal 2 of the brief; decision 113): for each provider one baseline that runs the
// create script the model gives, checked in. The tests of a database run on the run's provider; the
// comparison of the scripts needs no server and is made for both providers in every run. What P1A-10 adds
// beside the baseline for the full-text index is not the model's and will need its own line in the comparison.
public sealed partial class MigrationTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static bool PostgreSql => TestDatabases.OnPostgreSql;

    [SubjectFact(Subjects.Migrations, "N-5", "113", ProductOnly = true)]
    public async Task A_migrated_database_is_the_one_the_model_describes()
    {
        await using var created = await TestDatabases.Provider.Create();
        await using var migrated = await TestDatabases.Provider.Create();
        await using var creating = Store(created);
        await creating.CreateSchema(Cancel);

        await using var migrating = Store(migrated);
        await ProductSlice.Migrate(migrating, Cancel);

        var expected = await RawDatabase.Catalogue(created.ConnectionString, PostgreSql);
        Assert.NotEmpty(expected);
        Assert.Equal(expected, await RawDatabase.Catalogue(migrated.ConnectionString, PostgreSql));
    }

    [SubjectFact(Subjects.Migrations, "113", ProductOnly = true)]
    public async Task One_baseline_is_recorded_and_migrating_again_changes_nothing()
    {
        await using var database = await TestDatabases.Provider.Create();
        await using var store = Store(database);
        await ProductSlice.Migrate(store, Cancel);
        var history = await History(database);
        var catalogue = await RawDatabase.Catalogue(database.ConnectionString, PostgreSql);
        Assert.Single(history);

        await using var again = Store(database);
        await ProductSlice.Migrate(again, Cancel);

        Assert.Equal(history, await History(database));
        Assert.Equal(catalogue, await RawDatabase.Catalogue(database.ConnectionString, PostgreSql));
    }

    [SubjectFact(Subjects.Migrations, "113", ProductOnly = true)]
    public async Task A_site_runs_on_a_migrated_database_and_migrating_it_again_keeps_what_it_holds()
    {
        await using var site = await DirectSite.Create();
        await ProductSlice.Migrate(site.Store, Cancel);
        var administrator = (await site.Site.Initialise(Cancel)).Administrator;
        (await site.Site.CreateProject(administrator, "project", "Project", Cancel)).AssertCommitted();
        var rows = await site.Read(r => r.ReplicatedRows(Cancel));

        await ProductSlice.Migrate(site.Store, Cancel);

        Assert.Equal(rows, await site.Read(r => r.ReplicatedRows(Cancel)));
        (await site.Site.CreateProject(administrator, "after", "After", Cancel)).AssertCommitted();
    }

    // The proof is a column added to the model: the script it gives is then another than the one checked in.
    [SubjectTheory(Subjects.Migrations, "113", ProductOnly = true)]
    [InlineData(SiteDatabaseProviders.Sqlite)]
    [InlineData(SiteDatabaseProviders.PostgreSql)]
    public void The_checked_in_script_is_the_one_the_model_gives_now(string provider)
    {
        var options = new DbContextOptionsBuilder<SiteDbContext>();
        _ = provider == SiteDatabaseProviders.Sqlite ? options.UseSqlite("Data Source=:memory:") : options.UseNpgsql("Host=unused");
        using var context = new SiteDbContext(options.Options);
        var now = Lines(context.Database.GenerateCreateScript());
        if (Lines(ProductSlice.BaselineScript(provider)).SequenceEqual(now))
        {
            return;
        }

        var written = Path.Combine(AppContext.BaseDirectory, "baseline", $"{provider}.sql");
        Directory.CreateDirectory(Path.GetDirectoryName(written)!);
        File.WriteAllText(written, string.Join('\n', now) + "\n");
        Assert.Fail($"The model gives another create script for {provider} than the one checked in. The new one is in {written}: check it in, before the first release, as the baseline.");
    }

    // The product migrates; only a test creates the schema from the model. Read in the source, so that every
    // project under src is covered, those this project does not reference among them.
    [SubjectFact(Subjects.Migrations, "113", ProductOnly = true)]
    public void Nothing_in_the_product_creates_the_schema_without_the_migrations()
    {
        var calls = Directory.EnumerateFiles(RepoLayout.Source, "*.cs", SearchOption.AllDirectories)
            .Select(f => (Path: Path.GetRelativePath(RepoLayout.Source, f).Replace('\\', '/'), Full: f))
            .Where(f => !f.Path.Contains("/obj/", StringComparison.Ordinal) && !f.Path.Contains("/bin/", StringComparison.Ordinal))
            .SelectMany(f => File.ReadLines(f.Full).Select((l, i) => (f.Path, Line: i + 1, Text: l.Trim())))
            .Where(l => !l.Text.StartsWith("//", StringComparison.Ordinal))
            .ToList();
        var creates = calls.Where(l => CallsCreateSchema().IsMatch(l.Text)).Select(l => $"{l.Path}:{l.Line}").ToList();
        var ensures = calls.Where(l => l.Text.Contains("EnsureCreated", StringComparison.Ordinal)).Select(l => l.Path).Distinct().ToList();

        Assert.Empty(creates);
        Assert.Equal(["Alexandria.Infrastructure/Persistence/EfSiteStore.cs"], ensures);
    }

    private static EfSiteStore Store(SiteDatabase database) => new(ProductSite.SettingsOf(database, checkWriterOrder: false));

    private static Task<IReadOnlyList<string>> History(SiteDatabase database) =>
        RawDatabase.Query(database.ConnectionString, PostgreSql, "SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\" ORDER BY \"MigrationId\"");

    // Line ends and blank lines are the checkout's and the generator's, and say nothing of the schema.
    private static IReadOnlyList<string> Lines(string script) =>
        [.. script.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0)];

    [GeneratedRegex(@"\.\s*CreateSchema\b")]
    private static partial Regex CallsCreateSchema();
}
