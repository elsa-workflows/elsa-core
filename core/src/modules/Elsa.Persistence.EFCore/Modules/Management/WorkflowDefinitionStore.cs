using System.Data;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Text.Json.Serialization;
using Elsa.Common.Entities;
using Elsa.Common.Models;
using Elsa.Common.Multitenancy;
using Elsa.Extensions;
using Elsa.Persistence.EFCore.Extensions;
using Elsa.Workflows;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Models;
using Elsa.Workflows.Memory;
using Elsa.Workflows.Models;
using JetBrains.Annotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Open.Linq.AsyncExtensions;

namespace Elsa.Persistence.EFCore.Modules.Management;

/// <inheritdoc />
[UsedImplicitly]
public class EFCoreWorkflowDefinitionStore(EntityStore<ManagementElsaDbContext, WorkflowDefinition> store, IPayloadSerializer payloadSerializer, ILogger<EFCoreWorkflowDefinitionStore> logger)
    : IWorkflowDefinitionStore
{
    /// <inheritdoc />
    public async Task<WorkflowDefinition?> FindAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default)
    {
        var orderBy = new WorkflowDefinitionOrder<DateTimeOffset>(x => x.CreatedAt, OrderDirection.Ascending);
        return await FindAsync(filter, orderBy, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<WorkflowDefinition?> FindAsync<TOrderBy>(WorkflowDefinitionFilter filter, WorkflowDefinitionOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        return await store.QueryAsync(queryable => Filter(queryable, filter).OrderBy(order), OnLoadAsync, filter.TenantAgnostic, cancellationToken).FirstOrDefault();
    }

    /// <inheritdoc />
    public async Task<Page<WorkflowDefinition>> FindManyAsync(WorkflowDefinitionFilter filter, PageArgs pageArgs, CancellationToken cancellationToken = default)
    {
        var orderBy = new WorkflowDefinitionOrder<DateTimeOffset>(x => x.CreatedAt, OrderDirection.Ascending);
        return await FindManyAsync(filter, orderBy, pageArgs, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<Page<WorkflowDefinition>> FindManyAsync<TOrderBy>(WorkflowDefinitionFilter filter, WorkflowDefinitionOrder<TOrderBy> order, PageArgs pageArgs, CancellationToken cancellationToken = default)
    {
        var count = await store.QueryAsync(queryable => Filter(queryable, filter), cancellationToken).LongCount();
        var results = await store.QueryAsync(queryable => Filter(queryable, filter).OrderBy(order).Paginate(pageArgs), OnLoadAsync, filter.TenantAgnostic, cancellationToken).ToList();
        return new(results, count);
    }

    /// <inheritdoc />
    public async Task<IEnumerable<WorkflowDefinition>> FindManyAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default)
    {
        var orderBy = new WorkflowDefinitionOrder<DateTimeOffset>(x => x.CreatedAt, OrderDirection.Ascending);
        return await FindManyAsync(filter, orderBy, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IEnumerable<WorkflowDefinition>> FindManyAsync<TOrderBy>(WorkflowDefinitionFilter filter, WorkflowDefinitionOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        return await store.QueryAsync(queryable => Filter(queryable, filter).OrderBy(order), OnLoadAsync, filter.TenantAgnostic, cancellationToken).ToList();
    }

    /// <inheritdoc />
    [RequiresUnreferencedCode("The method 'FindSummariesAsync' is used for serialization and requires unreferenced code to be preserved.")]
    public async Task<Page<WorkflowDefinitionSummary>> FindSummariesAsync(WorkflowDefinitionFilter filter, PageArgs pageArgs, CancellationToken cancellationToken = default)
    {
        var orderBy = new WorkflowDefinitionOrder<DateTimeOffset>(x => x.CreatedAt, OrderDirection.Ascending);
        return await FindSummariesAsync(filter, orderBy, pageArgs, cancellationToken);
    }

    /// <inheritdoc />
    [RequiresUnreferencedCode("The method 'FindSummariesAsync' is used for serialization and requires unreferenced code to be preserved.")]
    public async Task<Page<WorkflowDefinitionSummary>> FindSummariesAsync<TOrderBy>(WorkflowDefinitionFilter filter, WorkflowDefinitionOrder<TOrderBy> order, PageArgs pageArgs, CancellationToken cancellationToken = default)
    {
        await using var dbContext = await store.CreateDbContextAsync(cancellationToken);
        var set = dbContext.WorkflowDefinitions.AsNoTracking();
        var queryable = Filter(set.AsQueryable(), filter).OrderBy(order);
        
        if (filter.TenantAgnostic)
            queryable = queryable.IgnoreQueryFilters();

        var count = await queryable.LongCountAsync(cancellationToken);
        queryable = Paginate(queryable, pageArgs);
        var results = await queryable.Select(WorkflowDefinitionSummary.FromDefinitionExpression()).ToListAsync(cancellationToken);
        return Page.Of(results, count);
    }

    /// <inheritdoc />
    [RequiresUnreferencedCode("The method 'FindSummariesAsync' is used for serialization and requires unreferenced code to be preserved.")]
    public async Task<IEnumerable<WorkflowDefinitionSummary>> FindSummariesAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default)
    {
        var orderBy = new WorkflowDefinitionOrder<DateTimeOffset>(x => x.CreatedAt, OrderDirection.Ascending);
        return await FindSummariesAsync(filter, orderBy, cancellationToken);
    }

    /// <inheritdoc />
    [RequiresUnreferencedCode("The method 'FindSummariesAsync' is used for serialization and requires unreferenced code to be preserved.")]
    public async Task<IEnumerable<WorkflowDefinitionSummary>> FindSummariesAsync<TOrderBy>(WorkflowDefinitionFilter filter, WorkflowDefinitionOrder<TOrderBy> order, CancellationToken cancellationToken = default)
    {
        await using var dbContext = await store.CreateDbContextAsync(cancellationToken);
        var set = dbContext.WorkflowDefinitions.AsNoTracking();
        var queryable = Filter(set.AsQueryable(), filter).OrderBy(order);
        
        if (filter.TenantAgnostic)
            queryable = queryable.IgnoreQueryFilters();
        
        return await queryable.Select(WorkflowDefinitionSummary.FromDefinitionExpression()).ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<WorkflowDefinition?> FindLastVersionAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken)
    {
        return await store.QueryAsync(queryable => Filter(queryable, filter).OrderByDescending(x => x.Version), OnLoadAsync, filter.TenantAgnostic, cancellationToken).FirstOrDefault();
    }

    /// <inheritdoc />
    public async Task SaveAsync(WorkflowDefinition definition, CancellationToken cancellationToken = default)
    {
        await store.SaveAsync(definition, OnSaveAsync, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> TryAddAsync(WorkflowDefinition definition, CancellationToken cancellationToken = default)
    {
        try
        {
            await store.AddAsync(definition, OnSaveAsync, cancellationToken);
            return true;
        }
        catch (DbUpdateException ex) when (DbExceptionClassifier.IsDuplicateKey(ex))
        {
            return false;
        }
    }

    /// <inheritdoc />
    public async Task<bool> TryRetractAsync(WorkflowDefinition expected, CancellationToken cancellationToken = default)
    {
        await using var dbContext = await store.CreateDbContextAsync(cancellationToken);
        var updated = await dbContext.WorkflowDefinitions.WhereTenantCanWrite(dbContext)
            .Where(x => x.Id == expected.Id && x.DefinitionId == expected.DefinitionId && x.Version == expected.Version &&
                        x.TenantId == expected.TenantId && x.IsPublished && x.IsReadonly == expected.IsReadonly &&
                        (x.IsSystem == expected.IsSystem || (!expected.IsSystem && x.IsSystem == null!)))
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.IsPublished, false), cancellationToken);

        return updated == 1;
    }

    /// <inheritdoc />
    /// <remarks>In a joined ambient transaction, a write failure aborts the transaction and propagates the exception.</remarks>
    public Task<bool> TryPublishAsync(WorkflowDefinition definition, Func<IReadOnlyCollection<WorkflowDefinition>, bool> matchesExpected,
        CancellationToken cancellationToken = default) =>
        TryWriteLatestAsync(definition, matchesExpected, promoteDraft: false, cancellationToken);

    /// <inheritdoc />
    /// <remarks>In a joined ambient transaction, a write failure aborts the transaction and propagates the exception.</remarks>
    public Task<bool> TryPromoteExistingDraftAsync(WorkflowDefinition definition, Func<IReadOnlyCollection<WorkflowDefinition>, bool> matchesExpected,
        CancellationToken cancellationToken = default) =>
        TryWriteLatestAsync(definition, matchesExpected, promoteDraft: true, cancellationToken);

    private async Task<bool> TryWriteLatestAsync(WorkflowDefinition definition, Func<IReadOnlyCollection<WorkflowDefinition>, bool> matchesExpected,
        bool promoteDraft, CancellationToken cancellationToken)
    {
        await using var dbContext = await store.CreateDbContextAsync(cancellationToken);
        await using var transaction = await BeginOwnTransactionAsync(dbContext, IsolationLevel.Serializable, cancellationToken);
        // Compare and retire only the versions of the tenant that owns the proposed version (TenantVisibility.CanReplace).
        // The tenant view also shows the "*" versions that share the definition ID; a tenant override must leave them published.
        var ownerTenantId = definition.TenantId.NormalizeTenantId();
        var ownerIsDefaultTenant = ownerTenantId == Tenant.DefaultTenantId;
        var versions = dbContext.WorkflowDefinitions.Where(version => version.DefinitionId == definition.DefinitionId &&
            (version.TenantId == ownerTenantId || ownerIsDefaultTenant && version.TenantId == null) &&
            (version.IsLatest || (promoteDraft ? version.Id == definition.Id : version.IsPublished)));
        var current = await versions.AsTracking().ToListAsync(cancellationToken);
        if (current.Count == 0 || await versions.WhereTenantCanWrite(dbContext).CountAsync(cancellationToken) != current.Count)
            return false;

        foreach (var version in current)
            await OnLoadAsync(dbContext, version, cancellationToken);
        if (!matchesExpected(current))
            return false;

        var replacing = current.SingleOrDefault(version => version.Id == definition.Id);
        if (promoteDraft && (current.Count != 2 || replacing == null || replacing.IsLatest || replacing.IsPublished || replacing.IsReadonly ||
                             replacing.IsSystem || current.Any(version => version.TenantId.NormalizeTenantId() != replacing.TenantId.NormalizeTenantId()) ||
                             !definition.IsLatest || definition.IsPublished))
        {
            return false;
        }

        if (replacing != null)
        {
            if (replacing.TenantId != definition.TenantId || replacing.Version != definition.Version)
                return false;

            var entry = dbContext.Entry(replacing);
            entry.CurrentValues.SetValues(definition);
            entry.Property("Data").CurrentValue = SerializeState(definition);
            entry.Property("UsableAsActivity").CurrentValue = definition.Options.UsableAsActivity;
        }
        else
        {
            if (definition.TenantId.NormalizeTenantId() != dbContext.TenantId.NormalizeTenantId() &&
                !(definition.TenantId == Tenant.AgnosticTenantId && SharedTenantWriteScope.IsGranted(typeof(WorkflowDefinition))))
                return false;

            dbContext.WorkflowDefinitions.Add(definition);
            await OnSaveAsync(dbContext, definition, cancellationToken);
        }

        foreach (var version in current.Where(version => version.Id != definition.Id))
        {
            if (!promoteDraft)
            {
                version.IsPublished = false;
            }
            version.IsLatest = false;
        }

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            await CommitOwnTransactionAsync(transaction, cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException) when (transaction != null)
        {
            return false;
        }
        catch (DbUpdateException exception) when (transaction != null && DbExceptionClassifier.IsDuplicateKey(exception))
        {
            return false;
        }
        catch (Exception exception) when (transaction == null)
        {
            AbortJoinedTransaction(exception);
            throw;
        }
    }

    /// <inheritdoc />
    public bool SupportsDeletion(WorkflowDefinitionDeletionPlan plan) => true;

    /// <inheritdoc />
    /// <remarks>In a joined ambient transaction, a write failure aborts the transaction and propagates the exception.</remarks>
    public async Task<bool> TryDeleteAsync(WorkflowDefinitionDeletionPlan plan, CancellationToken cancellationToken = default)
    {
        await using var dbContext = await store.CreateDbContextAsync(cancellationToken);
        await using var transaction = await BeginOwnTransactionAsync(dbContext, IsolationLevel.Serializable, cancellationToken);
        var current = await dbContext.WorkflowDefinitions.AsTracking().Where(version => plan.DefinitionIds.Contains(version.DefinitionId)).ToListAsync(cancellationToken);
        if (!plan.Matches(current))
            return false;

        var removedIds = plan.Deleted.Select(version => version.Id).ToArray();
        var promotedIds = plan.Promoted.Select(version => version.Id).ToArray();
        var changedIds = removedIds.Concat(promotedIds).ToArray();
        if (await dbContext.WorkflowDefinitions.WhereTenantCanWrite(dbContext).CountAsync(version => changedIds.Contains(version.Id), cancellationToken) != changedIds.Length)
            return false;

        dbContext.WorkflowDefinitions.RemoveRange(current.Where(version => removedIds.Contains(version.Id)));
        foreach (var survivor in current.Where(version => promotedIds.Contains(version.Id)))
            survivor.IsLatest = true;

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            await CommitOwnTransactionAsync(transaction, cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException) when (transaction != null)
        {
            return false;
        }
        catch (Exception exception) when (transaction == null)
        {
            AbortJoinedTransaction(exception);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task SaveManyAsync(IEnumerable<WorkflowDefinition> definitions, CancellationToken cancellationToken = default)
    {
        await store.SaveManyAsync(definitions, OnSaveAsync, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<WorkflowDefinitionUpdateResult> TryUpdateLatestAsync(
        WorkflowDefinitionFilter filter,
        Func<WorkflowDefinition, bool> matchesExpected,
        Func<WorkflowDefinition, WorkflowDefinition> update,
        CancellationToken cancellationToken = default)
    {
        await using var dbContext = await store.CreateDbContextAsync(cancellationToken);
        await using var transaction = await BeginOwnTransactionAsync(dbContext, null, cancellationToken);

        var queryable = Filter(dbContext.WorkflowDefinitions.AsTracking(), filter);

        if (filter.TenantAgnostic)
            queryable = queryable.IgnoreQueryFilters();

        var current = await queryable.WhereTenantCanWrite(dbContext).OrderBy(x => x.CreatedAt).FirstOrDefaultAsync(cancellationToken);

        if (current == null)
            return WorkflowDefinitionUpdateResult.NotFound();

        await OnLoadAsync(dbContext, current, cancellationToken);

        if (!matchesExpected(current))
            return WorkflowDefinitionUpdateResult.Conflict();

        var expected = current.ShallowClone();
        var expectedData = (string?)dbContext.Entry(current).Property("Data").CurrentValue;

        // Preserve shadow state while loading, then keep the callback outside change tracking.
        dbContext.Entry(current).State = EntityState.Detached;

        var next = update(current);
        var nextData = SerializeState(next);
        var nextUsableAsActivity = next.Options.UsableAsActivity;

        if (next.Id != expected.Id)
        {
            try
            {
                var unmarked = await dbContext.WorkflowDefinitions.WhereTenantCanWrite(dbContext)
                    .Where(MatchesLoadedSnapshot(dbContext, expected, expectedData))
                    .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.IsLatest, false), cancellationToken);

                if (unmarked == 0)
                    return WorkflowDefinitionUpdateResult.Conflict();

                next.TenantId ??= dbContext.TenantId.NormalizeTenantId();
                dbContext.WorkflowDefinitions.Add(next);
                dbContext.Entry(next).Property("Data").CurrentValue = nextData;
                dbContext.Entry(next).Property("UsableAsActivity").CurrentValue = nextUsableAsActivity;
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (Exception exception) when (transaction == null)
            {
                AbortJoinedTransaction(exception);
                throw;
            }

            await CommitOwnTransactionAsync(transaction, cancellationToken);
            return WorkflowDefinitionUpdateResult.Updated(next);
        }

        var updated = await dbContext.WorkflowDefinitions.WhereTenantCanWrite(dbContext)
            .Where(MatchesLoadedSnapshot(dbContext, expected, expectedData))
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(x => x.Name, next.Name)
                    .SetProperty(x => x.Description, next.Description)
                    .SetProperty(x => x.StringData, next.StringData)
                    .SetProperty(x => x.MaterializerName, next.MaterializerName)
                    .SetProperty(x => x.OriginalSource, next.OriginalSource)
                    .SetProperty(x => x.ToolVersion, next.ToolVersion)
                    .SetProperty(x => x.IsReadonly, next.IsReadonly)
                    .SetProperty(x => EF.Property<string?>(x, "Data"), nextData)
                    .SetProperty(x => EF.Property<bool?>(x, "UsableAsActivity"), nextUsableAsActivity),
                cancellationToken);

        if (updated == 0)
            return WorkflowDefinitionUpdateResult.Conflict();

        await CommitOwnTransactionAsync(transaction, cancellationToken);
        return WorkflowDefinitionUpdateResult.Updated(next);
    }

    /// <summary>
    /// Begins a transaction this store owns, or returns <c>null</c> after joining the caller's ambient transaction.
    /// </summary>
    /// <remarks>
    /// EF Core cannot begin a transaction on a connection enlisted in an ambient <see cref="System.Transactions.Transaction"/>.
    /// Inside one, the writes join it and the caller decides whether they commit. The connection is enlisted explicitly,
    /// because a connection string can turn automatic enlistment off (<c>Enlist=false</c>), and a write that did not join
    /// would commit on its own and survive the caller's rollback. A connection that cannot enlist fails before writing.
    /// A method that needs serializable isolation refuses a weaker ambient transaction rather than run with less
    /// protection than it relies on.
    /// </remarks>
    private static async Task<IDbContextTransaction?> BeginOwnTransactionAsync(DbContext dbContext, IsolationLevel? isolationLevel, CancellationToken cancellationToken)
    {
        var ambientTransaction = System.Transactions.Transaction.Current;

        if (ambientTransaction == null)
        {
            return isolationLevel is { } level
                ? await dbContext.Database.BeginTransactionAsync(level, cancellationToken)
                : await dbContext.Database.BeginTransactionAsync(cancellationToken);
        }

        if (isolationLevel == IsolationLevel.Serializable && ambientTransaction.IsolationLevel != System.Transactions.IsolationLevel.Serializable)
            throw new InvalidOperationException("This workflow definition write requires a serializable transaction when it runs inside an ambient transaction.");

        await dbContext.Database.OpenConnectionAsync(cancellationToken);

        try
        {
            dbContext.Database.GetDbConnection().EnlistTransaction(ambientTransaction);
        }
        catch (Exception exception) when (exception is NotSupportedException or InvalidOperationException)
        {
            throw new InvalidOperationException("This workflow definition write runs inside an ambient transaction, but its database connection could not join it.", exception);
        }

        // EF Core does not see an explicit enlistment, and would otherwise begin its own transaction for a multi-statement save.
        dbContext.Database.AutoTransactionBehavior = AutoTransactionBehavior.Never;
        return null;
    }

    /// <summary>
    /// Aborts the caller's ambient transaction after a joined write failed part of the way through.
    /// </summary>
    /// <remarks>
    /// A write of several statements has no transaction of its own inside an ambient one, and some databases (Oracle)
    /// keep the statements that succeeded. Rethrowing alone would let a caller that handles the exception complete its
    /// scope and commit half of the write, for example a definition with no latest version. Aborting the transaction
    /// makes the caller's scope throw <see cref="System.Transactions.TransactionAbortedException"/> instead.
    /// </remarks>
    private static void AbortJoinedTransaction(Exception exception) => System.Transactions.Transaction.Current?.Rollback(exception);

    /// <summary>
    /// Commits a transaction this store began. A joined ambient transaction is committed by its owner.
    /// </summary>
    private static Task CommitOwnTransactionAsync(IDbContextTransaction? transaction, CancellationToken cancellationToken) =>
        transaction?.CommitAsync(cancellationToken) ?? Task.CompletedTask;

    /// <summary>
    /// Compares the stored graph, metadata and access flags before applying a draft mutation.
    /// </summary>
    private static Expression<Func<WorkflowDefinition, bool>> MatchesLoadedSnapshot(DbContext dbContext, WorkflowDefinition expected, string? expectedData)
    {
        var matchesColumns = MatchesLoadedColumns(expected, expectedData);
        var matchesGraph = MatchesLoadedGraph(dbContext, expected.StringData);
        var row = matchesColumns.Parameters[0];
        var graph = ReplacingExpressionVisitor.Replace(matchesGraph.Parameters[0], row, matchesGraph.Body);
        return Expression.Lambda<Func<WorkflowDefinition, bool>>(Expression.AndAlso(matchesColumns.Body, graph), row);
    }

    /// <summary>
    /// Compares the stored graph exactly. Where the provider stores it in a native JSON column, this goes through
    /// <see cref="WorkflowDefinitionDbFunctions.JsonTextEquals"/>, which compares the database's own serialization of
    /// both sides. A null graph is compared with <c>IS NULL</c>.
    /// </summary>
    private static Expression<Func<WorkflowDefinition, bool>> MatchesLoadedGraph(DbContext dbContext, string? expectedStringData)
    {
        if (expectedStringData == null || dbContext.Model.FindDbFunction(WorkflowDefinitionDbFunctions.JsonTextEqualsMethod) == null)
            return x => x.StringData == expectedStringData;

        return x => WorkflowDefinitionDbFunctions.JsonTextEquals(x.StringData, expectedStringData);
    }

    private static Expression<Func<WorkflowDefinition, bool>> MatchesLoadedColumns(WorkflowDefinition expected, string? expectedData) =>
        x => x.Id == expected.Id
             && x.Version == expected.Version
             && x.IsLatest
             && x.Name == expected.Name
             && x.Description == expected.Description
             && x.MaterializerName == expected.MaterializerName
             && x.OriginalSource == expected.OriginalSource
             && x.ToolVersion == expected.ToolVersion
             && x.IsReadonly == expected.IsReadonly
             && (x.IsSystem == expected.IsSystem || (!expected.IsSystem && x.IsSystem == null!))
             && x.IsPublished == expected.IsPublished
             && x.TenantId == expected.TenantId
             && EF.Property<string?>(x, "Data") == expectedData;

    /// <inheritdoc />
    public async Task<long> DeleteAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default)
    {
        await using var dbContext = await store.CreateDbContextAsync(cancellationToken);
        var set = dbContext.WorkflowDefinitions;
        var queryable = set.AsQueryable();
        
        if (filter.TenantAgnostic)
            queryable = queryable.IgnoreQueryFilters();
        
        var ids = await Filter(queryable, filter).Select(x => x.Id).Distinct().ToListAsync(cancellationToken);
        return await store.DeleteWhereAsync(x => ids.Contains(x.Id), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> AnyAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default)
    {
        return await store.QueryAsync(queryable => Filter(queryable, filter), filter.TenantAgnostic, cancellationToken).Any();
    }

    /// <inheritdoc />
    public async Task<long> CountDistinctAsync(CancellationToken cancellationToken = default)
    {
        return await store.CountAsync(x => true, x => x.DefinitionId, false, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> GetIsNameUnique(string name, string? definitionId = null, CancellationToken cancellationToken = default)
    {
        var exists = await store.AnyAsync(x => x.Name == name && x.DefinitionId != definitionId, false, cancellationToken);
        return !exists;
    }

    private ValueTask OnSaveAsync(ManagementElsaDbContext managementElsaDbContext, WorkflowDefinition entity, CancellationToken cancellationToken)
    {
        // PostgreSQL, MySQL and SQLite treat NULLs as distinct in unique indexes. Stamp the default tenant ("") even when
        // multitenancy is off (ApplyTenantId is a no-op then) so (DefinitionId, TenantId, Version) stays unique.
        entity.TenantId ??= managementElsaDbContext.TenantId.NormalizeTenantId();
        WorkflowDefinitionStateCodec.Write(managementElsaDbContext, entity, payloadSerializer);
        return ValueTask.CompletedTask;
    }

    private string SerializeState(WorkflowDefinition entity) => WorkflowDefinitionStateCodec.Serialize(entity, payloadSerializer);

    private ValueTask OnLoadAsync(ManagementElsaDbContext managementElsaDbContext, WorkflowDefinition? entity, CancellationToken cancellationToken)
    {
        if (entity == null)
        {
            return ValueTask.CompletedTask;
        }
        try
        {
            WorkflowDefinitionStateCodec.Read(managementElsaDbContext, entity, payloadSerializer);
        }
        catch (Exception exp)
        {
            logger.LogError(exp, "Could not deserialize workflow definition state: {DefinitionId}. Reverting to default state", entity.DefinitionId);
        }
        return ValueTask.CompletedTask;
    }

    private IQueryable<WorkflowDefinition> Filter(IQueryable<WorkflowDefinition> queryable, WorkflowDefinitionFilter filter)
    {
        var definitionId = filter.DefinitionId ?? filter.DefinitionHandle?.DefinitionId;
        var versionOptions = filter.VersionOptions ?? filter.DefinitionHandle?.VersionOptions;
        var id = filter.Id ?? filter.DefinitionHandle?.DefinitionVersionId;
        
        if (definitionId != null) queryable = queryable.Where(x => x.DefinitionId == definitionId);
        if (filter.DefinitionIds != null) queryable = queryable.Where(x => filter.DefinitionIds.Contains(x.DefinitionId));
        if (id != null) queryable = queryable.Where(x => x.Id == id);
        if (filter.Ids != null) queryable = queryable.Where(x => filter.Ids.Contains(x.Id));
        if (versionOptions != null) queryable = queryable.WithVersion(versionOptions.Value);
        if (filter.MaterializerName != null) queryable = queryable.Where(x => x.MaterializerName == filter.MaterializerName);
        if (filter.Name != null) queryable = queryable.Where(x => x.Name == filter.Name);
        if (filter.Names != null) queryable = queryable.Where(x => filter.Names.Contains(x.Name!));
        if (filter.UsableAsActivity != null) queryable = queryable.Where(x => EF.Property<bool>(x, "UsableAsActivity") == filter.UsableAsActivity);
        if (!string.IsNullOrWhiteSpace(filter.SearchTerm)) queryable = queryable.Where(x => x.Name!.ToLower().Contains(filter.SearchTerm.ToLower()) || x.Description!.ToLower().Contains(filter.SearchTerm.ToLower()) || x.Id.Contains(filter.SearchTerm) || x.DefinitionId.Contains(filter.SearchTerm));

        // TEMP: IsSystem may be null when upgrading from older versions of Elsa to 3.2. See issue #5366.
        // In a future version, we should remove this check and simply do queryable.Where(x => x.IsSystem == filter.IsSystem).
        if (filter.IsSystem != null)
            queryable = filter.IsSystem == true
                ? queryable.Where(x => x.IsSystem == true)
#pragma warning disable CS0472 // The result of the expression is always the same since a value of this type is never equal to 'null'
                : queryable.Where(x => x.IsSystem == false || x.IsSystem == null!);
#pragma warning restore CS0472 // The result of the expression is always the same since a value of this type is never equal to 'null'

        if (filter.IsReadonly != null) queryable = queryable.Where(x => x.IsReadonly == filter.IsReadonly);
        return queryable;
    }

    private IQueryable<WorkflowDefinition> Paginate(IQueryable<WorkflowDefinition> queryable, PageArgs? pageArgs)
    {
        if (pageArgs?.Offset != null) queryable = queryable.Skip(pageArgs.Offset.Value);
        if (pageArgs?.Limit != null) queryable = queryable.Take(pageArgs.Limit.Value);
        return queryable;
    }

    // Preserve the established CLR identity for hosts that configure a serialization alias for this shadow state.
    internal sealed class WorkflowDefinitionState
    {
        [JsonConstructor]
        public WorkflowDefinitionState()
        {
        }

        public WorkflowDefinitionState(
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
