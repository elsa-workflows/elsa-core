using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Common;
using Elsa.Common.Serialization;
using Elsa.Expressions.Models;
using Elsa.Workflows.Expressions;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Core.UnitTests.Expressions;

public class ObjectExpressionHandlerTests
{
    [Fact]
    public async Task EvaluateAsync_UsesConvertersRegisteredByTheHost()
    {
        var result = await EvaluateAsync<Order>(
            """{ "path": "/orders/1" }""",
            services => services.AddSingleton<ISerializationOptionsConfigurator, ResourcePathConfigurator>());

        Assert.Equal("/orders/1", result.Path.Value);
    }

    [Fact]
    public async Task EvaluateAsync_KeepsLenientConversionsAndReferences()
    {
        var result = await EvaluateAsync<Shipment>("""
            {
              "Quantity": "3",
              "price": "12.5",
              "status": "Sent",
              "origin": { "$id": "1", "city": "Utrecht" },
              "destination": { "$ref": "1" }
            }
            """);

        Assert.Equal(3, result.Quantity);
        Assert.Equal(12.5m, result.Price);
        Assert.Equal(ShipmentStatus.Sent, result.Status);
        Assert.Equal("Utrecht", result.Origin.City);
        Assert.Same(result.Origin, result.Destination);
    }

    private static async Task<T> EvaluateAsync<T>(string json, Action<IServiceCollection>? configureServices = null)
    {
        var services = new ServiceCollection().AddSingleton<IJsonSerializer, StandardJsonSerializer>();
        configureServices?.Invoke(services);
        await using var serviceProvider = services.BuildServiceProvider();
        var context = new ExpressionExecutionContext(serviceProvider, new MemoryRegister());
        var result = await new ObjectExpressionHandler().EvaluateAsync(new Expression("Object", json), typeof(T), context, new ExpressionEvaluatorOptions());

        return Assert.IsType<T>(result);
    }

    private class Order
    {
        public ResourcePath Path { get; set; }
    }

    private readonly struct ResourcePath(string value)
    {
        public string Value { get; } = value;
    }

    private class Shipment
    {
        public int Quantity { get; set; }
        public decimal Price { get; set; }
        public ShipmentStatus Status { get; set; }
        public Address Origin { get; set; } = null!;
        public Address Destination { get; set; } = null!;
    }

    private class Address
    {
        public string City { get; set; } = null!;
    }

    private enum ShipmentStatus
    {
        Pending,
        Sent
    }

    private class ResourcePathConfigurator : SerializationOptionsConfiguratorBase
    {
        public override void Configure(JsonSerializerOptions options) => options.Converters.Add(new ResourcePathConverter());
    }

    private class ResourcePathConverter : JsonConverter<ResourcePath>
    {
        public override ResourcePath Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetString()!);
        public override void Write(Utf8JsonWriter writer, ResourcePath value, JsonSerializerOptions options) => writer.WriteStringValue(value.Value);
    }
}
