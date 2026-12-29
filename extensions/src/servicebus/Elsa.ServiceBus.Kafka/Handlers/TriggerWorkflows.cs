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
using Elsa.Workflows.Runtime.Filters;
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

    private async Task InvokeTriggersAsync(IEnumerable<MatchedTrigger> matchingTriggers, KafkaTransportMessage transportMessage, CancellationToken cancellationToken)
    {
        var input = new Dictionary<string, object> { [MessageReceived.InputKey] = transportMessage };

        foreach (var match in matchingTriggers)
        {
            var invokeTriggerRequest = new InvokeTriggerRequest
            {
                Workflow = match.Binding.Workflow,
                ActivityId = match.Binding.TriggerActivityId,
                CorrelationId = GetCorrelationId(transportMessage),
                Input = input,
                Properties = new Dictionary<string, object> { [MessageReceived.InputKey] = transportMessage }
            };

            await RunInTenantAsync(match.Tenant, () => triggerInvoker.InvokeAsync(invokeTriggerRequest, cancellationToken));
        }
    }

    private async Task InvokeBookmarksAsync(IEnumerable<MatchedBookmark> matchingBookmarks, KafkaTransportMessage transportMessage, CancellationToken cancellationToken)
    {
        var input = new Dictionary<string, object> { [MessageReceived.InputKey] = transportMessage };

        var properties = new Dictionary<string, object> { [MessageReceived.InputKey] = transportMessage };

        foreach (var match in matchingBookmarks)
        {
            var bookmarkQueueItem = new NewBookmarkQueueItem
            {
                WorkflowInstanceId = match.Binding.WorkflowInstanceId,
                BookmarkId = match.Binding.BookmarkId,
                Options = new ResumeBookmarkOptions { Input = input, Properties = properties },
                ActivityTypeName = MessageReceivedActivityTypeName
            };

            await RunInTenantAsync(match.Tenant, () => bookmarkQueue.EnqueueAsync(bookmarkQueueItem, cancellationToken));
        }
    }

    private async Task<IEnumerable<MatchedTrigger>> GetMatchingTriggerBindingsAsync(IEnumerable<TriggerBinding> boundTriggers, string consumerDefinitionId, KafkaTransportMessage transportMessage, CancellationToken cancellationToken)
    {
        var matchingTriggers = new List<MatchedTrigger>();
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

            var deliveryTenant = await TryResolveDeliveryTenantAsync(binding.TenantId, transportMessage, cancellationToken);
            if (deliveryTenant == null)
                continue;

            if (IsShared(binding.TenantId) && !await SharedTriggerIsVisibleAsync(binding.TriggerId, deliveryTenant, cancellationToken))
                continue;

            if (!string.IsNullOrWhiteSpace(stimulus.SchemaFullName))
            {
                if (transportMessage.SchemaFullName != stimulus.SchemaFullName)
                    continue;
            }

            var isMatch = await RunInTenantAsync(deliveryTenant, () => EvaluatePredicateAsync(transportMessage, stimulus, null, cancellationToken));

            if (isMatch)
                matchingTriggers.Add(new MatchedTrigger(binding with { TenantId = deliveryTenant.Id }, deliveryTenant));
        }

        return matchingTriggers;
    }

    private async Task<IEnumerable<MatchedBookmark>> GetMatchingBookmarkBindingsAsync(IEnumerable<BookmarkBinding> boundBookmarks, string consumerDefinitionId, KafkaTransportMessage transportMessage, CancellationToken cancellationToken)
    {
        var matchingBookmarks = new List<MatchedBookmark>();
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

            var deliveryTenant = await TryResolveDeliveryTenantAsync(binding.TenantId, transportMessage, cancellationToken);
            if (deliveryTenant == null)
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

            var delivered = binding with { TenantId = deliveryTenant.Id };
            var isMatch = await RunInTenantAsync(deliveryTenant, () => EvaluatePredicateAsync(transportMessage, stimulus, delivered, cancellationToken));

            if (isMatch)
                matchingBookmarks.Add(new MatchedBookmark(delivered, deliveryTenant));
        }

        return matchingBookmarks;
    }

    private async Task<Tenant?> TryResolveDeliveryTenantAsync(string? bindingTenantId, KafkaTransportMessage transportMessage, CancellationToken cancellationToken)
    {
        if (IsShared(bindingTenantId))
        {
            var id = ReadTenantHeader(transportMessage) ?? Tenant.DefaultTenantId;
            if (IsShared(id))
                return null;

            var tenantService = serviceProvider.GetService<ITenantService>();
            if (tenantService == null)
                return null;

            return await tenantService.FindAsync(id, cancellationToken);
        }

        if (string.IsNullOrEmpty(bindingTenantId))
        {
            if (options.Value.RequireEmptyTenantHeaderForDefaultBindings && !string.IsNullOrEmpty(ReadTenantHeader(transportMessage)))
                return null;

            return Tenant.Default;
        }

        var header = ReadTenantHeader(transportMessage);
        if (header is null || header != bindingTenantId)
            return null;

        return await ResolveNamedTenantAsync(bindingTenantId, cancellationToken);
    }

    private string? ReadTenantHeader(KafkaTransportMessage transportMessage)
    {
        var tenantHeaderKey = options.Value.TenantHeaderKey;
        if (!transportMessage.Headers.TryGetValue(tenantHeaderKey, out var tenantHeaderBytes))
            return null;

        return Encoding.UTF8.GetString(tenantHeaderBytes);
    }

    private static bool IsShared(string? tenantId) => tenantId == Tenant.AgnosticTenantId;

    private async Task<bool> SharedTriggerIsVisibleAsync(string triggerId, Tenant deliveryTenant, CancellationToken cancellationToken)
    {
        var store = serviceProvider.GetService<ITriggerStore>();
        if (store == null)
            return true;

        using (tenantAccessor.PushContext(deliveryTenant))
        {
            var found = await store.FindAsync(new TriggerFilter { Id = triggerId }, cancellationToken);
            return found != null;
        }
    }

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

    private async Task<Tenant> ResolveNamedTenantAsync(string boundId, CancellationToken cancellationToken)
    {
        if (string.Equals(tenantAccessor.TenantId, boundId, StringComparison.Ordinal) && tenantAccessor.Tenant != null)
            return tenantAccessor.Tenant;

        var tenantFinder = serviceProvider.GetService<ITenantFinder>();
        if (tenantFinder != null)
            return await tenantFinder.FindByIdAsync(boundId, cancellationToken) ?? new Tenant { Id = boundId, Name = boundId };

        return new Tenant { Id = boundId, Name = boundId };
    }

    private async Task RunInTenantAsync(Tenant tenant, Func<Task> action) =>
        await RunInTenantAsync(tenant, async () =>
        {
            await action();
            return true;
        });

    private async Task<T> RunInTenantAsync<T>(Tenant tenant, Func<Task<T>> action)
    {
        var boundId = tenant.Id ?? string.Empty;
        if (string.Equals(tenantAccessor.TenantId, boundId, StringComparison.Ordinal))
            return await action();

        using (tenantAccessor.PushContext(tenant))
            return await action();
    }

    private readonly record struct MatchedTrigger(TriggerBinding Binding, Tenant Tenant);

    private readonly record struct MatchedBookmark(BookmarkBinding Binding, Tenant Tenant);
}
