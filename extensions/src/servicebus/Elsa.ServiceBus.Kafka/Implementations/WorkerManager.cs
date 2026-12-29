using System.Collections.Concurrent;
using Elsa.Common.Entities;
using Elsa.Common.Multitenancy;
using Elsa.Extensions;
using Elsa.ServiceBus.Kafka.Activities;
using Elsa.ServiceBus.Kafka.Stimuli;
using Elsa.Tenants.Options;
using Elsa.Workflows;
using Elsa.Workflows.Helpers;
using Elsa.Workflows.Management;
using Elsa.Workflows.Runtime.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Open.Linq.AsyncExtensions;

namespace Elsa.ServiceBus.Kafka.Implementations;

public class WorkerManager(IHasher hasher, IServiceScopeFactory scopeFactory) : IWorkerManager
{
    private static readonly string MessageReceivedActivityTypeName = ActivityTypeNameHelper.GenerateTypeName<MessageReceived>();
    private readonly SemaphoreSlim _updateLock = new(1, 1);
    private readonly ConcurrentDictionary<string, byte> _knownTenants = new(StringComparer.Ordinal);
    private CancellationTokenSource _workerLifetime = new();
    private IDictionary<string, IWorker> Workers { get; set; } = new Dictionary<string, IWorker>();

    public async Task UpdateWorkersAsync(CancellationToken cancellationToken = default)
    {
        await _updateLock.WaitAsync(cancellationToken);

        try
        {
            RememberCurrentTenant();
            await using var scope = scopeFactory.CreateAsyncScope();
            var consumerDefinitionEnumerator = scope.ServiceProvider.GetRequiredService<IConsumerDefinitionEnumerator>();
            var consumerDefinitions = await consumerDefinitionEnumerator.EnumerateAsync(cancellationToken).ToList();
            var workers = new Dictionary<string, IWorker>(Workers);
            var workersToRemove = workers.Keys.Except(consumerDefinitions.Select(x => x.Id)).ToList();

            // Remove workers that are no longer needed.
            foreach (var workerToRemove in workersToRemove)
            {
                if (workers.TryGetValue(workerToRemove, out var worker))
                {
                    worker.Stop();
                    workers.Remove(workerToRemove);
                }
            }

            // Add or update workers.
            foreach (var consumerDefinition in consumerDefinitions)
            {
                var existingWorker = workers.GetValueOrDefault(consumerDefinition.Id);

                if (existingWorker == null)
                {
                    // Add a new worker.
                    var worker = await CreateWorkerAsync(scope.ServiceProvider, consumerDefinition, cancellationToken);
                    workers.Add(consumerDefinition.Id, worker);
                }
                else
                {
                    // Compare the existing worker's consumer definition with the new consumer definition using a hash.
                    var existingHash = ComputeHash(existingWorker.ConsumerDefinition);
                    var hash = ComputeHash(consumerDefinition);

                    // If the hash is different, update the worker.
                    if (existingHash != hash)
                    {
                        existingWorker.Stop();
                        var worker = await CreateWorkerAsync(scope.ServiceProvider, consumerDefinition, cancellationToken);
                        workers[consumerDefinition.Id] = worker;
                    }
                }
            }

            // Shared workers use the manager lifetime so a single tenant stopping does not cancel consume.
            var workerLifetime = _workerLifetime.Token;
            foreach (var worker in workers.Values)
                worker.Start(workerLifetime);

            // Update the worker dictionary.
            Workers = workers;
        }
        finally
        {
            _updateLock.Release();
        }
    }

