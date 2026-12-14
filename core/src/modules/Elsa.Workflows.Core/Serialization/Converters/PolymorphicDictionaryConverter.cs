using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Common.Serialization;

namespace Elsa.Workflows.Serialization.Converters;

/// <summary>
/// A converter that can convert a dictionary of string keys and object values while preserving the object type.
/// </summary>
public class PolymorphicDictionaryConverter : JsonConverter<IDictionary<string, object>>
{
    private readonly JsonConverter<object> _objectConverter;
    private readonly Func<IDictionary<string, object>> _createDictionary;

    /// <inheritdoc />
    public PolymorphicDictionaryConverter(JsonSerializerOptions options, ISerializationTypeRegistry workflowJsonTypeRegistry)
        : this(options, workflowJsonTypeRegistry, CreateDictionary)
    {
    }

    /// <summary>
    /// Creates a converter that materializes each JSON object with <paramref name="createDictionary"/>.
    /// </summary>
    internal PolymorphicDictionaryConverter(
        JsonSerializerOptions options,
        ISerializationTypeRegistry workflowJsonTypeRegistry,
        Func<IDictionary<string, object>> createDictionary)
    {
        var factory = (JsonConverterFactory)(options.Converters.FirstOrDefault(x => x is PolymorphicObjectConverterFactory) ?? new PolymorphicObjectConverterFactory(workflowJsonTypeRegistry));
        _objectConverter = (JsonConverter<object>)factory.CreateConverter(typeof(object), options)!;
        _createDictionary = createDictionary;
    }

    /// <inheritdoc />
    public override IDictionary<string, object> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("Expected start of object.");

        var dictionary = _createDictionary();

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
                return dictionary;

            var key = reader.GetString()!;
            reader.Read();
            var value = _objectConverter.Read(ref reader, typeof(object), options)!;
            dictionary.Add(key, value);
        }

        throw new JsonException("Expected end of object.");
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, IDictionary<string, object> value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();

        foreach (var kvp in value)
        {
            writer.WritePropertyName(kvp.Key);
            _objectConverter.Write(writer, kvp.Value, options);
        }

        writer.WriteEndObject();
    }

    private static IDictionary<string, object> CreateDictionary() => new Dictionary<string, object>();
}
