using System.Security.Cryptography;
using System.Text;

namespace Alexandria.Core.Logging;

/// <summary>
/// The template of a route whose path carries a capability, such as
/// <c>/content/{capability}/{document}</c>, declared with a project's events. The other parameters
/// of the template stay as they are written: what a request put in them is not recorded.
/// </summary>
public sealed class RecordedRoute
{
    public const string CapabilityParameter = "{capability}";

    public RecordedRoute(string template)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (!template.Contains(CapabilityParameter, StringComparison.Ordinal))
        {
            throw new ArgumentException($"The template has no {CapabilityParameter} parameter.", nameof(template));
        }

        Template = template;
    }

    public string Template { get; }
}

/// <summary>
/// The recorded form of a request path, for a request log, an error log, a metric tag or a trace
/// (security.md): the route's template with the capability replaced by a short identifier that
/// cannot be turned back into it. The path as requested is never recorded, so neither is a file name
/// or anything else in it.
/// </summary>
public readonly record struct RecordedPath
{
    private readonly string? _text;

    private RecordedPath(string text) => _text = text;

    /// <summary>The recorded form of a request that matched no route: nothing of its path.</summary>
    public static RecordedPath Unrouted => default;

    public static RecordedPath Of(RecordedRoute route, string? capability)
    {
        ArgumentNullException.ThrowIfNull(route);
        return new(route.Template.Replace(RecordedRoute.CapabilityParameter, Identify(capability), StringComparison.Ordinal));
    }

    /// <summary>
    /// The identifier that stands for a capability: the first 48 bits of its SHA-256, the same for
    /// the same capability, so that requests made with it can be told together. It cannot be turned
    /// back into the capability only if the capability cannot be guessed, as a signed token cannot:
    /// this is never to be used for a short or guessable value, which trying each would recover.
    /// </summary>
    public static string Identify(string? capability) =>
        string.IsNullOrEmpty(capability)
            ? "cap-none"
            : "cap-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(capability)).AsSpan(0, 6));

    public override string ToString() => _text ?? "(unrouted)";
}