    public async Task BindTriggersAsync(IEnumerable<StoredTrigger> triggers, CancellationToken cancellationToken = default)
    {
        RememberCurrentTenant();

        // Group by stored TenantId so we can set the correct tenant scope when resolving workflow
        // definitions. Without this, FindWorkflowAsync runs with no tenant context and the
        // EF Core tenant filter returns null for every tenant-specific workflow definition.
        // Null and empty triggers are bound as the ambient tenant. Agnostic ('*') triggers stay shared.
        var triggerGroups = triggers.Where(x => x.Name == MessageReceivedActivityTypeName).GroupBy(t => ((Entity)t).TenantId);
        var tenancyEnabled = TenancyEnabled();

        foreach (var group in triggerGroups)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var workflowDefinitionService = scope.ServiceProvider.GetRequiredService<IWorkflowDefinitionService>();
            var tenantAccessor = scope.ServiceProvider.GetService<ITenantAccessor>();
            var ownerId = OwnerTenantId(group.Key, tenantAccessor?.TenantId, tenancyEnabled);

            IDisposable? tenantCtx = null;
            if (!string.IsNullOrEmpty(group.Key) && group.Key != Tenant.AgnosticTenantId && tenantAccessor != null)
                tenantCtx = tenantAccessor.PushContext(new Tenant { Id = group.Key, Name = group.Key });

            try
            {
                foreach (var trigger in group)
                {
                    var workflow = await workflowDefinitionService.FindWorkflowAsync(trigger.WorkflowDefinitionVersionId, cancellationToken);

                    if (workflow == null)
                        continue;

                    var stimulus = trigger.GetPayload<MessageReceivedStimulus>();
                    var consumerDefinitionId = stimulus.ConsumerDefinitionId;
                    var worker = GetWorker(consumerDefinitionId);

                    if (worker == null)
                        continue;

                    RememberTenant(ownerId);
                    var triggerBinding = new TriggerBinding(workflow, trigger.Id, trigger.ActivityId, stimulus, ownerId);
                    worker.BindTrigger(triggerBinding);
                }
            }
            finally
            {
                tenantCtx?.Dispose();
            }
        }
    }

    public Task UnbindTriggersAsync(IEnumerable<StoredTrigger> triggers, CancellationToken cancellationToken = default)
    {
        var triggerList = triggers.Where(x => x.Name == MessageReceivedActivityTypeName).ToList();
        var removedTriggerIds = triggerList.Select(x => x.Id).ToList();

        foreach (var trigger in triggerList)
        {
            var consumerDefinitionId = trigger.GetPayload<MessageReceivedStimulus>().ConsumerDefinitionId;
            var worker = GetWorker(consumerDefinitionId);

            worker?.RemoveTriggers(removedTriggerIds);
        }

        return Task.CompletedTask;
    }

    public Task BindBookmarksAsync(IEnumerable<StoredBookmark> bookmarks, CancellationToken cancellationToken = default)
    {
        var bookmarkList = bookmarks.Where(x => x.Name == MessageReceivedActivityTypeName).ToList();

        if (bookmarkList.Count == 0)
            return Task.CompletedTask;

        RememberCurrentTenant();
        var ambientTenantId = CurrentTenantId();
        var tenancyEnabled = TenancyEnabled();

        // Bind bookmarks to workers. OwnerTenantId uses a stored tenant ID when tenancy is enabled.
        foreach (var bookmark in bookmarkList)
        {
            var stimulus = bookmark.GetPayload<MessageReceivedStimulus>();
            var consumerDefinitionId = stimulus.ConsumerDefinitionId;
            var worker = GetWorker(consumerDefinitionId);

            if (worker == null)
                continue;

            var ownerId = OwnerTenantId(bookmark.TenantId, ambientTenantId, tenancyEnabled);
            RememberTenant(ownerId);
            var bookmarkBinding = new BookmarkBinding(bookmark.WorkflowInstanceId, bookmark.CorrelationId, bookmark.Id, stimulus, ownerId);
            worker.BindBookmark(bookmarkBinding);
        }

        return Task.CompletedTask;
    }

    public Task UnbindBookmarksAsync(IEnumerable<StoredBookmark> bookmarks, CancellationToken cancellationToken = default)
    {
        var bookmarkList = bookmarks.Where(x => x.Name == MessageReceivedActivityTypeName).ToList();
        var removedBookmarkIds = bookmarkList.Select(x => x.Id).ToList();

        foreach (var bookmark in bookmarkList)
        {
            var stimulus = bookmark.GetPayload<MessageReceivedStimulus>();
            var consumerDefinitionId = stimulus.ConsumerDefinitionId;
            var worker = GetWorker(consumerDefinitionId);

            worker?.RemoveBookmarks(removedBookmarkIds);
        }

        return Task.CompletedTask;
    }

    public void StopWorkers()
    {
        _updateLock.Wait();
        try
        {
            var tenantId = CurrentTenantId();
            var othersUseManager = _knownTenants.Keys.Any(id => id != tenantId) || HasBindingsFromOtherTenants(tenantId);

            if (!othersUseManager)
            {
                foreach (var worker in Workers.Values)
                    worker.Stop();
                _knownTenants.TryRemove(tenantId, out _);
                ResetWorkerLifetime();
                return;
            }

            foreach (var worker in Workers.Values)
            {
                var triggerIds = worker.TriggerBindings
                    .Where(pair => BindingBelongsToStoppingTenant(pair.Value.TenantId, tenantId))
                    .Select(pair => pair.Key)
                    .ToList();
                var bookmarkIds = worker.BookmarkBindings
                    .Where(pair => BindingBelongsToStoppingTenant(pair.Value.TenantId, tenantId))
                    .Select(pair => pair.Key)
                    .ToList();

                if (triggerIds.Count > 0)
                    worker.RemoveTriggers(triggerIds);
                if (bookmarkIds.Count > 0)
                    worker.RemoveBookmarks(bookmarkIds);
            }

            _knownTenants.TryRemove(tenantId, out _);
        }
        finally
        {
            _updateLock.Release();
        }
    }

    public IWorker? GetWorker(string consumerDefinitionId)
    {
        return Workers.TryGetValue(consumerDefinitionId, out var worker) ? worker : null;
    }

    internal static string OwnerTenantId(string? storedTenantId, string? ambientTenantId, bool tenancyEnabled = true)
    {
        if (!tenancyEnabled)
            return ambientTenantId ?? string.Empty;

        if (string.IsNullOrEmpty(storedTenantId))
            return ambientTenantId ?? string.Empty;

        return storedTenantId;
    }

    internal static bool IsShared(string? tenantId) => tenantId == Tenant.AgnosticTenantId;

    private void RememberCurrentTenant() => RememberTenant(CurrentTenantId());

    private void RememberTenant(string tenantId)
    {
        if (IsShared(tenantId))
            return;

        _knownTenants[tenantId] = 0;
    }

    private string CurrentTenantId()
    {
        using var scope = scopeFactory.CreateScope();
        return scope.ServiceProvider.GetService<ITenantAccessor>()?.TenantId ?? string.Empty;
    }

    private bool TenancyEnabled()
    {
        using var scope = scopeFactory.CreateScope();
        return scope.ServiceProvider.GetService<IOptions<TenantsOptions>>()?.Value.IsEnabled == true;
    }

    private static bool TenantIdsEqual(string? left, string? right) =>
        string.Equals(left ?? string.Empty, right ?? string.Empty, StringComparison.Ordinal);

    private static bool BindingBelongsToStoppingTenant(string? bindingTenantId, string stoppingTenantId)
    {
        if (IsShared(stoppingTenantId))
            return IsShared(bindingTenantId);

        return !IsShared(bindingTenantId) && TenantIdsEqual(bindingTenantId, stoppingTenantId);
    }

    private bool HasBindingsFromOtherTenants(string tenantId) =>
        Workers.Values.Any(worker =>
            worker.TriggerBindings.Values.Any(binding => !IsShared(binding.TenantId) && !TenantIdsEqual(binding.TenantId, tenantId)) ||
            worker.BookmarkBindings.Values.Any(binding => !IsShared(binding.TenantId) && !TenantIdsEqual(binding.TenantId, tenantId)));

    private void ResetWorkerLifetime()
    {
        var previous = _workerLifetime;
        _workerLifetime = new CancellationTokenSource();
        previous.Cancel();
        previous.Dispose();
    }

    private async Task<IWorker> CreateWorkerAsync(IServiceProvider serviceProvider, ConsumerDefinition consumerDefinition, CancellationToken cancellationToken)
    {
        var factoryType = consumerDefinition.FactoryType;

        if (factoryType == null!)
            throw new InvalidOperationException("Worker factory type not specified.");

        var consumerFactory = ActivatorUtilities.GetServiceOrCreateInstance(serviceProvider, factoryType) as IConsumerFactory;

        if (consumerFactory == null)
            throw new InvalidOperationException($"Worker factory of type '{factoryType}' not found.");

        var schemaRegistryDefinition = await GetSchemaRegistryDefinitionAsync(serviceProvider, consumerDefinition.SchemaRegistryId, cancellationToken);
        var createConsumerContext = new CreateConsumerContext(consumerDefinition, schemaRegistryDefinition);
        var consumerProxy = consumerFactory.CreateConsumer(createConsumerContext);
        var wrappedConsumer = consumerProxy.Consumer;
        var wrappedConsumerType = wrappedConsumer.GetType();
        var keyType = wrappedConsumerType.GetGenericArguments()[0];
        var valueType = wrappedConsumerType.GetGenericArguments()[1];
        var workerType = typeof(Worker<,>).MakeGenericType(keyType, valueType);
        var workerContext = new WorkerContext(serviceProvider.GetRequiredService<IServiceScopeFactory>(), consumerDefinition, consumerProxy.ValueTransformer);
        var worker = (IWorker)ActivatorUtilities.CreateInstance(serviceProvider, workerType, workerContext, consumerProxy.Consumer);
        return worker;
    }

    private string ComputeHash(ConsumerDefinition consumerDefinition)
    {
        return hasher.Hash(consumerDefinition);
    }

    private async Task<SchemaRegistryDefinition?> GetSchemaRegistryDefinitionAsync(IServiceProvider serviceProvider, string? id, CancellationToken cancellationToken = default)
    {
        if (id == null)
            return null;

        var schemaRegistryDefinitionEnumerator = serviceProvider.GetRequiredService<ISchemaRegistryDefinitionEnumerator>();
        var schemaRegistryDefinitions = await schemaRegistryDefinitionEnumerator.EnumerateAsync(cancellationToken).ToList();
        return schemaRegistryDefinitions.FirstOrDefault(x => x.Id == id);
    }
}
