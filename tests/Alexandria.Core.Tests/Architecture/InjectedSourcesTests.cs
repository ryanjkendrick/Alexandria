using Alexandria.Core.Tests.Architecture.Fixtures;
using Alexandria.Testing;

namespace Alexandria.Core.Tests.Architecture;

public class InjectedSourcesTests
{
    private const string Fixtures = "Alexandria.Core.Tests.Architecture.Fixtures.";

    private static readonly Lazy<IlScan> FixtureScan = new(() => IlScanner.Scan(typeof(DirectCall).Assembly.Location));

    // The assemblies of src, found beside their projects. Core.Tests references every src project (for
    // build order only, without referencing its assembly), so each is built before this test runs.
    private static IReadOnlyList<(string Name, string Path)> SourceAssemblies()
    {
        var output = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var framework = output.Name;
        var configuration = output.Parent!.Name;
        return [.. Directory.EnumerateFiles(RepoLayout.Source, "*.csproj", SearchOption.AllDirectories)
            .Select(p => Path.GetFileNameWithoutExtension(p))
            .Order(StringComparer.Ordinal)
            .Select(name => (name, Path.Combine(RepoLayout.Source, name, "bin", configuration, framework, name + ".dll")))];
    }

    [Fact]
    public void Every_assembly_under_src_is_scanned_and_takes_its_clock_identifiers_and_randomness_from_injected_sources()
    {
        var assemblies = SourceAssemblies();
        var missing = assemblies.Where(a => !File.Exists(a.Path)).ToList();
        Assert.True(
            missing.Count == 0,
            "These src assemblies were not found, so they were not scanned; give Alexandria.Core.Tests a ProjectReference with " +
            "ReferenceOutputAssembly=\"false\" to each, and build the solution: " + string.Join(", ", missing.Select(m => $"{m.Name} ({m.Path})")));
        Assert.NotEmpty(assemblies);

        var scans = assemblies.Select(a => IlScanner.Scan(a.Path)).ToList();
        var exceptions = InjectedSourceExceptions.Load();

        var unexcused = scans.SelectMany(s => InjectedSourceExceptions.Unexcused(s, exceptions)).ToList();
        Assert.True(
            unexcused.Count == 0,
            string.Join(
                Environment.NewLine,
                unexcused.Select(u => $"{u.Assembly}: {u.Type} ({u.Method}) uses {u.Member}; inject it, or list it in injected-source-exceptions.txt with a reason.")));

        var stale = InjectedSourceExceptions.Stale(scans, exceptions);
        Assert.True(
            stale.Count == 0,
            string.Join(Environment.NewLine, stale.Select(e => $"injected-source-exceptions.txt lists {e.Assembly} | {e.Type} | {e.Member}, which no longer occurs.")));
    }

    [Theory]
    [InlineData("DirectCall", "System.DateTime::get_UtcNow")]
    [InlineData("QualifiedCall", "System.Guid::NewGuid")]
    [InlineData("UsingStaticCall", "System.Guid::NewGuid")]
    [InlineData("AliasCall", "System.DateTime::get_Now")]
    [InlineData("LineBreakCall", "System.DateTimeOffset::get_UtcNow")]
    [InlineData("TargetTypedNew", "System.Random::.ctor")]
    [InlineData("MethodGroup", "System.Guid::CreateVersion7")]
    [InlineData("LambdaCall", "System.DateTime::get_Today")]
    [InlineData("AsyncCall", "System.Threading.Tasks.Task::Delay")]
    [InlineData("LocalFunctionCall", "System.Diagnostics.Stopwatch::GetTimestamp")]
    [InlineData("TickCall", "System.Environment::get_TickCount64")]
    [InlineData("SystemProvider", "System.TimeProvider::get_System")]
    public void The_scanner_finds_each_way_of_writing_a_banned_call(string fixture, string member)
    {
        var uses = FixtureScan.Value.Uses.Where(u => u.Type == Fixtures + fixture).ToList();

        var use = Assert.Single(uses.DistinctBy(u => u.Member));
        Assert.Equal(member, use.Member);
    }

