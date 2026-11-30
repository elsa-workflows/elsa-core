using System.Data;
using Elsa.Persistence.Dapper.Contracts;
using Elsa.Persistence.Dapper.Dialects;
using Elsa.Persistence.Dapper.TypeHandlers;
using JetBrains.Annotations;
using Npgsql;

namespace Elsa.Persistence.Dapper.Services;

/// <summary>
/// Provides a PostgreSql connection to the database.
/// </summary>
[PublicAPI]
public class PostgreSqlDbConnectionProvider : IDbConnectionProvider
{
    private readonly string _connectionString = "";

    static PostgreSqlDbConnectionProvider() => RegisterTypeHandlers();

    /// <summary>
    /// Registers the shared Dapper <see cref="DateTimeOffset"/> handler used by every provider.
    /// </summary>
    internal static void RegisterTypeHandlers() => DateTimeOffsetHandler.Register();

    /// <summary>
    /// Initializes a new instance of the <see cref="PostgreSqlDbConnectionProvider"/> class.
    /// </summary>
    public PostgreSqlDbConnectionProvider()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PostgreSqlDbConnectionProvider"/> class.
    /// </summary>
    /// <param name="connectionString">The connection string to use.</param>
    public PostgreSqlDbConnectionProvider(string connectionString)
    {
        _connectionString = connectionString;
    }


    /// <inheritdoc />
    public string GetConnectionString() => _connectionString;

    /// <inheritdoc />
    public IDbConnection GetConnection()
    {
        return new NpgsqlConnection
        {
            ConnectionString = GetConnectionString()
        };
    }

    /// <inheritdoc />
    public ISqlDialect Dialect => new PostgreSqlDialect();
}