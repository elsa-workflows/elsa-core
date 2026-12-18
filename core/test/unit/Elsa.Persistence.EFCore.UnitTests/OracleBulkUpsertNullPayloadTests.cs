using Elsa.Persistence.EFCore.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Oracle.ManagedDataAccess.Client;

namespace Elsa.Persistence.EFCore.UnitTests;

public class OracleBulkUpsertNullPayloadTests
{
    [Theory]
    [InlineData("NCLOB", "TO_NCLOB({0})", false)]
    [InlineData("NCLOB", "TO_NCLOB({0})", true)]
    [InlineData("CLOB", "TO_CLOB({0})", false)]
    [InlineData("CLOB", "TO_CLOB({0})", true)]
    [InlineData("JSON", "TO_NCLOB({0})", false)]
    [InlineData("JSON", "TO_NCLOB({0})", true)]
    [InlineData("VARCHAR2(2000)", "CAST({0} AS VARCHAR2(2000))", false)]
    [InlineData("VARCHAR2(2000)", "CAST({0} AS VARCHAR2(2000))", true)]
    [InlineData("NCHAR(20)", "CAST({0} AS NCHAR(20))", false)]
    [InlineData("NCHAR(20)", "CAST({0} AS NCHAR(20))", true)]
    public void GenerateOracleUpsert_NormalizesTextPayloadTypesForEveryRow(string columnType, string expression, bool nullsFirst)
    {
        using var context = CreateContext(columnType);
        var missing = new TextPayload { Id = "missing" };
        var populated = new TextPayload { Id = "populated", Payload = "{\"value\":1}" };
        var rows = nullsFirst ? new[] { missing, populated } : new[] { populated, missing };

        var (sql, parameters) = BulkUpsertExtensions.GenerateOracleUpsert(context, rows, row => row.Id);

        Assert.Contains(expression.Replace("{0}", "{1}") + " AS \"Payload\"", sql);
        Assert.Contains(expression.Replace("{0}", "{3}") + " AS \"Payload\"", sql);
        Assert.Equal(4, parameters.Length);
        Assert.Null(parameters[nullsFirst ? 1 : 3]);
        var parameter = parameters[nullsFirst ? 3 : 1];
        if (columnType is "NCLOB" or "JSON")
        {
            AssertNClob(parameter, populated.Payload);
        }
        else
        {
            Assert.Equal(populated.Payload, parameter);
        }
    }

    [Theory]
    [InlineData("JSON")]
    [InlineData("NCLOB")]
    public void GenerateOracleUpsert_BindsLargePayloadsAsDistinctNClobs(string columnType)
    {
        using var context = CreateContext(columnType);
        var json = "{\"value\":\"" + new string('x', 100_000) + "\"}";
        var unicode = string.Concat(Enumerable.Repeat("漢字🚀", 20_000));
        var rows = new[]
        {
            new TextPayload { Id = "first", Payload = json },
            new TextPayload { Id = "missing" },
            new TextPayload { Id = "last", Payload = $"\"{unicode}\"" }
        };

        var (_, parameters) = BulkUpsertExtensions.GenerateOracleUpsert(context, rows, row => row.Id);

        var first = AssertNClob(parameters[1], json);
        Assert.Null(parameters[3]);
        var last = AssertNClob(parameters[5], rows[2].Payload!);
        Assert.Equal("lob1", first.ParameterName);
        Assert.Equal("lob5", last.ParameterName);
    }

    [Theory]
    [InlineData("NCLOB")]
    [InlineData("JSON")]
    public void GenerateOracleUpsert_EmptyLobStringDoesNotRequireAnOpenConnection(string columnType)
    {
        using var context = CreateContext(columnType);
        var rows = new[] { new TextPayload { Id = "empty", Payload = string.Empty } };

        var (_, parameters) = BulkUpsertExtensions.GenerateOracleUpsert(context, rows, row => row.Id);

        Assert.Equal(string.Empty, parameters[1]);
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("small ASCII text")]
    [InlineData("短いUnicode🚀")]
    public void GenerateOracleUpsert_BindsNonEmptyNClobStringsAsNClob(string payload)
    {
        using var context = CreateContext("NCLOB");
        var rows = new[] { new TextPayload { Id = "payload", Payload = payload } };

        var (_, parameters) = BulkUpsertExtensions.GenerateOracleUpsert(context, rows, row => row.Id);

        AssertNClob(parameters[1], payload);
    }

    [Fact]
    public void GenerateOracleUpsert_ConvertsPayloadOnceBeforeBindingAsNClob()
    {
        using var context = CreateConvertedContext();
        const string json = "{ \"value\": \"漢字🚀\" }";
        var payload = new JsonPayload(json);
        var emptyPayload = new JsonPayload(string.Empty);
        var rows = new[]
        {
            new ConvertedRow { Id = "populated", Payload = payload },
            new ConvertedRow { Id = "missing" },
            new ConvertedRow { Id = "empty", Payload = emptyPayload }
        };

        var (_, parameters) = BulkUpsertExtensions.GenerateOracleUpsert(context, rows, row => row.Id);

        Assert.Equal(1, payload.ConversionCount);
        AssertNClob(parameters[1], json);
        Assert.Null(parameters[3]);
        Assert.Equal(1, emptyPayload.ConversionCount);
        Assert.Equal(string.Empty, parameters[5]);
    }

