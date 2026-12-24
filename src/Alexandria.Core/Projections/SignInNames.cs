namespace Alexandria.Core.Projections;

/// <summary>
/// P-10, sign-in names: 1 to 64 ASCII letters, digits, dots, hyphens and underscores, and not in the form of
/// a UUID, with its hyphens or without them, so that nothing that takes a name or an identifier mistakes one
/// for the other. Names are compared in their lower-case form, which is the form stored. To whom a name
/// belongs, of the credentials that hold it, is computed where it is read and stored nowhere.
/// </summary>
public static class SignInNames
{
    /// <summary>The greatest number of characters in a name.</summary>
    public const int MaximumLength = 64;

    /// <summary>Whether a text is a sign-in name, in any case of its letters.</summary>
    public static bool IsValid(string? name) =>
        name is { Length: > 0 and <= MaximumLength }
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')
        && !Guid.TryParseExact(name, "D", out _)
        && !Guid.TryParseExact(name, "N", out _);

    /// <summary>A name's lower-case form, ASCII only.</summary>
    public static string Normalise(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.ToLowerInvariant();
    }
}
