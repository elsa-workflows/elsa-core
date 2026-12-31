using System.Collections;
using System.Data;
using System.Reflection;
using Elsa.Expressions.Contracts;
using Elsa.Expressions.JavaScript.Contracts;
using Elsa.Expressions.JavaScript.Options;
using Elsa.Expressions.JavaScript.TypeDefinitions.Contracts;
using Elsa.Expressions.JavaScript.TypeDefinitions.Models;
using Elsa.Expressions.Liquid.Contracts;
using Elsa.Expressions.Models;
using Elsa.Extensions;
using Elsa.Testing.Shared;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Memory;
using Elsa.Workflows.Models;
using Jint;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit.Abstractions;

namespace Elsa.JavaScript.IntegrationTests;

public class DataSetScriptViewTests(ITestOutputHelper testOutputHelper)
{
    private readonly WorkflowTestFixture _fixture = new(testOutputHelper);

    public static TheoryData<string> ViewRoutes =>
    [
        "getDs()",
        "getVariable('Ds')",
        "getInput('MyInput')",
        "getMyInput()",
        "getArg()",
        "getLastResult()"
    ];

    [Theory]
    [MemberData(nameof(ViewRoutes))]
    public async Task Route_ReturnsReadOnlyDataSetView(string getter)
    {
        var dataSet = CreateDataSet();
        var (context, options) = await CreateRouteContextAsync(dataSet, getter);
        var evaluator = (await BuiltEvaluatorAsync()).evaluator;
        await AssertIsDataSetView(evaluator, context, getter, options);
        Assert.Same(dataSet, context.GetVariable<DataSet>("Ds") ?? dataSet);
    }

    [Fact]
    public async Task VariablesDs_ReturnsReadOnlyView_AndDoesNotReplaceLiveDataSet()
    {
        var dataSet = CreateDataSet();
        var context = await CreateContextAsync(dataSet);
        var evaluator = (await BuiltEvaluatorAsync()).evaluator;
        await AssertIsDataSetView(evaluator, context, "variables.Ds");
        Assert.Same(dataSet, context.GetVariable<DataSet>("Ds"));
    }

    [Fact]
    public async Task NestedValues_AreAlsoViews()
    {
        var dataSet = CreateDataSet();
        var context = await CreateContextAsync(dataSet);
        var evaluator = (await BuiltEvaluatorAsync()).evaluator;
        Assert.Equal("string", await evaluator.EvaluateAsync("return typeof getDs().Tables[0].Columns[0].DataType;", typeof(string), context) as string);
        Assert.Equal("undefined", await evaluator.EvaluateAsync("return typeof getDs().Tables[0].Rows[0].Table.WriteXml;", typeof(string), context) as string);
        Assert.Equal("undefined", await evaluator.EvaluateAsync("return typeof getDs().Relations;", typeof(string), context) as string);
        Assert.Null(await evaluator.EvaluateAsync("return getDs().Tables[0].DefaultView[0].Row.Table.WriteXml;", typeof(object), context));
    }

    [Fact]
    public async Task IoMethodsAreAbsent()
    {
        var dataSet = CreateDataSet();
        var context = await CreateContextAsync(dataSet);
        var evaluator = (await BuiltEvaluatorAsync()).evaluator;
        Assert.Equal("undefined", await evaluator.EvaluateAsync("return typeof getDs().WriteXml;", typeof(string), context) as string);
        Assert.Equal("undefined", await evaluator.EvaluateAsync("return typeof getDs().ReadXml;", typeof(string), context) as string);
        Assert.Equal("undefined", await evaluator.EvaluateAsync("return typeof getDs().WriteXmlSchema;", typeof(string), context) as string);
        Assert.Equal("undefined", await evaluator.EvaluateAsync("return typeof getDs().ReadXmlSchema;", typeof(string), context) as string);
        Assert.Equal("undefined", await evaluator.EvaluateAsync("return typeof getDs().GetChanges;", typeof(string), context) as string);
    }