    [Fact]
    public void The_scanner_attributes_a_closure_or_state_machine_to_its_outermost_type()
    {
        var lambda = Assert.Single(FixtureScan.Value.Uses, u => u.Type == Fixtures + "LambdaCall");
        var async = Assert.Single(FixtureScan.Value.Uses, u => u.Type == Fixtures + "AsyncCall");

        Assert.Contains("+", lambda.Method, StringComparison.Ordinal);
        Assert.Contains("MoveNext", async.Method, StringComparison.Ordinal);
    }

    [Fact]
    public void The_scanner_finds_random_sources_and_every_timer_that_bypasses_a_time_provider()
    {
        var random = FixtureScan.Value.Uses.Where(u => u.Type == Fixtures + "RandomSources").Select(u => u.Member).Order();
        var timers = FixtureScan.Value.Uses.Where(u => u.Type == Fixtures + "TimerCalls").Select(u => u.Member).Order();

        Assert.Equal(
            ["System.IO.Path::GetRandomFileName", "System.Random::get_Shared", "System.Security.Cryptography.RandomNumberGenerator::GetInt32"],
            random);
        Assert.Equal(
            [
                "System.Threading.CancellationTokenSource::.ctor",
                "System.Threading.CancellationTokenSource::CancelAfter",
                "System.Threading.PeriodicTimer::.ctor",
                "System.Threading.Thread::Sleep",
                "System.Threading.Timer::.ctor",
                "System.Timers.Timer::.ctor",
            ],
            timers);
    }

    [Fact]
    public void The_scanner_allows_the_overloads_that_take_a_time_provider_and_everything_unrelated()
    {
        Assert.DoesNotContain(FixtureScan.Value.Uses, u => u.Type == Fixtures + "Clean");
    }

    [Fact]
    public void The_scanner_reads_the_entry_point_type_of_an_executable()
    {
        var host = IlScanner.Scan(typeof(DirectCall).Assembly.Location);

        Assert.NotNull(host.EntryPointType);
        Assert.Equal("Alexandria.Core.Tests", host.Assembly);
    }

    [Fact]
    public void An_exception_excuses_one_types_use_of_one_member_and_a_host_entry_point_may_name_the_system_provider()
    {
        var scan = new IlScan(
            "Alexandria.Web",
            "Program",
            [
                new BannedUse("Alexandria.Web", "Program", InjectedSourceExceptions.SystemProvider, "Main"),
                new BannedUse("Alexandria.Web", "Program", "System.Guid::NewGuid", "Main"),
                new BannedUse("Alexandria.Web", "Other", InjectedSourceExceptions.SystemProvider, "Run"),
                new BannedUse("Alexandria.Web", "Ids", "System.Guid::NewGuid", "Make"),
                new BannedUse("Alexandria.Web", "Ids", "System.Guid::CreateVersion7", "Make"),
            ]);
        var exceptions = InjectedSourceExceptions.Parse("Alexandria.Web | Ids | System.Guid::NewGuid | identifier of a log line only\n");

        var unexcused = InjectedSourceExceptions.Unexcused(scan, exceptions);

        Assert.Equal(
            ["Program|System.Guid::NewGuid", "Other|System.TimeProvider::get_System", "Ids|System.Guid::CreateVersion7"],
            unexcused.Select(u => $"{u.Type}|{u.Member}"));
    }

    [Fact]
    public void A_library_entry_point_gets_no_allowance_and_a_stale_exception_is_found()
    {
        var scan = new IlScan(
            "Alexandria.Jobs",
            "Program",
            [new BannedUse("Alexandria.Jobs", "Program", InjectedSourceExceptions.SystemProvider, "Main")]);
        var exceptions = InjectedSourceExceptions.Parse("A | T | System.Guid::NewGuid | reason\n");

        Assert.Single(InjectedSourceExceptions.Unexcused(scan, []));
        Assert.Single(InjectedSourceExceptions.Stale([scan], exceptions));
        Assert.Throws<CatalogueException>(() => InjectedSourceExceptions.Parse("A | T | System.Guid::NewGuid\n"));
    }

