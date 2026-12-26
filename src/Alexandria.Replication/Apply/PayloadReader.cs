using System.Text.Json;
using System.Text.Json.Serialization;
using Alexandria.Core;
using Alexandria.Core.Storage;

namespace Alexandria.Replication.Apply;

/// <summary>
/// Reads the payload of a change for its rule, strictly: a member of the wrong JSON type, a value
/// its converter refuses, a null where the payload's type allows none, as an entry of a list, a set or a map
/// too, a constructor parameter left out, or a member this build does not know, at any depth, makes the payload unreadable. A member
/// a later build added is one this build cannot apply: applied without it, the change would leave
/// that field different here for good. A change of a known type whose payload this build cannot
/// read is one it does not know how to apply: judgement buffers it as unknown (D-9), never drops
/// it and never rejects it, and takes it up again after the build changes.
/// </summary>
public static class PayloadReader
{
    private static readonly JsonSerializerOptions s_strict = Strict();

    public static T Read<T>(ChangeEnvelope change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var payload = change.Payload ?? throw new JsonException($"{change.Type} at {change.Coordinates} has no payload.");
        return JsonSerializer.Deserialize<T>(payload, s_strict) ?? throw new JsonException($"{change.Type} at {change.Coordinates} has a null payload.");
    }

    /// <summary>Whether the change's payload reads as a <typeparamref name="T"/>.</summary>
    public static bool CanRead<T>(ChangeEnvelope change)
    {
        try
        {
            Read<T>(change);
            return true;
        }
        catch (Exception e) when (IsReadError(e))
        {
            return false;
        }
    }

    /// <summary>The errors reading a payload can give: those of the JSON reader and of the converters of the Core types.</summary>
    public static bool IsReadError(Exception error) =>
        error is JsonException or FormatException or ArgumentException or NotSupportedException or InvalidOperationException or OverflowException;

    private static JsonSerializerOptions Strict()
    {
        var options = new JsonSerializerOptions(CoreJson.Options)
        {
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
