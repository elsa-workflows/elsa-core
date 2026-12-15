using System.Data;
using Dapper;
using Elsa.Persistence.Dapper.Services;
using Microsoft.Data.Sqlite;

namespace Elsa.Persistence.Dapper.UnitTests;

/// <summary>
/// Both providers install one process-wide <see cref="DateTimeOffset"/> handler.
/// These cases fail if a later registration accepts only one of the shapes below.
/// </summary>
public sealed class DateTimeOffsetProviderOrderTests
{
    private static readonly DateTimeOffset Offset = new(2026, 9, 28, 9, 52, 22, TimeSpan.FromHours(2));
    private static readonly DateTimeOffset Utc = new(2026, 9, 28, 7, 52, 22, TimeSpan.Zero);

    public static TheoryData<object, DateTimeOffset> Shapes { get; } = new()
    {
        { Offset, Offset },
        { new DateTime(2026, 9, 28, 7, 52, 22, DateTimeKind.Utc), Utc },
        { new DateTime(2026, 9, 28, 7, 52, 22, DateTimeKind.Unspecified), Utc },
        { "2026-09-28T07:52:22+00:00", Utc }
    };

    [Theory(DisplayName = "Both providers leave a handler that reads DateTimeOffset, DateTime, and string")]
    [MemberData(nameof(Shapes))]
    public void BothProviders_ReadEveryDateTimeOffsetShape(object value, DateTimeOffset expected)
    {
        _ = new SqliteDbConnectionProvider();
        _ = new PostgreSqlDbConnectionProvider();

        using var table = new DataTable();
        table.Columns.Add("Value", typeof(object));
        table.Rows.Add(value);
        using var reader = table.CreateDataReader();

        var loaded = reader.Parse<DateTimeOffset>().Single();

        Assert.True(loaded.EqualsExact(expected), $"expected {expected:o} but was {loaded:o}");
    }

    [Fact(DisplayName = "SQLite still stores a DateTimeOffset as text and reads the same instant back")]
    public void Sqlite_RoundTripsDateTimeOffsetText()
    {
        _ = new SqliteDbConnectionProvider();
        _ = new PostgreSqlDbConnectionProvider();

        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        connection.Execute("create table Timestamps (Value text)");
        connection.Execute("insert into Timestamps (Value) values (@Value)", new { Value = Offset });

        Assert.Equal("2026-09-28 09:52:22+02:00", connection.QuerySingle<string>("select Value from Timestamps"));
        Assert.True(connection.QuerySingle<DateTimeOffset>("select Value from Timestamps").EqualsExact(Offset));
    }
}
