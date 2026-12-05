using System.Data;
using System.Data.Common;
using System.Text.Json;
using Dapper;
using Elsa.Common.Entities;
using Elsa.Common.Models;
using Elsa.Common.Multitenancy;
using Elsa.Extensions;
using Elsa.Persistence.Dapper.Contracts;
using Elsa.Persistence.Dapper.Extensions;
using Elsa.Persistence.Dapper.Models;
using Elsa.Persistence.Dapper.Modules.Management.Records;
using Elsa.Persistence.Dapper.Services;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Models;
using Elsa.Workflows.Management;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Providers;
using Elsa.Workflows.Memory;
using Elsa.Workflows.Models;
using Elsa.Workflows;
using JetBrains.Annotations;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json;
using Npgsql;

namespace Elsa.Persistence.Dapper.Modules.Management.Stores;

/// <summary>
/// Provides a Dapper implementation of <see cref="IWorkflowDefinitionStore"/>.
/// </summary>
[UsedImplicitly]
internal class DapperWorkflowDefinitionStore(Store<WorkflowDefinitionRecord> store, IPayloadSerializer payloadSerializer, IDbConnectionProvider connectionProvider)
    : IWorkflowDefinitionStore, IClrWorkflowDefinitionTenantRestamper
{
    /// <inheritdoc />
    public async Task<WorkflowDefinition?> FindAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default)
    {
        var record = await store.FindAsync(q => ApplyFilter(q, filter), cancellationToken);
        return record == null ? null : Map(record);
    }

    /// <inheritdoc />
    public async Task<WorkflowDefinition?> FindAsync<TOrderBy>(WorkflowDefinitionFilter filter, WorkflowDefinitionOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        var record = await store.FindAsync(q => ApplyFilter(q, filter), order.KeySelector.GetPropertyName(), order.Direction, cancellationToken);
        return record == null ? null : Map(record);
    }

    /// <inheritdoc />
    public async Task<Page<WorkflowDefinition>> FindManyAsync(WorkflowDefinitionFilter filter, PageArgs pageArgs, CancellationToken cancellationToken = default)
    {
        return await FindManyAsync(
            filter,
            new WorkflowDefinitionOrder<DateTimeOffset>(x => x.CreatedAt, OrderDirection.Ascending),
            pageArgs,
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<Page<WorkflowDefinition>> FindManyAsync<TOrderBy>(WorkflowDefinitionFilter filter, WorkflowDefinitionOrder<TOrderBy> order, PageArgs pageArgs, CancellationToken cancellationToken = default)
    {
        var page = await store.FindManyAsync(q => ApplyFilter(q, filter), pageArgs, order.KeySelector.GetPropertyName(), order.Direction, cancellationToken);
        return Map(page);
    }

    /// <inheritdoc />
    public async Task<IEnumerable<WorkflowDefinition>> FindManyAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default)
    {
        var records = await store.FindManyAsync(q => ApplyFilter(q, filter), cancellationToken);
        return Map(records).ToList();
    }

    /// <inheritdoc />
    public async Task<IEnumerable<WorkflowDefinition>> FindManyAsync<TOrderBy>(WorkflowDefinitionFilter filter, WorkflowDefinitionOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        var records = await store.FindManyAsync(q => ApplyFilter(q, filter), order.KeySelector.GetPropertyName(), order.Direction, cancellationToken);
        return Map(records).ToList();
    }

    /// <inheritdoc />
    public async Task<Page<WorkflowDefinitionSummary>> FindSummariesAsync(WorkflowDefinitionFilter filter, PageArgs pageArgs, CancellationToken cancellationToken = default)
    {
        return await FindSummariesAsync(
            filter,
            new WorkflowDefinitionOrder<DateTimeOffset>(x => x.CreatedAt, OrderDirection.Ascending),
            pageArgs,
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<Page<WorkflowDefinitionSummary>> FindSummariesAsync<TOrderBy>(WorkflowDefinitionFilter filter, WorkflowDefinitionOrder<TOrderBy> order, PageArgs pageArgs, CancellationToken cancellationToken = default)
    {
        return await store.FindManyAsync<WorkflowDefinitionSummary>(q => ApplyFilter(q, filter), pageArgs, order.KeySelector.GetPropertyName(), order.Direction, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IEnumerable<WorkflowDefinitionSummary>> FindSummariesAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default)
    {
        var records = await store.FindManyAsync<WorkflowDefinitionSummary>(q => ApplyFilter(q, filter), cancellationToken);
        return records.ToList();
    }

    /// <inheritdoc />
    public async Task<IEnumerable<WorkflowDefinitionSummary>> FindSummariesAsync<TOrderBy>(WorkflowDefinitionFilter filter, WorkflowDefinitionOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        return await store.FindManyAsync<WorkflowDefinitionSummary>(q => ApplyFilter(q, filter), order.KeySelector.GetPropertyName(), order.Direction, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<WorkflowDefinition?> FindLastVersionAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken)
    {
        var record = await store.FindAsync(q => ApplyFilter(q, filter), nameof(WorkflowDefinitionRecord.Version), OrderDirection.Descending, cancellationToken);
        return record == null ? null : Map(record);
    }

    /// <inheritdoc />
    public async Task SaveAsync(WorkflowDefinition definition, CancellationToken cancellationToken = default)
    {
        var record = Map(definition);
        await store.SaveAsync(record, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> TryAddAsync(WorkflowDefinition definition, CancellationToken cancellationToken = default)
    {
        try
        {
            await store.AddAsync(Map(definition), cancellationToken);
            return true;
        }
        catch (System.Data.Common.DbException ex) when (DapperExceptionClassifier.IsDuplicateKey(ex))
        {
            return false;
        }
    }

    /// <inheritdoc />
    public async Task<bool> TryRetractAsync(WorkflowDefinition expected, CancellationToken cancellationToken = default)
    {
        var update = new WorkflowDefinitionRecord { IsPublished = false };
        var updated = await store.UpdateAsync(update, [x => x.IsPublished], query =>
        {
            query.Is(nameof(WorkflowDefinitionRecord.Id), expected.Id)
                .Is(nameof(WorkflowDefinitionRecord.DefinitionId), expected.DefinitionId)
                .Is(nameof(WorkflowDefinitionRecord.Version), expected.Version)
                .Is(nameof(WorkflowDefinitionRecord.IsReadonly), expected.IsReadonly);

            var systemColumn = query.Dialect.QuoteIdentifier(nameof(WorkflowDefinitionRecord.IsSystem));
            query.Sql.AppendLine(expected.IsSystem ? $"and {systemColumn} = @ExpectedSystem" : $"and ({systemColumn} = @ExpectedSystem or {systemColumn} is null)");
            query.Parameters.Add("@ExpectedSystem", expected.IsSystem);

            var publishedColumn = query.Dialect.QuoteIdentifier(nameof(WorkflowDefinitionRecord.IsPublished));
            query.Sql.AppendLine($"and {publishedColumn} = @ExpectedPublished");
            query.Parameters.Add("@ExpectedPublished", true);

            if (expected.TenantId == null)
                query.IsNull(nameof(WorkflowDefinitionRecord.TenantId));
            else
            {
                var tenantColumn = query.Dialect.QuoteIdentifier(nameof(WorkflowDefinitionRecord.TenantId));
                query.Sql.AppendLine($"and {tenantColumn} = @ExpectedTenantId");
                query.Parameters.Add("@ExpectedTenantId", expected.TenantId);
            }
        }, cancellationToken);

        return updated == 1;
    }

    /// <inheritdoc />
    public Task<bool> TryPublishAsync(WorkflowDefinition definition, Func<IReadOnlyCollection<WorkflowDefinition>, bool> matchesExpected,
        CancellationToken cancellationToken = default) =>
        TryWriteLatestAsync(definition, matchesExpected, promoteDraft: false, cancellationToken);

    /// <inheritdoc />
    public Task<bool> TryPromoteExistingDraftAsync(WorkflowDefinition definition, Func<IReadOnlyCollection<WorkflowDefinition>, bool> matchesExpected,
        CancellationToken cancellationToken = default) =>
        TryWriteLatestAsync(definition, matchesExpected, promoteDraft: true, cancellationToken);

    private async Task<bool> TryWriteLatestAsync(WorkflowDefinition definition, Func<IReadOnlyCollection<WorkflowDefinition>, bool> matchesExpected,
        bool promoteDraft, CancellationToken cancellationToken)
    {
        using var connection = connectionProvider.GetConnection();
        if (connection is DbConnection dbConnection)
            await dbConnection.OpenAsync(cancellationToken);
        else
        {
            cancellationToken.ThrowIfCancellationRequested();
            connection.Open();
        }

        using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
        var targets = new WorkflowDefinitionFilter
        {
            DefinitionId = definition.DefinitionId,
            VersionOptions = promoteDraft ? VersionOptions.Latest : VersionOptions.LatestOrPublished
        };
        var visibleQuery = connectionProvider.CreateQuery().From(store.TableName);
        ApplyFilter(visibleQuery, targets);
        store.ApplyTenantVisibility(visibleQuery);
        var sharedWrite = SharedTenantWriteScope.IsGranted(typeof(WorkflowDefinition));
        var current = (await connection.QueryAsync<WorkflowDefinitionRecord>(Command(visibleQuery)))
            .Where(version => TenantVisibility.IsPublicationTenant(version.TenantId, store.AmbientTenantId, sharedWrite))
            .ToList();
        if (promoteDraft)
        {
            var draftQuery = connectionProvider.CreateQuery().From(store.TableName);
            ApplyFilter(draftQuery, new WorkflowDefinitionFilter { DefinitionId = definition.DefinitionId, Id = definition.Id });
            store.ApplyWriteTenantScope(draftQuery);
            var draft = await connection.QuerySingleOrDefaultAsync<WorkflowDefinitionRecord>(Command(draftQuery));
            if (current.Count != 1 || draft == null || draft.TenantId.NormalizeTenantId() != current[0].TenantId.NormalizeTenantId() ||
                draft.TenantId == Tenant.AgnosticTenantId && !SharedTenantWriteScope.IsGranted(typeof(WorkflowDefinition)) ||
                draft.IsLatest || draft.IsPublished || draft.IsReadonly || draft.IsSystem ||
                !definition.IsLatest || definition.IsPublished)
            {
                return false;
            }

            current.Add(draft);
        }

        if (current.Count == 0 || !matchesExpected(current.Select(Map).ToArray()))
            return false;

        var writeScopeQuery = connectionProvider.CreateQuery().Count(store.TableName);
        ApplyFilter(writeScopeQuery, targets);
        ApplyPublicationTenant(writeScopeQuery, store.AmbientTenantId, sharedWrite);
        if (await connection.ExecuteScalarAsync<long>(Command(writeScopeQuery)) != (promoteDraft ? 1 : current.Count))
            return false;

        var replacing = current.SingleOrDefault(version => version.Id == definition.Id);
        var owner = current.FirstOrDefault(version => version.IsLatest) ?? current[0];
        if (replacing != null && (replacing.TenantId != definition.TenantId || replacing.Version != definition.Version) ||
            replacing == null && definition.TenantId.NormalizeTenantId() != owner.TenantId.NormalizeTenantId())
            return false;

        try
        {
            foreach (var previous in current.Where(version => version.Id != definition.Id))
            {
                previous.IsLatest = false;
                if (!promoteDraft)
                {
                    previous.IsPublished = false;
                }
                var update = connectionProvider.CreateQuery().Update(store.TableName, previous, store.PrimaryKey,
                    [nameof(WorkflowDefinitionRecord.IsLatest), nameof(WorkflowDefinitionRecord.IsPublished)]);
                if (await connection.ExecuteAsync(Command(update)) != 1)
                    return false;
            }

            var record = Map(definition);
            record.ToolVersion = replacing?.ToolVersion ?? owner.ToolVersion;
            var publish = replacing == null
                ? connectionProvider.CreateQuery().Insert(store.TableName, record)
                : connectionProvider.CreateQuery().Update(store.TableName, record, store.PrimaryKey);
            publish.Parameters.Add(nameof(WorkflowDefinitionRecord.BinaryData), record.BinaryData, DbType.Binary);
            if (await connection.ExecuteAsync(Command(publish)) != 1)
                return false;
        }
        catch (DbException exception) when (DapperExceptionClassifier.IsDuplicateKey(exception) || IsAbortedContention(exception))
        {
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
        return true;

        CommandDefinition Command(ParameterizedQuery query) =>
            new(query.Sql.ToString(), query.Parameters, transaction, cancellationToken: cancellationToken);
    }

    /// <inheritdoc />
    public bool SupportsDeletion(WorkflowDefinitionDeletionPlan plan) => true;

    /// <inheritdoc />
    public async Task<bool> TryDeleteAsync(WorkflowDefinitionDeletionPlan plan, CancellationToken cancellationToken = default)
    {
        using var connection = connectionProvider.GetConnection();
        if (connection is DbConnection dbConnection)
            await dbConnection.OpenAsync(cancellationToken);
        else
        {
            cancellationToken.ThrowIfCancellationRequested();
            connection.Open();
        }

        using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
        try
        {
            var read = connectionProvider.CreateQuery().From(store.TableName).In(nameof(WorkflowDefinitionRecord.DefinitionId), plan.DefinitionIds);
            store.ApplyTenantVisibility(read);
            var current = (await connection.QueryAsync<WorkflowDefinitionRecord>(Command(read))).ToDictionary(version => version.Id);
            if (!plan.Matches(current.Values.Select(Map).ToArray()))
                return false;

            var removedIds = plan.Deleted.Select(version => version.Id).ToArray();
            var changedIds = removedIds.Concat(plan.Promoted.Select(version => version.Id)).ToArray();
            var scope = connectionProvider.CreateQuery().Count(store.TableName).In(store.PrimaryKey, changedIds);
            store.ApplyWriteTenantScope(scope);
            if (await connection.ExecuteScalarAsync<long>(Command(scope)) != changedIds.Length)
                return false;

            var remove = connectionProvider.CreateQuery().Delete(store.TableName).In(store.PrimaryKey, removedIds);
            store.ApplyWriteTenantScope(remove);
            if (await connection.ExecuteAsync(Command(remove)) != removedIds.Length)
                return false;

            foreach (var version in plan.Promoted)
            {
                var survivor = current[version.Id];
                survivor.IsLatest = true;
                var promote = connectionProvider.CreateQuery().Update(store.TableName, survivor, store.PrimaryKey, [nameof(WorkflowDefinitionRecord.IsLatest)]);
                if (await connection.ExecuteAsync(Command(promote)) != 1)
                    return false;
            }
        }
        catch (DbException exception) when (IsAbortedContention(exception))
        {
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
        return true;

        CommandDefinition Command(ParameterizedQuery query) =>
            new(query.Sql.ToString(), query.Parameters, transaction, cancellationToken: cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> RestampAsync(string definitionId, int version, string declaredTenantId, CancellationToken cancellationToken = default)
    {
        var record = await store.FindAsync(query =>
        {
            query.Is(nameof(WorkflowDefinitionRecord.DefinitionId), definitionId);
            query.Is(nameof(WorkflowDefinitionRecord.Version), version);
            query.Is(nameof(WorkflowDefinitionRecord.ProviderName), ClrWorkflowsProvider.ProviderName);
        }, tenantAgnostic: true, cancellationToken);

        if (record == null)
        {
            return false;
        }

        var declared = declaredTenantId ?? Tenant.AgnosticTenantId;
        if (string.Equals(record.TenantId ?? string.Empty, declared, StringComparison.Ordinal))
        {
            return true;
        }

        record.TenantId = declared;
        using var connection = connectionProvider.GetConnection();
        var write = connectionProvider.CreateQuery()
            .Update(store.TableName, record, [nameof(WorkflowDefinitionRecord.TenantId)])
            .Is(store.PrimaryKey, record.Id)
            .Is(nameof(WorkflowDefinitionRecord.ProviderName), ClrWorkflowsProvider.ProviderName);
        await write.ExecuteAsync(connection);
        return true;
    }

    /// <inheritdoc />
    public async Task<WorkflowDefinitionUpdateResult> TryUpdateLatestAsync(
        WorkflowDefinitionFilter filter,
        Func<WorkflowDefinition, bool> matchesExpected,
        Func<WorkflowDefinition, WorkflowDefinition> update,
        CancellationToken cancellationToken = default)
    {
        // Keep the read and both possible writes in the same serializable transaction.
        // This also protects against existing SaveAsync writers, which do not carry a CAS stamp.
        using var connection = connectionProvider.GetConnection();
        if (connection is DbConnection dbConnection)
        {
            await dbConnection.OpenAsync(cancellationToken);
        }
        else
        {
            cancellationToken.ThrowIfCancellationRequested();
            connection.Open();
        }

        var invokingCallback = false;
        try
        {
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            var record = await FindInScopeAsync(latestOnly: true);
            if (record == null)
            {
                // A filter can name a version that has since been superseded (for example by Id). As in the
                // memory, EF Core and MongoDB stores, that lost race is a Conflict; only a missing row is NotFound.
                return await FindInScopeAsync(latestOnly: false) == null
                    ? WorkflowDefinitionUpdateResult.NotFound()
                    : WorkflowDefinitionUpdateResult.Conflict();
            }

            var current = Map(record);
            invokingCallback = true;
            if (!matchesExpected(current))
            {
                return WorkflowDefinitionUpdateResult.Conflict();
            }

            var next = update(current);
            invokingCallback = false;
            if (next.TenantId != record.TenantId || next.DefinitionId != record.DefinitionId)
            {
                throw new InvalidOperationException("An atomic workflow update cannot change its tenant or logical definition.");
            }

            var nextRecord = Map(next);
            // ToolVersion is not part of the public entity. Preserve it on both update and draft creation.
            nextRecord.ToolVersion = record.ToolVersion;
            var write = connectionProvider.CreateQuery();
            if (next.Id == record.Id)
            {
                write.Update(store.TableName, nextRecord, store.PrimaryKey);
            }
            else
            {
                record.IsLatest = false;
                write.Update(store.TableName, record, store.PrimaryKey, [nameof(WorkflowDefinitionRecord.IsLatest)]);
            }

            var changed = await connection.ExecuteAsync(new CommandDefinition(
                write.Sql.ToString(), write.Parameters, transaction, cancellationToken: cancellationToken));
            if (changed != 1)
            {
                return WorkflowDefinitionUpdateResult.Conflict();
            }

            if (next.Id != record.Id)
            {
                var insert = connectionProvider.CreateQuery().Insert(store.TableName, nextRecord);
                // Explicitly type nullable binary data, just as the existing update path does.
                insert.Parameters.Add(nameof(WorkflowDefinitionRecord.BinaryData), nextRecord.BinaryData, DbType.Binary);
                await connection.ExecuteAsync(new CommandDefinition(
                    insert.Sql.ToString(), insert.Parameters, transaction, cancellationToken: cancellationToken));
            }

            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
            return WorkflowDefinitionUpdateResult.Updated(next);

            Task<WorkflowDefinitionRecord?> FindInScopeAsync(bool latestOnly)
            {
                var query = connectionProvider.CreateQuery().From(store.TableName);
                ApplyFilter(query, filter);
                if (latestOnly)
                {
                    query.Is(nameof(WorkflowDefinitionRecord.IsLatest), true);
                }
                if (!filter.TenantAgnostic)
                {
                    store.ApplyTenantVisibility(query);
                }

                return connection.QueryFirstOrDefaultAsync<WorkflowDefinitionRecord?>(new CommandDefinition(
                    query.Sql.ToString(), query.Parameters, transaction, cancellationToken: cancellationToken));
            }
        }
        catch (DbException exception) when (!invokingCallback && IsAbortedContention(exception))
        {
            // Only known aborted contention is a conflict. Transport/ambiguous commit failures propagate.
            return WorkflowDefinitionUpdateResult.Conflict();
        }
    }

    private static bool IsAbortedContention(DbException exception) => exception switch
    {
        SqliteException { SqliteErrorCode: 5 or 6 } => true,
        SqlException { Number: 1205 } => true,
        PostgresException { SqlState: "40001" or "40P01" } => true,
        _ => false
    };

    /// <inheritdoc />
    public async Task SaveManyAsync(IEnumerable<WorkflowDefinition> definitions, CancellationToken cancellationToken = default)
    {
        var records = definitions.Select(Map).ToList();
        await store.SaveManyAsync(records, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<long> DeleteAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default)
    {
        return await store.DeleteAsync(q => ApplyFilter(q, filter), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> AnyAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default)
    {
        return await store.AnyAsync(q => ApplyFilter(q, filter), filter.TenantAgnostic, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<long> CountDistinctAsync(CancellationToken cancellationToken = default)
    {
        return await store.CountAsync(
            filter => filter.Count($"distinct {nameof(WorkflowDefinition.DefinitionId)}", store.TableName),
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> GetIsNameUnique(string name, string? definitionId = null, CancellationToken cancellationToken = default)
    {
        var exists = await store.AnyAsync(query =>
        {
            query.Is(nameof(WorkflowDefinition.Name), name);

            if (definitionId != null)
                query.IsNot(nameof(WorkflowDefinition.DefinitionId), definitionId);
        }, cancellationToken);

        return !exists;
    }

    private void ApplyFilter(ParameterizedQuery query, WorkflowDefinitionFilter filter)
    {
        var definitionId = filter.DefinitionId ?? filter.DefinitionHandle?.DefinitionId;
        var versionOptions = filter.VersionOptions ?? filter.DefinitionHandle?.VersionOptions;
        var id = filter.Id ?? filter.DefinitionHandle?.DefinitionVersionId;
        
        query
            .Is(nameof(WorkflowDefinition.DefinitionId), definitionId)
            .In(nameof(WorkflowDefinition.DefinitionId), filter.DefinitionIds)
            .Is(nameof(WorkflowDefinition.Id), id)
            .In(nameof(WorkflowDefinition.Id), filter.Ids)
            .Is(versionOptions)
            .Is(nameof(WorkflowDefinition.MaterializerName), filter.MaterializerName)
            .Is(nameof(WorkflowDefinition.Name), filter.Name)
            .In(nameof(WorkflowDefinition.Name), filter.Names)
            .Is(nameof(WorkflowDefinition.Options.UsableAsActivity), filter.UsableAsActivity)
            .Is(nameof(WorkflowDefinition.IsSystem), filter.IsSystem)
            .Is(nameof(WorkflowDefinition.IsReadonly), filter.IsReadonly)
            .WorkflowDefinitionSearchTerm(filter.SearchTerm);
    }

    /// <summary>
    /// Counts the same rows <see cref="TenantVisibility.IsPublicationTenant"/> keeps. A shared-write grant counts
    /// only "*" rows; otherwise the ambient tenant's own rows, never the shared ones.
    /// </summary>
    private static void ApplyPublicationTenant(ParameterizedQuery query, string ambientTenantId, bool sharedWrite)
    {
        var ident = query.Dialect.QuoteIdentifier(nameof(WorkflowDefinitionRecord.TenantId));
        if (sharedWrite)
        {
            query.Sql.AppendLine($"and {ident} = @PublicationTenantId");
            query.Parameters.Add("@PublicationTenantId", Tenant.AgnosticTenantId);
            return;
        }

        if (ambientTenantId == Tenant.AgnosticTenantId)
        {
            query.Sql.AppendLine("and 1 = 0");
            return;
        }

        if (string.IsNullOrEmpty(ambientTenantId))
        {
            query.Sql.AppendLine($"and ({ident} is null or {ident} = @PublicationTenantId)");
            query.Parameters.Add("@PublicationTenantId", Tenant.DefaultTenantId);
            return;
        }

        query.Sql.AppendLine($"and {ident} = @PublicationTenantId");
        query.Parameters.Add("@PublicationTenantId", ambientTenantId);
    }

    private Page<WorkflowDefinition> Map(Page<WorkflowDefinitionRecord> source) => new(Map(source.Items).ToList(), source.TotalCount);
    private IEnumerable<WorkflowDefinition> Map(IEnumerable<WorkflowDefinitionRecord> records) => records.Select(Map);

    private WorkflowDefinition Map(WorkflowDefinitionRecord source)
    {
        var props = payloadSerializer.Deserialize<WorkflowDefinitionProps>(source.Props);
        return new WorkflowDefinition
        {
            Id = source.Id,
            DefinitionId = source.DefinitionId,
            Version = source.Version,
            Name = source.Name,
            Description = source.Description,
            IsPublished = source.IsPublished,
            IsLatest = source.IsLatest,
            IsReadonly = source.IsReadonly,
            IsSystem = source.IsSystem,
            CreatedAt = source.CreatedAt,
            StringData = source.StringData,
            Options = props.Options,
            Variables = props.Variables,
            Inputs = props.Inputs,
            Outputs = props.Outputs,
            Outcomes = props.Outcomes,
            CustomProperties = props.CustomProperties,
            MaterializerContext = source.MaterializerContext,
            BinaryData = source.BinaryData,
            MaterializerName = source.MaterializerName,
            ProviderName = source.ProviderName,
            TenantId = source.TenantId
        };
    }

    private WorkflowDefinitionRecord Map(WorkflowDefinition source)
    {
        var props = new WorkflowDefinitionProps
        {
            Options = source.Options,
            Variables = source.Variables,
            Inputs = source.Inputs,
            Outputs = source.Outputs,
            Outcomes = source.Outcomes,
            CustomProperties = source.CustomProperties
        };

        return new WorkflowDefinitionRecord
        {
            Id = source.Id,
            DefinitionId = source.DefinitionId,
            Version = source.Version,
            Name = source.Name,
            Description = source.Description,
            IsPublished = source.IsPublished,
            IsLatest = source.IsLatest,
            CreatedAt = source.CreatedAt,
            IsReadonly = source.IsReadonly,
            IsSystem = source.IsSystem,
            StringData = source.StringData,
            Props = payloadSerializer.Serialize(props),
            MaterializerName = source.MaterializerName,
            UsableAsActivity = source.Options.UsableAsActivity,
            ProviderName = source.ProviderName,
            BinaryData = source.BinaryData,
            MaterializerContext = source.MaterializerContext,
            TenantId = source.TenantId
        };
    }

    private class WorkflowDefinitionProps
    {
        [JsonConstructor]
        public WorkflowDefinitionProps()
        {
        }

        public WorkflowDefinitionProps(
            WorkflowOptions options,
            ICollection<Variable> variables,
            ICollection<InputDefinition> inputs,
            ICollection<OutputDefinition> outputs,
            ICollection<string> outcomes,
            IDictionary<string, object> customProperties
        )
        {
            Options = options;
            Variables = variables;
            Inputs = inputs;
            Outputs = outputs;
            Outcomes = outcomes;
            CustomProperties = customProperties;
        }

        public WorkflowOptions Options { get; set; } = new();
        public ICollection<Variable> Variables { get; set; } = new List<Variable>();
        public ICollection<InputDefinition> Inputs { get; set; } = new List<InputDefinition>();
        public ICollection<OutputDefinition> Outputs { get; set; } = new List<OutputDefinition>();
        public ICollection<string> Outcomes { get; set; } = new List<string>();
        public IDictionary<string, object> CustomProperties { get; set; } = new Dictionary<string, object>();
    }
}
