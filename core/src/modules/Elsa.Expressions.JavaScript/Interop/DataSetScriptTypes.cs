using System.Data;

namespace Elsa.Expressions.JavaScript.Interop;

/// <summary>
/// ADO.NET types the JavaScript converter maps or withholds.
/// </summary>
internal static class DataSetScriptTypes
{
    public static readonly Type[] Handled =
    [
        typeof(DataSet),
        typeof(DataTable),
        typeof(DataRow),
        typeof(DataView),
        typeof(DataRowView),
        typeof(DataViewManager),
        typeof(DataColumn),
        typeof(DataTableCollection),
        typeof(DataRowCollection),
        typeof(DataColumnCollection),
        typeof(DataRelation),
        typeof(Constraint),
        typeof(InternalDataCollectionBase),
        typeof(PropertyCollection)
    ];

    public static bool IsLiveAdoNet(object value) =>
        value is DataSet or DataTable or DataRow or DataView or DataRowView or DataViewManager or DataColumn
            or InternalDataCollectionBase or Constraint or DataRelation or PropertyCollection;

    public static bool IsDescribedClrType(Type type) => RestrictedViewTypeName(type) is not null;

    public static string? RestrictedViewTypeName(Type type)
    {
        if (typeof(DataSet).IsAssignableFrom(type))
            return "DataSet";
        if (typeof(DataTable).IsAssignableFrom(type))
            return "DataTable";
        if (typeof(DataRow).IsAssignableFrom(type))
            return "DataRow";
        if (typeof(DataView).IsAssignableFrom(type))
            return "DataView";
        if (typeof(DataRowView).IsAssignableFrom(type))
            return "DataRowView";
        if (typeof(DataViewManager).IsAssignableFrom(type))
            return "DataViewManager";
        if (typeof(DataColumn).IsAssignableFrom(type))
            return "DataColumn";
        if (typeof(DataTableCollection).IsAssignableFrom(type))
            return "DataTableCollection";
        if (typeof(DataRowCollection).IsAssignableFrom(type))
            return "DataRowCollection";
        if (typeof(DataColumnCollection).IsAssignableFrom(type))
            return "DataColumnCollection";
        return null;
    }
}
