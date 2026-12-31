using System.Dynamic;
using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Common.Serialization;

namespace Elsa.Workflows.Serialization.Converters;

/// <summary>
/// Reads and writes an <see cref="ExpandoObject"/> while preserving polymorphic property values.
/// </summary>
internal sealed class PolymorphicExpandoObjectConverter : JsonConverter<ExpandoObject>
{
    private readonly PolymorphicDictionaryConverter _dictionaryConverter;

    public PolymorphicExpandoObjectConverter(JsonSerializerOptions options, ISerializationTypeRegistry workflowJsonTypeRegistry)
    {
        _dictionaryConverter = new PolymorphicDictionaryConverter(options, workflowJsonTypeRegistry, CreateExpandoObject);
    }

    /// <inheritdoc />
    public override ExpandoObject Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var dictionary = _dictionaryConverter.Read(ref reader, typeToConvert, options);
        if (dictionary is ExpandoObject expando)
            return expando;

        throw new JsonException($"Expected {nameof(ExpandoObject)} but deserialized {dictionary.GetType()}.");
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, ExpandoObject value, JsonSerializerOptions options)
    {
        _dictionaryConverter.Write(writer, AsDictionary(value), options);
    }

    private static IDictionary<string, object> AsDictionary(ExpandoObject value) => value!;

    private static IDictionary<string, object> CreateExpandoObject() => new ExpandoObject()!;
}
