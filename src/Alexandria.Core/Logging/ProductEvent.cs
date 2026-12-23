using System.Text;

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
/// parameters are written <c>{Name}</c>: a letter followed by letters or digits, each name once, and
/// with no format or alignment. Each project declares its events as static fields of one class named
/// <c>...Events</c>, so that every template can be reviewed without running anything. Nothing here
/// can tell a fixed template from one built out of content: an architecture test refuses a
/// construction anywhere but in that class's static initialisation. An identifier, once released,
/// is never given to another event.
/// </summary>
public sealed class ProductEvent
{
    // The template as literal text before each parameter; the last is what follows the last one.
    private readonly List<string> _literals = [];

    public ProductEvent(int id, string name, EventSeverity severity, string template)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentException.ThrowIfNullOrEmpty(template);
        Id = id;
        Name = name;
        Severity = severity;
        Template = template;

        var parameters = new List<string>();
        var after = 0;
        for (var open = template.IndexOf('{'); open >= 0; open = template.IndexOf('{', after))
        {
            var close = template.IndexOf('}', open);
            if (close < 0)
            {
                throw new ArgumentException("A parameter of the template is not closed.", nameof(template));
            }

            var parameter = template[(open + 1)..close];
            if (parameter.Length == 0 || !char.IsAsciiLetter(parameter[0]) || !parameter.All(char.IsAsciiLetterOrDigit))
            {
                throw new ArgumentException("A parameter's name is a letter followed by letters or digits.", nameof(template));
            }

            if (parameters.Contains(parameter, StringComparer.Ordinal))
            {
                throw new ArgumentException("A parameter is named twice.", nameof(template));
            }

            parameters.Add(parameter);
            _literals.Add(template[after..open]);
            after = close + 1;
        }

        _literals.Add(template[after..]);
        Parameters = parameters;
    }

    public int Id { get; }

    public string Name { get; }

    public EventSeverity Severity { get; }

    public string Template { get; }

    /// <summary>The names of the template's parameters, in the order they appear.</summary>
    public IReadOnlyList<string> Parameters { get; }

    /// <summary>
    /// The template with each parameter replaced by its value; one value for each parameter. In one
    /// pass, so that braces inside a value stay as they are.
    /// </summary>
    public string Render(IReadOnlyList<LogValue> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count != Parameters.Count)
        {
            throw new ArgumentException($"Event {Id} takes {Parameters.Count} values and was given {values.Count}.", nameof(values));
        }

        var message = new StringBuilder(_literals[0]);
        for (var i = 0; i < values.Count; i++)
        {
            message.Append(values[i].ToString()).Append(_literals[i + 1]);
        }

        return message.ToString();
    }
}
