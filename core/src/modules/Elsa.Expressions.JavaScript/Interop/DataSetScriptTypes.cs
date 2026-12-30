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

    public static bool IsDescribedClrType(Type type) =>
        typeof(DataSet).IsAssignableFrom(type)
        || typeof(DataTable).IsAssignableFrom(type)
        || typeof(DataRow).IsAssignableFrom(type)
        || typeof(DataView).IsAssignableFrom(type)
        || typeof(DataRowView).IsAssignableFrom(type)
        || typeof(DataViewManager).IsAssignableFrom(type)
        || typeof(DataColumn).IsAssignableFrom(type)
        || typeof(DataTableCollection).IsAssignableFrom(type)
        || typeof(DataRowCollection).IsAssignableFrom(type)
        || typeof(DataColumnCollection).IsAssignableFrom(type);
}