    [Fact]
    public async Task SupportedReadsWork()
    {
        var dataSet = CreateDataSet();
        var context = await CreateContextAsync(dataSet);
        var evaluator = (await BuiltEvaluatorAsync()).evaluator;

        Assert.Equal("Products", await evaluator.EvaluateAsync("return getDs().DataSetName;", typeof(string), context) as string);
        Assert.Equal(1, await evaluator.EvaluateAsync("return getDs().Tables.Count;", typeof(int), context));
        Assert.Equal("Items", await evaluator.EvaluateAsync("return getDs().Tables[0].TableName;", typeof(string), context) as string);
        Assert.Equal("Items", await evaluator.EvaluateAsync("return getDs().Tables['Items'].TableName;", typeof(string), context) as string);
        Assert.True(await evaluator.EvaluateAsync("return getDs().Tables.Contains('Items');", typeof(bool), context) as bool?);
        Assert.False(await evaluator.EvaluateAsync("return getDs().Tables.Contains('Missing');", typeof(bool), context) as bool?);
        Assert.Equal(2, await evaluator.EvaluateAsync("return getDs().Tables[0].Rows.Count;", typeof(int), context));
        Assert.Equal("Widget", await evaluator.EvaluateAsync("return getDs().Tables[0].Rows[0]['Name'];", typeof(string), context) as string);
        Assert.Equal("Widget", await evaluator.EvaluateAsync("return getDs().Tables[0].Rows[0][1];", typeof(string), context) as string);
        var itemArray = Assert.IsAssignableFrom<IList>(await evaluator.EvaluateAsync("return getDs().Tables[0].Rows[0].ItemArray;", typeof(object), context));
        Assert.Equal(1, Convert.ToInt32(itemArray[0]));
        Assert.False(await evaluator.EvaluateAsync("return getDs().Tables[0].Rows[0].IsNull('Name');", typeof(bool), context) as bool?);
        Assert.True(await evaluator.EvaluateAsync("return getDs().Tables[0].Rows[1].IsNull(1);", typeof(bool), context) as bool?);
        Assert.Equal("Items", await evaluator.EvaluateAsync("return getDs().Tables[0].Rows[0].Table.TableName;", typeof(string), context) as string);
        Assert.Equal(4, await evaluator.EvaluateAsync("return getDs().Tables[0].Columns.Count;", typeof(int), context));
        Assert.Equal("Id", await evaluator.EvaluateAsync("return getDs().Tables[0].Columns[0].ColumnName;", typeof(string), context) as string);
        Assert.Equal(0, await evaluator.EvaluateAsync("return getDs().Tables[0].Columns['Id'].Ordinal;", typeof(int), context));
        Assert.Equal("System.Int32", await evaluator.EvaluateAsync("return getDs().Tables[0].Columns[0].DataType;", typeof(string), context) as string);
        Assert.Equal("Widget", await evaluator.EvaluateAsync("return getDs().Tables[0].Select('Id = 1')[0]['Name'];", typeof(string), context) as string);
        Assert.Equal("Widget", await evaluator.EvaluateAsync("return getDs().Tables[0].Select(\"Name = 'Widget'\", 'Name ASC')[0]['Name'];", typeof(string), context) as string);
        Assert.Equal(22.99m, Convert.ToDecimal(await evaluator.EvaluateAsync("return getDs().Tables[0].Compute('SUM(Price)', '');", typeof(object), context)));
        Assert.Contains("<Name>Widget</Name>", Assert.IsType<string>(await evaluator.EvaluateAsync("return getDs().GetXml();", typeof(string), context)));
        Assert.Contains("xs:schema", Assert.IsType<string>(await evaluator.EvaluateAsync("return getDs().GetXmlSchema();", typeof(string), context)));
        Assert.Equal(2, await evaluator.EvaluateAsync("return getDs().Tables[0].DefaultView.Count;", typeof(int), context));
        Assert.Equal("Widget", await evaluator.EvaluateAsync("return getDs().Tables[0].DefaultView[0]['Name'];", typeof(string), context) as string);
        Assert.Equal("https://example.com/", await evaluator.EvaluateAsync("return getDs().Tables[0].Rows[0]['Link'];", typeof(string), context) as string);
        Assert.Null(await evaluator.EvaluateAsync("return getDs().Tables[0].Rows[1]['Name'];", typeof(object), context));
    }

