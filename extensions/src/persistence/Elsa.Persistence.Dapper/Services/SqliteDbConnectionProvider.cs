using System.Data;
using Dapper;
using Elsa.Persistence.Dapper.Contracts;
using Elsa.Persistence.Dapper.Dialects;
using Elsa.Persistence.Dapper.TypeHandlers;
using Elsa.Persistence.Dapper.TypeHandlers.Sqlite;
using JetBrains.Annotations;
using Microsoft.Data.Sqlite;

namespace Elsa.Persistence.Dapper.Services;

/// <summary>
/// Provides a SQLite connection to the database.
/// </summary>
[PublicAPI]
public class SqliteDbConnectionProvider : IDbConnectionProvider
{
    private readonly string _connectionString = "Data Source=:memory:;Cache=Shared";

    static SqliteDbConnectionProvider() => RegisterTypeHandlers();

    /// <summary>
    /// Registers Dapper handlers required to read SQLite values.
    /// See https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/dapper-limitations#data-types.
    /// </summary>
    internal static void RegisterTypeHandlers()
    {
        DateTimeOffsetHandler.Register();
        SqlMapper.AddTypeHandler(new TimeSpanHandler());
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SqliteDbConnectionProvider"/> class.
    /// </summary>
    public SqliteDbConnectionProvider()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SqliteDbConnectionProvider"/> class.
    /// </summary>
    /// <param name="connectionString">The connection string to use.</param>
    public SqliteDbConnectionProvider(string connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc />
    public string GetConnectionString() => _connectionString;

    /// <inheritdoc />
    public IDbConnection GetConnection()
    {
        return new SqliteConnection
        {
            ConnectionString = GetConnectionString()
        };
    }

    /// <inheritdoc />
    public ISqlDialect Dialect => new SqliteDialect();
}