using System.Data;

namespace Elsa.Expressions.JavaScript.Interop;

/// <summary>
/// Maps ADO.NET result objects to a read-only view. Invoked from the JavaScript object converter, not DI.
/// </summary>
internal static class DataSetScriptMapper
{
    public static bool TryMap(object value, DataSetViewCache cache, out object? mapped)
    {
        switch (value)
        {
            case DataSet dataSet:
                mapped = cache.Wrap(dataSet);
                return true;
            case DataTable table:
                mapped = cache.Wrap(table);
                return true;
            case DataRow row:
                mapped = cache.Wrap(row);
                return true;
            case DataView view:
                mapped = cache.Wrap(view);
                return true;
            case DataRowView rowView:
                mapped = cache.Wrap(rowView);
                return true;
            case DataViewManager manager:
                mapped = cache.Wrap(manager);
                return true;
            case DataColumn column:
                mapped = cache.Wrap(column);
                return true;
            case DataTableCollection tables:
                mapped = cache.Wrap(tables);
                return true;
            case DataRowCollection rows:
                mapped = cache.Wrap(rows);
                return true;
            case DataColumnCollection columns:
                mapped = cache.Wrap(columns);
                return true;
            case DataRelation:
            case Constraint:
            case InternalDataCollectionBase:
            case PropertyCollection:
                mapped = null;
                return true;
            default:
                mapped = null;
                return false;
        }
    }
}
