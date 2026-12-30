using System.ComponentModel;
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
        var liquid = _fixture.Services.GetRequiredService<ILiquidTemplateManager>();
        Assert.True(string.IsNullOrEmpty(await liquid.RenderAsync("{{ Variables.Services }}", context)));
    }

    [Fact]
    public async Task DefaultSettings_CustomComponentServiceProvider_MapsToNull()
    {
        var component = new CustomComponent();
        await _fixture.BuildAsync();
        var context = await _fixture.CreateExpressionExecutionContextAsync([
            new Variable<object>("Comp", component)
        ]);
        var evaluator = _fixture.Services.GetRequiredService<IJavaScriptEvaluator>();
        var liquid = _fixture.Services.GetRequiredService<ILiquidTemplateManager>();

        Assert.Null(await evaluator.EvaluateAsync("return getComp();", typeof(object), context));
        Assert.True(string.IsNullOrEmpty(await liquid.RenderAsync("{{ Variables.Comp }}", context)));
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

    private sealed class CustomComponent : MarshalByValueComponent;
}
