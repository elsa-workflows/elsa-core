using System.Diagnostics.CodeAnalysis;
using FluentMigrator;
using JetBrains.Annotations;

namespace Elsa.Persistence.Dapper.Migrations.Identity;

/// <summary>
/// Adds the <c>RevokedSessions</c> table used by <c>DapperRevokedSessionStore</c> (elsa-core#8588).
/// </summary>
/// <remarks>
/// Sign-out revocation is durable only when Identity persistence stores revoked sessions. This migration adds that
/// table, with a primary key on the session id and an index on <c>ExpiresAt</c> for pruning, and changes nothing else.
/// It is existence-guarded so a hand-created table keeps working.
/// </remarks>
[Migration(30007, "Elsa:Identity:V3.13")]
[PublicAPI]
[SuppressMessage("ReSharper", "InconsistentNaming")]
public class V3_13 : Migration
{
    /// <summary>
    /// The name of the index on <c>RevokedSessions.ExpiresAt</c>, matching EF Core.
    /// </summary>
    public const string ExpiresAtIndex = "IX_RevokedSession_ExpiresAt";

    /// <inheritdoc />
    public override void Up()
    {
        if (Schema.Table("RevokedSessions").Exists())
        {
            return;
        }

        IfDatabase(MigrationDatabases.DateTimeOffsetProviders)
            .Create
            .Table("RevokedSessions")
            .WithColumn("Id").AsString().PrimaryKey()
            .WithColumn("RevokedAt").AsDateTimeOffset().NotNullable()
            .WithColumn("ExpiresAt").AsDateTimeOffset().NotNullable()
            .WithColumn("TenantId").AsString().Nullable();

        // TEXT keeps the ISO timestamp Microsoft.Data.Sqlite writes for DateTimeOffset, including sub-millisecond
        // ticks. DATETIME affinity would coerce that string to a julian day and round to the millisecond.
        IfDatabase("Sqlite")
            .Create
            .Table("RevokedSessions")
            .WithColumn("Id").AsString().PrimaryKey()
            .WithColumn("RevokedAt").AsString().NotNullable()
            .WithColumn("ExpiresAt").AsString().NotNullable()
            .WithColumn("TenantId").AsString().Nullable();

        Create.Index(ExpiresAtIndex)
            .OnTable("RevokedSessions")
            .OnColumn("ExpiresAt");
    }

    /// <inheritdoc />
    public override void Down()
    {
        if (Schema.Table("RevokedSessions").Exists())
        {
            Delete.Table("RevokedSessions");
        }
    }
}
