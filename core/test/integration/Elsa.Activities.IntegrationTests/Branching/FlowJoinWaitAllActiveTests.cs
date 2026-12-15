using Elsa.Testing.Shared;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Activities.Flowchart.Activities;
using Elsa.Workflows.Activities.Flowchart.Models;
using Xunit.Abstractions;
using static Elsa.Activities.IntegrationTests.Flow.FlowchartTestHelpers;

namespace Elsa.Activities.IntegrationTests.Branching;

/// <summary>
/// Regression tests for #9483: a FlowJoin in WaitAllActive mode must proceed once every
/// branch that actually activated has completed, ignoring branches that never activated
/// (exclusive decision) and waiting for all of them (fan-out). The counter-based scheduler
/// already does this; the token-based one left the join unscheduled, silently dropping it
/// and everything downstream of it.
/// </summary>
public class FlowJoinWaitAllActiveTests
{
    private readonly IServiceProvider _services;
    private readonly CapturingTextWriter _output;

    public FlowJoinWaitAllActiveTests(ITestOutputHelper testOutputHelper)
    {
        _output = new();
        _services = CreateServiceProvider(testOutputHelper, _output);
    }

    [Theory]
    [InlineData(FlowchartExecutionMode.TokenBased)]
    [InlineData(FlowchartExecutionMode.CounterBased)]
    public async Task Join_Proceeds_After_Taken_Branch_Only(FlowchartExecutionMode executionMode)
    {
        // Arrange: a decision takes exactly one of two paths into the join.
        var decision = new FlowDecision(_ => true);
        var left = new WriteLine("left");
        var right = new WriteLine("right");
        var join = CreateJoin();
        var final = new WriteLine("final");

        var flowchart = new Flowchart
        {
            Start = decision,
            Activities = { decision, left, right, join, final },
            Connections =
            {
                new Connection(new Endpoint(decision, "True"), new Endpoint(left)),
                new Connection(new Endpoint(decision, "False"), new Endpoint(right)),
                new Connection(left, join),
                new Connection(right, join),
                new Connection(join, final),
            }
        };

        // Act
        await RunFlowchartAsync(_services, flowchart, executionMode);

        // Assert
        Assert.Contains("left", _output.Lines);
        Assert.DoesNotContain("right", _output.Lines);
        Assert.Contains("final", _output.Lines);
    }

    [Theory]
    [InlineData(FlowchartExecutionMode.TokenBased)]
    [InlineData(FlowchartExecutionMode.CounterBased)]
    public async Task Join_Waits_For_All_Activated_Branches(FlowchartExecutionMode executionMode)
    {
        // Arrange: one source activates both branches; the join must wait for both.
        var start = new WriteLine("start");
        var left = new WriteLine("left");
        var right = new WriteLine("right");
        var join = CreateJoin();
        var final = new WriteLine("final");

        var flowchart = new Flowchart
        {
            Start = start,
            Activities = { start, left, right, join, final },
            Connections =
            {
                new Connection(start, left),
                new Connection(start, right),
                new Connection(left, join),
                new Connection(right, join),
                new Connection(join, final),
            }
        };

        // Act
        await RunFlowchartAsync(_services, flowchart, executionMode);

        // Assert
        Assert.Contains("left", _output.Lines);
        Assert.Contains("right", _output.Lines);
        Assert.Equal(1, _output.Lines.Count(l => l == "final"));
    }

    private static FlowJoin CreateJoin() => new() { Mode = new(FlowJoinMode.WaitAllActive) };
}
