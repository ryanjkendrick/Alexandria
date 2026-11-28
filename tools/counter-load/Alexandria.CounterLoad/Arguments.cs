using System.Globalization;

namespace Alexandria.CounterLoad;

/// <summary>A mistake in the arguments: reported with the usage text, never as a crash.</summary>
public sealed class UsageException(string message) : Exception(message);

/// <summary>
/// The command line: a verb, then <c>--name value</c> or <c>--name=value</c> pairs. Every value read is
/// remembered with what it came to, so that the report lists every parameter of the run, the defaults
/// included, and an argument nobody read is refused. Nothing secret is ever an argument: the
/// connection comes from the environment or a file.
/// </summary>
public sealed class Arguments
{
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _read = new(StringComparer.OrdinalIgnoreCase);
    private readonly SortedDictionary<string, string> _effective = new(StringComparer.Ordinal);

    private Arguments(string verb)
    {
        Verb = verb;
    }

    public string Verb { get; }

    /// <summary>Every parameter read so far, as it was understood.</summary>
    public IReadOnlyDictionary<string, string> Effective => _effective;

    public static Arguments Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Count == 0)
        {
            throw new UsageException("Name a mode: rate, max or fault.");
        }

        var parsed = new Arguments(args[0].ToLowerInvariant());
        for (var i = 1; i < args.Count; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal) || arg.Length == 2)
            {
                throw new UsageException($"'{arg}' is not an option; options are written --name value.");
            }

            var body = arg[2..];
            var equals = body.IndexOf('=', StringComparison.Ordinal);
            string name;
            string value;
            if (equals >= 0)
            {
                (name, value) = (body[..equals], body[(equals + 1)..]);
            }
            else if (i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                (name, value) = (body, args[++i]);
            }
            else
            {
                (name, value) = (body, "true");
            }

            if (!parsed._values.TryAdd(name, value))
            {
                throw new UsageException($"--{name} is given twice.");
            }
        }

        return parsed;
    }

    public string String(string name, string fallback)
    {
        var value = Take(name) ?? fallback;
        Note(name, value);
        return value;
    }

    public string? OptionalString(string name)
    {
        var value = Take(name);
        if (value is not null)
        {
            Note(name, value);
        }

        return value;
    }

    public int Int(string name, int fallback, int minimum = int.MinValue, int maximum = int.MaxValue)
    {
        var value = Take(name) is { } text ? ParseInt(name, text) : fallback;
        Check(name, value, minimum, maximum);
        Note(name, value.ToString(CultureInfo.InvariantCulture));
        return value;
    }

    /// <summary>A whole number the run may leave to be worked out, which is then recorded with <see cref="Set"/>.</summary>
    public int? OptionalInt(string name, int minimum, int maximum)
    {
        if (Take(name) is not { } text)
        {
            return null;
        }

        var value = ParseInt(name, text);
        Check(name, value, minimum, maximum);
        Note(name, value.ToString(CultureInfo.InvariantCulture));
        return value;
    }

    /// <summary>Records what a parameter came to when the run worked it out, so that the report lists the value used.</summary>
    public void Set(string name, string value) => Note(name, value);

    public double Double(string name, double fallback, double minimum = double.MinValue, double maximum = double.MaxValue)
    {
        var value = fallback;
        if (Take(name) is { } text && !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            throw new UsageException($"--{name} wants a number, not '{text}'.");
        }

        Check(name, value, minimum, maximum);
        Note(name, value.ToString("R", CultureInfo.InvariantCulture));
        return value;
    }

    public TimeSpan Duration(string name, TimeSpan fallback)
    {
        var value = fallback;
        if (Take(name) is { } text && !Durations.TryParse(text, out value))
        {
            throw new UsageException($"--{name} wants a duration such as 500ms, 30s or 2m, not '{text}'.");
        }

        Note(name, value.ToString("c", CultureInfo.InvariantCulture));
        return value;
    }

    public IReadOnlyList<int> Ints(string name, IReadOnlyList<int> fallback)
    {
        var values = Take(name) is { } text ? [.. text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(t => ParseInt(name, t))] : fallback;
        if (values.Count == 0 || values.Any(v => v < 1))
        {
            throw new UsageException($"--{name} wants one or more whole numbers of at least 1, separated by commas.");
        }

        Note(name, string.Join(',', values));
        return values;
    }

    public bool Flag(string name)
    {
        var value = Take(name);
        var on = value is not null && !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
        Note(name, on ? "true" : "false");
        return on;
    }

    /// <summary>Refuses any argument that no part of the run read.</summary>
    public void RequireAllRead()
    {
        var unknown = _values.Keys.Where(k => !_read.Contains(k)).ToList();
        if (unknown.Count != 0)
        {
            throw new UsageException($"Unknown option(s) for '{Verb}': {string.Join(", ", unknown.Select(k => "--" + k))}.");
        }
    }

    private string? Take(string name)
    {
        _read.Add(name);
        return _values.GetValueOrDefault(name);
    }

    private void Note(string name, string value) => _effective[name] = value;

    private static int ParseInt(string name, string text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new UsageException($"--{name} wants a whole number, not '{text}'.");

    private static void Check<T>(string name, T value, T minimum, T maximum)
        where T : IComparable<T>
    {
        if (value.CompareTo(minimum) < 0 || value.CompareTo(maximum) > 0)
        {
            throw new UsageException($"--{name} is {value}, outside {minimum} to {maximum}.");
        }
    }
}
