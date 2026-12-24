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

    // The order a host keeps: it migrates, and then opens the site. The database is this test's own, since the
    // harness's sites are given a schema made from the model.
    [SubjectFact(Subjects.Migrations, "113", "123", ProductOnly = true)]
    public async Task A_site_runs_on_a_migrated_database_and_migrating_it_again_keeps_what_it_holds()
    {
        await using var database = await TestDatabases.Provider.Create();
        await using var store = Store(database);
        await ProductSlice.Migrate(store, Cancel);
        var site = FileSite.Service(store);
        var administrator = (await site.Initialise(Cancel)).Administrator;
        (await site.CreateProject(administrator, "project", "Project", Cancel)).AssertCommitted();
        var rows = await store.Read(r => r.ReplicatedRows(Cancel), Cancel);

        await ProductSlice.Migrate(store, Cancel);

        Assert.Equal(rows, await store.Read(r => r.ReplicatedRows(Cancel), Cancel));
        (await site.CreateProject(administrator, "after", "After", Cancel)).AssertCommitted();
    }

    // What only a file has: the write-ahead log, and a second process that has it open. The command migrates it
    // again while the other holds a read transaction, and waits for nothing the other holds.
    [SubjectFact(Subjects.Migrations, "112", "113", ProductOnly = true)]
    public async Task A_new_file_is_migrated_runs_a_site_and_is_migrated_again_beside_a_reader()
    {
        await using var file = new SqliteFile();
        await using var store = new EfSiteStore(new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, file.Connect()));
        await ProductSlice.Migrate(store, Cancel);
        await using var beside = await file.Another();
        Assert.Equal(["wal"], await RawDatabase.Query(beside, "PRAGMA journal_mode"));
        var site = FileSite.Service(store);
        var administrator = (await site.Initialise(Cancel)).Administrator;
        (await site.CreateProject(administrator, "project", "Project", Cancel)).AssertCommitted();
        var rows = await store.Read(r => r.ReplicatedRows(Cancel), Cancel);
        await RawDatabase.Query(beside, "BEGIN");
        var seen = await RawDatabase.Query(beside, "SELECT count(*) FROM \"Change\"");

        await using var command = new EfSiteStore(new SiteDatabaseSettings(SiteDatabaseProviders.Sqlite, file.Connect()));
        await ProductSlice.Migrate(command, Cancel).WaitAsync(TimeSpan.FromSeconds(20), Cancel);

        Assert.Equal(seen, await RawDatabase.Query(beside, "SELECT count(*) FROM \"Change\""));
        await RawDatabase.Query(beside, "ROLLBACK");
        Assert.Single(await History(file.ConnectionString, postgreSql: false));
        Assert.Equal(rows, await store.Read(r => r.ReplicatedRows(Cancel), Cancel));
        (await site.CreateProject(administrator, "after", "After", Cancel)).AssertCommitted();
        Assert.Equal(["wal"], await RawDatabase.Query(beside, "PRAGMA journal_mode"));
    }

    // A schema made from the model has no history, so the baseline would run over tables that exist; taken for the
    // product's own, it would leave a database of an unknown build in service. It is refused in words, and kept.
    [SubjectFact(Subjects.Migrations, "113", "123", ProductOnly = true)]
    public async Task A_database_with_tables_and_no_history_is_refused_and_left_as_it_was()
    {
        await using var database = await TestDatabases.Provider.Create();
        await using var store = Store(database);
        await store.CreateSchema(Cancel);
        await FileSite.Service(store).Initialise(Cancel);
        var catalogue = await RawDatabase.Catalogue(database.ConnectionString, PostgreSql);
        var rows = await store.Read(r => r.ReplicatedRows(Cancel), Cancel);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => ProductSlice.Migrate(store, Cancel));

        Assert.Contains("migration", refused.Message, StringComparison.OrdinalIgnoreCase);

        // Nor does the first refusal leave a history behind, by which a second attempt would go through.
        await Assert.ThrowsAsync<InvalidOperationException>(() => ProductSlice.Migrate(store, Cancel));
        Assert.Equal(catalogue, await RawDatabase.Catalogue(database.ConnectionString, PostgreSql));
        Assert.Equal(rows, await store.Read(r => r.ReplicatedRows(Cancel), Cancel));
    }

    // Neither makes a schema of its own, whatever the site was asked for first.
    [SubjectTheory(Subjects.Migrations, "113", "123", ProductOnly = true)]
    [InlineData("initialise")]
    [InlineData("load a seed")]
    [InlineData("start")]
    public async Task A_site_opened_on_a_database_with_no_schema_fails_and_makes_none(string how)
    {
        await using var peer = await DirectSite.Create(DirectSite.SiteB, "B", machine: 2);
        await peer.Site.Initialise(Cancel);
        var seed = (await peer.Site.ExportSeed(Cancel)).Seed!;
        await using var database = await TestDatabases.Provider.Create();
        await using var store = Store(database);
        var site = FileSite.Service(store);

        await Assert.ThrowsAnyAsync<Exception>(() => how switch
        {
            "initialise" => site.Initialise(Cancel),
            "load a seed" => site.LoadSeed(seed, new DirectLink(peer.Site, DirectSite.SiteA), Cancel),
            _ => site.Start(Cancel),
        });

        Assert.Empty(await RawDatabase.Catalogue(database.ConnectionString, PostgreSql));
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

    private static Task<IReadOnlyList<string>> History(SiteDatabase database) => History(database.ConnectionString, PostgreSql);

    private static Task<IReadOnlyList<string>> History(string connectionString, bool postgreSql) =>
        RawDatabase.Query(connectionString, postgreSql, "SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\" ORDER BY \"MigrationId\"");

    // Line ends and blank lines are the checkout's and the generator's, and say nothing of the schema.
    private static IReadOnlyList<string> Lines(string script) =>
        [.. script.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0)];

    [GeneratedRegex(@"\.\s*CreateSchema\b")]
    private static partial Regex CallsCreateSchema();
}
