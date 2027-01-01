using System.Text;
using Confluent.Kafka;
using Elsa.Common.Multitenancy;
using Elsa.Extensions;
using Elsa.ServiceBus.Kafka.UIHints;
using Elsa.Workflows;
using Elsa.Workflows.Attributes;
using Elsa.Workflows.Models;
using Elsa.Workflows.UIHints;
using Microsoft.Extensions.Options;
using Open.Linq.AsyncExtensions;

namespace Elsa.ServiceBus.Kafka.Activities;

[Activity("Elsa.ServiceBus.Kafka", "Kafka", "Produces a message and delivers it to a given topic.")]
public class ProduceMessage : CodeActivity
{
    /// <summary>
    /// The topic to which the message will be sent.
    /// </summary>
    [Input(
        Description = "The topic to which the message will be delivered.",
        UIHint = InputUIHints.DropDown,
        UIHandler = typeof(TopicDefinitionsDropdownOptionsProvider)
    )]
    public Input<string> Topic { get; set; } = null!;

    /// <summary>
    /// The producer to use when sending the message.
    /// </summary>
    [Input(
        DisplayName = "Producer",
        Description = "The producer to use to produce the message.",
        UIHint = InputUIHints.DropDown,
        UIHandler = typeof(ProducerDefinitionsDropdownOptionsProvider)
    )]
    public Input<string> ProducerDefinitionId { get; set; } = null!;

    [Input(DisplayName = "Local", Description = "When checked, the message will be delivered to this workflow instance only.")]
    public Input<bool> IsLocal { get; set; } = null!;

    /// <summary>
    /// Optional. The correlation ID to assign to the message.
    /// </summary>
    [Input(
        DisplayName = "Correlation ID",
        Description = "Optional. The correlation ID to assign to the message."
    )]
    public Input<string?> CorrelationId { get; set; } = null!;

    /// <summary>
    /// The content of the message to produce.
    /// </summary>
    [Input(Description = "The content of the message to produce.")]
    public Input<object> Content { get; set; } = null!;

    /// <summary>
    /// The key of the message to send.
    /// </summary>
    [Input(Description = "The key of the message to produce.")]
    public Input<object?> Key { get; set; } = null!;

    protected override async ValueTask ExecuteAsync(ActivityExecutionContext context)
    {
        var cancellationToken = context.CancellationToken;
        var topic = Topic.Get(context);
        var producerDefinitionId = ProducerDefinitionId.Get(context);
        var producerDefinitionEnumerator = context.GetRequiredService<IProducerDefinitionEnumerator>();
        var producerDefinition = await producerDefinitionEnumerator.GetByIdAsync(producerDefinitionId);
        var content = Content.Get(context);
        var key = Key.GetOrDefault(context);

        if (key is string keyString && string.IsNullOrWhiteSpace(keyString))
            key = null;

        using var producer = await CreateProducerAsync(context, producerDefinition);
        var headers = CreateHeaders(context);
        await producer.ProduceAsync(topic, key, content, headers, cancellationToken);
    }

    private Headers CreateHeaders(ActivityExecutionContext context)
    {
        return CreateHeaders(
            context.GetRequiredService<IOptions<KafkaOptions>>().Value,
            CorrelationId.GetOrDefault(context),
            IsLocal.Get(context),
            context.WorkflowExecutionContext.Id,
            context.GetService<ITenantAccessor>());
    }

    /// <summary>
    /// Builds Kafka headers for a produced message, using the tenant the instance is running as.
    /// </summary>
    internal static Headers CreateHeaders(
        KafkaOptions options,
        string? correlationId,
        bool isLocal,
        string workflowInstanceId,
        ITenantAccessor? tenantAccessor)
    {
        var headers = new Headers();

        if (!string.IsNullOrWhiteSpace(correlationId))
            headers.Add(options.CorrelationHeaderKey, Encoding.UTF8.GetBytes(correlationId));

        if (isLocal)
            headers.Add(options.WorkflowInstanceIdHeaderKey, Encoding.UTF8.GetBytes(workflowInstanceId));

        WriteTenantHeader(headers, options.TenantHeaderKey, tenantAccessor?.TenantId);

        return headers;
    }

    internal static void WriteTenantHeader(Headers headers, string headerKey, string? tenantId)
    {
        if (!string.IsNullOrEmpty(tenantId))
            headers.Add(headerKey, Encoding.UTF8.GetBytes(tenantId));
    }

    private async Task<IProducer> CreateProducerAsync(ActivityExecutionContext context, ProducerDefinition producerDefinition)
    {
        var factory = context.GetOrCreateService(producerDefinition.FactoryType) as IProducerFactory;

        if (factory == null)
            throw new InvalidOperationException($"Producer factory of type '{producerDefinition.FactoryType}' not found.");

        var schemaRegistryDefinition = await GetSchemaRegistryDefinitionAsync(context, producerDefinition.SchemaRegistryId);
        var createProducerContext = new CreateProducerContext(producerDefinition, schemaRegistryDefinition);
        return factory.CreateProducer(createProducerContext);
    }

    private async Task<SchemaRegistryDefinition?> GetSchemaRegistryDefinitionAsync(ActivityExecutionContext context, string? id, CancellationToken cancellationToken = default)
    {
        if (id == null)
            return null;
        
        var schemaRegistryDefinitionEnumerator = context.GetRequiredService<ISchemaRegistryDefinitionEnumerator>();
        var schemaRegistryDefinitions = await schemaRegistryDefinitionEnumerator.EnumerateAsync(cancellationToken).ToList();
        return schemaRegistryDefinitions.FirstOrDefault(x => x.Id == id);
    }
}