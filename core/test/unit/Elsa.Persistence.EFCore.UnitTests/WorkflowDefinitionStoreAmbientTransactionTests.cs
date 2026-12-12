using System.Data.Common;
using System.Transactions;
using Elsa.Persistence.EFCore.Extensions;
using Elsa.Persistence.EFCore.Modules.Management;
using Elsa.Persistence.EFCore.Sqlite;
using Elsa.Workflows;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Oracle.ManagedDataAccess.Client;

namespace Elsa.Persistence.EFCore.UnitTests;

/// <summary>
/// The workflow definition store began its own transaction for every conditional write. Inside a caller's
/// <see cref="TransactionScope"/>, EF Core refuses to begin one, so draft saves, promotion and publication threw
/// before writing. The store now joins the caller's transaction and commits only a transaction it began.
/// </summary>
/// <remarks>
/// Microsoft.Data.Sqlite does not support ambient transactions, so the tests that join one run only against the
/// PostgreSQL and Oracle databases named by <see cref="PostgreSqlConnectionVariable"/> and
/// <see cref="OracleConnectionVariable"/>.
/// </remarks>
public class WorkflowDefinitionStoreAmbientTransactionTests
{
    private const string PostgreSqlConnectionVariable = "ELSA_EF_POSTGRES_TEST_CONNECTION";
    private const string OracleConnectionVariable = "ELSA_EF_ORACLE_TEST_CONNECTION";

    public static TheoryData<string> Providers()
    {
        var providers = new TheoryData<string> { "Sqlite" };

        foreach (var provider in NativeProviderNames())
            providers.Add(provider);

        return providers;
    }

    public static TheoryData<string> AmbientProviders()
    {
        var providers = new TheoryData<string>();

        foreach (var provider in NativeProviderNames())
            providers.Add(provider);

        return providers;
    }

