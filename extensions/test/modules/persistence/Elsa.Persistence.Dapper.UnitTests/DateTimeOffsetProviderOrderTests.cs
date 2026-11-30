using System.Collections;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Dapper;
using Elsa.Persistence.Dapper.Services;
using Microsoft.Data.Sqlite;

namespace Elsa.Persistence.Dapper.UnitTests;

/// <summary>
/// Dapper keeps one process-wide <see cref="DateTimeOffset"/> handler. SQLite reads strings and
/// Npgsql reads <see cref="DateTime"/>, so whichever provider is initialized last must still accept both.
/// </summary>
public sealed class DateTimeOffsetProviderOrderTests
{
    private static readonly DateTimeOffset Stored = new(2026, 9, 28, 9, 52, 22, TimeSpan.FromHours(2));
    private static readonly DateTimeOffset UtcInstant = new(2026, 9, 28, 7, 52, 22, TimeSpan.Zero);

    [Theory(DisplayName = "Both providers round-trip DateTimeOffset whichever one is initialized last")]
    [InlineData("sqlite-then-postgresql")]
    [InlineData("postgresql-then-sqlite")]
    public void BothProviders_RoundTripDateTimeOffset(string order)
    {
        Initialize(order);

        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        connection.Execute("create table Timestamps (Value text)");
        connection.Execute("insert into Timestamps (Value) values (@Value)", new { Value = Stored });

        var raw = connection.QuerySingle<string>($"select Value from Timestamps /* stored {order} */");
        var loaded = connection.QuerySingle<DateTimeOffset>($"select Value from Timestamps /* read {order} */");

        Assert.Equal("2026-09-28 09:52:22+02:00", raw);
        AssertExact(Stored, loaded);

        connection.Execute("delete from Timestamps");
        connection.Execute("insert into Timestamps (Value) values ('2026-09-28T07:52:22.0000000+00:00')");
        AssertExact(UtcInstant, connection.QuerySingle<DateTimeOffset>($"select Value from Timestamps /* iso {order} */"));

        var utc = new DateTime(2026, 9, 28, 7, 52, 22, DateTimeKind.Utc);
        AssertExact(UtcInstant, ReadRegistered(order, utc));

        var unspecified = new DateTime(2026, 9, 28, 7, 52, 22, DateTimeKind.Unspecified);
        AssertExact(UtcInstant, ReadRegistered(order, unspecified));

        AssertExact(Stored, ReadRegistered(order, Stored));
        AssertExact(UtcInstant, ReadRegistered(order, "2026-09-28T07:52:22+00:00"));
    }

    private static void Initialize(string order)
    {
        if (order == "postgresql-then-sqlite")
        {
            InitializePostgreSql();
            InitializeSqlite();
            return;
        }

        InitializeSqlite();
        InitializePostgreSql();
    }

    private static void InitializeSqlite()
    {
        // Static constructors run once per process, so apply the same registration they use.
        _ = new SqliteDbConnectionProvider();
        SqliteDbConnectionProvider.RegisterTypeHandlers();
    }

    private static void InitializePostgreSql()
    {
        _ = new PostgreSqlDbConnectionProvider();
        PostgreSqlDbConnectionProvider.RegisterTypeHandlers();
    }

    private static DateTimeOffset ReadRegistered(string order, object value)
    {
        using var connection = new ValueConnection(value);
        return connection.QuerySingle<DateTimeOffset>($"select Value /* {order} {value.GetType().FullName} */");
    }

    private static void AssertExact(DateTimeOffset expected, DateTimeOffset actual) =>
        Assert.True(actual.EqualsExact(expected), $"expected {expected:o} but was {actual:o}");

    private sealed class ValueConnection(object value) : DbConnection
    {
        private ConnectionState _state = ConnectionState.Closed;

        [AllowNull]
        public override string ConnectionString { get; set; } = "";

        public override string Database => "values";

        public override string DataSource => "values";

        public override string ServerVersion => "0";

        public override ConnectionState State => _state;

        public override void ChangeDatabase(string databaseName)
        {
        }

        public override void Close() => _state = ConnectionState.Closed;

        public override void Open() => _state = ConnectionState.Open;

        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) =>
            throw new NotSupportedException();

        protected override DbCommand CreateDbCommand() => new ValueCommand(this, value);
    }

    private sealed class ValueCommand(ValueConnection connection, object value) : DbCommand
    {
        private readonly ValueParameterCollection _parameters = new();

        [AllowNull]
        public override string CommandText { get; set; } = "";

        public override int CommandTimeout { get; set; }

        public override CommandType CommandType { get; set; }

        public override UpdateRowSource UpdatedRowSource { get; set; }

        public override bool DesignTimeVisible { get; set; }

        protected override DbConnection? DbConnection { get; set; } = connection;

        protected override DbParameterCollection DbParameterCollection => _parameters;

        protected override DbTransaction? DbTransaction { get; set; }

        public override void Cancel()
        {
        }

        public override int ExecuteNonQuery() => 0;

        public override object? ExecuteScalar() => value;

        public override void Prepare()
        {
        }

        protected override DbParameter CreateDbParameter() => throw new NotSupportedException();

        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            var table = new DataTable();
            table.Columns.Add("Value", typeof(object));
            table.Rows.Add(value);
            return table.CreateDataReader();
        }
    }

    private sealed class ValueParameterCollection : DbParameterCollection
    {
        public override int Count => 0;

        public override object SyncRoot => this;

        public override int Add(object value) => throw new NotSupportedException();

        public override void AddRange(Array values) => throw new NotSupportedException();

        public override void Clear()
        {
        }

        public override bool Contains(object value) => false;

        public override bool Contains(string value) => false;

        public override void CopyTo(Array array, int index)
        {
        }

        public override IEnumerator GetEnumerator() => Array.Empty<object>().GetEnumerator();

        public override int IndexOf(object value) => -1;

        public override int IndexOf(string parameterName) => -1;

        public override void Insert(int index, object value) => throw new NotSupportedException();

        public override void Remove(object value) => throw new NotSupportedException();

        public override void RemoveAt(int index) => throw new NotSupportedException();

        public override void RemoveAt(string parameterName) => throw new NotSupportedException();

        protected override DbParameter GetParameter(int index) => throw new NotSupportedException();

        protected override DbParameter GetParameter(string parameterName) => throw new NotSupportedException();

        protected override void SetParameter(int index, DbParameter value) => throw new NotSupportedException();

        protected override void SetParameter(string parameterName, DbParameter value) => throw new NotSupportedException();
    }
}
