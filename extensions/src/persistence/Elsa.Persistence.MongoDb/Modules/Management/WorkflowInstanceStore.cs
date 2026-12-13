using System.Diagnostics.CodeAnalysis;
using Elsa.Common.Models;
using Elsa.Extensions;
using Elsa.Persistence.MongoDb.Common;
using Elsa.Persistence.MongoDb.Helpers;
using Elsa.Workflows;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Exceptions;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Models;
using JetBrains.Annotations;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Open.Linq.AsyncExtensions;

namespace Elsa.Persistence.MongoDb.Modules.Management;

/// <summary>
/// A MongoDb implementation of <see cref="IWorkflowInstanceStore"/>.
/// </summary>
[UsedImplicitly]
public class MongoWorkflowInstanceStore(MongoDbStore<WorkflowInstance> mongoDbStore, ILogger<MongoWorkflowInstanceStore> logger) : IWorkflowInstanceStore
{
    /// <inheritdoc />
    public async ValueTask<WorkflowInstance?> FindAsync(WorkflowInstanceFilter filter, CancellationToken cancellationToken = default)
    {
        return (await mongoDbStore.FindManyAsync(query => Filter(query, filter), filter.TenantAgnostic, cancellationToken).ToList()).Select(InjectRowTenant).FirstOrDefault();
    }

    private static WorkflowInstance InjectRowTenant(WorkflowInstance instance)
    {
        // States persisted before WorkflowState.TenantId existed deserialize without one; the document is the owner of record.
        // Only a concrete row tenant is injected; the default tenant ("") adds nothing and would
        // change the serialized state, breaking admission fingerprints recorded at creation.
        if (instance.WorkflowState != null && !string.IsNullOrEmpty(instance.TenantId))
            instance.WorkflowState.TenantId ??= instance.TenantId;
        return instance;
    }

    /// <inheritdoc />
    public async ValueTask<Page<WorkflowInstance>> FindManyAsync(WorkflowInstanceFilter filter, PageArgs pageArgs, CancellationToken cancellationToken = default)
    {
        var count = await mongoDbStore.CountAsync(query => Filter(query, filter), filter.TenantAgnostic, cancellationToken);
        var documents = (await mongoDbStore.FindManyAsync(query => Paginate(Filter(query, filter), pageArgs), filter.TenantAgnostic, cancellationToken).ToList()).Select(InjectRowTenant).ToList();
        return Page.Of(documents, count);
    }

    /// <inheritdoc />
    public async ValueTask<Page<WorkflowInstance>> FindManyAsync<TOrderBy>(WorkflowInstanceFilter filter, PageArgs pageArgs, WorkflowInstanceOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        var count = await mongoDbStore.CountAsync(query => Filter(query, filter), filter.TenantAgnostic, cancellationToken);
        var documents = (await mongoDbStore.FindManyAsync(query => OrderAndPaginate(Filter(query, filter), order, pageArgs), filter.TenantAgnostic, cancellationToken).ToList()).Select(InjectRowTenant).ToList();
        return Page.Of(documents, count);
    }

    /// <inheritdoc />
    public async ValueTask<IEnumerable<WorkflowInstance>> FindManyAsync(WorkflowInstanceFilter filter, CancellationToken cancellationToken = default)
    {
        return (await mongoDbStore.FindManyAsync(query => Filter(query, filter), filter.TenantAgnostic, cancellationToken).ToList()).Select(InjectRowTenant).AsEnumerable();
    }

    /// <inheritdoc />
    public async ValueTask<IEnumerable<WorkflowInstance>> FindManyAsync<TOrderBy>(WorkflowInstanceFilter filter, WorkflowInstanceOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        return (await mongoDbStore.FindManyAsync(query => Order(Filter(query, filter), order), filter.TenantAgnostic, cancellationToken).ToList()).Select(InjectRowTenant).AsEnumerable();
    }

