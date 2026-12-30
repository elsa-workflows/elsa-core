using Elsa.Expressions.JavaScript.Options;
using Elsa.Expressions.JavaScript.TypeDefinitions.Abstractions;
using Elsa.Expressions.JavaScript.TypeDefinitions.Models;
using JetBrains.Annotations;
using Microsoft.Extensions.Options;

namespace Elsa.Expressions.JavaScript.Providers;

/// <summary>
/// TypeScript shapes that match the read-only DataSet view JavaScript receives by default.
/// </summary>
[UsedImplicitly]
internal class DataSetScriptTypeDefinitionProvider(IOptions<JintOptions> jintOptions) : TypeDefinitionProvider
{
    protected override IEnumerable<TypeDefinition> GetTypeDefinitions(TypeDefinitionContext context)
    {
        if (jintOptions.Value.AllowLiveDataSetAccess || jintOptions.Value.AllowClrAccess)
            yield break;

        yield return Class("DataSet",
            properties: [Prop("DataSetName", "string"), Prop("Tables", "DataTableCollection")],
            methods:
            [
                Method("GetXml", "string"),
                Method("GetXmlSchema", "string")
            ]);

        yield return Class("DataTableCollection",
            properties: [Prop("Count", "number")],
            methods: [Method("Contains", "boolean", Param("name", "string"))]);

        yield return Class("DataTable",
            properties:
            [
                Prop("TableName", "string"),
                Prop("Rows", "DataRowCollection"),
                Prop("Columns", "DataColumnCollection"),
                Prop("DefaultView", "DataView")
            ],
            methods:
            [
                Method("Select", "DataRow[]", Param("filterExpression", "string")),
                Method("Select", "DataRow[]", Param("filterExpression", "string"), Param("sort", "string")),
                Method("Compute", "any", Param("expression", "string"), Param("filter", "string", optional: true))
            ]);

        yield return Class("DataRowCollection", properties: [Prop("Count", "number")]);

        yield return Class("DataRow",
            properties:
            [
                Prop("ItemArray", "any[]"),
                Prop("Table", "DataTable")
            ],
            methods:
            [
                Method("IsNull", "boolean", Param("columnName", "string")),
                Method("IsNull", "boolean", Param("columnIndex", "number"))
            ]);

        yield return Class("DataColumnCollection", properties: [Prop("Count", "number")]);

        yield return Class("DataColumn",
            properties:
            [
                Prop("ColumnName", "string"),
                Prop("Ordinal", "number"),
                Prop("DataType", "string")
            ]);

        yield return Class("DataView", properties: [Prop("Count", "number")]);
        yield return Class("DataRowView");
        yield return Class("DataViewManager", properties: [Prop("DataSet", "DataSet", optional: true)]);
    }

    private static TypeDefinition Class(string name, PropertyDefinition[]? properties = null, FunctionDefinition[]? methods = null) =>
        new()
        {
            DeclarationKeyword = "class",
            Name = name,
            Properties = properties ?? [],
            Methods = methods ?? []
        };

    private static PropertyDefinition Prop(string name, string type, bool optional = false) =>
        new() { Name = name, Type = type, IsOptional = optional };

    private static FunctionDefinition Method(string name, string returnType, params ParameterDefinition[] parameters) =>
        new(name, returnType, parameters);

    private static ParameterDefinition Param(string name, string type, bool optional = false) =>
        new() { Name = name, Type = type, IsOptional = optional };
}
