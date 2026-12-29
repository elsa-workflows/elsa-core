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
/// must not read that value from stored state when expanding {{ }} placeholders.
/// </summary>
public class SqlActivityPlaceholderTests
{
    private const string ClientName = "SqlServer";
    private const string ConnectionString = "Server=.;Database=app;";
    private const string PlaceholderSql = "SELECT {{Input.Id}} AS Id";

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
    public async Task EvaluateAsync_OriginalSignature_ReadsClientAndConnectionStringFromActivityInputs()
    {
        var activity = new SqlQuery
        {
            Client = new(ClientName),
            ConnectionString = new(ConnectionString),
            Query = new("SELECT 1"),
        };
        var sqlClient = new FakeSqlClient();
        var factory = new FakeSqlClientFactory(sqlClient);
        var fixture = new ActivityTestFixture(activity)
            .ConfigureServices(services =>
            {
                services.AddSingleton<ISqlClientFactory>(factory);
                services.AddScoped<ISqlEvaluator, SqlEvaluator>();
            })
            .ConfigureContext(context => context.WorkflowExecutionContext.Input["Id"] = 42);

        var context = await fixture.BuildAsync();
        await context.EvaluateInputPropertiesAsync();
        Assert.False(context.ActivityState.ContainsKey(nameof(SqlQuery.ConnectionString)));

        var evaluator = context.GetRequiredService<ISqlEvaluator>();
        var result = await evaluator.EvaluateAsync(
            PlaceholderSql,
            context.ExpressionExecutionContext,
            ExpressionEvaluatorOptions.Empty);

        Assert.Equal("SELECT @p0 AS Id", result.Query);
        Assert.Equal(42, result.Parameters["@p0"]);
        Assert.Equal(ClientName, factory.LastClientName);
        Assert.Equal(ConnectionString, factory.LastConnectionString);
        Assert.False(context.ActivityState.ContainsKey(nameof(SqlQuery.ConnectionString)));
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

    private static async Task<(ActivityExecutionContext Context, FakeSqlClient Client, FakeSqlClientFactory Factory)> ExecuteAsync(IActivity activity)
    {
        var sqlClient = new FakeSqlClient();
        var factory = new FakeSqlClientFactory(sqlClient);
        var fixture = new ActivityTestFixture(activity)
            .ConfigureServices(services =>
            {
                services.AddSingleton<ISqlClientFactory>(factory);
                services.AddScoped<ISqlEvaluator, SqlEvaluator>();
            })
            .ConfigureContext(context => context.WorkflowExecutionContext.Input["Id"] = 42);

        var context = await fixture.ExecuteAsync();
        return (context, sqlClient, factory);
    }

    private static void AssertSuccessfulPlaceholderEvaluation(
        ActivityExecutionContext context,
        FakeSqlClient sqlClient,
        FakeSqlClientFactory factory)
    {
        Assert.Equal(ActivityStatus.Completed, context.Status);
        Assert.False(context.ActivityState.ContainsKey("ConnectionString"));
        Assert.Equal(ClientName, factory.LastClientName);
        Assert.Equal(ConnectionString, factory.LastConnectionString);
        Assert.NotNull(sqlClient.LastQuery);
        Assert.Equal("SELECT @p0 AS Id", sqlClient.LastQuery.Query);
        Assert.Equal(42, sqlClient.LastQuery.Parameters["@p0"]);
    }
}
