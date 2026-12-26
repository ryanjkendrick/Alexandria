using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Alexandria.Core.Clocks;

namespace Alexandria.Core.Storage;

/// <summary>
/// The one JSON form of the Core value types, used wherever they are written as JSON: change
/// payloads, JSON columns, seed exports and the messages between sites. Identifiers are their
/// canonical text, an HLC is the hexadecimal of its stored bytes (<see cref="HlcEncoding"/>), a
/// sequence is a number, an entity reference is <c>Kind:identifier</c>, and the value collections
/// are arrays (a map as an array of key and value pairs, in key order). Property names are as
/// declared. The form never depends on the culture of the machine.
/// </summary>
public static class CoreJson
{
    public static JsonSerializerOptions Options { get; } = Create();

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException($"The JSON holds no {typeof(T).Name}.");

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = false,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            Converters =
            {
                new JsonStringEnumConverter(),
                Text<SiteId>(v => v.ToString(), s => new SiteId(Guid.Parse(s, CultureInfo.InvariantCulture))),
                Text<IncarnationId>(v => v.ToString(), s => new IncarnationId(Guid.Parse(s, CultureInfo.InvariantCulture))),
                Text<EntityId>(v => v.ToString(), s => new EntityId(Guid.Parse(s, CultureInfo.InvariantCulture))),
                Text<ChangeId>(v => v.ToString(), s => new ChangeId(Guid.Parse(s, CultureInfo.InvariantCulture))),
                Text<BootId>(v => v.ToString(), s => new BootId(Guid.Parse(s, CultureInfo.InvariantCulture))),
                Text<Hlc>(HlcEncoding.ToText, HlcEncoding.FromText),
                Text<EntityKind>(v => v.Name, s => new EntityKind(s)),
                Text<OperationKind>(v => v.Name, s => new OperationKind(s)),
                Text<ContentHash>(v => v.ToString(), ContentHash.Parse),
                Text<EntityRef>(FormatEntity, ParseEntity),
                new SequenceConverter(),
                new RunningTimeConverter(),
                new CoordinatesConverter(),
                new OriginStreamConverter(),
                new CollectionConverterFactory(),
            },
        };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    public static string FormatEntity(EntityRef entity) => $"{entity.Kind.Name}:{entity.Id}";

    public static EntityRef ParseEntity(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var colon = text.LastIndexOf(':');
        if (colon <= 0)
        {
            throw new FormatException($"'{text}' is not an entity reference of the form Kind:identifier.");
        }

        return new EntityRef(new EntityKind(text[..colon]), new EntityId(Guid.Parse(text[(colon + 1)..], CultureInfo.InvariantCulture)));
    }

    private static TextConverter<T> Text<T>(Func<T, string> format, Func<string, T> parse) => new(format, parse);

    private sealed class TextConverter<T>(Func<T, string> format, Func<string, T> parse) : JsonConverter<T>
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.GetString() is { } text ? parse(text) : throw new JsonException($"A {typeof(T).Name} is written as a string.");

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(format(value));

        public override T ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            Read(ref reader, typeToConvert, options);

        public override void WriteAsPropertyName(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WritePropertyName(format(value));
    }

    private sealed class SequenceConverter : JsonConverter<Sequence>
    {
        public override Sequence Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetInt64());

        public override void Write(Utf8JsonWriter writer, Sequence value, JsonSerializerOptions options) => writer.WriteNumberValue(value.Value);
    }

    private sealed class RunningTimeConverter : JsonConverter<RunningTime>
    {
        public override RunningTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            new(TimeSpan.FromTicks(reader.GetInt64()));

        public override void Write(Utf8JsonWriter writer, RunningTime value, JsonSerializerOptions options) =>
            writer.WriteNumberValue(value.Elapsed.Ticks);
    }

    private sealed class CoordinatesConverter : JsonConverter<Coordinates>
    {
        public override Coordinates Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var parts = JsonSerializer.Deserialize<CoordinatesForm>(ref reader, options)
                ?? throw new JsonException("Coordinates are written as an object.");
            return new Coordinates(parts.Origin, parts.Incarnation, parts.Sequence);
        }

        public override void Write(Utf8JsonWriter writer, Coordinates value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, new CoordinatesForm(value.Origin, value.Incarnation, value.Sequence), options);
    }

    private sealed record CoordinatesForm(SiteId Origin, IncarnationId Incarnation, Sequence Sequence);

    private sealed class OriginStreamConverter : JsonConverter<OriginStream>
    {
        public override OriginStream Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var parts = JsonSerializer.Deserialize<StreamForm>(ref reader, options)
                ?? throw new JsonException("A stream is written as an object.");
            return new OriginStream(parts.Site, parts.Incarnation);
        }

        public override void Write(Utf8JsonWriter writer, OriginStream value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, new StreamForm(value.Site, value.Incarnation), options);
    }

    private sealed record StreamForm(SiteId Site, IncarnationId Incarnation);

    private sealed class CollectionConverterFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) =>
            typeToConvert.IsGenericType
            && typeToConvert.GetGenericTypeDefinition() is var definition
            && (definition == typeof(ValueSet<>) || definition == typeof(ValueList<>) || definition == typeof(ValueMap<,>));

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
        {
            var arguments = typeToConvert.GetGenericArguments();
            var definition = typeToConvert.GetGenericTypeDefinition();
            var converter = definition == typeof(ValueSet<>) ? typeof(ValueSetConverter<>).MakeGenericType(arguments)
                : definition == typeof(ValueList<>) ? typeof(ValueListConverter<>).MakeGenericType(arguments)
                : typeof(ValueMapConverter<,>).MakeGenericType(arguments);
            return (JsonConverter)Activator.CreateInstance(converter)!;
        }
    }

    /// <summary>
    /// The entries of a collection as read. Where the options hold a reader to the nullable annotations, an entry that is
    /// null is an error, as a member that is: no collection of the Core types has a place for one, and the serialiser's own
    /// check does not reach the entries of a collection.
    /// </summary>
    private static List<T> NoNull<T>(List<T> entries, JsonSerializerOptions options) =>
        options.RespectNullableAnnotations && entries.Any(e => e is null)
            ? throw new JsonException($"An entry of a collection of {typeof(T).Name} is null.")
            : entries;

    private sealed class ValueSetConverter<T> : JsonConverter<ValueSet<T>>
        where T : IComparable<T>
    {
        public override ValueSet<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            new(NoNull(JsonSerializer.Deserialize<List<T>>(ref reader, options) ?? [], options));

        public override void Write(Utf8JsonWriter writer, ValueSet<T> value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value.ToList(), options);
    }

    private sealed class ValueListConverter<T> : JsonConverter<ValueList<T>>
    {
        public override ValueList<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            new(NoNull(JsonSerializer.Deserialize<List<T>>(ref reader, options) ?? [], options));

        public override void Write(Utf8JsonWriter writer, ValueList<T> value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value.ToList(), options);
    }

    private sealed class ValueMapConverter<TKey, TValue> : JsonConverter<ValueMap<TKey, TValue>>
        where TKey : IComparable<TKey>
    {
        public override ValueMap<TKey, TValue> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var entries = NoNull(JsonSerializer.Deserialize<List<Entry>>(ref reader, options) ?? [], options);
            return new ValueMap<TKey, TValue>(entries.Select(e => KeyValuePair.Create(e.Key, e.Value)));
        }

        public override void Write(Utf8JsonWriter writer, ValueMap<TKey, TValue> value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value.Select(e => new Entry(e.Key, e.Value)).ToList(), options);

        private sealed record Entry(TKey Key, TValue Value);
    }
}
