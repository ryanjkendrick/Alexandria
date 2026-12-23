namespace Alexandria.Core.Logging;

/// <summary>How serious an event is.</summary>
public enum EventSeverity
{
    Information,
    Warning,
    Error,
}

/// <summary>
/// One thing the product logs: a stable identifier, a name and a fixed message template whose
/// parameters are written <c>{Name}</c>. Each project declares its events as static fields of one
/// class named <c>...Events</c>, so that every template can be reviewed without running anything; an
/// architecture test refuses a declaration anywhere else. An identifier, once released, is never
/// given to another event.
/// </summary>
public sealed class ProductEvent
{
    public ProductEvent(int id, string name, EventSeverity severity, string template)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentException.ThrowIfNullOrEmpty(template);
        Id = id;
        Name = name;
        Severity = severity;
        Template = template;

        var parameters = new List<string>();
        for (var open = template.IndexOf('{'); open >= 0; open = template.IndexOf('{', open + 1))
        {
            var close = template.IndexOf('}', open);
            if (close < 0)
            {
                throw new ArgumentException("A parameter of the template is not closed.", nameof(template));
            }

            parameters.Add(template[(open + 1)..close]);
        }

        Parameters = parameters;
    }

    public int Id { get; }

    public string Name { get; }

    public EventSeverity Severity { get; }

    public string Template { get; }

    /// <summary>The names of the template's parameters, in the order they appear.</summary>
    public IReadOnlyList<string> Parameters { get; }

    /// <summary>The template with each parameter replaced by its value; one value for each parameter.</summary>
    public string Render(IReadOnlyList<LogValue> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count != Parameters.Count)
        {
            throw new ArgumentException($"Event {Id} takes {Parameters.Count} values and was given {values.Count}.", nameof(values));
        }

        var message = Template;
        for (var i = 0; i < values.Count; i++)
        {
            message = message.Replace("{" + Parameters[i] + "}", values[i].ToString(), StringComparison.Ordinal);
        }

        return message;
    }
}
