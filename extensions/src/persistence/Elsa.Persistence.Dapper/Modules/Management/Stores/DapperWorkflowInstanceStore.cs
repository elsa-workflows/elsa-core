using System.Diagnostics.CodeAnalysis;
using Elsa.Common.Entities;
using Elsa.Common.Models;
using Elsa.Common.Multitenancy;
using Elsa.Persistence.Dapper.Extensions;
using Elsa.Persistence.Dapper.Models;
using Elsa.Persistence.Dapper.Modules.Management.Records;
using Elsa.Persistence.Dapper.Services;
using Elsa.Extensions;
using Elsa.Workflows;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Exceptions;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Models;
using JetBrains.Annotations;

namespace Elsa.Persistence.Dapper.Modules.Management.Stores;

/// <summary>
/// Provides a Dapper implementation of <see cref="IWorkflowInstanceStore"/>.
/// </summary>
[UsedImplicitly]
internal class DapperWorkflowInstanceStore(Store<WorkflowInstanceRecord> store, IWorkflowStateSerializer workflowStateSerializer)
    : IWorkflowInstanceStore
{
    /// <inheritdoc />
    [RequiresUnreferencedCode("Calls Elsa.Persistence.Dapper.Modules.Management.Stores.DapperWorkflowInstanceStore.MapAsync(WorkflowInstanceRecord)")]
    public async ValueTask<WorkflowInstance?> FindAsync(WorkflowInstanceFilter filter, CancellationToken cancellationToken = default)
    {
        var record = await store.FindAsync(q => ApplyFilter(q, filter), filter.TenantAgnostic, cancellationToken);
        return record == null ? null : Map(record);
    }

    /// <inheritdoc />
    [RequiresUnreferencedCode("Calls Elsa.Persistence.Dapper.Modules.Management.Stores.DapperWorkflowInstanceStore.FindManyAsync<TOrderBy>(WorkflowInstanceFilter, PageArgs, WorkflowInstanceOrder<TOrderBy>, CancellationToken)")]
    public async ValueTask<Page<WorkflowInstance>> FindManyAsync(WorkflowInstanceFilter filter, PageArgs pageArgs, CancellationToken cancellationToken = default)
    {
        return await FindManyAsync(
            filter,
            pageArgs,
            new WorkflowInstanceOrder<DateTimeOffset>(x => x.CreatedAt, OrderDirection.Ascending),
            cancellationToken);
    }

    /// <inheritdoc />
    [RequiresUnreferencedCode("Calls Elsa.Persistence.Dapper.Modules.Management.Stores.DapperWorkflowInstanceStore.MapAsync(Page<WorkflowInstanceRecord>)")]
    public async ValueTask<Page<WorkflowInstance>> FindManyAsync<TOrderBy>(WorkflowInstanceFilter filter, PageArgs pageArgs, WorkflowInstanceOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        var page = await store.FindManyAsync(q => ApplyFilter(q, filter), pageArgs, order.KeySelector.GetPropertyName(), order.Direction, filter.TenantAgnostic, cancellationToken);
        return Map(page);
    }

    /// <inheritdoc />
    [RequiresUnreferencedCode("Calls Elsa.Persistence.Dapper.Modules.Management.Stores.DapperWorkflowInstanceStore.MapAsync(IEnumerable<WorkflowInstanceRecord>)")]
    public async ValueTask<IEnumerable<WorkflowInstance>> FindManyAsync(WorkflowInstanceFilter filter, CancellationToken cancellationToken = default)
    {
        var records = await store.FindManyAsync(q => ApplyFilter(q, filter), filter.TenantAgnostic, cancellationToken);
        return Map(records).ToList();
    }

    /// <inheritdoc />
    [RequiresUnreferencedCode("Calls Elsa.Persistence.Dapper.Modules.Management.Stores.DapperWorkflowInstanceStore.MapAsync(IEnumerable<WorkflowInstanceRecord>)")]
    public async ValueTask<IEnumerable<WorkflowInstance>> FindManyAsync<TOrderBy>(WorkflowInstanceFilter filter, WorkflowInstanceOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        var records = await store.FindManyAsync(q => ApplyFilter(q, filter), order.KeySelector.GetPropertyName(), order.Direction, filter.TenantAgnostic, cancellationToken);
        return Map(records).ToList();
    }

    /// <inheritdoc />
    public async ValueTask<long> CountAsync(WorkflowInstanceFilter filter, CancellationToken cancellationToken = default)
    {
        return await store.CountAsync(query => ApplyFilter(query, filter), filter.TenantAgnostic, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<Page<WorkflowInstanceSummary>> SummarizeManyAsync(WorkflowInstanceFilter filter, PageArgs pageArgs, CancellationToken cancellationToken = default)
    {
        return await SummarizeManyAsync(
            filter,
            pageArgs,
            new WorkflowInstanceOrder<DateTimeOffset>(x => x.CreatedAt, OrderDirection.Ascending),
            cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<Page<WorkflowInstanceSummary>> SummarizeManyAsync<TOrderBy>(WorkflowInstanceFilter filter, PageArgs pageArgs, WorkflowInstanceOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        return await store.FindManyAsync<WorkflowInstanceSummary>(q => ApplyFilter(q, filter), pageArgs, order.KeySelector.GetPropertyName(), order.Direction, filter.TenantAgnostic, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<IEnumerable<WorkflowInstanceSummary>> SummarizeManyAsync(WorkflowInstanceFilter filter, CancellationToken cancellationToken = default)
    {
        return await SummarizeManyAsync(filter, new WorkflowInstanceOrder<DateTimeOffset>(x => x.CreatedAt, OrderDirection.Ascending), cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<IEnumerable<WorkflowInstanceSummary>> SummarizeManyAsync<TOrder>(WorkflowInstanceFilter filter, WorkflowInstanceOrder<TOrder> order, CancellationToken cancellationToken = default)
    {
        return await store.FindManyAsync<WorkflowInstanceSummary>(q => ApplyFilter(q, filter), order.KeySelector.GetPropertyName(), order.Direction, filter.TenantAgnostic, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<IEnumerable<string>> FindManyIdsAsync(WorkflowInstanceFilter filter, CancellationToken cancellationToken = default)
    {
        var items = await store.FindManyAsync<WorkflowInstanceId>(q => ApplyFilter(q, filter), filter.TenantAgnostic, cancellationToken);
        return items.Select(x => x.Id).ToList();
    }

    /// <inheritdoc />
    public async ValueTask<Page<string>> FindManyIdsAsync(WorkflowInstanceFilter filter, PageArgs pageArgs, CancellationToken cancellationToken = default)
    {
        return await FindManyIdsAsync(
            filter,
            pageArgs,
            new WorkflowInstanceOrder<DateTimeOffset>(x => x.CreatedAt, OrderDirection.Ascending),
            cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<Page<string>> FindManyIdsAsync<TOrderBy>(WorkflowInstanceFilter filter, PageArgs pageArgs, WorkflowInstanceOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        var page = await store.FindManyAsync<WorkflowInstanceId>(q => ApplyFilter(q, filter), pageArgs, order.KeySelector.GetPropertyName(), order.Direction, filter.TenantAgnostic, cancellationToken);
        var ids = page.Items.Select(x => x.Id).ToList();
        return Page.Of(ids, page.TotalCount);
    }

    /// <inheritdoc />
    [RequiresUnreferencedCode("Calls Elsa.Workflows.Contracts.IWorkflowStateSerializer.DeserializeAsync(String, CancellationToken)")]
    public async ValueTask SaveAsync(WorkflowInstance instance, CancellationToken cancellationToken = default)
    {
        var record = Map(instance);
        await store.SaveAsync(record, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask AddAsync(WorkflowInstance instance, CancellationToken cancellationToken = default)
    {
        var record = Map(instance);
        try
        {
            await store.AddAsync(record, cancellationToken);
        }
        catch (System.Data.Common.DbException ex) when (DapperExceptionClassifier.IsDuplicateKey(ex))
        {
            throw new WorkflowInstanceAlreadyExistsException(instance.Id, ex);
        }
    }

    /// <inheritdoc />
    public async ValueTask UpdateAsync(WorkflowInstance instance, CancellationToken cancellationToken = default)
    {
        var record = Map(instance);
        await store.UpdateAsync(record, cancellationToken);
    }

    /// <inheritdoc />
    [RequiresUnreferencedCode("Calls Elsa.Workflows.Contracts.IWorkflowStateSerializer.DeserializeAsync(String, CancellationToken)")]
    public async ValueTask SaveManyAsync(IEnumerable<WorkflowInstance> instances, CancellationToken cancellationToken = default)
    {
        var records = Map(instances);
        await store.SaveManyAsync(records, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<long> DeleteAsync(WorkflowInstanceFilter filter, CancellationToken cancellationToken = default)
    {
        return await store.DeleteAsync(q => ApplyFilter(q, filter), cancellationToken);
    }

    public async Task UpdateUpdatedTimestampAsync(string workflowInstanceId, DateTimeOffset value, CancellationToken cancellationToken = default)
    {
        var record = new WorkflowInstanceRecord
        {
            Id = workflowInstanceId,
            UpdatedAt = value
        };
        var updated = await store.UpdateAsync(record, [x => x.UpdatedAt], q => q.Is(nameof(WorkflowInstanceRecord.Id), workflowInstanceId), cancellationToken);

        if (updated > 0)
            return;

        // A negative count (SQL Server NOCOUNT ON) does not say whether the row matched. Unless it is a "*" row,
        // the store's own update writes it and checks its tenant, as before.
        if (updated < 0 && !await store.AnyAsync(q =>
            {
                q.Is(nameof(WorkflowInstanceRecord.Id), workflowInstanceId);
                q.Is(nameof(WorkflowInstanceRecord.TenantId), Tenant.AgnosticTenantId);
            }, cancellationToken))
        {
            await store.UpdateAsync(record, [x => x.UpdatedAt], cancellationToken);
            return;
        }

        // Not a row of the current tenant. Write it as tenant-agnostic, so a "*" row keeps its tenant;
        // a row of another tenant still throws, and a missing row is a no-op.
        record.TenantId = Tenant.AgnosticTenantId;
        await store.UpdateAsync(record, [x => x.UpdatedAt], cancellationToken);
    }

    /// <inheritdoc />
    /// <remarks>
    /// <paramref name="allowFinishedCancelled"/> is unused: drain no longer promotes Finished/Cancelled (#8419).
    /// The parameter remains so the 3.8.4 signature stays binary-compatible.
    /// </remarks>
    public async ValueTask<bool> TryMarkInterruptedAsync(string workflowInstanceId, CancellationToken cancellationToken = default, bool allowFinishedCancelled = false)
    {
        var record = new WorkflowInstanceRecord
        {
            Id = workflowInstanceId,
            Status = WorkflowStatus.Running.ToString(),
            SubStatus = WorkflowSubStatus.Interrupted.ToString(),
            IsExecuting = false
        };

        var updated = await store.UpdateAsync(
            record,
            [x => x.Status, x => x.SubStatus, x => x.IsExecuting],
            q =>
            {
                q.Is(nameof(WorkflowInstanceRecord.Id), workflowInstanceId);
                // Refuse every Finished row (#8419). Distinct param names avoid colliding
                // with SET Status = Running.
                q.Parameters.Add("@FinishedStatus", WorkflowStatus.Finished.ToString());
                q.Sql.AppendLine($"and not {q.Dialect.QuoteIdentifier("Status")} = @FinishedStatus");
            },
            cancellationToken);

        return updated > 0;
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

        var record = new WorkflowInstanceRecord
        {
            Id = workflowInstanceId,
            SubStatus = next.ToString(),
            UpdatedAt = stampedAt
        };

        var updated = await store.UpdateAsync(
            record,
            [x => x.SubStatus, x => x.UpdatedAt],
            q =>
            {
                q.Is(nameof(WorkflowInstanceRecord.Id), workflowInstanceId);
                q.Is(nameof(WorkflowInstanceRecord.Status), WorkflowStatus.Running.ToString());
                // SET already binds @SubStatus and @UpdatedAt. Keep the predicate parameters distinct.
                q.Parameters.Add("@ExpectedSubStatus", expected.ToString());
                var subStatus = q.Dialect.QuoteIdentifier(nameof(WorkflowInstanceRecord.SubStatus));
                q.Sql.AppendLine($"and {subStatus} = @ExpectedSubStatus");

                if (expectedUpdatedAt is { } expectedStamp)
                {
                    q.Parameters.Add("@ExpectedUpdatedAt", expectedStamp);
                    var updatedAt = q.Dialect.QuoteIdentifier(nameof(WorkflowInstanceRecord.UpdatedAt));
                    q.Sql.AppendLine($"and {updatedAt} = @ExpectedUpdatedAt");
                }

                if (next == WorkflowSubStatus.Cancelling)
                {
                    q.Is(nameof(WorkflowInstanceRecord.IsExecuting), false);
                    q.Parameters.Add("@ExecutingSubStatus", WorkflowSubStatus.Executing.ToString());
                    q.Sql.AppendLine($"and not {subStatus} = @ExecutingSubStatus");
                }
            },
            cancellationToken);

        return updated > 0;
    }

    private void ApplyFilter(ParameterizedQuery query, WorkflowInstanceFilter filter)
    {
        query
            .Is(nameof(WorkflowInstance.Id), filter.Id)
            .In(nameof(WorkflowInstance.Id), filter.Ids)
            .Is(nameof(WorkflowInstance.DefinitionId), filter.DefinitionId)
            .In(nameof(WorkflowInstance.DefinitionId), filter.DefinitionIds)
            .Is(nameof(WorkflowInstance.DefinitionVersionId), filter.DefinitionVersionId)
            .In(nameof(WorkflowInstance.DefinitionVersionId), filter.DefinitionVersionIds)
            .In(nameof(WorkflowInstance.ParentWorkflowInstanceId), filter.ParentWorkflowInstanceIds)
            .Is(nameof(WorkflowInstance.Status), filter.WorkflowStatus?.ToString())
            .Is(nameof(WorkflowInstance.SubStatus), filter.WorkflowSubStatus?.ToString())
            .Is(nameof(WorkflowInstance.Name), filter.Version)
            .Is(nameof(WorkflowInstance.CorrelationId), filter.CorrelationId)
            .In(nameof(WorkflowInstance.CorrelationId), filter.CorrelationIds)
            .In(nameof(WorkflowInstance.Status), filter.WorkflowStatuses?.Select(x => x.ToString()))
            .In(nameof(WorkflowInstance.SubStatus), filter.WorkflowSubStatuses?.Select(x => x.ToString()))
            .Is(nameof(WorkflowInstance.IsExecuting), filter.IsExecuting)
            .LessThan(nameof(WorkflowInstance.UpdatedAt), filter.BeforeLastUpdated)
            .AndWorkflowInstanceSearchTerm(filter.SearchTerm);
    }

    [RequiresUnreferencedCode("Calls Elsa.Workflows.Contracts.IWorkflowStateSerializer.DeserializeAsync(String, CancellationToken)")]
    private Page<WorkflowInstance> Map(Page<WorkflowInstanceRecord> source)
    {
        var items = Map(source.Items).ToList();
        return Page.Of(items, source.TotalCount);
    }

    [RequiresUnreferencedCode("Calls Elsa.Workflows.Contracts.IWorkflowStateSerializer.DeserializeAsync(String, CancellationToken)")]
    private IEnumerable<WorkflowInstance> Map(IEnumerable<WorkflowInstanceRecord> source)
    {
        return source.Select(Map);
    }

    [RequiresUnreferencedCode("Calls Elsa.Workflows.Contracts.IWorkflowStateSerializer.DeserializeAsync(String, CancellationToken)")]
    private IEnumerable<WorkflowInstanceRecord> Map(IEnumerable<WorkflowInstance> source)
    {
        return source.Select(Map);
    }

    [RequiresUnreferencedCode("Calls Elsa.Workflows.Contracts.IWorkflowStateSerializer.DeserializeAsync(String, CancellationToken)")]
    private WorkflowInstance Map(WorkflowInstanceRecord source)
    {
        var workflowState = workflowStateSerializer.Deserialize(source.WorkflowState);
        // States persisted before WorkflowState.TenantId existed deserialize without one; the row is the owner of record.
        // Only a concrete row tenant is injected; the default tenant ("") adds nothing and would
        // change the serialized state, breaking admission fingerprints recorded at creation.
        if (workflowState != null && !string.IsNullOrEmpty(source.TenantId))
            workflowState.TenantId ??= source.TenantId;
        return new()
        {
            Id = source.Id,
            DefinitionId = source.DefinitionId,
            DefinitionVersionId = source.DefinitionVersionId,
            Version = source.Version,
            Name = source.Name,
            IncidentCount = source.IncidentCount,
            IsSystem = source.IsSystem,
            WorkflowState = workflowState,
            CreatedAt = source.CreatedAt,
            UpdatedAt = source.UpdatedAt,
            FinishedAt = source.FinishedAt,
            Status = Enum.Parse<WorkflowStatus>(source.Status),
            SubStatus = Enum.Parse<WorkflowSubStatus>(source.SubStatus),
            IsExecuting = source.IsExecuting,
            CorrelationId = source.CorrelationId,
            TenantId = source.TenantId
        };
    }

    [RequiresUnreferencedCode("Calls Elsa.Workflows.Contracts.IWorkflowStateSerializer.DeserializeAsync(String, CancellationToken)")]
    private WorkflowInstanceRecord Map(WorkflowInstance source)
    {
        var workflowState = workflowStateSerializer.Serialize(source.WorkflowState);
        return new()
        {
            Id = source.Id,
            DefinitionId = source.DefinitionId,
            DefinitionVersionId = source.DefinitionVersionId,
            Version = source.Version,
            Name = source.Name,
            IncidentCount = source.IncidentCount,
            IsSystem = source.IsSystem,
            WorkflowState = workflowState,
            CreatedAt = source.CreatedAt,
            UpdatedAt = source.UpdatedAt,
            FinishedAt = source.FinishedAt,
            Status = source.Status.ToString(),
            SubStatus = source.SubStatus.ToString(),
            IsExecuting = source.IsExecuting,
            CorrelationId = source.CorrelationId,
            TenantId = source.TenantId
        };
    }
}