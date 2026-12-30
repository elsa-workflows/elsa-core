using System.Collections;
using System.Data;
using System.Diagnostics.CodeAnalysis;

namespace Elsa.Expressions.JavaScript.Interop;

internal sealed class DataSetSnapshot(DataSet dataSet, DataSetViewCache cache) : IScriptValue
{
    public string DataSetName => dataSet.DataSetName;
    public DataTableCollectionSnapshot Tables => cache.Wrap(dataSet.Tables);
    public string GetXml() => dataSet.GetXml();
    public string GetXmlSchema() => dataSet.GetXmlSchema();

    bool IScriptValue.TryGetOriginal([NotNullWhen(true)] out object? original)
    {
        original = dataSet;
        return true;
    }
}

internal sealed class DataTableCollectionSnapshot(DataTableCollection tables, DataSetViewCache cache) : IScriptValue, IEnumerable<DataTableSnapshot>
{
    public int Count => tables.Count;
    public DataTableSnapshot this[int index] => cache.Wrap(tables[index]!);
    public DataTableSnapshot? this[string name]
    {
        get
        {
            var table = tables[name];
            return table is null ? null : cache.Wrap(table);
        }
    }
    public bool Contains(string name) => tables.Contains(name);

    public IEnumerator<DataTableSnapshot> GetEnumerator()
    {
        foreach (DataTable table in tables)
            yield return cache.Wrap(table);
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    bool IScriptValue.TryGetOriginal([NotNullWhen(true)] out object? original)
    {
        original = tables;
        return true;
    }
}

internal sealed class DataTableSnapshot(DataTable table, DataSetViewCache cache) : IScriptValue
{
    public string TableName => table.TableName;
    public DataRowCollectionSnapshot Rows => cache.Wrap(table.Rows);
    public DataColumnCollectionSnapshot Columns => cache.Wrap(table.Columns);
    public DataViewSnapshot DefaultView => cache.Wrap(table.DefaultView);

    public DataRowSnapshot[] Select(string filterExpression) => WrapRows(table.Select(filterExpression));
    public DataRowSnapshot[] Select(string filterExpression, string sort) => WrapRows(table.Select(filterExpression, sort));
    public object? Compute(string expression, string? filter) => DataSetCellValues.Convert(table.Compute(expression, filter));

    private DataRowSnapshot[] WrapRows(DataRow[] rows)
    {
        var wrapped = new DataRowSnapshot[rows.Length];
        for (var i = 0; i < rows.Length; i++)
            wrapped[i] = cache.Wrap(rows[i]);
        return wrapped;
    }

    bool IScriptValue.TryGetOriginal([NotNullWhen(true)] out object? original)
    {
        original = table;
        return true;
    }
}

internal sealed class DataRowCollectionSnapshot(DataRowCollection rows, DataSetViewCache cache) : IScriptValue, IEnumerable<DataRowSnapshot>
{
    public int Count => rows.Count;
    public DataRowSnapshot this[int index] => cache.Wrap(rows[index]);

    public IEnumerator<DataRowSnapshot> GetEnumerator()
    {
        foreach (DataRow row in rows)
            yield return cache.Wrap(row);
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    bool IScriptValue.TryGetOriginal([NotNullWhen(true)] out object? original)
    {
        original = rows;
        return true;
    }
}

internal sealed class DataRowSnapshot(DataRow row, DataSetViewCache cache) : IScriptValue
{
    public object? this[string columnName] => DataSetCellValues.Convert(row[columnName]);
    public object? this[int columnIndex] => DataSetCellValues.Convert(row[columnIndex]);
    public object?[] ItemArray => ConvertItemArray(row.ItemArray);
    public DataTableSnapshot Table => cache.Wrap(row.Table);
    public bool IsNull(string columnName) => row.IsNull(columnName);
    public bool IsNull(int columnIndex) => row.IsNull(columnIndex);

    private static object?[] ConvertItemArray(object?[] items)
    {
        var converted = new object?[items.Length];
        for (var i = 0; i < items.Length; i++)
            converted[i] = DataSetCellValues.Convert(items[i]);
        return converted;
    }

    bool IScriptValue.TryGetOriginal([NotNullWhen(true)] out object? original)
    {
        original = row;
        return true;
    }
}

internal sealed class DataColumnCollectionSnapshot(DataColumnCollection columns, DataSetViewCache cache) : IScriptValue, IEnumerable<DataColumnSnapshot>
{
    public int Count => columns.Count;
    public DataColumnSnapshot this[int index] => cache.Wrap(columns[index]!);
    public DataColumnSnapshot? this[string name]
    {
        get
        {
            var column = columns[name];
            return column is null ? null : cache.Wrap(column);
        }
    }

    public IEnumerator<DataColumnSnapshot> GetEnumerator()
    {
        foreach (DataColumn column in columns)
            yield return cache.Wrap(column);
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    bool IScriptValue.TryGetOriginal([NotNullWhen(true)] out object? original)
    {
        original = columns;
        return true;
    }
}

internal sealed class DataColumnSnapshot(DataColumn column) : IScriptValue
{
    public string ColumnName => column.ColumnName;
    public int Ordinal => column.Ordinal;
    public string DataType => column.DataType.FullName ?? column.DataType.Name;

    bool IScriptValue.TryGetOriginal([NotNullWhen(true)] out object? original)
    {
        original = column;
        return true;
    }
}

internal sealed class DataViewSnapshot(DataView view, DataSetViewCache cache) : IScriptValue, IEnumerable<DataRowViewSnapshot>
{
    public int Count => view.Count;
    public DataRowViewSnapshot this[int recordIndex] => cache.Wrap(view[recordIndex]);

    public IEnumerator<DataRowViewSnapshot> GetEnumerator()
    {
        foreach (DataRowView rowView in view)
            yield return cache.Wrap(rowView);
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    bool IScriptValue.TryGetOriginal([NotNullWhen(true)] out object? original)
    {
        original = view;
        return true;
    }
}

internal sealed class DataRowViewSnapshot(DataRowView rowView, DataSetViewCache cache) : IScriptValue
{
    public object? this[string columnName] => DataSetCellValues.Convert(rowView[columnName]);
    public object? this[int columnIndex] => DataSetCellValues.Convert(rowView[columnIndex]);
    public DataRowSnapshot Row => cache.Wrap(rowView.Row);

    bool IScriptValue.TryGetOriginal([NotNullWhen(true)] out object? original)
    {
        original = rowView;
        return true;
    }
}

internal sealed class DataViewManagerSnapshot(DataViewManager manager, DataSetViewCache cache) : IScriptValue
{
    public DataSetSnapshot? DataSet => manager.DataSet is { } dataSet ? cache.Wrap(dataSet) : null;

    bool IScriptValue.TryGetOriginal([NotNullWhen(true)] out object? original)
    {
        original = manager;
        return true;
    }
}
