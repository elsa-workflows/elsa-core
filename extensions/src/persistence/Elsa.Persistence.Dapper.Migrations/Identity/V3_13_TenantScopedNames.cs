using System.Data;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using FluentMigrator;
using JetBrains.Annotations;

namespace Elsa.Persistence.Dapper.Migrations.Identity;

/// <summary>
/// Adds unique indexes on <c>Users (TenantId, Name)</c> and <c>Applications (TenantId, Name)</c>, so two tenants can
/// each hold a user or application with the same name while one tenant cannot hold two (elsa-core#8617).
/// </summary>
/// <remarks>
/// <para>
/// Earlier versions had no user or application name uniqueness in the Dapper schema, so existing data can already
/// contain duplicates. This migration never rewrites or deletes rows. Before it creates each index it checks for
/// same-tenant duplicate names, counting a <c>NULL</c> and a <c>''</c> tenant ID as the default tenant. If it finds
/// any, it fails with the colliding IDs and changes nothing; the operator resolves those rows and runs the migration
/// again.
/// </para>
/// <para>
/// User and application names are compared exactly, matching <c>UserManager</c> and the application create path.
/// The index follows the database collation: typically case-insensitive on SQL Server and MySQL, case-sensitive on
/// SQLite, PostgreSQL and Oracle.
/// </para>
/// <para>
/// The index itself is on the stored values. SQL Server treats NULLs as equal in a unique index, so it allows one
/// <c>(NULL, Name)</c> row per name. SQLite, PostgreSQL, MySQL and Oracle treat NULLs as distinct, so the index does
/// not reject two <c>NULL</c>-tenant rows, or a <c>NULL</c>/<c>''</c> pair, with the same name; there, name uniqueness
/// for rows without a tenant stays with the application's pre-save check.
/// </para>
/// </remarks>
[Migration(30008, "Elsa:Identity:V3.13")]
[PublicAPI]
[SuppressMessage("ReSharper", "InconsistentNaming")]
public class V3_13_TenantScopedNames : Migration
{
    /// <summary>
    /// The name of the unique index on <c>Users (TenantId, Name)</c>.
    /// </summary>
    public const string UsersTenantIdNameUniqueIndex = "IX_Users_TenantId_Name";

    /// <summary>
    /// The name of the unique index on <c>Applications (TenantId, Name)</c>.
    /// </summary>
    public const string ApplicationsTenantIdNameUniqueIndex = "IX_Applications_TenantId_Name";

    /// <inheritdoc />
    public override void Up()
    {
        EnsureUniqueNameIndex("Users", UsersTenantIdNameUniqueIndex, "user names");
        EnsureUniqueNameIndex("Applications", ApplicationsTenantIdNameUniqueIndex, "application names");
    }

    /// <inheritdoc />
    public override void Down()
    {
        DropIndexIfExists("Users", UsersTenantIdNameUniqueIndex);
        DropIndexIfExists("Applications", ApplicationsTenantIdNameUniqueIndex);
    }

    private void EnsureUniqueNameIndex(string table, string indexName, string entityNames)
    {
        if (!Schema.Table(table).Exists() || !Schema.Table(table).Column("TenantId").Exists())
        {
            return;
        }

        if (Schema.Table(table).Index(indexName).Exists())
        {
            return;
        }

        IfDatabase(MigrationDatabases.QuotedIdentifiers)
            .Execute.WithConnection((connection, transaction) => ThrowIfDuplicateTenantNames(connection, transaction, table, indexName, entityNames, quoted: true));
        IfDatabase(MigrationDatabases.UnquotedIdentifiers)
            .Execute.WithConnection((connection, transaction) => ThrowIfDuplicateTenantNames(connection, transaction, table, indexName, entityNames, quoted: false));

        Create.Index(indexName)
            .OnTable(table)
            .OnColumn("TenantId").Ascending()
            .OnColumn("Name").Ascending()
            .WithOptions().Unique();
    }

    private void DropIndexIfExists(string table, string indexName)
    {
        if (Schema.Table(table).Index(indexName).Exists())
        {
            Delete.Index(indexName).OnTable(table);
        }
    }

    internal static void ThrowIfDuplicateTenantNames(
        IDbConnection connection,
        IDbTransaction? transaction,
        string table,
        string indexName,
        string entityNames,
        bool quoted)
    {
        var duplicates = ReadRows(connection, transaction, table, quoted)
            .GroupBy(row => (TenantKey: NormalizeTenantKey(row.TenantId), NameKey: row.Name))
            .Where(group => group.Count() > 1)
            .OrderBy(group => group.Key.TenantKey, StringComparer.Ordinal)
            .ThenBy(group => group.Key.NameKey, StringComparer.Ordinal)
            .ToList();

        if (duplicates.Count == 0)
        {
            return;
        }

        var message = new StringBuilder()
            .Append("Cannot create unique index ")
            .Append(indexName)
            .Append(" on ")
            .Append(table)
            .Append(" (TenantId, Name): the table already has same-tenant duplicate ")
            .Append(entityNames)
            .Append(". ")
            .Append("No rows were changed. Rename or delete the extra rows and run the migration again.");

        foreach (var group in duplicates)
        {
            message.AppendLine()
                .Append("  tenant ")
                .Append(FormatTenant(group.Key.TenantKey))
                .Append(", name(s) ")
                .Append(string.Join(" / ", group.Select(row => $"'{row.Name}'").Distinct(StringComparer.Ordinal)))
                .Append(": ")
                .Append(string.Join(", ", group.OrderBy(row => row.Id, StringComparer.Ordinal).Select(row => $"Id={row.Id}")));
        }

        throw new InvalidOperationException(message.ToString());
    }

    private static List<NameRow> ReadRows(IDbConnection connection, IDbTransaction? transaction, string table, bool quoted)
    {
        var rows = new List<NameRow>();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = quoted
            ? $"SELECT \"Id\", \"TenantId\", \"Name\" FROM \"{table}\""
            : $"SELECT Id, TenantId, Name FROM {table}";
        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            rows.Add(new(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(2) ? string.Empty : reader.GetString(2)));
        }

        return rows;
    }

    private static string NormalizeTenantKey(string? tenantId) => string.IsNullOrEmpty(tenantId) ? string.Empty : tenantId;

    private static string FormatTenant(string tenantKey) => tenantKey.Length == 0 ? "(default)" : $"'{tenantKey}'";

    private sealed record NameRow(string Id, string? TenantId, string Name);
}