    [Fact]
    public async Task MissingTableAndColumn_ReturnNull()
    {
        var dataSet = CreateDataSet();
        var context = await CreateContextAsync(dataSet);
        var evaluator = (await BuiltEvaluatorAsync()).evaluator;

        Assert.Null(await evaluator.EvaluateAsync("return getDs().Tables['Missing'];", typeof(object), context));
        Assert.Null(await evaluator.EvaluateAsync("return getDs().Tables[0].Columns['Missing'];", typeof(object), context));
    }

    [Fact]
    public async Task BinaryCell_WriteDoesNotChangeSourceRow()
    {
        var dataSet = new DataSet("Products");
        var table = dataSet.Tables.Add("Items");
        table.Columns.Add("Blob", typeof(byte[]));
        var original = new byte[] { 1, 2, 3 };
        table.Rows.Add(original);
        var context = await CreateContextAsync(dataSet);
        var evaluator = (await BuiltEvaluatorAsync()).evaluator;

        await evaluator.EvaluateAsync("new Uint8Array(getDs().Tables[0].Rows[0]['Blob'])[0] = 9;", typeof(object), context);

        Assert.Equal(new byte[] { 1, 2, 3 }, (byte[])dataSet.Tables[0].Rows[0]["Blob"]);
    }

    [Fact]
    public async Task IndexersAndForOf_WorkOnCollections()
    {
        var dataSet = CreateDataSet();
        var context = await CreateContextAsync(dataSet);
        var evaluator = (await BuiltEvaluatorAsync()).evaluator;
        var names = await evaluator.EvaluateAsync("""
            const tables = [];
            for (const table of getDs().Tables) tables.push(table.TableName);
            const rows = [];
            for (const row of getDs().Tables[0].Rows) rows.push(row['Id']);
            const columns = [];
            for (const column of getDs().Tables[0].Columns) columns.push(column.ColumnName);
            const viewRows = [];
            for (const row of getDs().Tables[0].DefaultView) viewRows.push(row[0]);
            return { tables, rows, columns, viewRows, byName: getDs().Tables['Items'].TableName, byIndex: getDs().Tables[0].TableName };
            """, typeof(object), context) as IDictionary<string, object>;
        Assert.NotNull(names);
        Assert.Equal("Items", Assert.IsAssignableFrom<IList>(names["tables"])[0]?.ToString());
        Assert.Equal(1, Convert.ToInt32(Assert.IsAssignableFrom<IList>(names["rows"])[0]));
        Assert.Equal("Id", Assert.IsAssignableFrom<IList>(names["columns"])[0]?.ToString());
        Assert.Equal(1, Convert.ToInt32(Assert.IsAssignableFrom<IList>(names["viewRows"])[0]));
        Assert.Equal("Items", names["byName"]?.ToString());
        Assert.Equal("Items", names["byIndex"]?.ToString());
    }

    [Fact]
    public async Task AllowLiveDataSetAccess_RestoresLiveDataSet()
    {
        var dataSet = CreateDataSet();
        var fixture = new WorkflowTestFixture(testOutputHelper)
            .ConfigureElsa(elsa => elsa.UseJavaScript(options => options.AllowLiveDataSetAccess = true));
        await fixture.BuildAsync();
        var context = await fixture.CreateExpressionExecutionContextAsync([new Variable<DataSet>("Ds", dataSet)]);
        var evaluator = fixture.Services.GetRequiredService<IJavaScriptEvaluator>();
        Assert.Same(dataSet, await evaluator.EvaluateAsync("return getDs();", typeof(object), context));
        Assert.Equal("function", await evaluator.EvaluateAsync("return typeof getDs().WriteXml;", typeof(string), context) as string);
    }

