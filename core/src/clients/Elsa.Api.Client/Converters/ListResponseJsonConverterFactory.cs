using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Api.Client.Shared.Models;

namespace Elsa.Api.Client.Converters;

/// <summary>
/// Reads <see cref="ListResponse{T}"/> from JSON that uses either <c>count</c> or <c>totalCount</c>.
/// Serialization still emits <c>count</c> only.
/// </summary>
public sealed class ListResponseJsonConverterFactory : JsonConverterFactory
{
    /// <inheritdoc />
    public override bool CanConvert(Type typeToConvert) =>
        typeToConvert.IsGenericType && typeToConvert.GetGenericTypeDefinition() == typeof(ListResponse<>);

    /// <inheritdoc />
    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        var itemType = typeToConvert.GetGenericArguments()[0];
        var converterType = typeof(ListResponseJsonConverter<>).MakeGenericType(itemType);
        return (JsonConverter)Activator.CreateInstance(converterType)!;
    }

    private sealed class ListResponseJsonConverter<T> : JsonConverter<ListResponse<T>>
    {
        public override ListResponse<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            ICollection<T> items = [];
            long? count = null;
            long? totalCount = null;

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Name.Equals("items", StringComparison.OrdinalIgnoreCase))
                    items = property.Value.Deserialize<ICollection<T>>(options) ?? [];
                else if (property.Name.Equals("count", StringComparison.OrdinalIgnoreCase) && property.Value.TryGetInt64(out var parsedCount))
                    count = parsedCount;
                else if (property.Name.Equals("totalCount", StringComparison.OrdinalIgnoreCase) && property.Value.TryGetInt64(out var parsedTotalCount))
                    totalCount = parsedTotalCount;
            }

            return new ListResponse<T>(items, count ?? totalCount ?? 0);
        }

        public override void Write(Utf8JsonWriter writer, ListResponse<T> value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WritePropertyName(ResolveName(options, nameof(ListResponse<T>.Items)));
            JsonSerializer.Serialize(writer, value.Items, options);
            writer.WritePropertyName(ResolveName(options, nameof(ListResponse<T>.Count)));
            writer.WriteNumberValue(value.Count);
            writer.WriteEndObject();
        }

        private static string ResolveName(JsonSerializerOptions options, string name) =>
            options.PropertyNamingPolicy?.ConvertName(name) ?? name;
    }
}
