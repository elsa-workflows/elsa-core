using Elsa.Expressions.Models;
using Elsa.Extensions;
using Elsa.Sql.Activities;
using Elsa.Sql.Contracts;
using Elsa.Sql.Services;
using Elsa.Testing.Shared;
using Elsa.Workflows;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Sql.UnitTests.Activities;

/// <summary>
/// Regression tests for https://github.com/elsa-workflows/elsa-core/issues/9582.
/// Sensitive ConnectionString inputs are omitted from ActivityState, so SQL activities
/// pass the already evaluated values into the evaluator instead of reading stored state.
/// The original overload still reads in-memory inputs, then ActivityState as a last resort.
/// </summary>
public class SqlActivityPlaceholderTests
{
    private const string ClientName = "SqlServer";
    private const string ConnectionString = "Server=.;Database=app;";
    private const string PlaceholderSql = "SELECT {{Input.Id}} AS Id";
    private const string OtherClientName = "PostgreSql";
    private const string OtherConnectionString = "Host=other;";

    [Fact]
    public async Task SqlQuery_DoesNotStoreConnectionStringInActivityState()
    {
        var (context, _, _) = await ExecuteAsync(new SqlQuery
        {
            Client = new(ClientName),
            ConnectionString = new(ConnectionString),
            Query = new("SELECT 1"),
        });

        Assert.False(context.ActivityState.ContainsKey(nameof(SqlQuery.ConnectionString)));
        Assert.Equal(ClientName, context.ActivityState[nameof(SqlQuery.Client)]);
    }

    [Fact]
    public async Task SqlQuery_WithPlaceholders_EvaluatesWithoutReadingConnectionStringFromActivityState()
    {
        var activity = new SqlQuery
        {
            Client = new(ClientName),
            ConnectionString = new(ConnectionString),
            Query = new(PlaceholderSql),
        };
        var (context, sqlClient, factory) = await ExecuteAsync(activity);

        AssertSuccessfulPlaceholderEvaluation(context, sqlClient, factory);
    }

    [Fact]
    public async Task SqlCommand_WithPlaceholders_EvaluatesWithoutReadingConnectionStringFromActivityState()
    {
        var activity = new SqlCommand
        {
            Client = new(ClientName),
            ConnectionString = new(ConnectionString),
            Command = new(PlaceholderSql),
        };
        var (context, sqlClient, factory) = await ExecuteAsync(activity);

        AssertSuccessfulPlaceholderEvaluation(context, sqlClient, factory);
    }

    [Fact]
    public async Task SqlSingleValue_WithPlaceholders_EvaluatesWithoutReadingConnectionStringFromActivityState()
    {
        var activity = new SqlSingleValue
        {
            Client = new(ClientName),
            ConnectionString = new(ConnectionString),
            Command = new(PlaceholderSql),
        };
        var (context, sqlClient, factory) = await ExecuteAsync(activity);

        AssertSuccessfulPlaceholderEvaluation(context, sqlClient, factory);
    }

    [Fact]
    public async Task EvaluateAsync_OriginalSignature_ReadsClientAndConnectionStringFromActivityInputs()
    {
        var activity = new SqlQuery
        {
            Client = new(ClientName),
            ConnectionString = new(ConnectionString),
            Query = new("SELECT 1"),
        };
        var (context, factory) = await BuildEvaluatorContextAsync(activity);
        await context.EvaluateInputPropertiesAsync();
        Assert.False(context.ActivityState.ContainsKey(nameof(SqlQuery.ConnectionString)));

        var evaluator = context.GetRequiredService<ISqlEvaluator>();
        var result = await evaluator.EvaluateAsync(
            PlaceholderSql,
            context.ExpressionExecutionContext,
            ExpressionEvaluatorOptions.Empty);

        Assert.Equal("SELECT @p0 AS Id", result.Query);
        Assert.Equal(42, result.Parameters["@p0"]);
        AssertSingleCreateClientCall(factory, ClientName, ConnectionString);
        Assert.False(context.ActivityState.ContainsKey(nameof(SqlQuery.ConnectionString)));
    }

