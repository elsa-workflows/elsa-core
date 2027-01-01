using System.Data;

namespace Elsa.Expressions.JavaScript.Interop;

/// <summary>
/// One view graph per evaluation, keyed by the original ADO.NET instance.
/// </summary>
internal sealed class DataSetViewCache
{
    private readonly Dictionary<object, object> _map = new(ReferenceEqualityComparer.Instance);

    public DataSetSnapshot Wrap(DataSet dataSet) => GetOrAdd(dataSet, () => new DataSetSnapshot(dataSet, this));
    public DataTableSnapshot Wrap(DataTable table) => GetOrAdd(table, () => new DataTableSnapshot(table, this));
    public DataRowSnapshot Wrap(DataRow row) => GetOrAdd(row, () => new DataRowSnapshot(row, this));
    public DataColumnSnapshot Wrap(DataColumn column) => GetOrAdd(column, () => new DataColumnSnapshot(column));
    public DataViewSnapshot Wrap(DataView view) => GetOrAdd(view, () => new DataViewSnapshot(view, this));
    public DataRowViewSnapshot Wrap(DataRowView rowView) => GetOrAdd(rowView, () => new DataRowViewSnapshot(rowView, this));
    public DataViewManagerSnapshot Wrap(DataViewManager manager) => GetOrAdd(manager, () => new DataViewManagerSnapshot(manager, this));
    public DataTableCollectionSnapshot Wrap(DataTableCollection tables) => GetOrAdd(tables, () => new DataTableCollectionSnapshot(tables, this));
    public DataRowCollectionSnapshot Wrap(DataRowCollection rows) => GetOrAdd(rows, () => new DataRowCollectionSnapshot(rows, this));
    public DataColumnCollectionSnapshot Wrap(DataColumnCollection columns) => GetOrAdd(columns, () => new DataColumnCollectionSnapshot(columns, this));

    private T GetOrAdd<T>(object original, Func<T> factory) where T : class
    {
        if (_map.TryGetValue(original, out var existing))
            return (T)existing;

        var created = factory();
        _map[original] = created;
        return created;
    }
}
