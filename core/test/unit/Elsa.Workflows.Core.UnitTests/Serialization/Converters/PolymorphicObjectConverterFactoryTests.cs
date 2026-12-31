using System.Dynamic;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Serialization.Converters;

namespace Elsa.Workflows.Core.UnitTests.Serialization.Converters;

public sealed class PolymorphicObjectConverterFactoryTests
{
    [Fact]
    public void When_DeserializeExpandoObjectArray_Then_ReturnsExpandoElements()
    {
        // Arrange — issue #8633's minimal repro.
        var options = CreateOptions();
        var node = JsonNode.Parse("""[{ "id": 1 }, { "id": 2 }]""")!;

        // Act
        var items = node.Deserialize<ExpandoObject[]>(options);

        // Assert
        Assert.NotNull(items);
        Assert.Collection(
            items,
            item => AssertId(item, 1),
            item => AssertId(item, 2));
    }

    [Fact]
    public void When_DeserializeExpandoObject_Then_ReturnsExpandoObject()
    {
        // Arrange
        var options = CreateOptions();
        var node = JsonNode.Parse("""{ "id": 1 }""")!;

        // Act
        var item = node.Deserialize<ExpandoObject>(options);

        // Assert
        AssertId(item, 1);
    }

    [Fact]
    public void When_DeserializeDictionaryArray_Then_ReturnsDictionaries()
    {
        // Arrange
        var options = CreateOptions();
        var node = JsonNode.Parse("""[{ "id": 1 }, { "id": 2 }]""")!;

        // Act
        var items = node.Deserialize<IDictionary<string, object>[]>(options);

        // Assert
        Assert.NotNull(items);
        Assert.Collection(
            items,
            item => AssertDictionaryId(item, 1),
            item => AssertDictionaryId(item, 2));
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions();
        options.Converters.Add(new PolymorphicObjectConverterFactory());
        return options;
    }

    private static void AssertId(ExpandoObject? item, long expected)
    {
        var expando = Assert.IsType<ExpandoObject>(item);
        Assert.Equal(expected, Convert.ToInt64(((IDictionary<string, object?>)expando)["id"]));
    }

    private static void AssertDictionaryId(IDictionary<string, object>? item, long expected)
    {
        var dictionary = Assert.IsType<Dictionary<string, object>>(item);
        Assert.Equal(expected, Convert.ToInt64(dictionary["id"]));
    }
}
