using Elsa.Testing.Shared;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Activities.Flowchart.Activities;
using Elsa.Workflows.Activities.Flowchart.Extensions;
using Elsa.Workflows.Activities.Flowchart.Models;
using Xunit.Abstractions;
using static Elsa.Activities.IntegrationTests.Flow.FlowchartTestHelpers;

namespace Elsa.Activities.IntegrationTests.Branching;

/// <summary>
/// Regression tests for #9483: a FlowJoin in WaitAllActive mode must proceed once every
/// branch that actually activated has completed, ignoring branches that never activated
/// (exclusive decision) and waiting for all of them (fan-out), however many hops deep. The counter-based scheduler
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
        Assert.Single(_output.Lines, l => l == "final");
    }

    [Theory]
    [InlineData(FlowchartExecutionMode.TokenBased)]
    [InlineData(FlowchartExecutionMode.CounterBased)]
    public async Task Join_Proceeds_After_Multi_Hop_Taken_Branch(FlowchartExecutionMode executionMode)
    {
        // Arrange: the decision takes a two-hop branch; the other branch never activates.
        var decision = new FlowDecision(_ => true);
        var left1 = new WriteLine("left1");
        var left2 = new WriteLine("left2");
        var right = new WriteLine("right");
        var join = CreateJoin();
        var final = new WriteLine("final");

        var flowchart = new Flowchart
        {
            Start = decision,
            Activities = { decision, left1, left2, right, join, final },
            Connections =
            {
                new Connection(new Endpoint(decision, "True"), new Endpoint(left1)),
                new Connection(new Endpoint(decision, "False"), new Endpoint(right)),
                new Connection(left1, left2),
                new Connection(left2, join),
                new Connection(right, join),
                new Connection(join, final),
            }
        };

        // Act
        await RunFlowchartAsync(_services, flowchart, executionMode);

        // Assert: final runs once, after the taken branch has finished.
        var lines = _output.Lines.ToList();
        Assert.DoesNotContain("right", lines);
        Assert.Single(lines, l => l == "final");
        Assert.Contains("left2", lines);
        Assert.True(lines.IndexOf("left2") < lines.IndexOf("final"), string.Join(", ", lines));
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

    [Theory]
    [InlineData(FlowchartExecutionMode.TokenBased)]
    [InlineData(FlowchartExecutionMode.CounterBased)]
    public async Task Join_Waits_For_Longer_Activated_Branch(FlowchartExecutionMode executionMode)
    {
        // Arrange: both branches activate, but the right one is two hops deep.
        var start = new WriteLine("start");
        var left = new WriteLine("left");
        var right = new WriteLine("right");
        var y = new WriteLine("y");
        var join = CreateJoin();
        var final = new WriteLine("final");

        var flowchart = new Flowchart
        {
            Start = start,
            Activities = { start, left, right, y, join, final },
            Connections =
            {
                new Connection(start, left),
                new Connection(start, right),
                new Connection(left, join),
                new Connection(right, y),
                new Connection(y, join),
                new Connection(join, final),
            }
        };

        // Act
        await RunFlowchartAsync(_services, flowchart, executionMode);

        // Assert: final runs once, after the longer branch has finished.
        var lines = _output.Lines.ToList();
        Assert.Single(lines, l => l == "final");
        Assert.Contains("y", lines);
        Assert.True(lines.IndexOf("y") < lines.IndexOf("final"), string.Join(", ", lines));
    }

    [Theory]
    [InlineData(FlowchartExecutionMode.TokenBased)]
    [InlineData(FlowchartExecutionMode.CounterBased)]
    public async Task Join_Proceeds_When_Upstream_Decision_Takes_Path_Around_It(FlowchartExecutionMode executionMode)
    {
        // Arrange: start activates a and a decision; the decision takes the path to a leaf instead of the join.
        var start = new WriteLine("start");
        var a = new WriteLine("a");
        var decision = new FlowDecision(_ => false);
        var leaf = new WriteLine("leaf");
        var join = CreateJoin();
        var final = new WriteLine("final");

        var flowchart = new Flowchart
        {
            Start = start,
            Activities = { start, a, decision, leaf, join, final },
            Connections =
            {
                new Connection(start, a),
                new Connection(start, decision),
                new Connection(a, join),
                new Connection(new Endpoint(decision, "True"), new Endpoint(join)),
                new Connection(new Endpoint(decision, "False"), new Endpoint(leaf)),
                new Connection(join, final),
            }
        };

        // Act
        await RunFlowchartAsync(_services, flowchart, executionMode);

        // Assert
        var lines = _output.Lines.ToList();
        Assert.Contains("a", lines);
        Assert.Contains("leaf", lines);
        Assert.Single(lines, l => l == "final");
    }

    [Theory]
    [InlineData(FlowchartExecutionMode.TokenBased)]
    [InlineData(FlowchartExecutionMode.CounterBased)]
    public async Task Chained_Joins_Inside_A_Loop_Do_Not_Wait_On_Each_Other(FlowchartExecutionMode executionMode)
    {
        // Arrange: two joins in one loop body; the decision loops back once, then exits.
        var iterations = 0;
        var entry = new WriteLine("entry");
        var fork = new WriteLine("fork");
        var a = new WriteLine("a");
        var b = new WriteLine("b");
        var join1 = CreateJoin();
        var join2 = CreateJoin();
        var decision = new FlowDecision(_ => ++iterations < 2);
        var end = new WriteLine("end");

        var flowchart = new Flowchart
        {
            Start = entry,
            Activities = { entry, fork, a, b, join1, join2, decision, end },
            Connections =
            {
                new Connection(entry, fork),
                new Connection(fork, a),
                new Connection(fork, b),
                new Connection(a, join1),
                new Connection(join1, join2),
                new Connection(b, join2),
                new Connection(join2, decision),
                new Connection(new Endpoint(decision, "True"), new Endpoint(fork)),
                new Connection(new Endpoint(decision, "False"), new Endpoint(end)),
            }
        };

        // Act
        var result = await RunFlowchartAsync(_services, flowchart, executionMode);

        // Assert
        var lines = _output.Lines.ToList();
        Assert.Equal(WorkflowStatus.Finished, result.WorkflowState.Status);
        Assert.Equal(2, lines.Count(l => l == "a"));
        Assert.Equal(2, lines.Count(l => l == "b"));
        Assert.Single(lines, l => l == "end");
    }

    [Theory]
    [InlineData(FlowchartExecutionMode.TokenBased, true, false)]
    [InlineData(FlowchartExecutionMode.TokenBased, true, true)]
    [InlineData(FlowchartExecutionMode.TokenBased, false, true)]
    [InlineData(FlowchartExecutionMode.CounterBased, true, false)]
    [InlineData(FlowchartExecutionMode.CounterBased, true, true)]
    [InlineData(FlowchartExecutionMode.CounterBased, false, true)]
    public async Task Sibling_Joins_Feeding_The_Loop_Decision_Do_Not_Wait_On_Each_Other(FlowchartExecutionMode executionMode, bool loopOnce, bool decisionWaitsForBothJoins)
    {
        // Arrange: two sibling joins in one loop body both feed the decision that closes the loop.
        //   entry -> fork; fork -> a1, a2 -> join1; fork -> b1, b2 -> join2; join1, join2 -> decision
        //   decision True -> fork (loop); decision False -> end
        var iterations = 0;
        var entry = new WriteLine("entry");
        var fork = new WriteLine("fork");
        var a1 = new WriteLine("a1");
        var a2 = new WriteLine("a2");
        var b1 = new WriteLine("b1");
        var b2 = new WriteLine("b2");
        var join1 = CreateJoin();
        var join2 = CreateJoin();
        var decision = new FlowDecision(_ => loopOnce && ++iterations < 2);
        var end = new WriteLine("end");

        if (decisionWaitsForBothJoins)
            decision.SetMergeMode(MergeMode.Merge);

        var flowchart = new Flowchart
        {
            Start = entry,
            Activities = { entry, fork, a1, a2, b1, b2, join1, join2, decision, end },
            Connections =
            {
                new Connection(entry, fork),
                new Connection(fork, a1),
                new Connection(fork, a2),
                new Connection(fork, b1),
                new Connection(fork, b2),
                new Connection(a1, join1),
                new Connection(a2, join1),
                new Connection(b1, join2),
                new Connection(b2, join2),
                new Connection(join1, decision),
                new Connection(join2, decision),
                new Connection(new Endpoint(decision, "True"), new Endpoint(fork)),
                new Connection(new Endpoint(decision, "False"), new Endpoint(end)),
            }
        };

        // Act
        var result = await RunFlowchartAsync(_services, flowchart, executionMode);

        // Assert
        var passes = loopOnce ? 2 : 1;
        var lines = _output.Lines.ToList();
        Assert.Equal(WorkflowStatus.Finished, result.WorkflowState.Status);
        Assert.Equal(passes, lines.Count(l => l == "a1"));
        Assert.Equal(passes, lines.Count(l => l == "b2"));
        Assert.Single(lines, l => l == "end");
    }

    private static FlowJoin CreateJoin() => new() { Mode = new(FlowJoinMode.WaitAllActive) };
}
