using Alexandria.Core.Logging;

namespace Alexandria.Core.Tests.Logging;

public class LoggingTests
{
    private const string Capability = "Zq7capability-secret";

    private static readonly RecordedRoute Route = new("/content/{capability}/{document}");

    [Fact]
    public void A_recorded_path_is_the_route_with_the_capability_replaced_and_nothing_of_the_request()
    {
        var recorded = RecordedPath.Of(Route, Capability).ToString();

        Assert.Matches("^/content/cap-[0-9a-f]{12}/\\{document\\}$", recorded);
        Assert.DoesNotContain(Capability, recorded, StringComparison.OrdinalIgnoreCase);
    }

    // The same capability is recognised from one line to the next; another is told apart. The value
    // is fixed, so that lines written by different processes and releases agree: it is the first six
    // bytes of the SHA-256 of "abc".
    [Fact]
    public void The_identifier_of_a_capability_is_the_same_for_it_alone()
    {
        Assert.Equal("cap-ba7816bf8f01", RecordedPath.Identify("abc"));
        Assert.NotEqual(RecordedPath.Identify("abc"), RecordedPath.Identify("abd"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void A_request_with_no_capability_is_recorded_as_having_none(string? capability)
    {
        Assert.Equal("/content/cap-none/{document}", RecordedPath.Of(Route, capability).ToString());
    }

    [Fact]
    public void A_request_of_no_route_records_nothing_of_its_path()
    {
        Assert.Equal("(unrouted)", RecordedPath.Unrouted.ToString());
    }

    [Fact]
    public void A_route_with_no_capability_parameter_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new RecordedRoute("/content/" + Capability));
    }

    [Fact]
    public void A_failure_is_recorded_as_its_types_and_nothing_it_says()
    {
        var failure = new InvalidOperationException("outer title", new ArgumentException("inner text"));
        failure.Data["key"] = "a file name";

        Assert.Equal("System.InvalidOperationException > System.ArgumentException", LogValue.Failure(failure).ToString());
    }

    [Fact]
    public void An_event_renders_its_template_with_one_value_for_each_parameter()
    {
        var what = new ProductEvent(1, "Kept", EventSeverity.Information, "Kept {Rows} rows in {Elapsed}.");

        Assert.Equal(["Rows", "Elapsed"], what.Parameters);
        Assert.Equal("Kept 3 rows in 00:00:02.", what.Render([LogValue.Count(3), LogValue.Duration(TimeSpan.FromSeconds(2))]));
        Assert.Throws<ArgumentException>(() => what.Render([LogValue.Count(3)]));
    }

    [Theory]
    [InlineData("Lost {Rows")]
    [InlineData("Lost {Rows} of {Rows}.")]
    [InlineData("Lost {}.")]
    [InlineData("Lost {2Rows}.")]
    [InlineData("Lost {Rows:N0}.")]
    [InlineData("Lost {Row Count}.")]
    [InlineData("Lost {{Rows}}.")]
    public void A_template_with_an_unclosed_repeated_or_formatted_parameter_is_refused(string template)
    {
        Assert.Throws<ArgumentException>(() => new ProductEvent(1, "Broken", EventSeverity.Error, template));
    }

    [Fact]
    public void Braces_inside_a_value_are_not_taken_for_a_parameter()
    {
        var what = new ProductEvent(1, "Served", EventSeverity.Information, "Served {Path} to {document}.");
        var route = new RecordedRoute("/{capability}/{document}");

        Assert.Equal("Served /cap-none/{document} to 4.", what.Render([LogValue.Of(RecordedPath.Of(route, null)), LogValue.Count(4)]));
    }

    [Fact]
    public void The_silent_log_refuses_what_a_real_one_refuses()
    {
        var what = new ProductEvent(1, "Kept", EventSeverity.Information, "Kept {Rows}.");

        ProductLog.None.Write(what, LogValue.Count(1));
        Assert.Throws<ArgumentException>(() => ProductLog.None.Write(what));
    }

    [Fact]
    public void A_failure_of_several_is_recorded_with_the_types_of_each()
    {
        var failure = new AggregateException(new InvalidOperationException("a", new FormatException("b")), new ArgumentException("c"));

        Assert.Equal(
            "System.AggregateException > System.InvalidOperationException > System.FormatException > System.ArgumentException",
            LogValue.Failure(failure).ToString());
    }
}
