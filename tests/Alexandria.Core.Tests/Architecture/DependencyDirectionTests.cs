using Alexandria.Testing;

namespace Alexandria.Core.Tests.Architecture;

public class DependencyDirectionTests
{
    [Fact]
    public void Projects_under_src_reference_only_what_the_overview_allows()
    {
        var references = DependencyDirection.ReadReferences(RepoLayout.Source);

        Assert.NotEmpty(references);
        var violations = DependencyDirection.Violations(references, DependencyDirection.Allowed);
        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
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
}