    [Fact]
    public async Task AllowClrAccess_RestoresLiveDataSet()
    {
        var dataSet = CreateDataSet();
        var fixture = new WorkflowTestFixture(testOutputHelper)
            .ConfigureElsa(elsa => elsa.UseJavaScript(options => options.AllowClrAccess = true));
        await fixture.BuildAsync();
        var context = await fixture.CreateExpressionExecutionContextAsync([new Variable<DataSet>("Ds", dataSet)]);
        var evaluator = fixture.Services.GetRequiredService<IJavaScriptEvaluator>();
        Assert.Same(dataSet, await evaluator.EvaluateAsync("return getDs();", typeof(object), context));
        Assert.Equal("function", await evaluator.EvaluateAsync("return typeof getDs().WriteXml;", typeof(string), context) as string);
    }

    [Fact]
    public async Task HttpAndConfigurationSwitches_DoNotUnlockDataSet()
    {
        var dataSet = CreateDataSet();
        var fixture = new WorkflowTestFixture(testOutputHelper)
            .ConfigureElsa(elsa => elsa.UseJavaScript(options =>
            {
                options.AllowLiveHttpRequestAccess = true;
                options.AllowConfigurationAccess = true;
            }));
        await fixture.BuildAsync();
        var context = await fixture.CreateExpressionExecutionContextAsync([new Variable<DataSet>("Ds", dataSet)]);
        var evaluator = fixture.Services.GetRequiredService<IJavaScriptEvaluator>();
        Assert.Equal("undefined", await evaluator.EvaluateAsync("return typeof getDs().WriteXml;", typeof(string), context) as string);
        Assert.Equal("Products", await evaluator.EvaluateAsync("return getDs().DataSetName;", typeof(string), context) as string);
    }

    [Fact]
    public async Task DataSetSwitch_DoesNotUnlockHttp()
    {
        var request = CreateRequest();
        var dataSet = CreateDataSet();
        var fixture = new WorkflowTestFixture(testOutputHelper)
            .ConfigureElsa(elsa => elsa.UseJavaScript(options => options.AllowLiveDataSetAccess = true));
        await fixture.BuildAsync();
        var context = await fixture.CreateExpressionExecutionContextAsync([
            new Variable<DataSet>("Ds", dataSet),
            new Variable<object>("Req", request)
        ]);
        var evaluator = fixture.Services.GetRequiredService<IJavaScriptEvaluator>();
        Assert.Same(dataSet, await evaluator.EvaluateAsync("return getDs();", typeof(object), context));
        Assert.Null(await evaluator.EvaluateAsync("return getReq();", typeof(object), context));
    }

    [Fact]
    public async Task BothGuardsActive_UnlockOnlyTheirOwnObjects()
    {
        var request = CreateRequest();
        var dataSet = CreateDataSet();
        var fixture = new WorkflowTestFixture(testOutputHelper)
            .ConfigureElsa(elsa => elsa.UseJavaScript(options =>
            {
                options.AllowLiveDataSetAccess = true;
                options.AllowLiveHttpRequestAccess = true;
            }));
        await fixture.BuildAsync();
        var context = await fixture.CreateExpressionExecutionContextAsync([
            new Variable<DataSet>("Ds", dataSet),
            new Variable<object>("Req", request)
        ]);
        var evaluator = fixture.Services.GetRequiredService<IJavaScriptEvaluator>();
        Assert.Same(dataSet, await evaluator.EvaluateAsync("return getDs();", typeof(object), context));
        Assert.Same(request, await evaluator.EvaluateAsync("return getReq();", typeof(object), context));
    }

