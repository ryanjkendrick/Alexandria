using System.Globalization;

namespace Alexandria.Core.Logging;

/// <summary>
/// A value an event may carry: an identifier, an enumerated value, a count, a duration, a recorded
/// path, or the type of a failure. Content (message text, a question, search text, document text, a
/// title, a file name) cannot be made into one: there is no conversion from a string, and an
/// architecture test refuses a factory that would take one.
/// </summary>
public readonly record struct LogValue
{
    private readonly string? _text;

    private LogValue(string text) => _text = text;

    public static LogValue Of(SiteId id) => new(id.ToString());

    public static LogValue Of(IncarnationId id) => new(id.ToString());

    public static LogValue Of(EntityId id) => new(id.ToString());

    public static LogValue Of(ChangeId id) => new(id.ToString());

    public static LogValue Of(BootId id) => new(id.ToString());

    public static LogValue Of(RecordedPath path) => new(path.ToString());

    public static LogValue Enumerated<TEnum>(TEnum value)
        where TEnum : struct, Enum => new(value.ToString());

    public static LogValue Count(long count) => new(count.ToString(CultureInfo.InvariantCulture));

    public static LogValue Duration(TimeSpan duration) => new(duration.ToString("c", CultureInfo.InvariantCulture));

    /// <summary>
    /// The types of a failure and of the exceptions inside it, outermost first, every one of an
    /// aggregate's included. Never its message, data or stack: a message may quote a value of a row
    /// or of a request.
    /// </summary>
    public static LogValue Failure(Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        var types = new List<string>();
        AddTypes(failure, types);
        return new(string.Join(" > ", types));
    }

    private static void AddTypes(Exception failure, List<string> types)
    {
        types.Add(failure.GetType().FullName ?? failure.GetType().Name);
        if (failure is AggregateException aggregate)
        {
            foreach (var inner in aggregate.InnerExceptions)
            {
                AddTypes(inner, types);
            }
        }
        else if (failure.InnerException is { } inner)
        {
            AddTypes(inner, types);
        }
    }

    public override string ToString() => _text ?? "(none)";
}