    [Fact]
    public async Task EvaluateAsync_OriginalSignature_FallsBackToActivityStateWhenInputsAreAbsent()
    {
        var (context, factory) = await BuildEvaluatorContextAsync(new ActivityWithoutSqlInputs());
        context.ActivityState["Client"] = ClientName;
        context.ActivityState["ConnectionString"] = ConnectionString;

        var evaluator = context.GetRequiredService<ISqlEvaluator>();
        var result = await evaluator.EvaluateAsync(
            PlaceholderSql,
            context.ExpressionExecutionContext,
            ExpressionEvaluatorOptions.Empty);

        Assert.Equal("SELECT @p0 AS Id", result.Query);
        Assert.Equal(42, result.Parameters["@p0"]);
        AssertSingleCreateClientCall(factory, ClientName, ConnectionString);
        Assert.Equal(ClientName, context.ActivityState["Client"]);
        Assert.Equal(ConnectionString, context.ActivityState["ConnectionString"]);
    }

    [Fact]
    public async Task EvaluateAsync_NewOverload_UsesPassedValuesInsteadOfActivityInputs()
    {
        var activity = new SqlQuery
        {
            Client = new(ClientName),
            ConnectionString = new(ConnectionString),
            Query = new("SELECT 1"),
        };
        var (context, factory) = await BuildEvaluatorContextAsync(activity);
        await context.EvaluateInputPropertiesAsync();

        var evaluator = context.GetRequiredService<ISqlEvaluator>();
        var result = await evaluator.EvaluateAsync(
            PlaceholderSql,
            context.ExpressionExecutionContext,
            ExpressionEvaluatorOptions.Empty,
            OtherClientName,
            OtherConnectionString);

        Assert.Equal("SELECT @p0 AS Id", result.Query);
        Assert.Equal(42, result.Parameters["@p0"]);
        AssertSingleCreateClientCall(factory, OtherClientName, OtherConnectionString);
        Assert.False(context.ActivityState.ContainsKey(nameof(SqlQuery.ConnectionString)));
    }

    private static async Task<(ActivityExecutionContext Context, FakeSqlClient Client, FakeSqlClientFactory Factory)> ExecuteAsync(IActivity activity)
    {
        var sqlClient = new FakeSqlClient();
        var factory = new FakeSqlClientFactory(sqlClient);
        var fixture = CreateFixture(activity, factory);
        var context = await fixture.ExecuteAsync();
        return (context, sqlClient, factory);
    }

    private static async Task<(ActivityExecutionContext Context, FakeSqlClientFactory Factory)> BuildEvaluatorContextAsync(IActivity activity)
    {
        var factory = new FakeSqlClientFactory(new FakeSqlClient());
        var fixture = CreateFixture(activity, factory);
        var context = await fixture.BuildAsync();
        return (context, factory);
    }

    private static ActivityTestFixture CreateFixture(IActivity activity, FakeSqlClientFactory factory)
        => new ActivityTestFixture(activity)
            .ConfigureServices(services =>
            {
                services.AddSingleton<ISqlClientFactory>(factory);
                services.AddScoped<ISqlEvaluator, SqlEvaluator>();
            })
            .ConfigureContext(context => context.WorkflowExecutionContext.Input["Id"] = 42);

    private static void AssertSuccessfulPlaceholderEvaluation(
        ActivityExecutionContext context,
        FakeSqlClient sqlClient,
        FakeSqlClientFactory factory)
    {
        Assert.Equal(ActivityStatus.Completed, context.Status);
        Assert.False(context.ActivityState.ContainsKey("ConnectionString"));
        Assert.Equal(2, factory.CreateClientCalls.Count);
        Assert.All(factory.CreateClientCalls, call =>
        {
            Assert.Equal(ClientName, call.ClientName);
            Assert.Equal(ConnectionString, call.ConnectionString);
        });
        Assert.NotNull(sqlClient.LastQuery);
        Assert.Equal("SELECT @p0 AS Id", sqlClient.LastQuery.Query);
        Assert.Equal(42, sqlClient.LastQuery.Parameters["@p0"]);
    }

    private static void AssertSingleCreateClientCall(FakeSqlClientFactory factory, string clientName, string connectionString)
    {
        var call = Assert.Single(factory.CreateClientCalls);
        Assert.Equal(clientName, call.ClientName);
        Assert.Equal(connectionString, call.ConnectionString);
    }

    /// <summary>
    /// Stand-in for a custom activity that supplies Client and ConnectionString through
    /// ActivityState instead of <see cref="Input{T}"/> properties.
    /// </summary>
    private sealed class ActivityWithoutSqlInputs : Activity;
}
