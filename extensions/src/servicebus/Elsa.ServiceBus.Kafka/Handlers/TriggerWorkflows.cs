using System.Text;
using Elsa.Common.Multitenancy;
using Elsa.Expressions.Contracts;
using Elsa.Expressions.Models;
using Elsa.Extensions;
using Elsa.Mediator.Contracts;
using Elsa.ServiceBus.Kafka.Activities;
using Elsa.ServiceBus.Kafka.Notifications;
using Elsa.ServiceBus.Kafka.Stimuli;
using Elsa.Workflows;
using Elsa.Workflows.Helpers;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Memory;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Options;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.ServiceBus.Kafka.Handlers;

[UsedImplicitly]
public class TriggerWorkflows(
    ITriggerInvoker triggerInvoker,
    IBookmarkQueue bookmarkQueue,
    ICorrelationStrategy correlationStrategy,
    IWorkflowInstanceStore workflowInstanceStore,
    IWorkflowDefinitionService workflowDefinitionService,
    IVariablePersistenceManager variablePersistenceManager,
    IExpressionEvaluator expressionEvaluator,
    IOptions<KafkaOptions> options,
    ITenantAccessor tenantAccessor,
    IServiceProvider serviceProvider,
    ILogger<TriggerWorkflows> logger
) : INotificationHandler<TransportMessageReceived>
{
    private static readonly string MessageReceivedActivityTypeName = ActivityTypeNameHelper.GenerateTypeName<MessageReceived>();

    public async Task HandleAsync(TransportMessageReceived notification, CancellationToken cancellationToken)
    {
        var worker = notification.Worker;
        var consumerDefinition = worker.ConsumerDefinition;
        var consumerDefinitionId = consumerDefinition.Id;
        var transportMessage = notification.TransportMessage;
        var boundTriggers = worker.TriggerBindings.Values;
        var boundBookmarks = worker.BookmarkBindings.Values;
        var matchingTriggers = await GetMatchingTriggerBindingsAsync(boundTriggers, consumerDefinitionId, transportMessage, cancellationToken);
        var matchingBookmarks = await GetMatchingBookmarkBindingsAsync(boundBookmarks, consumerDefinitionId, transportMessage, cancellationToken);

        await InvokeTriggersAsync(matchingTriggers, transportMessage, cancellationToken);
        await InvokeBookmarksAsync(matchingBookmarks, transportMessage, cancellationToken);
    }

    private async Task InvokeTriggersAsync(IEnumerable<TriggerBinding> matchingTriggers, KafkaTransportMessage transportMessage, CancellationToken cancellationToken)
    {
        var input = new Dictionary<string, object> { [MessageReceived.InputKey] = transportMessage };

        foreach (var binding in matchingTriggers)
        {
            var invokeTriggerRequest = new InvokeTriggerRequest
            {
                Workflow = binding.Workflow,
                ActivityId = binding.TriggerActivityId,
                CorrelationId = GetCorrelationId(transportMessage),
                Input = input,
                Properties = new Dictionary<string, object> { [MessageReceived.InputKey] = transportMessage }
            };

            await RunInBindingTenantAsync(binding.TenantId, () => triggerInvoker.InvokeAsync(invokeTriggerRequest, cancellationToken), cancellationToken);
        }
    }

    private async Task InvokeBookmarksAsync(IEnumerable<BookmarkBinding> matchingBookmarks, KafkaTransportMessage transportMessage, CancellationToken cancellationToken)
    {
        var input = new Dictionary<string, object> { [MessageReceived.InputKey] = transportMessage };

        var properties = new Dictionary<string, object> { [MessageReceived.InputKey] = transportMessage };

        foreach (var binding in matchingBookmarks)
        {
            var bookmarkQueueItem = new NewBookmarkQueueItem
            {
                WorkflowInstanceId = binding.WorkflowInstanceId,
                BookmarkId = binding.BookmarkId,
                Options = new ResumeBookmarkOptions { Input = input, Properties = properties },
                ActivityTypeName = MessageReceivedActivityTypeName
            };

            await RunInBindingTenantAsync(binding.TenantId, () => bookmarkQueue.EnqueueAsync(bookmarkQueueItem, cancellationToken), cancellationToken);
        }
    }

    private async Task<IEnumerable<TriggerBinding>> GetMatchingTriggerBindingsAsync(IEnumerable<TriggerBinding> boundTriggers, string consumerDefinitionId, KafkaTransportMessage transportMessage, CancellationToken cancellationToken)
    {
        var matchingTriggers = new List<TriggerBinding>();
        var topic = transportMessage.Topic;
        var boundList = boundTriggers as IList<TriggerBinding> ?? boundTriggers.ToList();

        if (string.IsNullOrEmpty(topic))
            return matchingTriggers;

        foreach (var binding in boundList)
        {
            var stimulus = binding.Stimulus;
            if (stimulus.ConsumerDefinitionId != consumerDefinitionId)
                continue;

            if (stimulus.Topics.All(x => x != topic))
                continue;

            if (!TryGetDeliveryTenant(binding.TenantId, transportMessage, out var deliveryTenantId))
                continue;

            if (IsShared(binding.TenantId) && HasNamedTriggerOverride(boundList, binding.Workflow.Identity.DefinitionId, deliveryTenantId))
                continue;

            if (!string.IsNullOrWhiteSpace(stimulus.SchemaFullName))
            {
                if (transportMessage.SchemaFullName != stimulus.SchemaFullName)
                    continue;
            }

            var isMatch = await RunInBindingTenantAsync(deliveryTenantId, () => EvaluatePredicateAsync(transportMessage, stimulus, null, cancellationToken), cancellationToken);

            if (isMatch)
                matchingTriggers.Add(binding with { TenantId = deliveryTenantId });
        }

        return matchingTriggers;
    }

    private async Task<IEnumerable<BookmarkBinding>> GetMatchingBookmarkBindingsAsync(IEnumerable<BookmarkBinding> boundBookmarks, string consumerDefinitionId, KafkaTransportMessage transportMessage, CancellationToken cancellationToken)
    {
        var matchingBookmarks = new List<BookmarkBinding>();
        var topic = transportMessage.Topic;

        if (string.IsNullOrEmpty(topic))
            return matchingBookmarks;

        var correlationId = GetCorrelationId(transportMessage);
        var workflowInstanceId = GetWorkflowInstanceId(transportMessage);

        foreach (var binding in boundBookmarks)
        {
            var stimulus = binding.Stimulus;
            if (stimulus.ConsumerDefinitionId != consumerDefinitionId)
                continue;

            if (stimulus.Topics.All(x => x != topic))
                continue;

            if (!TryGetDeliveryTenant(binding.TenantId, transportMessage, out var deliveryTenantId))
                continue;

            if (!string.IsNullOrWhiteSpace(stimulus.SchemaFullName))
            {
                if (transportMessage.SchemaFullName != stimulus.SchemaFullName)
                    continue;
            }

            if (stimulus.IsLocal)
            {
                if (binding.WorkflowInstanceId != workflowInstanceId)
                {
                    if (string.IsNullOrWhiteSpace(correlationId))
                        continue;

                    if (binding.CorrelationId != correlationId)
                        continue;
                }
            }

            var isMatch = await RunInBindingTenantAsync(deliveryTenantId, () => EvaluatePredicateAsync(transportMessage, stimulus, binding with { TenantId = deliveryTenantId }, cancellationToken), cancellationToken);

            if (isMatch)
                matchingBookmarks.Add(binding with { TenantId = deliveryTenantId });
        }

        return matchingBookmarks;
    }

    private bool TryGetDeliveryTenant(string? bindingTenantId, KafkaTransportMessage transportMessage, out string deliveryTenantId)
    {
        deliveryTenantId = bindingTenantId ?? string.Empty;

        if (IsShared(bindingTenantId))
        {
            deliveryTenantId = ReadTenantHeader(transportMessage) ?? Tenant.DefaultTenantId;
            return !IsShared(deliveryTenantId);
        }

        if (string.IsNullOrEmpty(bindingTenantId))
        {
            if (!options.Value.RequireEmptyTenantHeaderForDefaultBindings)
                return true;

            return string.IsNullOrEmpty(ReadTenantHeader(transportMessage));
        }

        var header = ReadTenantHeader(transportMessage);
        if (header is null || header != bindingTenantId)
            return false;

        deliveryTenantId = bindingTenantId;
        return true;
    }

    private string? ReadTenantHeader(KafkaTransportMessage transportMessage)
    {
        var tenantHeaderKey = options.Value.TenantHeaderKey;
        if (!transportMessage.Headers.TryGetValue(tenantHeaderKey, out var tenantHeaderBytes))
            return null;

        return Encoding.UTF8.GetString(tenantHeaderBytes);
    }

    private static bool IsShared(string? tenantId) => tenantId == Tenant.AgnosticTenantId;

    private static bool HasNamedTriggerOverride(IEnumerable<TriggerBinding> boundTriggers, string definitionId, string deliveryTenantId) =>
        boundTriggers.Any(binding =>
            binding.Workflow.Identity.DefinitionId == definitionId
            && !IsShared(binding.TenantId)
            && string.Equals(binding.TenantId ?? string.Empty, deliveryTenantId, StringComparison.Ordinal));

    private async Task<bool> EvaluatePredicateAsync(KafkaTransportMessage transportMessage, MessageReceivedStimulus stimulus, BookmarkBinding? binding, CancellationToken cancellationToken)
    {
        var predicate = stimulus.Predicate;

        if (predicate == null)
            return true;

        if (string.IsNullOrWhiteSpace(predicate.Value as string))
            return true;

        var expressionExecutionContext = await GetExpressionExecutionContextAsync(transportMessage, binding, cancellationToken);

        try
        {
            return await expressionEvaluator.EvaluateAsync<bool>(predicate, expressionExecutionContext);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "An error occurred while evaluating the predicate for stimulus {Stimulus}", stimulus);
            return false;
        }
    }

    private async Task<ExpressionExecutionContext> GetExpressionExecutionContextAsync(KafkaTransportMessage transportMessage, BookmarkBinding? binding, CancellationToken cancellationToken)
    {
        var memory = new MemoryRegister();
        var expressionExecutionContext = new ExpressionExecutionContext(serviceProvider, memory, cancellationToken: cancellationToken);
        var transportMessageVariable = new Variable("transportMessage", transportMessage);
        var messageVariable = new Variable("message", transportMessage.Value);

        transportMessageVariable.Set(expressionExecutionContext, transportMessage);
        messageVariable.Set(expressionExecutionContext, transportMessage.Value);

        if (binding == null)
        {
            return new ExpressionExecutionContext(serviceProvider, memory, cancellationToken: cancellationToken);
        }

        var boundWorkflowInstanceId = binding.WorkflowInstanceId;

        var boundWorkflowInstance = await workflowInstanceStore.FindAsync(boundWorkflowInstanceId, cancellationToken);

        if (boundWorkflowInstance == null)
        {
            logger.LogWarning("Could not find workflow instance with ID {WorkflowInstanceId}", boundWorkflowInstanceId);
            throw new InvalidOperationException($"Could not find workflow instance with ID {boundWorkflowInstanceId}");
        }

        var workflowExecutionContext = await CreateWorkflowExecutionContextAsync(boundWorkflowInstance, cancellationToken);
        var bookmark = workflowExecutionContext.Bookmarks.FirstOrDefault(x => x.Id == binding.BookmarkId) ?? throw new InvalidOperationException($"Could not find bookmark with ID {binding.BookmarkId}");
        var activityInstanceId = bookmark.ActivityInstanceId!;
        var activityExecutionContext = workflowExecutionContext.ActivityExecutionContexts.FirstOrDefault(x => x.Id == activityInstanceId) ?? throw new InvalidOperationException($"Could not find activity execution context with ID {activityInstanceId}");
        var parentExecutionContext = activityExecutionContext.ExpressionExecutionContext;
        expressionExecutionContext.ParentContext = parentExecutionContext;
        await variablePersistenceManager.LoadVariablesAsync(workflowExecutionContext);

        return expressionExecutionContext;
    }

    private string? GetWorkflowInstanceId(KafkaTransportMessage transportMessage)
    {
        var key = options.Value.WorkflowInstanceIdHeaderKey;
        return transportMessage.Headers.TryGetValue(key, out var value) ? Encoding.UTF8.GetString(value) : null;
    }

    private string? GetCorrelationId(KafkaTransportMessage transportMessage)
    {
        return correlationStrategy.GetCorrelationId(transportMessage);
    }

    private async Task<WorkflowExecutionContext> CreateWorkflowExecutionContextAsync(WorkflowInstance workflowInstance, CancellationToken cancellationToken)
    {
        var workflowDefinition = await workflowDefinitionService.FindWorkflowGraphAsync(workflowInstance.DefinitionVersionId, cancellationToken);

        if (workflowDefinition == null)
            throw new InvalidOperationException($"Could not find workflow definition with ID {workflowInstance.DefinitionVersionId}");

        var workflowState = workflowInstance.WorkflowState;
        return await WorkflowExecutionContext.CreateAsync(serviceProvider, workflowDefinition, workflowState, cancellationToken: cancellationToken);
    }

    private async Task RunInBindingTenantAsync(string? boundTenantId, Func<Task> action, CancellationToken cancellationToken) =>
        await RunInBindingTenantAsync(boundTenantId, async () =>
        {
            await action();
            return true;
        }, cancellationToken);

    private async Task<T> RunInBindingTenantAsync<T>(string? boundTenantId, Func<Task<T>> action, CancellationToken cancellationToken)
    {
        var boundId = boundTenantId ?? string.Empty;
        if (boundId == Tenant.AgnosticTenantId)
            boundId = Tenant.DefaultTenantId;

        if (string.Equals(tenantAccessor.TenantId, boundId, StringComparison.Ordinal))
            return await action();

        Tenant tenant;
        if (string.IsNullOrEmpty(boundId))
            tenant = Tenant.Default;
        else
        {
            var tenantFinder = serviceProvider.GetService<ITenantFinder>();
            tenant = tenantFinder != null
                ? await tenantFinder.FindByIdAsync(boundId, cancellationToken) ?? new Tenant { Id = boundId, Name = boundId }
                : new Tenant { Id = boundId, Name = boundId };
        }

        using (tenantAccessor.PushContext(tenant))
            return await action();
    }
}