    [Fact]
    public void The_scanner_finds_every_wait_with_a_timeout_the_compiler_names_the_declaring_base_for_derived_handles()
    {
        var members = FixtureScan.Value.Uses.Where(u => u.Type == Fixtures + "WaitCalls").Select(u => u.Member).Order(StringComparer.Ordinal).ToList();

        Assert.Equal(
            new[]
            {
                "System.Threading.Monitor::TryEnter",
                "System.Threading.Monitor::Wait",
                "System.Threading.ManualResetEventSlim::Wait",
                "System.Threading.SemaphoreSlim::Wait",
                "System.Threading.SemaphoreSlim::WaitAsync",
                "System.Threading.SpinWait::SpinUntil",
                "System.Threading.Tasks.Task::Wait",
                "System.Threading.Tasks.Task::Wait",
                "System.Threading.Tasks.Task::WaitAll",
                "System.Threading.Tasks.Task::WaitAny",
                "System.Threading.Tasks.Task::WaitAsync",
                "System.Threading.Tasks.Task::WaitAsync",
                "System.Threading.Thread::Join",
                "System.Threading.WaitHandle::WaitAll",
                "System.Threading.WaitHandle::WaitAny",
                "System.Threading.WaitHandle::WaitOne",
                "System.Threading.WaitHandle::WaitOne",
                "System.Threading.WaitHandle::WaitOne",
            }.Order(StringComparer.Ordinal),
            members);
    }

    [Fact]
    public void The_scanner_allows_waits_with_no_timeout_or_with_a_time_provider()
    {
        Assert.DoesNotContain(FixtureScan.Value.Uses, u => u.Type == Fixtures + "AllowedWaits");
    }

    [Fact]
    public void The_scanner_finds_banned_types_named_as_tokens_type_arguments_and_instantiations()
    {
        var members = FixtureScan.Value.Uses.Where(u => u.Type == Fixtures + "TypeTokens").Select(u => u.Member).Order().ToList();
        Assert.Contains("System.Random::<type>", members);
        Assert.Contains("System.Diagnostics.Stopwatch::<type>", members);
        Assert.Contains("System.Security.Cryptography.RandomNumberGenerator::<type>", members);
        Assert.True(members.Count(m => m == "System.Random::<type>") >= 3, "typeof, CreateInstance<Random> and List<Random> should each be seen");
    }

    [Fact]
    public void The_scanner_finds_database_clock_and_identifier_functions_in_string_literals()
    {
        var members = FixtureScan.Value.Uses.Where(u => u.Type == Fixtures + "SqlStrings").Select(u => u.Member).Order().ToList();

        Assert.Equal(
            ["sql::current_timestamp", "sql::datetime('now'", "sql::gen_random_uuid", "sql::now()", "sql::strftime('now')"],
            members);
    }

    [Fact]
    public void A_compiler_generated_type_counts_as_its_user_declared_owner_and_a_nested_user_type_is_its_own()
    {
        var types = FixtureScan.Value.Uses
            .Where(u => u.Type.StartsWith(Fixtures + "Outer", StringComparison.Ordinal))
            .Select(u => $"{u.Type[Fixtures.Length..]}|{u.Member}")
            .Order();

        Assert.Equal(["Outer+Inner|System.Guid::NewGuid", "Outer|System.DateTime::get_Now"], types);
    }

    [Fact]
    public void An_exception_for_an_outer_type_does_not_excuse_its_nested_type()
    {
        var scan = new IlScan("A", null, [new BannedUse("A", "N.Outer+Inner", "System.Guid::NewGuid", "M")]);
        var exceptions = InjectedSourceExceptions.Parse("A | N.Outer | System.Guid::NewGuid | reason");

        Assert.Single(InjectedSourceExceptions.Unexcused(scan, exceptions));
    }

    [Fact]
    public void The_banned_list_is_reportable()
    {
        Assert.Contains("System.Threading.Tasks.Task::WaitAsync (overloads without a time provider / with a timeout)", IlScanner.BannedMembers());
        Assert.Contains("sql::now() (string literal)", IlScanner.BannedMembers());
    }
}
