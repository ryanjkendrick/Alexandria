using Alexandria.Core.Extraction;
using Alexandria.Documents.Extraction;

namespace Alexandria.Documents.Tests.Extraction;

public sealed class ExtractCommandTests : IDisposable
{
    private readonly string _scratch = Directory.CreateTempSubdirectory("alx-").FullName;

    private string[] Arguments => ["extract", "--scratch", _scratch];

    [Fact]
    public void It_gives_the_selected_extractor_the_input_and_the_output()
    {
        Select("copy");
        File.WriteAllText(Path.Combine(_scratch, "input"), "abc");
        var extractors = Only("copy", e =>
        {
            Assert.Equal(("txt", _scratch), (e.Format, e.ScratchDirectory));
            e.Input.CopyTo(e.Output);
        });

        Assert.Equal(ExtractExitCode.Done, ExtractCommand.Run(Arguments, extractors));

        Assert.Equal("abc", File.ReadAllText(Path.Combine(_scratch, "output")));
    }

    [Fact]
    public void It_ends_with_a_code_and_no_exception_whatever_happens()
    {
        var none = Only("other", _ => { });
        Assert.Equal(ExtractExitCode.Usage, ExtractCommand.Run(["extract"], none));

        // No selection, then no such extractor, then no input.
        Assert.Equal(ExtractExitCode.Failed, ExtractCommand.Run(Arguments, none));
        Select("text");
        Assert.Equal(ExtractExitCode.UnknownExtractor, ExtractCommand.Run(Arguments, none));
        Assert.Equal(ExtractExitCode.Failed, ExtractCommand.Run(Arguments, Only("text", _ => { })));

        File.WriteAllText(Path.Combine(_scratch, "input"), "abc");
        Assert.Equal(ExtractExitCode.Failed, ExtractCommand.Run(Arguments, Only("text", _ => throw new FormatException("a fragment of the document"))));
        Assert.Equal(ExtractExitCode.OutOfMemory, ExtractCommand.Run(Arguments, Only("text", _ => throw new OutOfMemoryException())));
    }

    [Theory]
    [InlineData("")]
    [InlineData("text")]
    [InlineData("text\ntxt")]
    [InlineData("../text\ntxt\n")]
    [InlineData("text\n--txt\n")]
    [InlineData("text\ntxt\nmore\n")]
    public void It_checks_again_what_the_parent_wrote_about_the_input(string selection)
    {
        File.WriteAllText(Path.Combine(_scratch, "selection"), selection);
        File.WriteAllText(Path.Combine(_scratch, "input"), "abc");

        Assert.Equal(ExtractExitCode.Usage, ExtractCommand.Run(Arguments, Only("text", _ => Assert.Fail("It ran."))));
    }

    [Fact]
    public void The_verb_selects_it_and_nothing_else_does()
    {
        Assert.True(ExtractCommand.IsSelectedBy(["extract"]));
        Assert.False(ExtractCommand.IsSelectedBy([]));
        Assert.False(ExtractCommand.IsSelectedBy(["other", "extract"]));
    }

    [Fact]
    public void The_product_has_none_of_the_self_tests_extractors() =>
        Assert.DoesNotContain(ExtractCommand.ProductExtractors.Keys, k => k.StartsWith("self-test", StringComparison.Ordinal));

    public void Dispose() => Directory.Delete(_scratch, recursive: true);

    private static Dictionary<string, ChildExtractor> Only(string name, ChildExtractor extractor) => new() { [name] = extractor };

    private void Select(string extractor) =>
        File.WriteAllBytes(Path.Combine(_scratch, "selection"), new ExtractorSelection(extractor, "txt").ToBytes());
}
