using Elsa.Persistence.EFCore.Extensions;
using Elsa.Persistence.EFCore.Modules.Management;
using Elsa.Persistence.EFCore.Sqlite;
using Elsa.Workflows;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Oracle.ManagedDataAccess.Client;

namespace Elsa.Persistence.EFCore.UnitTests;

/// <summary>
/// <see cref="EFCoreWorkflowDefinitionStore.TryUpdateLatestAsync"/> only writes when the stored row still matches the
/// snapshot it loaded. Oracle stores <c>StringData</c> as a native JSON column, and a JSON object does not compare with a
/// text bind, so an unchanged draft with a graph was reported as a conflict. Oracle now compares both documents serialized
/// as UTF-8; other providers keep comparing text. Both stay exact, so a rewrite that only reorders keys is still a conflict.
/// </summary>
public class WorkflowDefinitionStoreJsonSnapshotTests
{
    private const string OracleConnectionVariable = "ELSA_EF_ORACLE_TEST_CONNECTION";
    private const string Graph = """{"root":{"type":"Elsa.Sequence","activities":[{"id":"a"}]}}""";
    private static readonly System.Reflection.MethodInfo JsonTextEqualsMethod = typeof(WorkflowDefinitionDbFunctions).GetMethod(nameof(WorkflowDefinitionDbFunctions.JsonTextEquals))!;
    private const string ChangedGraph = """{"root":{"type":"Elsa.Sequence","activities":[{"id":"b"}]}}""";
    private const string ReorderedGraph = """{"root":{"activities":[{"id":"a"}],"type":"Elsa.Sequence"}}""";
    private const string GraphOracleNormalizes = "{ \"root\": {\"type\": \"Elsa.Sequence\", \"weight\": 2.50, \"label\": \"caf\\u00e9\"} }";