    [OracleFact]
    public async Task Oracle_BulkUpsert_RoundTripsLargeJsonAndNClobValues()
    {
        var connectionString = Environment.GetEnvironmentVariable("ELSA_EF_ORACLE_TEST_CONNECTION")!;
        var tableName = $"BulkUpsert_{Guid.NewGuid():N}";
        var options = new DbContextOptionsBuilder<OracleIntegrationContext>()
            .UseOracle(connectionString)
            .Options;

        await using var context = new OracleIntegrationContext(options, tableName);
        await context.Database.ExecuteSqlRawAsync(
            $"""
             CREATE TABLE "{tableName}" (
                 "Id" NVARCHAR2(100) PRIMARY KEY,
                 "JsonPayload" JSON NULL,
                 "UnicodeJson" JSON NULL,
                 "TextPayload" NCLOB NULL,
                 "ConvertedJson" JSON NULL
             )
             """
        );

        try
        {
            var asciiJson = System.Text.Json.JsonSerializer.Serialize(new { value = new string('x', 89_190) });
            var unicodeJson = System.Text.Json.JsonSerializer.Serialize(new { value = string.Concat(Enumerable.Repeat("漢字🚀हिन्दी", 10_000)) });
            var unicodeText = string.Concat(Enumerable.Repeat("漢字🚀हिन्दी", 10_000));
            var smallAsciiJson = System.Text.Json.JsonSerializer.Serialize(new { value = "small ASCII" });
            var smallUnicodeJson = System.Text.Json.JsonSerializer.Serialize(new { value = "短いUnicode🚀" });
            var converted = new JsonPayload(asciiJson);
            var smallConverted = new JsonPayload(smallUnicodeJson);
            var rows = new[]
            {
                new IntegrationPayload { Id = "first" },
                new IntegrationPayload { Id = "second", JsonPayload = asciiJson, UnicodeJson = unicodeJson, TextPayload = unicodeText, ConvertedJson = converted },
                new IntegrationPayload { Id = "third", JsonPayload = asciiJson, UnicodeJson = unicodeJson, TextPayload = unicodeText + "end", ConvertedJson = new JsonPayload(asciiJson) },
                new IntegrationPayload { Id = "small", JsonPayload = smallAsciiJson, UnicodeJson = smallUnicodeJson, TextPayload = " \t", ConvertedJson = smallConverted },
                new IntegrationPayload { Id = "empty", TextPayload = string.Empty }
            };

            Assert.Equal(System.Data.ConnectionState.Closed, context.Database.GetDbConnection().State);
            await context.BulkUpsertAsync(rows, row => row.Id, 50);
            await AssertPersistedAsync(context, rows);
            Assert.Equal(1, converted.ConversionCount);
            Assert.Equal(1, smallConverted.ConversionCount);

            (rows[0].Id, rows[1].Id, rows[2].Id) = (rows[1].Id, rows[2].Id, rows[0].Id);
            rows[0].JsonPayload = System.Text.Json.JsonSerializer.Serialize(new { value = new string('y', 89_190) });
            rows[3].JsonPayload = System.Text.Json.JsonSerializer.Serialize(new { value = "updated small ASCII" });
            rows[3].TextPayload = string.Empty;
            rows[4].TextPayload = "updated whitespace  ";
            await context.BulkUpsertAsync(rows, row => row.Id, 50);
            await AssertPersistedAsync(context, rows);
        }
        finally
        {
            await context.Database.ExecuteSqlRawAsync($"""DROP TABLE "{tableName}" PURGE""");
        }
    }

    private static async Task AssertPersistedAsync(OracleIntegrationContext context, IReadOnlyCollection<IntegrationPayload> expected)
    {
        var actual = await context.Payloads.AsNoTracking().ToDictionaryAsync(row => row.Id);
        Assert.Equal(expected.Count, actual.Count);

        foreach (var row in expected)
        {
            AssertJsonEqual(row.JsonPayload, actual[row.Id].JsonPayload);
            AssertJsonEqual(row.UnicodeJson, actual[row.Id].UnicodeJson);
            Assert.Equal(row.TextPayload == string.Empty ? null : row.TextPayload, actual[row.Id].TextPayload);
            AssertJsonEqual(row.ConvertedJson?.ToJsonValue, actual[row.Id].ConvertedJson?.ToJsonValue);
        }
    }

