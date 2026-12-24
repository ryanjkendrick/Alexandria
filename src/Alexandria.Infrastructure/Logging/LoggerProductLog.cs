using Alexandria.Core.Logging;
using Microsoft.Extensions.Logging;

namespace Alexandria.Infrastructure.Logging;

/// <summary>
/// The product's events written to the framework's logging, under the category
/// <see cref="Category"/>: the only place in the product that calls it. The values are given to a
/// structured sink by the names of the template's parameters, and no exception is passed on. Nor does one of a
/// sink's come back: whoever writes an event has something else to say or to finish, such as an error that its
/// caller may retry, and a full disk of the log's must not take its place. An event with the wrong values is a
/// fault of the product's and is thrown.
/// </summary>
public sealed class LoggerProductLog(ILoggerFactory factory) : IProductLog
{
    public const string Category = "Alexandria";

    private readonly ILogger _logger = (factory ?? throw new ArgumentNullException(nameof(factory))).CreateLogger(Category);

    public void Write(ProductEvent what, params LogValue[] values)
    {
        ArgumentNullException.ThrowIfNull(what);
        var message = what.Render(values);
        var state = what.Parameters
            .Zip(values, (name, value) => KeyValuePair.Create(name, (object?)value.ToString()))
            .Append(KeyValuePair.Create("{OriginalFormat}", (object?)what.Template))
            .ToList();
        try
        {
            _logger.Log(Level(what.Severity), new EventId(what.Id, what.Name), state, exception: null, (_, _) => message);
        }
        catch (Exception)
        {
            // There is nowhere left to say it.
        }
    }

    private static LogLevel Level(EventSeverity severity) => severity switch
    {
        EventSeverity.Information => LogLevel.Information,
        EventSeverity.Warning => LogLevel.Warning,
        _ => LogLevel.Error,
    };
}