    /// <inheritdoc />
    public async ValueTask<long> CountAsync(WorkflowInstanceFilter filter, CancellationToken cancellationToken = default)
    {
        return await mongoDbStore.CountAsync(queryable => Filter(queryable, filter), filter.TenantAgnostic, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<Page<WorkflowInstanceSummary>> SummarizeManyAsync(WorkflowInstanceFilter filter, PageArgs pageArgs, CancellationToken cancellationToken = default)
    {
        var count = await mongoDbStore.CountAsync(query => Filter(query, filter), filter.TenantAgnostic, cancellationToken);
        var documents = await mongoDbStore.FindManyAsync<WorkflowInstanceSummary>(query => Paginate(Filter(query, filter), pageArgs), ExpressionHelpers.WorkflowInstanceSummary, filter.TenantAgnostic, cancellationToken).ToList();
        return Page.Of(documents, count);
    }

    /// <inheritdoc />
    public async ValueTask<Page<WorkflowInstanceSummary>> SummarizeManyAsync<TOrderBy>(WorkflowInstanceFilter filter, PageArgs pageArgs, WorkflowInstanceOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        var count = await mongoDbStore.CountAsync(query => Filter(query, filter), filter.TenantAgnostic, cancellationToken);
        var documents = await mongoDbStore.FindManyAsync(query => OrderAndPaginate(Filter(query, filter), order, pageArgs), ExpressionHelpers.WorkflowInstanceSummary, filter.TenantAgnostic, cancellationToken).ToList();
        return Page.Of(documents, count);
    }

    /// <inheritdoc />
    public async ValueTask<IEnumerable<WorkflowInstanceSummary>> SummarizeManyAsync(WorkflowInstanceFilter filter, CancellationToken cancellationToken = default)
    {
        return await mongoDbStore.FindManyAsync(query => Filter(query, filter), ExpressionHelpers.WorkflowInstanceSummary, filter.TenantAgnostic, cancellationToken).ToList().AsEnumerable();
    }

    /// <inheritdoc />
    public async ValueTask<IEnumerable<WorkflowInstanceSummary>> SummarizeManyAsync<TOrderBy>(WorkflowInstanceFilter filter, WorkflowInstanceOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        return await mongoDbStore.FindManyAsync(query => Order(Filter(query, filter), order), ExpressionHelpers.WorkflowInstanceSummary, filter.TenantAgnostic, cancellationToken).ToList().AsEnumerable();
    }

    /// <inheritdoc />
    public async ValueTask<IEnumerable<string>> FindManyIdsAsync(WorkflowInstanceFilter filter, CancellationToken cancellationToken = default)
    {
        var documents = await mongoDbStore.FindManyAsync(query => Filter(query, filter), ExpressionHelpers.WorkflowInstanceId, filter.TenantAgnostic, cancellationToken).ToList().AsEnumerable();
        return documents.Select(x => x.Id).ToList();
    }

    /// <inheritdoc />
    public async ValueTask<Page<string>> FindManyIdsAsync(WorkflowInstanceFilter filter, PageArgs pageArgs, CancellationToken cancellationToken = default)
    {
        var count = await mongoDbStore.CountAsync(query => Filter(query, filter), filter.TenantAgnostic, cancellationToken);
        var documents = await mongoDbStore.FindManyAsync(query => Paginate(Filter(query, filter), pageArgs), ExpressionHelpers.WorkflowInstanceId, filter.TenantAgnostic, cancellationToken).ToList();
        var ids = documents.Select(x => x.Id).ToList();
        return Page.Of(ids, count);
    }

    /// <inheritdoc />
    public async ValueTask<Page<string>> FindManyIdsAsync<TOrderBy>(WorkflowInstanceFilter filter, PageArgs pageArgs, WorkflowInstanceOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        var count = await mongoDbStore.CountAsync(query => Filter(query, filter), filter.TenantAgnostic, cancellationToken);
        var documents = await mongoDbStore.FindManyAsync(query => OrderAndPaginate(Filter(query, filter), order, pageArgs), ExpressionHelpers.WorkflowInstanceId, filter.TenantAgnostic, cancellationToken).ToList();
        var ids = documents.Select(x => x.Id).ToList();
        return Page.Of(ids, count);
    }

    /// <inheritdoc />
    public async ValueTask<long> DeleteAsync(WorkflowInstanceFilter filter, CancellationToken cancellationToken = default)
    {
        return await mongoDbStore.DeleteWhereAsync<string>(query => Filter(query, filter), x => x.Id, cancellationToken);
    }

    public async Task UpdateUpdatedTimestampAsync(string workflowInstanceId, DateTimeOffset value, CancellationToken cancellationToken = default)
    {
        var props = new Dictionary<string, object>
        {
            [nameof(WorkflowInstance.UpdatedAt)] = value
        };

        var updated = await mongoDbStore.UpdatePartialAsync(workflowInstanceId, props, throwIfNotFound: false, cancellationToken: cancellationToken);
        
        if (!updated) 
            logger.LogDebug("Failed to update the 'UpdatedAt' timestamp for workflow instance with ID '{WorkflowInstanceId}'. This means this workflow does not yet exist in the DB.", workflowInstanceId);
    }

    /// <inheritdoc />
    /// <remarks>
    /// <paramref name="allowFinishedCancelled"/> is unused: drain no longer promotes Finished/Cancelled (#8419).
    /// The parameter remains so the 3.8.4 signature stays binary-compatible.
    /// </remarks>
    public async ValueTask<bool> TryMarkInterruptedAsync(string workflowInstanceId, CancellationToken cancellationToken = default, bool allowFinishedCancelled = false)
    {
        // Refuse every Finished row (#8419). allowFinishedCancelled is ignored.
        // Single filtered update; tenant scope is applied by MongoDbStore (#228).
        var idFilter = Builders<WorkflowInstance>.Filter.Eq(x => x.Id, workflowInstanceId);
        var notFinished = Builders<WorkflowInstance>.Filter.Ne(x => x.Status, WorkflowStatus.Finished);
        var filter = Builders<WorkflowInstance>.Filter.And(idFilter, notFinished);
        var update = Builders<WorkflowInstance>.Update
            .Set(x => x.Status, WorkflowStatus.Running)
            .Set(x => x.SubStatus, WorkflowSubStatus.Interrupted)
            .Set(x => x.IsExecuting, false);

        var result = await mongoDbStore.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.MatchedCount > 0;
    }

    /// <inheritdoc />
    public async ValueTask<bool> TryTransitionSubStatusAsync(
        string workflowInstanceId,
        WorkflowSubStatus expected,
        DateTimeOffset? expectedUpdatedAt,
        WorkflowSubStatus next,
        DateTimeOffset stampedAt,
        CancellationToken cancellationToken = default)
    {
        if (!expected.IsPermittedSubStatusTransition(next))
            return false;

        var filters = new List<FilterDefinition<WorkflowInstance>>
        {
            Builders<WorkflowInstance>.Filter.Eq(x => x.Id, workflowInstanceId),
            Builders<WorkflowInstance>.Filter.Eq(x => x.Status, WorkflowStatus.Running),
            Builders<WorkflowInstance>.Filter.Eq(x => x.SubStatus, expected)
        };

        if (expectedUpdatedAt is { } expectedStamp)
            filters.Add(Builders<WorkflowInstance>.Filter.Eq(x => x.UpdatedAt, expectedStamp));

        if (next == WorkflowSubStatus.Cancelling)
        {
            filters.Add(Builders<WorkflowInstance>.Filter.Eq(x => x.IsExecuting, false));
            filters.Add(Builders<WorkflowInstance>.Filter.Ne(x => x.SubStatus, WorkflowSubStatus.Executing));
        }

        var filter = Builders<WorkflowInstance>.Filter.And(filters);
        var update = Builders<WorkflowInstance>.Update
            .Set(x => x.SubStatus, next)
            .Set(x => x.UpdatedAt, stampedAt);

        var result = await mongoDbStore.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.MatchedCount > 0;
    }

    /// <inheritdoc />
    public async ValueTask SaveAsync(WorkflowInstance instance, CancellationToken cancellationToken = default)
    {
        await mongoDbStore.SaveAsync(instance, cancellationToken);
    }

    public async ValueTask AddAsync(WorkflowInstance instance, CancellationToken cancellationToken = default)
    {
        try
        {
            await mongoDbStore.AddAsync(instance, cancellationToken);
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            throw new WorkflowInstanceAlreadyExistsException(instance.Id, ex);
        }
    }

    public async ValueTask UpdateAsync(WorkflowInstance instance, CancellationToken cancellationToken = default)
    {
        await mongoDbStore.SaveAsync(instance, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask SaveManyAsync(IEnumerable<WorkflowInstance> instances, CancellationToken cancellationToken = default)
    {
        await mongoDbStore.SaveManyAsync(instances.Select(i => i), cancellationToken);
    }

    [RequiresUnreferencedCode("Calls Elsa.Workflows.Management.Filters.WorkflowInstanceFilter.Apply(IQueryable<WorkflowInstance>)")]
    private IQueryable<WorkflowInstance> Filter(IQueryable<WorkflowInstance> queryable, WorkflowInstanceFilter filter)
    {
        return filter.Apply(queryable.Select(i => i));
    }

    private IQueryable<WorkflowInstance> Order<TOrderBy>(IQueryable<WorkflowInstance> queryable, WorkflowInstanceOrder<TOrderBy> order)
    {
        return queryable.OrderBy(order);
    }

    private IQueryable<WorkflowInstance> Paginate(IQueryable<WorkflowInstance> queryable, PageArgs pageArgs)
    {
        return queryable.Paginate(pageArgs);
    }

    private IQueryable<WorkflowInstance> OrderAndPaginate<TOrderBy>(IQueryable<WorkflowInstance> queryable, WorkflowInstanceOrder<TOrderBy> order, PageArgs pageArgs)
    {
        return queryable.OrderBy(order).Paginate(pageArgs);
    }
}
