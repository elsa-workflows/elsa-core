# DataSet view in JavaScript

JavaScript expressions that read a `System.Data.DataSet` now receive a read-only view of that DataSet instead of the live ADO.NET object. `SqlQuery` still stores the live DataSet as its result. C# activity code, Variable/Input/Output expressions, and C# or Python scripts are unchanged. Liquid is unchanged.

The view includes dataset name, tables (count, integer and name indexers, `Contains`, enumeration), rows, columns, `Select`, `Compute`, `DefaultView`, cell values, `GetXml`, and `GetXmlSchema`. It does not include file and stream I/O (`WriteXml`, `ReadXml`, and similar), mutation, relations, `GetChanges`, or `DataType` as a `System.Type`.

To restore the previous JavaScript behavior:

```csharp
elsa.UseJavaScript(options => options.AllowLiveDataSetAccess = true);
```

Or set `JavaScript__AllowLiveDataSetAccess=true`. Shell hosts have the same setting on the JavaScript feature. `AllowClrAccess=true` also keeps the live object. `AllowLiveHttpRequestAccess` and `AllowConfigurationAccess` do not. Enable live DataSet access only when every workflow author is trusted with that object.
