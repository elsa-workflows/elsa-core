using System.Data;
using Elsa.Sql.Client;
using Elsa.Sql.Contracts;
using Elsa.Sql.Models;

namespace Elsa.Sql.UnitTests;

internal sealed class FakeSqlClient : ISqlClient
{
    public string ParameterMarker { get; set; } = "@";
    public string ParameterText { get; set; } = "p";
    public bool IncrementParameter { get; set; } = true;
    public EvaluatedQuery? LastQuery { get; private set; }

    public Task<int?> ExecuteCommandAsync(EvaluatedQuery evaluatedQuery)
    {
        LastQuery = evaluatedQuery;
        return Task.FromResult<int?>(1);
    }

    public Task<object?> ExecuteScalarAsync(EvaluatedQuery evaluatedQuery)
    {
        LastQuery = evaluatedQuery;
        return Task.FromResult<object?>(42);
    }

    public Task<DataSet?> ExecuteQueryAsync(EvaluatedQuery evaluatedQuery)
    {
        LastQuery = evaluatedQuery;
        return Task.FromResult<DataSet?>(new DataSet("results"));
    }
}

internal sealed record CreateClientCall(string ClientName, string ConnectionString);

internal sealed class FakeSqlClientFactory(ISqlClient client) : ISqlClientFactory
{
    private readonly List<CreateClientCall> _calls = [];

    public IReadOnlyList<CreateClientCall> CreateClientCalls => _calls;

    public ISqlClient CreateClient(string clientName, string connectionString)
    {
        _calls.Add(new(clientName, connectionString));
        return client;
    }
}