    [Fact]
    public void OracleManagementModel_ComparesStringDataTextExactly()
    {
        using var dbContext = CreateOfflineContext("Oracle");

        var sql = dbContext.WorkflowDefinitions
            .Where(x => WorkflowDefinitionDbFunctions.JsonTextEquals(x.StringData, Graph))
            .ToQueryString();

        Assert.NotNull(dbContext.Model.FindDbFunction(JsonTextEqualsMethod));
        Assert.Contains("DBMS_LOB.COMPARE(JSON_QUERY(\"w\".\"StringData\", '$' RETURNING BLOB), JSON_QUERY(", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("JSON_EQUAL", sql, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Sqlite")]
    [InlineData("SqlServer")]
    [InlineData("PostgreSql")]
    public void OtherProviders_KeepComparingStringDataAsText(string provider)
    {
        using var dbContext = CreateOfflineContext(provider);

        Assert.Null(dbContext.Model.FindDbFunction(JsonTextEqualsMethod));
    }

    [Fact]
    public void JsonTextEquals_CannotRunOutsideAQuery()
    {
        Assert.Throws<InvalidOperationException>(() => WorkflowDefinitionDbFunctions.JsonTextEquals(Graph, Graph));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sqlite_UnchangedGraphIsUpdated(bool successor)
    {
        await using var scenario = await StoreScenario.CreateSqliteAsync();
        await VerifyUnchangedGraphIsUpdatedAsync(scenario, Graph, successor);
    }

    [Fact]
    public async Task Sqlite_ConcurrentGraphChangeIsAConflict()
    {
        await using var scenario = await StoreScenario.CreateSqliteAsync();
        await VerifyConcurrentGraphChangeIsAConflictAsync(scenario);
    }

    [Fact]
    public async Task Sqlite_ConcurrentKeyReorderIsAConflict()
    {
        await using var scenario = await StoreScenario.CreateSqliteAsync();
        await VerifyConcurrentGraphChangeIsAConflictAsync(scenario, ReorderedGraph);
    }

    [Fact]
    public async Task Sqlite_NullGraphIsUpdated()
    {
        await using var scenario = await StoreScenario.CreateSqliteAsync();
        await VerifyUnchangedGraphIsUpdatedAsync(scenario, null, successor: false);
    }

    [NativeOracleTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Oracle_UnchangedGraphIsUpdated(bool successor)
    {
        await using var scenario = await StoreScenario.CreateOracleAsync(Environment.GetEnvironmentVariable(OracleConnectionVariable)!);
        await VerifyUnchangedGraphIsUpdatedAsync(scenario, Graph, successor);
    }

    [NativeOracleFact]
    public async Task Oracle_LargeGraphIsUpdated()
    {
        var activities = string.Join(",", Enumerable.Range(0, 2_000).Select(index => $$"""{"id":"activity-{{index}}","type":"Elsa.WriteLine"}"""));
        var largeGraph = """{"root":{"type":"Elsa.Sequence","activities":[""" + activities + "]}}";
        await using var scenario = await StoreScenario.CreateOracleAsync(Environment.GetEnvironmentVariable(OracleConnectionVariable)!, largeData: true);

        Assert.True(largeGraph.Length > 32_767);
        await VerifyUnchangedGraphIsUpdatedAsync(scenario, largeGraph, successor: true);
    }

    [NativeOracleFact]
    public async Task Oracle_ConcurrentGraphChangeIsAConflict()
    {
        await using var scenario = await StoreScenario.CreateOracleAsync(Environment.GetEnvironmentVariable(OracleConnectionVariable)!);
        await VerifyConcurrentGraphChangeIsAConflictAsync(scenario);
    }

    [NativeOracleFact]
    public async Task Oracle_ConcurrentKeyReorderIsAConflict()
    {
        await using var scenario = await StoreScenario.CreateOracleAsync(Environment.GetEnvironmentVariable(OracleConnectionVariable)!);
        await VerifyConcurrentGraphChangeIsAConflictAsync(scenario, ReorderedGraph);
    }

    /// <summary>
    /// A database character set such as WE8MSWIN1252 cannot hold every character a graph may contain. The comparison
    /// must not convert the graph to that character set, or two different graphs compare equal.
    /// </summary>
    [NativeOracleTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Oracle_ConcurrentUnicodeGraphChangeIsAConflict(bool successor)
    {
        const string original = """{"root":{"type":"Elsa.Sequence","label":"日"}}""";
        const string changed = """{"root":{"type":"Elsa.Sequence","label":"月"}}""";
        await using var scenario = await StoreScenario.CreateOracleAsync(Environment.GetEnvironmentVariable(OracleConnectionVariable)!);
        var latest = await scenario.AddLatestAsync(original);

        var result = await scenario.Store.TryUpdateLatestAsync(
            Filter(latest),
            loaded =>
            {
                Assert.Contains("日", loaded.StringData);
                scenario.SetGraphAsync(latest.Id, changed).GetAwaiter().GetResult();
                using var verification = scenario.CreateDbContextAsync().GetAwaiter().GetResult();
                var storedGraph = verification.WorkflowDefinitions.AsNoTracking().Single(x => x.Id == latest.Id).StringData;
                Assert.Contains("月", storedGraph);
                Assert.NotEqual(loaded.StringData, storedGraph);
                return true;
            },
            current => successor ? Successor(current) : Renamed(current));

        Assert.Equal(WorkflowDefinitionUpdateOutcome.Conflict, result.Outcome);
    }

    [NativeOracleTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Oracle_UnchangedUnicodeGraphIsUpdated(bool successor)
    {
        await using var scenario = await StoreScenario.CreateOracleAsync(Environment.GetEnvironmentVariable(OracleConnectionVariable)!);
        await VerifyUnchangedGraphIsUpdatedAsync(scenario, """{"root":{"type":"Elsa.Sequence","label":"日 😀"}}""", successor);
    }

    /// <summary>
    /// Oracle stores the graph in its own form (no insignificant whitespace, <c>2.50</c> as <c>2.5</c>, escapes decoded).
    /// The text the store loads must be the text the database compares, or no edit would ever match.
    /// </summary>
    [NativeOracleFact]
    public async Task Oracle_GraphOracleNormalizesIsUpdated()
    {
        await using var scenario = await StoreScenario.CreateOracleAsync(Environment.GetEnvironmentVariable(OracleConnectionVariable)!);
        await VerifyUnchangedGraphIsUpdatedAsync(scenario, GraphOracleNormalizes, successor: true);
    }

    [NativeOracleFact]
    public async Task Oracle_NullGraphIsUpdated()
    {
        await using var scenario = await StoreScenario.CreateOracleAsync(Environment.GetEnvironmentVariable(OracleConnectionVariable)!);
        await VerifyUnchangedGraphIsUpdatedAsync(scenario, null, successor: false);
    }

    private static async Task VerifyUnchangedGraphIsUpdatedAsync(StoreScenario scenario, string? graph, bool successor)
    {
        var latest = await scenario.AddLatestAsync(graph);

        var result = await scenario.Store.TryUpdateLatestAsync(
            Filter(latest),
            _ => true,
            current => successor ? Successor(current) : Renamed(current));

        Assert.Equal(WorkflowDefinitionUpdateOutcome.Updated, result.Outcome);
        await using var dbContext = await scenario.CreateDbContextAsync();
        var stored = await dbContext.WorkflowDefinitions.AsNoTracking().Where(x => x.DefinitionId == latest.DefinitionId).ToListAsync();
        var current = Assert.Single(stored, x => x.IsLatest);
        Assert.Equal(successor ? $"{latest.Id}-v2" : latest.Id, current.Id);
        Assert.Equal("Renamed", current.Name);
    }

    private static async Task VerifyConcurrentGraphChangeIsAConflictAsync(StoreScenario scenario, string changedGraph = ChangedGraph)
    {
        var latest = await scenario.AddLatestAsync(Graph);

        var result = await scenario.Store.TryUpdateLatestAsync(
            Filter(latest),
            _ =>
            {
                // Another writer changes the graph after this caller loaded the row.
                scenario.SetGraphAsync(latest.Id, changedGraph).GetAwaiter().GetResult();
                return true;
            },
            Successor);

        Assert.Equal(WorkflowDefinitionUpdateOutcome.Conflict, result.Outcome);
        await using var dbContext = await scenario.CreateDbContextAsync();
        var stored = await dbContext.WorkflowDefinitions.AsNoTracking().Where(x => x.DefinitionId == latest.DefinitionId).ToListAsync();
        var current = Assert.Single(stored);
        Assert.Equal(latest.Id, current.Id);
        Assert.True(current.IsLatest);
    }

    private static WorkflowDefinitionFilter Filter(WorkflowDefinition definition) => new() { Id = definition.Id, DefinitionId = definition.DefinitionId };

    private static WorkflowDefinition Renamed(WorkflowDefinition current)
    {
        current.Name = "Renamed";
        return current;
    }

    private static WorkflowDefinition Successor(WorkflowDefinition current)
    {
        var next = current.ShallowClone();
        next.Id = $"{current.Id}-v2";
        next.Version = current.Version + 1;
        next.IsLatest = true;
        next.IsPublished = false;
        next.Name = "Renamed";
        return next;
    }

    private static ManagementElsaDbContext CreateOfflineContext(string provider)
    {
        var builder = new DbContextOptionsBuilder<ManagementElsaDbContext>();

        switch (provider)
        {
            case "Sqlite":
                builder.UseElsaSqlite(typeof(ManagementDbContextFactory).Assembly, "Data Source=:memory:");
                break;
            case "SqlServer":
                builder.UseElsaSqlServer(typeof(Elsa.Persistence.EFCore.SqlServer.Migrations.Management.TenantScopedDefinitionIds).Assembly, "Server=unused");
                break;
            case "PostgreSql":
                builder.UseElsaPostgreSql(typeof(Elsa.Persistence.EFCore.PostgreSql.Migrations.Management.TenantScopedDefinitionIds).Assembly, "Host=unused");
                break;
            case "Oracle":
                builder.UseElsaOracle(typeof(Elsa.Persistence.EFCore.Oracle.Migrations.Management.TenantScopedDefinitionIds).Assembly, "Data Source=unused", new ElsaDbContextOptions().ConfigureOracle());
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(provider), provider, null);
        }

        // Another test may already have cached a model built without this provider's configuration.
        builder.EnableServiceProviderCaching(false);
        var services = new ServiceCollection().AddSqliteEntityModelCreatingHandlers().BuildServiceProvider();
        return new(builder.Options, services);
    }

    private sealed class StoreScenario(ServiceProvider services, Func<ValueTask> cleanup) : IAsyncDisposable
    {
        private readonly IServiceScope _scope = services.CreateScope();

        public EFCoreWorkflowDefinitionStore Store => new(
            _scope.ServiceProvider.GetRequiredService<EntityStore<ManagementElsaDbContext, WorkflowDefinition>>(),
            services.GetRequiredService<IPayloadSerializer>(),
            NullLogger<EFCoreWorkflowDefinitionStore>.Instance);

        public static async Task<StoreScenario> CreateSqliteAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var services = CreateServices(
                    builder => builder.UseElsaSqlite(typeof(ManagementDbContextFactory).Assembly, connection.ConnectionString).UseSqlite(connection),
                    largeData: false)
                .AddSqliteEntityModelCreatingHandlers()
                .BuildServiceProvider();
            var scenario = new StoreScenario(services, connection.DisposeAsync);
            await using var dbContext = await scenario.CreateDbContextAsync();
            await dbContext.Database.EnsureCreatedAsync();
            return scenario;
        }

        public static async Task<StoreScenario> CreateOracleAsync(string connectionString, bool largeData = false)
        {
            var schema = new OracleConnectionStringBuilder(connectionString).UserID.ToUpperInvariant();
            var options = new ElsaDbContextOptions { SchemaName = schema }.ConfigureOracle();
            var services = CreateServices(
                    builder => builder.UseElsaOracle(typeof(Elsa.Persistence.EFCore.Oracle.Migrations.Management.TenantScopedDefinitionIds).Assembly, connectionString, options),
                    largeData)
                .BuildServiceProvider();
            var scenario = new StoreScenario(services, () => ValueTask.CompletedTask);
            await using var dbContext = await scenario.CreateDbContextAsync();
            await dbContext.Database.MigrateAsync();
            return scenario;
        }

        public Task<ManagementElsaDbContext> CreateDbContextAsync() =>
            services.GetRequiredService<IDbContextFactory<ManagementElsaDbContext>>().CreateDbContextAsync();

        public async Task<WorkflowDefinition> AddLatestAsync(string? graph)
        {
            var id = Guid.NewGuid().ToString("N");
            var definition = new WorkflowDefinition
            {
                Id = id,
                DefinitionId = $"definition-{id}",
                Name = "Original",
                Version = 1,
                IsLatest = true,
                MaterializerName = "Json",
                StringData = graph,
                TenantId = ""
            };

            await Store.SaveAsync(definition);
            return definition;
        }

        public async Task SetGraphAsync(string id, string graph)
        {
            await using var dbContext = await CreateDbContextAsync();
            await dbContext.WorkflowDefinitions.IgnoreQueryFilters().Where(x => x.Id == id).ExecuteUpdateAsync(x => x.SetProperty(definition => definition.StringData, graph));
        }

        public async ValueTask DisposeAsync()
        {
            _scope.Dispose();
            await services.DisposeAsync();
            await cleanup();
        }

        private static IServiceCollection CreateServices(Action<DbContextOptionsBuilder> configure, bool largeData)
        {
            var serializer = Substitute.For<IPayloadSerializer>();
            serializer.Serialize(Arg.Any<object>()).Returns(largeData ? $$"""{"padding":"{{new string('x', 40_000)}}"}""" : "{}");

            return new ServiceCollection()
                .AddLogging()
                .AddSingleton(serializer)
                .AddDbContextFactory<ManagementElsaDbContext>((_, builder) => configure(builder.EnableServiceProviderCaching(false)))
                .AddScoped<EntityStore<ManagementElsaDbContext, WorkflowDefinition>>();
        }
    }

    public sealed class NativeOracleFactAttribute : FactAttribute
    {
        public NativeOracleFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OracleConnectionVariable)))
                Skip = $"Set {OracleConnectionVariable} to a disposable Oracle 21c or later schema.";
        }
    }

    public sealed class NativeOracleTheoryAttribute : TheoryAttribute
    {
        public NativeOracleTheoryAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OracleConnectionVariable)))
                Skip = $"Set {OracleConnectionVariable} to a disposable Oracle 21c or later schema.";
        }
    }
}
