using System.ComponentModel;
using System.Data;
using Elsa.Expressions.Liquid.Contracts;
using Elsa.Extensions;
using Elsa.Testing.Shared;
using Elsa.Workflows.Memory;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Elsa.Http.IntegrationTests.Scripting;

public class DataSetLiquidRenderTests(ITestOutputHelper testOutputHelper)
{
    [Fact]
    public async Task UseHttpHost_RendersDataSetAndDataTable_AndWithholdsCustomComponent()
    {
        await AssertLiquidRenderAsync(new WorkflowTestFixture(testOutputHelper).ConfigureElsa(elsa => elsa.UseHttp()));
    }

    [Fact]
    public async Task NonHttpHost_RendersDataSetAndDataTable_AndWithholdsCustomComponent()
    {
        await AssertLiquidRenderAsync(new WorkflowTestFixture(testOutputHelper));
    }

    private static async Task AssertLiquidRenderAsync(WorkflowTestFixture fixture)
    {
        var dataSet = CreateDataSet();
        var component = new CustomComponent();
        await fixture.BuildAsync();
        var context = await fixture.CreateExpressionExecutionContextAsync([
            new Variable<DataSet>("Ds", dataSet),
            new Variable<DataTable>("Table", dataSet.Tables[0]),
            new Variable<object>("Comp", component)
        ]);
        var liquid = fixture.Services.GetRequiredService<ILiquidTemplateManager>();

        Assert.Equal("System.Data.DataSet", await liquid.RenderAsync("{{ Variables.Ds }}", context));
        Assert.Equal("Items", await liquid.RenderAsync("{{ Variables.Table }}", context));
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