    private static IEnumerable<string> NativeProviderNames()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PostgreSqlConnectionVariable)))
            yield return "PostgreSql";

        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OracleConnectionVariable)))
            yield return "Oracle";
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task UpdateLatest_WithoutAmbientTransaction_Commits(string provider)
    {
        await using var scenario = await StoreScenario.CreateAsync(provider);
        var latest = await scenario.AddAsync("v1", version: 1, isLatest: true);

        var result = await scenario.Store.TryUpdateLatestAsync(Filter(latest), _ => true, current => Successor(current, $"{latest.Id}-v2"));

        Assert.Equal(WorkflowDefinitionUpdateOutcome.Updated, result.Outcome);
        Assert.Equal($"{latest.Id}-v2", await scenario.FindLatestIdAsync(latest.DefinitionId));
    }

    [AmbientTransactionTheory]
    [MemberData(nameof(AmbientProviders))]
    public async Task UpdateLatest_InAmbientTransaction_CommitsWithCaller(string provider)
    {
        await using var scenario = await StoreScenario.CreateAsync(provider);
        var latest = await scenario.AddAsync("v1", version: 1, isLatest: true);
        var callerRowId = Guid.NewGuid().ToString("N");

        using (var scope = Ambient(IsolationLevel.ReadCommitted))
        {
            await scenario.AddCallerRowAsync(callerRowId);
            var result = await scenario.Store.TryUpdateLatestAsync(Filter(latest), _ => true, current => Successor(current, $"{latest.Id}-v2"));
            Assert.Equal(WorkflowDefinitionUpdateOutcome.Updated, result.Outcome);
            scope.Complete();
        }

        Assert.Equal($"{latest.Id}-v2", await scenario.FindLatestIdAsync(latest.DefinitionId));
        Assert.True(await scenario.ExistsAsync(callerRowId));
    }

    [AmbientTransactionTheory]
    [MemberData(nameof(AmbientProviders))]
    public async Task UpdateLatest_InAmbientTransaction_RollsBackWithCaller(string provider)
    {
        await using var scenario = await StoreScenario.CreateAsync(provider);
        var latest = await scenario.AddAsync("v1", version: 1, isLatest: true);
        var callerRowId = Guid.NewGuid().ToString("N");

        using (Ambient(IsolationLevel.ReadCommitted))
        {
            await scenario.AddCallerRowAsync(callerRowId);
            var result = await scenario.Store.TryUpdateLatestAsync(Filter(latest), _ => true, current => Successor(current, $"{latest.Id}-v2"));
            Assert.Equal(WorkflowDefinitionUpdateOutcome.Updated, result.Outcome);
        }

        Assert.Equal(latest.Id, await scenario.FindLatestIdAsync(latest.DefinitionId));
        Assert.False(await scenario.ExistsAsync($"{latest.Id}-v2"));
        Assert.False(await scenario.ExistsAsync(callerRowId));
    }

    /// <summary>
    /// The successor reuses an existing id, so the insert fails after the previous latest was unmarked. A caller that
    /// catches the exception and completes its scope must not commit that half of the write.
    /// </summary>
    [AmbientTransactionTheory]
    [MemberData(nameof(AmbientProviders))]
    public async Task FailedSuccessorInsert_InAmbientTransaction_AbortsCallersTransaction(string provider)
    {
        await using var scenario = await StoreScenario.CreateAsync(provider);
        var older = await scenario.AddAsync("v0", version: 1, isLatest: false);
        var latest = await scenario.AddAsync("v1", version: 2, isLatest: true, definitionId: older.DefinitionId);

        Assert.Throws<TransactionAbortedException>(() =>
        {
            using var scope = Ambient(IsolationLevel.ReadCommitted);
            Assert.ThrowsAny<DbUpdateException>(() =>
                scenario.Store.TryUpdateLatestAsync(Filter(latest), _ => true, current => Successor(current, older.Id)).GetAwaiter().GetResult());
            scope.Complete();
        });

        Assert.Equal(latest.Id, await scenario.FindLatestIdAsync(latest.DefinitionId));
    }

    /// <summary>
    /// A failure right after the statement that clears IsLatest, before the successor is inserted, aborts the
    /// caller's transaction too, so the definition never ends up with no latest version.
    /// </summary>
    [AmbientTransactionTheory]
    [MemberData(nameof(AmbientProviders))]
    public async Task FailureAfterClearingLatest_InAmbientTransaction_AbortsCallersTransaction(string provider)
    {
        await using var scenario = await StoreScenario.CreateAsync(provider);
        var latest = await scenario.AddAsync("v1", version: 1, isLatest: true);
        scenario.FailAfterClearingLatest();

        Assert.Throws<TransactionAbortedException>(() =>
        {
            using var scope = Ambient(IsolationLevel.ReadCommitted);
            Assert.Throws<InjectedFailureException>(() =>
                scenario.Store.TryUpdateLatestAsync(Filter(latest), _ => true, current => Successor(current, $"{latest.Id}-v2")).GetAwaiter().GetResult());
            scope.Complete();
        });

        Assert.Equal(latest.Id, await scenario.FindLatestIdAsync(latest.DefinitionId));
    }

    /// <summary>
    /// A conflict is reported before anything is written, so the caller's transaction stays usable.
    /// </summary>
    [AmbientTransactionTheory]
    [MemberData(nameof(AmbientProviders))]
    public async Task Conflict_InAmbientTransaction_LeavesCallersTransactionUsable(string provider)
    {
        await using var scenario = await StoreScenario.CreateAsync(provider);
        var latest = await scenario.AddAsync("v1", version: 1, isLatest: true);
        var callerRowId = Guid.NewGuid().ToString("N");

        using (var scope = Ambient(IsolationLevel.ReadCommitted))
        {
            var result = await scenario.Store.TryUpdateLatestAsync(Filter(latest), _ => false, current => Successor(current, $"{latest.Id}-v2"));
            Assert.Equal(WorkflowDefinitionUpdateOutcome.Conflict, result.Outcome);
            await scenario.AddCallerRowAsync(callerRowId);
            scope.Complete();
        }

        Assert.Equal(latest.Id, await scenario.FindLatestIdAsync(latest.DefinitionId));
        Assert.True(await scenario.ExistsAsync(callerRowId));
    }

    /// <summary>
    /// With <c>Enlist=false</c> the connection does not join the ambient transaction on open. The store must still
    /// write inside the caller's transaction rather than commit on its own.
    /// </summary>
    [AmbientTransactionTheory]
    [MemberData(nameof(AmbientProviders))]
    public async Task UpdateLatest_InAmbientTransactionWithoutAutomaticEnlistment_RollsBackWithCaller(string provider)
    {
        await using var scenario = await StoreScenario.CreateAsync(provider, automaticEnlistment: false);
        var latest = await scenario.AddAsync("v1", version: 1, isLatest: true);

        using (Ambient(IsolationLevel.ReadCommitted))
        {
            var result = await scenario.Store.TryUpdateLatestAsync(Filter(latest), _ => true, current => Successor(current, $"{latest.Id}-v2"));
            Assert.Equal(WorkflowDefinitionUpdateOutcome.Updated, result.Outcome);
        }

        Assert.Equal(latest.Id, await scenario.FindLatestIdAsync(latest.DefinitionId));
        Assert.False(await scenario.ExistsAsync($"{latest.Id}-v2"));
    }

    [AmbientTransactionTheory]
    [MemberData(nameof(AmbientProviders))]
    public async Task PromoteExistingDraft_InAmbientTransactionWithoutAutomaticEnlistment_RollsBackWithCaller(string provider)
    {
        await using var scenario = await StoreScenario.CreateAsync(provider, automaticEnlistment: false);
        var (latest, draft) = await scenario.AddLatestAndDraftAsync();

        using (Ambient(IsolationLevel.Serializable))
        {
            Assert.True(await scenario.Store.TryPromoteExistingDraftAsync(Promoted(draft), versions => versions.Count == 2));
        }

        Assert.Equal(latest.Id, await scenario.FindLatestIdAsync(latest.DefinitionId));
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task FailedSuccessorInsert_WithoutAmbientTransaction_KeepsPreviousLatest(string provider)
    {
        await using var scenario = await StoreScenario.CreateAsync(provider);
        var older = await scenario.AddAsync("v0", version: 1, isLatest: false);
        var latest = await scenario.AddAsync("v1", version: 2, isLatest: true, definitionId: older.DefinitionId);

        await Assert.ThrowsAnyAsync<DbUpdateException>(() =>
            scenario.Store.TryUpdateLatestAsync(Filter(latest), _ => true, current => Successor(current, older.Id)));

        Assert.Equal(latest.Id, await scenario.FindLatestIdAsync(latest.DefinitionId));
    }

    /// <summary>
    /// Microsoft.Data.Sqlite cannot join an ambient transaction, so the store fails before writing rather than commit
    /// outside the caller's transaction.
    /// </summary>
    [Fact]
    public async Task UpdateLatest_InAmbientTransaction_FailsBeforeWritingWhenTheProviderCannotJoin()
    {
        await using var scenario = await StoreScenario.CreateAsync("Sqlite");
        var latest = await scenario.AddAsync("v1", version: 1, isLatest: true);

        using (var scope = Ambient(IsolationLevel.ReadCommitted))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                scenario.Store.TryUpdateLatestAsync(Filter(latest), _ => true, current => Successor(current, $"{latest.Id}-v2")));
            scope.Complete();
        }

        Assert.Equal(latest.Id, await scenario.FindLatestIdAsync(latest.DefinitionId));
        Assert.False(await scenario.ExistsAsync($"{latest.Id}-v2"));
    }

    [AmbientTransactionTheory]
    [MemberData(nameof(AmbientProviders))]
    public async Task PromoteExistingDraft_InSerializableAmbientTransaction_CommitsWithCaller(string provider)
    {
        await using var scenario = await StoreScenario.CreateAsync(provider);
        var (latest, draft) = await scenario.AddLatestAndDraftAsync();

        using (var scope = Ambient(IsolationLevel.Serializable))
        {
            Assert.True(await scenario.Store.TryPromoteExistingDraftAsync(Promoted(draft), versions => versions.Count == 2));
            scope.Complete();
        }

        Assert.Equal(draft.Id, await scenario.FindLatestIdAsync(latest.DefinitionId));
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task PromoteExistingDraft_InWeakerAmbientTransaction_IsRefused(string provider)
    {
        await using var scenario = await StoreScenario.CreateAsync(provider);
        var (latest, draft) = await scenario.AddLatestAndDraftAsync();

        using (var scope = Ambient(IsolationLevel.ReadCommitted))
        {
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                scenario.Store.TryPromoteExistingDraftAsync(Promoted(draft), versions => versions.Count == 2));
            Assert.Contains("requires a serializable transaction", exception.Message, StringComparison.Ordinal);
            scope.Complete();
        }

        Assert.Equal(latest.Id, await scenario.FindLatestIdAsync(latest.DefinitionId));
    }

    public sealed class AmbientTransactionTheoryAttribute : TheoryAttribute
    {
        public AmbientTransactionTheoryAttribute()
        {
            if (!NativeProviderNames().Any())
                Skip = $"Set {PostgreSqlConnectionVariable} or {OracleConnectionVariable}; SQLite does not support ambient transactions.";
        }
    }

    private static TransactionScope Ambient(IsolationLevel isolationLevel) =>
        new(TransactionScopeOption.Required, new TransactionOptions { IsolationLevel = isolationLevel }, TransactionScopeAsyncFlowOption.Enabled);

    private static WorkflowDefinitionFilter Filter(WorkflowDefinition definition) => new() { Id = definition.Id, DefinitionId = definition.DefinitionId };

    private static WorkflowDefinition Successor(WorkflowDefinition current, string id)
    {
        var next = current.ShallowClone();
        next.Id = id;
        next.Version = current.Version + 1;
        next.IsLatest = true;
        next.IsPublished = false;
        return next;
    }

    private static WorkflowDefinition Promoted(WorkflowDefinition draft)
    {
        var promoted = draft.ShallowClone();
        promoted.IsLatest = true;
        return promoted;
    }

    private sealed class StoreScenario(ServiceProvider services, Func<ValueTask> cleanup) : IAsyncDisposable
    {
        private readonly IServiceScope _scope = services.CreateScope();

        public void FailAfterClearingLatest() => services.GetRequiredService<FailAfterClearingLatestInterceptor>().Armed = true;

        public EFCoreWorkflowDefinitionStore Store => new(
            _scope.ServiceProvider.GetRequiredService<EntityStore<ManagementElsaDbContext, WorkflowDefinition>>(),
            services.GetRequiredService<IPayloadSerializer>(),
            NullLogger<EFCoreWorkflowDefinitionStore>.Instance);

        public static async Task<StoreScenario> CreateAsync(string provider, bool automaticEnlistment = true)
        {
            var enlist = automaticEnlistment ? "" : ";Enlist=false";
            var failure = new FailAfterClearingLatestInterceptor();
            var serviceCollection = new ServiceCollection().AddLogging().AddSingleton(CreateSerializer()).AddSingleton(failure);
            Func<ValueTask> cleanup = () => ValueTask.CompletedTask;

            switch (provider)
            {
                case "Sqlite":
                    var databasePath = Path.Join(Path.GetTempPath(), $"elsa-ambient-{Guid.NewGuid():N}.db");
                    serviceCollection
                        .AddSqliteEntityModelCreatingHandlers()
                        .AddDbContextFactory<ManagementElsaDbContext>((_, builder) => builder
                            .UseElsaSqlite(typeof(ManagementDbContextFactory).Assembly, $"Data Source={databasePath};Default Timeout=5")
                            .EnableServiceProviderCaching(false)
                            .AddInterceptors(failure));
                    cleanup = () =>
                    {
                        SqliteConnection.ClearAllPools();
                        File.Delete(databasePath);
                        return ValueTask.CompletedTask;
                    };
                    break;
                case "PostgreSql":
                    var postgreSql = Environment.GetEnvironmentVariable(PostgreSqlConnectionVariable)! + enlist;
                    serviceCollection.AddPostgreSqlEntityModelCreatingHandlers().AddDbContextFactory<ManagementElsaDbContext>((_, builder) => builder
                        .UseElsaPostgreSql(typeof(Elsa.Persistence.EFCore.PostgreSql.Migrations.Management.TenantScopedDefinitionIds).Assembly, postgreSql)
                        .EnableServiceProviderCaching(false)
                            .AddInterceptors(failure));
                    break;
                case "Oracle":
                    var oracle = Environment.GetEnvironmentVariable(OracleConnectionVariable)! + enlist;
                    var options = new ElsaDbContextOptions { SchemaName = new OracleConnectionStringBuilder(oracle).UserID.ToUpperInvariant() }.ConfigureOracle();
                    serviceCollection.AddDbContextFactory<ManagementElsaDbContext>((_, builder) => builder
                        .UseElsaOracle(typeof(Elsa.Persistence.EFCore.Oracle.Migrations.Management.TenantScopedDefinitionIds).Assembly, oracle, options)
                        .EnableServiceProviderCaching(false)
                            .AddInterceptors(failure));
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(provider), provider, null);
            }

            var scenario = new StoreScenario(
                serviceCollection.AddScoped<EntityStore<ManagementElsaDbContext, WorkflowDefinition>>().BuildServiceProvider(),
                cleanup);
            await using var dbContext = await scenario.CreateDbContextAsync();

            if (provider == "Sqlite")
                await dbContext.Database.EnsureCreatedAsync();
            else
                await dbContext.Database.MigrateAsync();

            return scenario;
        }

        public async Task<WorkflowDefinition> AddAsync(string suffix, int version, bool isLatest, string? definitionId = null)
        {
            var definition = new WorkflowDefinition
            {
                Id = $"{Guid.NewGuid():N}-{suffix}",
                DefinitionId = definitionId ?? $"definition-{Guid.NewGuid():N}",
                Name = "Definition",
                Version = version,
                IsLatest = isLatest,
                MaterializerName = "Json",
                TenantId = ""
            };

            await Store.SaveAsync(definition);
            return definition;
        }

        public async Task<(WorkflowDefinition Latest, WorkflowDefinition Draft)> AddLatestAndDraftAsync()
        {
            var latest = await AddAsync("published", version: 1, isLatest: true);
            latest.IsPublished = true;
            await Store.SaveAsync(latest);
            var draft = await AddAsync("draft", version: 2, isLatest: false, definitionId: latest.DefinitionId);

            // Promote the draft as stored, as the publisher does: Oracle reads the default tenant back as null.
            var stored = await Store.FindAsync(new WorkflowDefinitionFilter { Id = draft.Id, TenantAgnostic = true });
            return (latest, stored!);
        }

        /// <summary>
        /// Writes a row through a separate context, as the caller's own work in the same transaction would.
        /// </summary>
        public async Task AddCallerRowAsync(string id)
        {
            await using var dbContext = await CreateDbContextAsync();
            dbContext.WorkflowDefinitions.Add(new WorkflowDefinition
            {
                Id = id,
                DefinitionId = $"caller-{id}",
                Name = "Caller",
                Version = 1,
                IsLatest = true,
                MaterializerName = "Json",
                TenantId = ""
            });
            await dbContext.SaveChangesAsync();
        }

        public async Task<string?> FindLatestIdAsync(string definitionId)
        {
            await using var dbContext = await CreateDbContextAsync();
            var latest = await dbContext.WorkflowDefinitions.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.DefinitionId == definitionId && x.IsLatest).Select(x => x.Id).ToListAsync();
            return Assert.Single(latest);
        }

        public async Task<bool> ExistsAsync(string id)
        {
            await using var dbContext = await CreateDbContextAsync();
            return await dbContext.WorkflowDefinitions.IgnoreQueryFilters().AnyAsync(x => x.Id == id);
        }

        public Task<ManagementElsaDbContext> CreateDbContextAsync() =>
            services.GetRequiredService<IDbContextFactory<ManagementElsaDbContext>>().CreateDbContextAsync();

        public async ValueTask DisposeAsync()
        {
            _scope.Dispose();
            await services.DisposeAsync();
            await cleanup();
        }

        private static IPayloadSerializer CreateSerializer()
        {
            var serializer = Substitute.For<IPayloadSerializer>();
            serializer.Serialize(Arg.Any<object>()).Returns("{}");
            return serializer;
        }
    }

    private sealed class InjectedFailureException() : Exception("Injected after the statement that clears IsLatest.");

    private sealed class FailAfterClearingLatestInterceptor : DbCommandInterceptor
    {
        public volatile bool Armed;

        public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (Armed && command.CommandText.Contains("UPDATE", StringComparison.OrdinalIgnoreCase) && command.CommandText.Contains("\"IsLatest\" = ", StringComparison.Ordinal))
            {
                Armed = false;
                throw new InjectedFailureException();
            }

            return ValueTask.FromResult(result);
        }
    }
}