    private static void AssertJsonEqual(string? expected, string? actual)
    {
        if (expected is null || actual is null)
        {
            Assert.Equal(expected, actual);
            return;
        }

        Assert.True(
            System.Text.Json.Nodes.JsonNode.DeepEquals(
                System.Text.Json.Nodes.JsonNode.Parse(expected),
                System.Text.Json.Nodes.JsonNode.Parse(actual)
            ),
            $"Expected JSON {expected}, got {actual}."
        );
    }

    private static OracleParameter AssertNClob(object value, string expected)
    {
        var parameter = Assert.IsType<OracleParameter>(value);
        Assert.Equal(OracleDbType.NClob, parameter.OracleDbType);
        Assert.Equal(expected, parameter.Value);
        return parameter;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GenerateOracleUpsert_NormalizesBinaryPayloadTypesForEveryRow(bool nullsFirst)
    {
        using var context = CreateContext("BLOB");
        var missing = new BinaryPayload { Id = "missing" };
        var populated = new BinaryPayload { Id = "populated", Payload = new byte[] { 1, 2, 3 } };
        var rows = nullsFirst ? new[] { missing, populated } : new[] { populated, missing };

        var (sql, parameters) = BulkUpsertExtensions.GenerateOracleUpsert(context, rows, row => row.Id);

        Assert.Contains("TO_BLOB({1}) AS \"Payload\"", sql);
        Assert.Contains("TO_BLOB({3}) AS \"Payload\"", sql);
        Assert.Equal(4, parameters.Length);
        Assert.Null(parameters[nullsFirst ? 1 : 3]);
        Assert.Same(populated.Payload, parameters[nullsFirst ? 3 : 1]);
    }

    private static PayloadContext CreateContext(string columnType) => new(
        new DbContextOptionsBuilder<PayloadContext>().UseOracle("Data Source=unused").EnableServiceProviderCaching(false).Options,
        columnType);

    private sealed class TextPayload
    {
        public string Id { get; set; } = null!;
        public string? Payload { get; set; }
    }

    private static ConvertedPayloadContext CreateConvertedContext() => new(
        new DbContextOptionsBuilder<ConvertedPayloadContext>()
            .UseOracle("Data Source=unused")
            .EnableServiceProviderCaching(false)
            .Options);

    private sealed class ConvertedPayloadContext(DbContextOptions<ConvertedPayloadContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder builder)
        {
            builder.Entity<ConvertedRow>().Property(row => row.Payload)
                .HasConversion(payload => payload!.ToJson(), json => new JsonPayload(json))
                .HasColumnType("JSON");
        }
    }

    private sealed class ConvertedRow
    {
        public string Id { get; set; } = null!;
        public JsonPayload? Payload { get; set; }
    }

    private sealed class JsonPayload(string json)
    {
        public int ConversionCount { get; private set; }
        public string ToJsonValue => json;

        public string ToJson()
        {
            ConversionCount++;
            return json;
        }
    }

    private sealed class BinaryPayload
    {
        public string Id { get; set; } = null!;
        public byte[]? Payload { get; set; }
    }

    private sealed class PayloadContext(DbContextOptions<PayloadContext> options, string columnType) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder builder)
        {
            if (columnType == "BLOB")
            {
                var entity = builder.Entity<BinaryPayload>();
                entity.Property(row => row.Id).HasColumnType("NVARCHAR2(450)");
                entity.Property(row => row.Payload).HasColumnType(columnType);
            }
            else
            {
                var entity = builder.Entity<TextPayload>();
                entity.Property(row => row.Id).HasColumnType("NVARCHAR2(450)");
                entity.Property(row => row.Payload).HasColumnType(columnType);
            }
        }
    }

    private sealed class OracleFactAttribute : FactAttribute
    {
        public OracleFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ELSA_EF_ORACLE_TEST_CONNECTION")))
                Skip = "Set ELSA_EF_ORACLE_TEST_CONNECTION to a disposable Oracle 21c or later schema.";
        }
    }

    private sealed class OracleIntegrationContext(DbContextOptions<OracleIntegrationContext> options, string tableName) : DbContext(options)
    {
        public DbSet<IntegrationPayload> Payloads => Set<IntegrationPayload>();

        protected override void OnModelCreating(ModelBuilder builder)
        {
            var entity = builder.Entity<IntegrationPayload>();
            entity.ToTable(tableName);
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).HasColumnType("NVARCHAR2(100)");
            entity.Property(row => row.JsonPayload).HasColumnType("JSON");
            entity.Property(row => row.UnicodeJson).HasColumnType("JSON");
            entity.Property(row => row.TextPayload).HasColumnType("NCLOB");
            entity.Property(row => row.ConvertedJson)
                .HasConversion(value => value!.ToJson(), json => new JsonPayload(json))
                .HasColumnType("JSON");
        }
    }

    private sealed class IntegrationPayload
    {
        public string Id { get; set; } = null!;
        public string? JsonPayload { get; set; }
        public string? UnicodeJson { get; set; }
        public string? TextPayload { get; set; }
        public JsonPayload? ConvertedJson { get; set; }
    }
}
