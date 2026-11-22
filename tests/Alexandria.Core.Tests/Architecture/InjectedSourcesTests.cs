using Alexandria.Testing;

namespace Alexandria.Core.Tests.Architecture;

public class InjectedSourcesTests
{
    private static List<SourceUse> ScanSource()
    {
        var uses = new List<SourceUse>();
        foreach (var path in Directory.EnumerateFiles(RepoLayout.Source, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(RepoLayout.Source, path).Replace('\\', '/');
            if (relative.Contains("/obj/", StringComparison.Ordinal) || relative.Contains("/bin/", StringComparison.Ordinal))
            {
                continue;
            }

            uses.AddRange(InjectedSourceScanner.Scan(relative, File.ReadAllText(path)));
        }

        return uses;
    }

    [Fact]
    public void Source_under_src_takes_its_clock_identifiers_and_randomness_from_injected_sources()
    {
        var uses = ScanSource();
        var exceptions = InjectedSourceExceptions.Load();

        var unexcused = InjectedSourceExceptions.Unexcused(uses, exceptions);
        Assert.True(
            unexcused.Count == 0,
            string.Join(Environment.NewLine, unexcused.Select(u => $"{u.File}({u.Line}): direct use of {u.Token}; inject it, or list the file in injected-source-exceptions.txt with a reason.")));

        var stale = InjectedSourceExceptions.Stale(uses, exceptions);
        Assert.True(
            stale.Count == 0,
            string.Join(Environment.NewLine, stale.Select(e => $"injected-source-exceptions.txt lists {e.File} | {e.Token}, which no longer occurs.")));
    }

    [Theory]
    [InlineData("var t = DateTime.Now;", "DateTime.Now")]
    [InlineData("var t = System.DateTime.UtcNow;", "DateTime.UtcNow")]
    [InlineData("var t = DateTimeOffset.Now;", "DateTimeOffset.Now")]
    [InlineData("var t = DateTimeOffset.UtcNow;", "DateTimeOffset.UtcNow")]
    [InlineData("var s = Stopwatch.StartNew();", "Stopwatch")]
    [InlineData("var s = new System.Diagnostics.Stopwatch();", "Stopwatch")]
    [InlineData("var n = Environment.TickCount;", "Environment.TickCount")]
    [InlineData("var n = Environment.TickCount64;", "Environment.TickCount")]
    [InlineData("var id = Guid.NewGuid();", "Guid.NewGuid")]
    [InlineData("var id = Guid.CreateVersion7();", "Guid.CreateVersion7")]
    [InlineData("var r = Random.Shared.Next();", "Random.Shared")]
    [InlineData("var r = new Random(1);", "new Random")]
    [InlineData("var b = RandomNumberGenerator.GetBytes(8);", "RandomNumberGenerator")]
    [InlineData("var c = TimeProvider.System;", "TimeProvider.System")]
    [InlineData("var t = $\"at {DateTime.UtcNow}\";", "DateTime.UtcNow")]
    public void The_scanner_finds_each_banned_use(string code, string token)
    {
        var use = Assert.Single(InjectedSourceScanner.Scan("X.cs", code));

        Assert.Equal(token, use.Token);
        Assert.Equal(1, use.Line);
    }

    [Theory]
    [InlineData("// DateTime.Now is not allowed")]
    [InlineData("/* Guid.NewGuid() */ var x = 1;")]
    [InlineData("var s = \"DateTime.UtcNow\";")]
    [InlineData("var s = @\"Guid.NewGuid() \"\"quoted\"\" Stopwatch\";")]
    [InlineData("var s = \"\"\"\nStopwatch\n\"\"\";")]
    [InlineData("var c = '\"'; var d = 1; // new Random")]
    [InlineData("var x = clock.GetUtcNow(); var y = new RandomSource(); var z = MyDateTime.Now;")]
    [InlineData("var t = timeProvider.GetTimestamp();")]
    public void The_scanner_ignores_comments_strings_and_lookalikes(string code)
    {
        Assert.Empty(InjectedSourceScanner.Scan("X.cs", code));
    }

    [Fact]
    public void The_scanner_reports_line_numbers_after_multi_line_comments_and_strings()
    {
        const string code = "/* one\ntwo */\nvar s = @\"a\nb\";\nvar t = DateTime.Now;\n";

        var use = Assert.Single(InjectedSourceScanner.Scan("X.cs", code));

        Assert.Equal(5, use.Line);
    }

    [Fact]
    public void An_unexcused_use_is_found_and_an_excepted_or_root_use_is_not()
    {
        var uses = new[]
        {
            new SourceUse("Alexandria.Core/Clock.cs", 3, "DateTime.UtcNow"),
            new SourceUse("Alexandria.Web/Program.cs", 9, "TimeProvider.System"),
            new SourceUse("Alexandria.Web/Program.cs", 10, "Guid.NewGuid"),
            new SourceUse("Alexandria.Core/Other.cs", 1, "TimeProvider.System"),
            new SourceUse("Alexandria.Jobs/Id.cs", 2, "Guid.NewGuid"),
        };
        var exceptions = InjectedSourceExceptions.Parse("Alexandria.Jobs/Id.cs | Guid.NewGuid | identifier of a log line only\n");

        var unexcused = InjectedSourceExceptions.Unexcused(uses, exceptions);

        Assert.Equal(
            ["Alexandria.Core/Clock.cs", "Alexandria.Web/Program.cs", "Alexandria.Core/Other.cs"],
            unexcused.Select(u => u.File));
        Assert.Equal(10, unexcused[1].Line);
    }

    [Fact]
    public void An_exception_with_no_matching_use_is_stale_and_one_without_a_reason_is_rejected()
    {
        var exceptions = InjectedSourceExceptions.Parse("A.cs | Stopwatch | timing a log line\n");

        Assert.Single(InjectedSourceExceptions.Stale([], exceptions));
        Assert.Throws<InvalidOperationException>(() => InjectedSourceExceptions.Parse("A.cs | Stopwatch\n"));
        Assert.Throws<InvalidOperationException>(() => InjectedSourceExceptions.Parse("A.cs | Stopwatch | \n"));
    }
}
