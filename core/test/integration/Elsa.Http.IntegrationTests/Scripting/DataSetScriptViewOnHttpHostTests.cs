using System.Data;
using Elsa.Expressions.JavaScript.Contracts;
using Elsa.Expressions.Liquid.Contracts;
using Elsa.Extensions;
using Elsa.Testing.Shared;
using Elsa.Workflows.Memory;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Elsa.Http.IntegrationTests.Scripting;

public class DataSetScriptViewOnHttpHostTests(ITestOutputHelper testOutputHelper)
{
    private readonly WorkflowTestFixture _fixture = new WorkflowTestFixture(testOutputHelper)
        .ConfigureElsa(elsa => elsa.UseHttp());

    [Fact]
    public async Task DefaultSettings_JavaScriptCanReadDataSetAndDataTable()
    {
        var dataSet = CreateDataSet();
        await _fixture.BuildAsync();
        var context = await _fixture.CreateExpressionExecutionContextAsync([
            new Variable<DataSet>("Ds", dataSet),
            new Variable<DataTable>("Table", dataSet.Tables[0])
        ]);
        var evaluator = _fixture.Services.GetRequiredService<IJavaScriptEvaluator>();

        Assert.Equal(1, await evaluator.EvaluateAsync("return getDs().Tables[0].Rows.Count;", typeof(int), context));
        Assert.Equal("Widget", await evaluator.EvaluateAsync("return getDs().Tables[0].Rows[0]['Name'];", typeof(string), context) as string);
        Assert.Equal("Widget", await evaluator.EvaluateAsync("return getVariable('Ds').Tables[0].Rows[0]['Name'];", typeof(string), context) as string);
        Assert.Equal("Widget", await evaluator.EvaluateAsync("return variables.Ds.Tables[0].Rows[0]['Name'];", typeof(string), context) as string);
        Assert.Equal("Widget", await evaluator.EvaluateAsync("return getTable().Rows[0]['Name'];", typeof(string), context) as string);
        Assert.Equal("undefined", await evaluator.EvaluateAsync("return typeof getDs().WriteXml;", typeof(string), context) as string);
    }

    [Fact]
    public async Task AllowLiveDataSetAccess_WithoutLiveHttp_GivesLiveDataSet()
    {
        var dataSet = CreateDataSet();
        var fixture = new WorkflowTestFixture(testOutputHelper)
            .ConfigureElsa(elsa =>
            {
                elsa.UseHttp();
                elsa.UseJavaScript(options => options.AllowLiveDataSetAccess = true);
            });
        await fixture.BuildAsync();
        var context = await fixture.CreateExpressionExecutionContextAsync([new Variable<DataSet>("Ds", dataSet)]);
        var evaluator = fixture.Services.GetRequiredService<IJavaScriptEvaluator>();

        Assert.Same(dataSet, await evaluator.EvaluateAsync("return getDs();", typeof(object), context));
        Assert.Equal("function", await evaluator.EvaluateAsync("return typeof getDs().WriteXml;", typeof(string), context) as string);
    }

    [Fact]
    public async Task DefaultSettings_RealServiceProvider_MapsToNull()
    {
        var services = new ServiceCollection().AddSingleton<object>(new object()).BuildServiceProvider();
        await _fixture.BuildAsync();
        var context = await _fixture.CreateExpressionExecutionContextAsync([
            new Variable<object>("Services", services)
        ]);
        var evaluator = _fixture.Services.GetRequiredService<IJavaScriptEvaluator>();

        Assert.NotNull(services.GetService(typeof(object)));
        Assert.Null(await evaluator.EvaluateAsync("return getServices();", typeof(object), context));
    }

    [Fact]
    public async Task DefaultSettings_LiquidDataSetMatchesHostWithoutHttp_AndWithholdsServiceProvider()
    {
        var dataSet = CreateDataSet();
        var services = new ServiceCollection().AddSingleton<object>(new object()).BuildServiceProvider();

        await _fixture.BuildAsync();
        var httpContext = await _fixture.CreateExpressionExecutionContextAsync([
            new Variable<DataSet>("Ds", dataSet),
            new Variable<object>("Services", services)
        ]);
        var httpLiquid = _fixture.Services.GetRequiredService<ILiquidTemplateManager>();

        var withoutHttp = new WorkflowTestFixture(testOutputHelper);
        await withoutHttp.BuildAsync();
        var withoutHttpContext = await withoutHttp.CreateExpressionExecutionContextAsync([
            new Variable<DataSet>("Ds", dataSet)
        ]);
        var withoutHttpLiquid = withoutHttp.Services.GetRequiredService<ILiquidTemplateManager>();

        var withoutHttpRender = await withoutHttpLiquid.RenderAsync("{{ Variables.Ds }}", withoutHttpContext);
        Assert.False(string.IsNullOrEmpty(withoutHttpRender));
        Assert.Equal(withoutHttpRender, await httpLiquid.RenderAsync("{{ Variables.Ds }}", httpContext));
        Assert.True(string.IsNullOrEmpty(await httpLiquid.RenderAsync("{{ Variables.Services }}", httpContext)));
    }

    private static DataSet CreateDataSet()
    {
        var dataSet = new DataSet("Products");
        var table = dataSet.Tables.Add("Items");
        table.Columns.Add("Id", typeof(int));
        table.Columns.Add("Name", typeof(string));
        table.Rows.Add(1, "Widget");
        return dataSet;
    }
}
