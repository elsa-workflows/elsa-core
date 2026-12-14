using System.Linq.Expressions;
using Elsa.Persistence.EFCore.Modules.Management;
using Elsa.Persistence.EFCore.Oracle;
using Elsa.Workflows.Management.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Oracle.EntityFrameworkCore.Metadata;

namespace Elsa.Persistence.EFCore.Oracle.Configurations;

internal class Management :
    IEntityTypeConfiguration<WorkflowDefinition>,
    IEntityTypeConfiguration<WorkflowInstance>,
    IEntityTypeConfiguration<WorkflowDefinitionRegistryGeneration>
{
    public void Configure(EntityTypeBuilder<WorkflowDefinition> builder)
    {
        // In order to use data more than 2000 char we have to use NCLOB.
        // In Oracle, we have to explicitly say the column is NCLOB otherwise it would be considered nvarchar(2000).
        builder.Property<string>("StringData").HasColumnType("JSON");
        builder.Property<string>("Data").HasColumnType("NCLOB");
        builder.Property(x => x.Description).HasColumnType("NCLOB");
        builder.Property(x => x.MaterializerContext).HasColumnType("NCLOB");
        builder.Property(x => x.OriginalSource).HasColumnType("NCLOB");
        builder.Property(x => x.BinaryData).HasColumnType("BLOB");
    }

    /// <summary>
    /// <c>StringData</c> is a native JSON column. Comparing a JSON object with a text bind does not match, so the store
    /// compares both documents serialized as UTF-8 with <c>DBMS_LOB.COMPARE</c>. Both sides go through Oracle's own JSON
    /// serialization, so the comparison is exact on Oracle's canonical text, not on the text the client sent. That is
    /// the text a caller reads back after a load and hashes, such as the BPMN ETag, so the two agree. It must stay
    /// exact: a rewrite that only reorders keys is still a change. Do not simplify it to <c>JSON_EQUAL</c>, which
    /// ignores key order, or to a raw text bind, which never matches the JSON column.
    /// It serializes to a BLOB rather than a CLOB because a CLOB is in the database character set, and a character set
    /// such as WE8MSWIN1252 turns different characters outside it into the same replacement character.
    /// <c>JSON_QUERY(x, '$' RETURNING BLOB)</c> gives the same bytes as <c>JSON_SERIALIZE(x RETURNING BLOB)</c>, and EF
    /// Core can generate it, because its clauses follow an argument separator.
    /// The expected document is bound with the column's own mapping; a default text bind is limited to 32,767 bytes.
    /// </summary>
    internal static void MapJsonTextEquals(ModelBuilder modelBuilder)
    {
        modelBuilder
            .HasDbFunction(typeof(WorkflowDefinitionDbFunctions).GetMethod(nameof(WorkflowDefinitionDbFunctions.JsonTextEquals))!)
            .HasTranslation(arguments =>
            {
                var stored = arguments[0];
                var expected = arguments[1] is SqlParameterExpression parameter
                    ? parameter.ApplyTypeMapping(stored.TypeMapping)
                    : arguments[1];
                var comparison = new SqlFunctionExpression(
                    "DBMS_LOB.COMPARE",
                    [ToUtf8Blob(stored), ToUtf8Blob(expected)],
                    nullable: true,
                    argumentsPropagateNullability: [true, true],
                    typeof(int),
                    IntTypeMapping.Default);

                return new SqlBinaryExpression(
                    ExpressionType.Equal,
                    comparison,
                    new SqlConstantExpression(0, typeof(int), IntTypeMapping.Default),
                    typeof(bool),
                    BoolTypeMapping.Default);
            });
    }

    private static readonly ByteArrayTypeMapping BlobTypeMapping = new("BLOB");

    private static SqlFunctionExpression ToUtf8Blob(SqlExpression json) =>
        new(
            "JSON_QUERY",
            [json, new SqlFragmentExpression("'$' RETURNING BLOB")],
            nullable: true,
            argumentsPropagateNullability: [true, false],
            typeof(byte[]),
            BlobTypeMapping);

    public void Configure(EntityTypeBuilder<WorkflowInstance> builder)
    {
        // In order to use data more than 2000 char we have to use NCLOB.
        // In Oracle, we have to explicitly say the column is NCLOB otherwise it would be considered nvarchar(2000).
        builder.Property<string>("Data").HasColumnType("NCLOB");
    }

    public void Configure(EntityTypeBuilder<WorkflowDefinitionRegistryGeneration> builder)
    {
        // TenantId is the PK on every other provider. Oracle forbids NULL in a primary key and stores
        // '' as NULL, so the default tenant cannot use TenantId as the key. A shadow identity PK keeps
        // the row addressable. One row per tenant is the NVL unique index in the migration (EF cannot
        // express NVL, so the snapshot has no unique index on TenantId).
        builder.Property<long>("Id")
            .ValueGeneratedOnAdd()
            .HasColumnType("NUMBER(19)");
        OraclePropertyBuilderExtensions.UseIdentityColumn(builder.Property<long>("Id"));
        builder.HasKey("Id");
        builder.Property(x => x.TenantId)
            .IsRequired(false)
            .HasMaxLength(450)
            .HasColumnType("NVARCHAR2(450)")
            .HasConversion(OracleEmptyStringAsNull.Converter);
    }
}
