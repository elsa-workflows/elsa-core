using System.Diagnostics.CodeAnalysis;
using FluentMigrator;
using JetBrains.Annotations;

namespace Elsa.Persistence.Dapper.Migrations.Identity;

/// <summary>
/// Replaces the unique index on <c>Roles (TenantId, Name)</c> with a case-insensitive one on the databases whose
/// collation is case-sensitive, so the database itself rejects a second role whose name differs only in case
/// (elsa-core#9065).
/// </summary>
/// <remarks>
/// <para>
/// Core compares role names case-insensitively, in <c>RoleManager</c>'s duplicate check and <c>FindByNameAsync</c>.
/// On PostgreSQL and SQLite, text comparison is case-sensitive, so the V3_10 index on the stored <c>Name</c> leaves
/// <c>Admin</c> and <c>admin</c> apart within a tenant until that check-then-insert rejects the second one; two
/// simultaneous creates, or two nodes seeding at the same time, can both pass the check. This migration adds a unique
/// index on <c>(TenantId, lower(Name))</c> and drops the exact-match index, which the case-insensitive one subsumes.
/// </para>
/// <para>
/// SQL Server and MySQL compare text case-insensitively by default, so there the V3_10 index already rejects
/// case-variant names and this migration changes nothing. On Oracle the index stays exact-match; names that differ
/// only in case are still rejected by <c>RoleManager</c> before saving.
/// </para>
/// <para>
/// Before creating the index, the same pre-check as V3_10 runs: if a tenant already holds two roles whose names match
/// ignoring case (with <c>NULL</c> and <c>''</c> both counted as the default tenant), the migration fails, lists the
/// role IDs, and changes nothing; the operator resolves those rows and runs it again. It only runs on the providers
/// this migration touches, because elsewhere the V3_10 upgrade already ran it against the same data.
/// </para>
/// <para>
/// SQLite's <c>lower()</c> folds only ASCII letters, so case variants outside ASCII (for example <c>Ä</c> and
/// <c>ä</c>) are still rejected only by <c>RoleManager</c>'s pre-save check; PostgreSQL folds Unicode text. As in
/// V3_10, <c>NULL</c> tenant IDs are distinct in the index, so name uniqueness for rows without a tenant stays with
/// the application's pre-save check.
/// </para>
/// </remarks>
[Migration(30006, "Elsa:Identity:V3.11")]
[PublicAPI]
[SuppressMessage("ReSharper", "InconsistentNaming")]
public class V3_11 : Migration
{
    /// <summary>
    /// The name of the unique case-insensitive index on <c>Roles (TenantId, lower(Name))</c>.
    /// </summary>
    public const string TenantIdLowerNameUniqueIndex = "IX_Roles_TenantId_LowerName";

    /// <inheritdoc />
    public override void Up()
    {
        if (!Schema.Table("Roles").Exists() || !Schema.Table("Roles").Column("TenantId").Exists())
        {
            return;
        }

        if (Schema.Table("Roles").Index(TenantIdLowerNameUniqueIndex).Exists())
        {
            return;
        }

        IfDatabase(MigrationDatabases.PostgreSql)
            .Execute.WithConnection((connection, transaction) => V3_10.ThrowIfDuplicateTenantRoleNames(connection, transaction, quoted: true, indexName: TenantIdLowerNameUniqueIndex));
        IfDatabase("Sqlite")
            .Execute.WithConnection((connection, transaction) => V3_10.ThrowIfDuplicateTenantRoleNames(connection, transaction, quoted: false, indexName: TenantIdLowerNameUniqueIndex));

        // Create the case-insensitive index before dropping the exact-match one, so the table never goes without
        // role-name uniqueness: if anything fails, the migration rolls back with both indexes as they were.
        CreateLowerNameIndex(MigrationDatabases.PostgreSql, quoted: true);
        CreateLowerNameIndex(["Sqlite"], quoted: false);
        DropIndex(V3_10.TenantIdNameUniqueIndex, MigrationDatabases.PostgreSql, quoted: true);
        DropIndex(V3_10.TenantIdNameUniqueIndex, ["Sqlite"], quoted: false);
    }

    /// <inheritdoc />
    public override void Down()
    {
        if (!Schema.Table("Roles").Index(TenantIdLowerNameUniqueIndex).Exists())
        {
            return;
        }

        // Recreate the V3_10 exact-match index before dropping the case-insensitive one, so a rollback never leaves
        // the table without role-name uniqueness. While the case-insensitive index was in place no case-variant rows
        // could be inserted, so the exact-match index cannot fail on the rows the table already holds.
        CreateExactIndex(MigrationDatabases.PostgreSql, quoted: true);
        CreateExactIndex(["Sqlite"], quoted: false);
        DropIndex(TenantIdLowerNameUniqueIndex, MigrationDatabases.PostgreSql, quoted: true);
        DropIndex(TenantIdLowerNameUniqueIndex, ["Sqlite"], quoted: false);
    }

    private void CreateLowerNameIndex(string[] databases, bool quoted)
    {
        var sql = quoted
            ? $@"CREATE UNIQUE INDEX IF NOT EXISTS ""{TenantIdLowerNameUniqueIndex}"" ON ""Roles"" (""TenantId"", lower(""Name""))"
            : $"CREATE UNIQUE INDEX IF NOT EXISTS {TenantIdLowerNameUniqueIndex} ON Roles (TenantId, lower(Name))";
        IfDatabase(databases).Execute.Sql(sql);
    }

    private void CreateExactIndex(string[] databases, bool quoted)
    {
        var sql = quoted
            ? $@"CREATE UNIQUE INDEX IF NOT EXISTS ""{V3_10.TenantIdNameUniqueIndex}"" ON ""Roles"" (""TenantId"", ""Name"")"
            : $"CREATE UNIQUE INDEX IF NOT EXISTS {V3_10.TenantIdNameUniqueIndex} ON Roles (TenantId, Name)";
        IfDatabase(databases).Execute.Sql(sql);
    }

    private void DropIndex(string indexName, string[] databases, bool quoted)
    {
        var sql = quoted ? $@"DROP INDEX IF EXISTS ""{indexName}""" : $"DROP INDEX IF EXISTS {indexName}";
        IfDatabase(databases).Execute.Sql(sql);
    }
}