    [Fact]
    public async Task RoundTrip_RestoresLiveDataSet()
    {
        var dataSet = CreateDataSet();
        var context = await CreateContextAsync(dataSet);
        var evaluator = (await BuiltEvaluatorAsync()).evaluator;
        Assert.Same(dataSet, await evaluator.EvaluateAsync("return getDs();", typeof(object), context));
        await evaluator.EvaluateAsync("setVariable('Copy', getDs());", typeof(object), context);
        Assert.Same(dataSet, context.GetVariable<DataSet>("Copy"));
        await evaluator.EvaluateAsync("setCopy(getDs());", typeof(object), context);
        Assert.Same(dataSet, context.GetVariable<DataSet>("Copy"));

        var objectResult = await evaluator.EvaluateAsync("return { inner: getDs() };", typeof(object), context);
        var objectMap = Assert.IsAssignableFrom<IDictionary<string, object>>(objectResult);
        Assert.Same(dataSet, objectMap["inner"]);
        await evaluator.EvaluateAsync("setVariable('Copy', { inner: getDs() });", typeof(object), context);
        var copy = Assert.IsAssignableFrom<IDictionary<string, object>>(context.GetVariable<object>("Copy"));
        Assert.Same(dataSet, copy["inner"]);
    }

    [Fact]
    public async Task RoundTrip_RestoresLiveDataSet_FromCustomObjectDictionary()
    {
        var dataSet = CreateDataSet();
        var fixture = new WorkflowTestFixture(testOutputHelper)
            .ConfigureElsa(elsa => elsa.UseJavaScript((JintOptions jintOptions) =>
                jintOptions.ConfigureEngineOptions(engineOptions =>
                    engineOptions.Interop.CreateClrObject = _ => new Dictionary<string, object?>())));
        await fixture.BuildAsync();
        var context = await fixture.CreateExpressionExecutionContextAsync([
            new Variable<DataSet>("Ds", dataSet),
            new Variable<object>("Copy", default!)
        ]);
        var evaluator = fixture.Services.GetRequiredService<IJavaScriptEvaluator>();

        var objectResult = await evaluator.EvaluateAsync("return { inner: getDs() };", typeof(object), context);
        var objectMap = Assert.IsAssignableFrom<IDictionary<string, object?>>(objectResult);
        Assert.Same(dataSet, objectMap["inner"]);
        await evaluator.EvaluateAsync("setVariable('Copy', { inner: getDs() });", typeof(object), context);
        var copy = Assert.IsAssignableFrom<IDictionary<string, object?>>(context.GetVariable<object>("Copy"));
        Assert.Same(dataSet, copy["inner"]);
    }

    [Fact]
    public async Task Restore_DoesNotMutateLiveDataView()
    {
        var dataSet = CreateDataSet();
        var view = dataSet.Tables[0].DefaultView;
        var count = view.Count;
        var fixture = new WorkflowTestFixture(testOutputHelper)
            .ConfigureElsa(elsa => elsa.UseJavaScript(options => options.AllowLiveDataSetAccess = true));
        await fixture.BuildAsync();
        var context = await fixture.CreateExpressionExecutionContextAsync([
            new Variable<DataSet>("Ds", dataSet),
            new Variable<object>("Copy", default!)
        ]);
        var evaluator = fixture.Services.GetRequiredService<IJavaScriptEvaluator>();
        await evaluator.EvaluateAsync("setVariable('Copy', { view: getDs().Tables[0].DefaultView });", typeof(object), context);
        var copy = Assert.IsAssignableFrom<IDictionary<string, object>>(context.GetVariable<object>("Copy"));
        Assert.Same(view, copy["view"]);
        Assert.Equal(count, view.Count);
        Assert.Equal("Widget", view[0]["Name"]);
    }

    [Fact]
    public async Task DataSetSubclass_IsReadOnlyView()
    {
        var dataSet = new ProductsDataSet();
        AddItemsTable(dataSet);
        var context = await CreateContextAsync(dataSet);
        var evaluator = (await BuiltEvaluatorAsync()).evaluator;
        await AssertIsDataSetView(evaluator, context, "getDs()");
        Assert.Same(dataSet, await evaluator.EvaluateAsync("return getDs();", typeof(object), context));
    }

