using Alexandria.Testing;

namespace Alexandria.Core.Tests.Architecture;

public class DependencyDirectionTests
{
    private static string LockOf(string project) =>
        File.ReadAllText(Path.Combine(RepoLayout.Source, project, "packages.lock.json"));

    [Fact]
    public void Projects_under_src_reference_only_what_the_overview_allows()
    {
        var references = DependencyDirection.ReadReferences(RepoLayout.Source);

        Assert.NotEmpty(references);
        var violations = DependencyDirection.Violations(references, DependencyDirection.Allowed);
        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void The_lock_files_under_src_show_only_what_the_overview_allows()
    {
        var locks = Directory.EnumerateDirectories(RepoLayout.Source)
            .Where(d => File.Exists(Path.Combine(d, "packages.lock.json")))
            .ToDictionary(d => Path.GetFileName(d), d => File.ReadAllText(Path.Combine(d, "packages.lock.json")));

        Assert.Equal(
            Directory.EnumerateFiles(RepoLayout.Source, "*.csproj", SearchOption.AllDirectories).Count(),
            locks.Count);
        var violations = DependencyDirection.LockViolations(locks, DependencyDirection.Allowed);
        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Core_depends_on_nothing_but_the_base_class_library()
    {
        Assert.True(DependencyDirection.LockIsEmpty(LockOf("Alexandria.Core")), "The lock file of Alexandria.Core lists a dependency.");

        var project = File.ReadAllText(Path.Combine(RepoLayout.Source, "Alexandria.Core", "Alexandria.Core.csproj"));
        var found = DependencyDirection.ElementsNamed(project, "PackageReference", "FrameworkReference", "Reference", "ProjectReference");
        Assert.True(found.Count == 0, $"Alexandria.Core.csproj contains {string.Join(", ", found)}.");
    }

    [Fact]
    public void Reads_project_references_from_project_file_text()
    {
        const string xml = """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <ProjectReference Include="..\Alexandria.Core\Alexandria.Core.csproj" />
                <ProjectReference Include="../Alexandria.Jobs/Alexandria.Jobs.csproj" />
              </ItemGroup>
            </Project>
            """;

        Assert.Equal(["Alexandria.Core", "Alexandria.Jobs"], DependencyDirection.ReferencesIn(xml));
    }

    [Fact]
    public void Reads_a_semicolon_separated_include()
    {
        const string xml = """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <ProjectReference Include="..\Alexandria.Core\Alexandria.Core.csproj;..\Alexandria.Jobs\Alexandria.Jobs.csproj" />
              </ItemGroup>
            </Project>
            """;

        Assert.Equal(["Alexandria.Core", "Alexandria.Jobs"], DependencyDirection.ReferencesIn(xml));
    }

    [Fact]
    public void Reads_a_project_file_in_an_xml_namespace()
    {
        const string xml = """
            <Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003" Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <ProjectReference Include="..\Alexandria.Jobs\Alexandria.Jobs.csproj" />
                <PackageReference Include="Something" />
              </ItemGroup>
            </Project>
            """;

        Assert.Equal(["Alexandria.Jobs"], DependencyDirection.ReferencesIn(xml));
        Assert.Equal(["PackageReference"], DependencyDirection.ElementsNamed(xml, "PackageReference", "Reference"));
    }

    [Fact]
    public void A_disallowed_reference_is_a_violation()
    {
        var references = new Dictionary<string, IReadOnlyList<string>>
        {
            ["Alexandria.Core"] = ["Alexandria.Infrastructure"],
            ["Alexandria.Documents"] = ["Alexandria.Core", "Alexandria.Assistant"],
            ["Alexandria.Inference"] = ["Alexandria.Core"],
            ["Alexandria.Web"] = ["Alexandria.Cli"],
            ["Alexandria.Jobs"] = ["Alexandria.Core"],
        };

        var violations = DependencyDirection.Violations(references, DependencyDirection.Allowed);

        Assert.Equal(4, violations.Count);
        Assert.Contains("Alexandria.Core references Alexandria.Infrastructure", violations[0]);
        Assert.Contains(violations, v => v.StartsWith("Alexandria.Documents references Alexandria.Assistant", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.StartsWith("Alexandria.Inference references Alexandria.Core", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.StartsWith("Alexandria.Web references Alexandria.Cli", StringComparison.Ordinal));
    }

    [Fact]
    public void A_project_missing_from_the_map_is_a_violation()
    {
        var references = new Dictionary<string, IReadOnlyList<string>> { ["Alexandria.Extra"] = [] };

        var violation = Assert.Single(DependencyDirection.Violations(references, DependencyDirection.Allowed));

        Assert.Contains("not in the dependency map", violation);
    }

    [Fact]
    public void A_lock_file_lists_projects_with_their_own_dependencies()
    {
        var projects = DependencyDirection.LockedProjects("""
            {"version":2,"dependencies":{"net11.0":{
              "alexandria.assistant":{"type":"Project","dependencies":{"Alexandria.Core":"[1.0.0, )"}},
              "alexandria.core":{"type":"Project"},
              "somepackage":{"type":"Transitive","resolved":"1.0.0"}}}}
            """);

        Assert.Equal(["alexandria.assistant", "alexandria.core"], projects.Keys.Order());
        Assert.Equal(["Alexandria.Core"], projects["Alexandria.Assistant"]);
        Assert.Empty(projects["alexandria.core"]);
    }

    [Fact]
    public void A_lock_file_that_adds_a_project_the_overview_forbids_is_a_violation()
    {
        var locks = new Dictionary<string, string>
        {
            ["Alexandria.Documents"] = """
                {"version":2,"dependencies":{"net11.0":{
                  "alexandria.assistant":{"type":"Project","dependencies":{"Alexandria.Core":"[1.0.0, )"}},
                  "alexandria.core":{"type":"Project"}}}}
                """,
            ["Alexandria.Jobs"] = """
                {"version":2,"dependencies":{"net11.0":{"alexandria.core":{"type":"Project"}}}}
                """,
            ["Alexandria.Assistant"] = """
                {"version":2,"dependencies":{"net11.0":{
                  "alexandria.core":{"type":"Project","dependencies":{"Alexandria.Jobs":"[1.0.0, )"}}}}}
                """,
        };

        var violations = DependencyDirection.LockViolations(locks, DependencyDirection.Allowed);

        Assert.Contains(violations, v => v.Contains("lock file of Alexandria.Documents lists project alexandria.assistant", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("lock file of Alexandria.Assistant shows Alexandria.Core depending on Alexandria.Jobs", StringComparison.Ordinal));
        Assert.DoesNotContain(violations, v => v.Contains("of Alexandria.Jobs lists", StringComparison.Ordinal));
    }

    [Fact]
    public void A_package_that_a_listed_project_uses_is_not_an_edge_of_the_dependency_direction()
    {
        var locks = new Dictionary<string, string>
        {
            ["Alexandria.Jobs"] = """
                {"version":2,"dependencies":{"net11.0":{
                  "alexandria.core":{"type":"Project","dependencies":{"Some.Package":"[1.0.0, )"}},
                  "Some.Package":{"type":"Transitive","resolved":"1.0.0"}}}}
                """,
        };

        var violations = DependencyDirection.LockViolations(locks, DependencyDirection.Allowed);

        Assert.Empty(violations);
    }

    [Fact]
    public void A_lock_file_is_empty_only_when_every_framework_lists_nothing()
    {
        Assert.True(DependencyDirection.LockIsEmpty("""{"version":2,"dependencies":{"net11.0":{}}}"""));
        Assert.False(DependencyDirection.LockIsEmpty("""{"version":2,"dependencies":{"net11.0":{},"net10.0":{"x":{"type":"Direct"}}}}"""));
    }
}