    [Fact]
    public async Task WithheldAdoNetTypes_AreNull()
    {
        var dataSet = CreateDataSet();
        var child = dataSet.Tables.Add("Child");
        child.Columns.Add("Id", typeof(int));
        var relation = new DataRelation("Rel", dataSet.Tables[0].Columns[0], child.Columns[0]);
        await _fixture.BuildAsync();
        var context = await _fixture.CreateExpressionExecutionContextAsync([
            new Variable<object>("Rel", relation),
            new Variable<object>("Constraints", dataSet.Tables[0].Constraints)
        ]);
        var evaluator = _fixture.Services.GetRequiredService<IJavaScriptEvaluator>();
        Assert.Null(await evaluator.EvaluateAsync("return getRel();", typeof(object), context));
        Assert.Null(await evaluator.EvaluateAsync("return getConstraints();", typeof(object), context));
    }

    [Fact]
    public async Task Liquid_DoesNotExposeDataSetMembers()
    {
        var dataSet = CreateDataSet();
        await _fixture.BuildAsync();
        var context = await _fixture.CreateExpressionExecutionContextAsync([new Variable<DataSet>("Ds", dataSet)]);
        var liquid = _fixture.Services.GetRequiredService<ILiquidTemplateManager>();
        Assert.True(string.IsNullOrEmpty(await liquid.RenderAsync("{{ Variables.Ds.WriteXml }}", context)));
        Assert.True(string.IsNullOrEmpty(await liquid.RenderAsync("{{ Variables.Ds.GetXml }}", context)));
    }

    [Fact]
    public async Task TypeDefinitions_MatchTheView()
    {
        await _fixture.BuildAsync();
        var workflow = new Workflow();
        var graph = await _fixture.Services.GetRequiredService<IWorkflowGraphBuilder>().BuildAsync(workflow);
        var generated = await _fixture.Services.GetRequiredService<ITypeDefinitionService>()
            .GenerateTypeDefinitionsAsync(new TypeDefinitionContext(graph, null, null, CancellationToken.None));
        Assert.Contains("declare class DataSet", generated);
        Assert.Contains("GetXml:", generated);
        Assert.DoesNotContain("WriteXml", generated);
        Assert.Contains("DataType: string", generated);
        Assert.Contains("Select: (filterExpression: string, sort?: string) => DataRow[];", generated);
        Assert.Contains("IsNull: (column: string | number) => boolean;", generated);
        Assert.Contains("[index: number]: DataTable;", generated);
        Assert.Contains("[index: number]: DataColumn;", generated);
        Assert.Contains("[name: string]: any;", generated);
        Assert.DoesNotContain("[name: string]: DataTable | null;", generated);
        Assert.DoesNotContain("[name: string]: DataColumn | null;", generated);
        Assert.Contains("[Symbol.iterator]: () => Iterator<DataTable>;", generated);
        Assert.DoesNotContain("Select: (filterExpression: string) => DataRow[];", generated);
    }

    [Fact]
    public async Task TypeDefinitions_MapDataSetSubclassVariableToDataSet()
    {
        await _fixture.BuildAsync();
        var workflow = new Workflow
        {
            Variables = { new Variable<ProductsDataSet>("Ds", default!) { Id = "ds" } }
        };
        var graph = await _fixture.Services.GetRequiredService<IWorkflowGraphBuilder>().BuildAsync(workflow);
        var generated = await _fixture.Services.GetRequiredService<ITypeDefinitionService>()
            .GenerateTypeDefinitionsAsync(new TypeDefinitionContext(graph, null, null, CancellationToken.None));
        Assert.Contains("Ds: DataSet;", generated);
        Assert.DoesNotContain("Ds: ProductsDataSet;", generated);
        Assert.Contains("declare class DataSet", generated);
    }

    [Fact]
    public void ShellSetting_BindsAllowLiveDataSetAccess()
    {
        var services = new ServiceCollection();
        var feature = new Elsa.Expressions.JavaScript.ShellFeatures.JavaScriptFeature
        {
            AllowLiveDataSetAccess = true
        };
        feature.ConfigureServices(services);
        Assert.True(services.BuildServiceProvider().GetRequiredService<IOptions<JintOptions>>().Value.AllowLiveDataSetAccess);
    }

    private static async Task AssertIsDataSetView(
        IJavaScriptEvaluator evaluator,
        ExpressionExecutionContext context,
        string getter,
        ExpressionEvaluatorOptions? options = null)
    {
        Assert.Equal("Products", await evaluator.EvaluateAsync($"return ({getter}).DataSetName;", typeof(string), context, options) as string);
        Assert.Equal("undefined", await evaluator.EvaluateAsync($"return typeof ({getter}).WriteXml;", typeof(string), context, options) as string);
        Assert.Equal("undefined", await evaluator.EvaluateAsync($"return typeof ({getter}).ReadXml;", typeof(string), context, options) as string);
        Assert.Equal("string", await evaluator.EvaluateAsync($"return typeof ({getter}).Tables[0].Columns[0].DataType;", typeof(string), context, options) as string);
    }

    private async Task<(ExpressionExecutionContext context, ExpressionEvaluatorOptions? options)> CreateRouteContextAsync(DataSet dataSet, string getter)
    {
        await _fixture.BuildAsync();
        ExpressionEvaluatorOptions? options = null;

        if (getter == "getArg()")
        {
            var context = await CreateContextAsync();
            options = new ExpressionEvaluatorOptions { Arguments = { ["Arg"] = dataSet } };
            return (context, options);
        }

        if (getter is "getInput('MyInput')" or "getMyInput()")
        {
            var context = await CreateContextAsync(dataSet);
            var workflow = context.GetWorkflowExecutionContext().Workflow;
            if (workflow.Inputs.All(i => i.Name != "MyInput"))
                workflow.Inputs.Add(new InputDefinition { Name = "MyInput", Type = typeof(DataSet) });
            context.GetWorkflowExecutionContext().Input["MyInput"] = dataSet;
            return (context, options);
        }

        if (getter == "getLastResult()")
        {
            var context = await CreateContextAsync(dataSet);
            var workflowExecutionContext = context.GetWorkflowExecutionContext();
            var lastResultKey = typeof(WorkflowExecutionContext)
                .GetField("LastActivityResultKey", BindingFlags.NonPublic | BindingFlags.Static)!
                .GetValue(null)!;
            workflowExecutionContext.TransientProperties[lastResultKey] = dataSet;
            return (context, options);
        }

        return (await CreateContextAsync(dataSet), options);
    }

    private async Task<(IJavaScriptEvaluator evaluator, IServiceProvider services)> BuiltEvaluatorAsync()
    {
        await _fixture.BuildAsync();
        return (_fixture.Services.GetRequiredService<IJavaScriptEvaluator>(), _fixture.Services);
    }

    private async Task<ExpressionExecutionContext> CreateContextAsync(DataSet? dataSet = null)
    {
        await _fixture.BuildAsync();
        Variable[] variables = dataSet is null
            ? [new Variable<object>("Copy", default!)]
            : [new Variable<DataSet>("Ds", dataSet), new Variable<object>("Copy", default!)];
        return await _fixture.CreateExpressionExecutionContextAsync(variables);
    }

    private static DataSet CreateDataSet()
    {
        var dataSet = new DataSet("Products");
        AddItemsTable(dataSet);
        return dataSet;
    }

    private static void AddItemsTable(DataSet dataSet)
    {
        var table = dataSet.Tables.Add("Items");
        table.Columns.Add("Id", typeof(int));
        table.Columns.Add("Name", typeof(string));
        table.Columns.Add("Price", typeof(decimal));
        table.Columns.Add("Link", typeof(object));
        table.Rows.Add(1, "Widget", 12.99m, new Uri("https://example.com/"));
        var nullName = table.NewRow();
        nullName["Id"] = 2;
        nullName["Name"] = DBNull.Value;
        nullName["Price"] = 10m;
        nullName["Link"] = DBNull.Value;
        table.Rows.Add(nullName);
    }

    private static HttpRequest CreateRequest()
    {
        var httpContext = new DefaultHttpContext();
        httpContext.RequestServices = new ServiceCollection().AddSingleton<object>(new object()).BuildServiceProvider();
        httpContext.Request.Method = "POST";
        httpContext.Request.Headers.Authorization = "secret";
        return httpContext.Request;
    }

    private sealed class ProductsDataSet() : DataSet("Products");
}
