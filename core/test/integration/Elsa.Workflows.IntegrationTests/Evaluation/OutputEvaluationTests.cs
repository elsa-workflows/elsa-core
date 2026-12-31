using Elsa.Expressions.JavaScript.Models;
using Elsa.Extensions;
using Elsa.Testing.Shared;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Activities.Flowchart.Activities;
using Elsa.Workflows.Activities.Flowchart.Extensions;
using Elsa.Workflows.Activities.Flowchart.Models;
using Elsa.Workflows.Models;
using Elsa.Workflows.Options;
using Xunit.Abstractions;

namespace Elsa.Workflows.IntegrationTests.Evaluation;

/// <summary>
/// Reproduces https://github.com/elsa-workflows/elsa-core/issues/9233:
/// reading an activity's output from an expression must return the most recent in-scope value, also when the activity runs several times in the same container.
/// </summary>
public class OutputEvaluationTests(ITestOutputHelper testOutputHelper)
{
    private static readonly string[] ExpectedLines =
    [
        "Producer = 1, Counter = 1",
        "Producer = 2, Counter = 2",
        "Producer = 3, Counter = 3"
    ];

    [Theory(DisplayName = "An output read from an expression returns the latest value when the activity runs in a loop")]
    [InlineData(OutputAccessor.CSharpDelegate, FlowchartExecutionMode.CounterBased)]
    [InlineData(OutputAccessor.CSharpDelegate, FlowchartExecutionMode.TokenBased)]
    [InlineData(OutputAccessor.JavaScript, FlowchartExecutionMode.CounterBased)]
    [InlineData(OutputAccessor.JavaScript, FlowchartExecutionMode.TokenBased)]
    public async Task OutputReadFromExpressionReturnsLatestValueInLoop(OutputAccessor accessor, FlowchartExecutionMode executionMode)
    {
        // Arrange
        var fixture = new WorkflowTestFixture(testOutputHelper).ConfigureElsa(elsa => elsa.UseJavaScript());
        await fixture.BuildAsync();
        var workflow = new LoopingProducerWorkflow(accessor);
        var options = new RunWorkflowOptions().WithFlowchartExecutionMode(executionMode);

        // Act
        var result = await fixture.RunWorkflowAsync(workflow, options);

        // Assert
        Assert.Equal(WorkflowStatus.Finished, result.WorkflowState.Status);
        Assert.Equal(ExpectedLines, fixture.CapturingTextWriter.Lines.ToList());
    }

    [Theory(DisplayName = "An activity reading its own output returns the value from its previous execution")]
    [InlineData(OutputAccessor.CSharpDelegate, FlowchartExecutionMode.CounterBased)]
    [InlineData(OutputAccessor.CSharpDelegate, FlowchartExecutionMode.TokenBased)]
    [InlineData(OutputAccessor.JavaScript, FlowchartExecutionMode.CounterBased)]
    [InlineData(OutputAccessor.JavaScript, FlowchartExecutionMode.TokenBased)]
    [InlineData(OutputAccessor.CSharpGetResult, FlowchartExecutionMode.CounterBased)]
    [InlineData(OutputAccessor.CSharpGetResult, FlowchartExecutionMode.TokenBased)]
    public async Task SelfOutputReadReturnsPreviousExecutionValue(OutputAccessor accessor, FlowchartExecutionMode executionMode)
    {
        // Arrange
        var fixture = new WorkflowTestFixture(testOutputHelper).ConfigureElsa(elsa => elsa.UseJavaScript());
        await fixture.BuildAsync();
        var workflow = new SelfReadingProducerWorkflow(accessor);
        var options = new RunWorkflowOptions().WithFlowchartExecutionMode(executionMode);

        // Act
        var result = await fixture.RunWorkflowAsync(workflow, options);

        // Assert
        Assert.Equal(WorkflowStatus.Finished, result.WorkflowState.Status);
        Assert.Equal(SelfReadExpectedLines, fixture.CapturingTextWriter.Lines.ToList());
    }

    [Fact(DisplayName = "An activity reading its own output in a loop body doesn't see the output of a previous iteration")]
    public async Task SelfOutputReadInLoopBodyDoesNotSeePreviousIterationOutput()
    {
        // Arrange
        var fixture = new WorkflowTestFixture(testOutputHelper);
        await fixture.BuildAsync();
        var ownOutputSeenByProducer = new List<object?>();
        var workflow = new LoopBodySelfReadWorkflow(ownOutputSeenByProducer);

        // Act
        var result = await fixture.RunWorkflowAsync(workflow);

        // Assert
        Assert.Equal(WorkflowStatus.Finished, result.WorkflowState.Status);
        Assert.Equal(2, ownOutputSeenByProducer.Count);
        Assert.All(ownOutputSeenByProducer, Assert.Null);
    }

    private static readonly string[] SelfReadExpectedLines =
    [
        "Producer = 1",
        "Producer = 12",
        "Producer = 123"
    ];


    public enum OutputAccessor
    {
        CSharpDelegate,
        JavaScript,
        CSharpGetResult
    }

    /// <summary>
    /// SetVariable (Counter = Counter + 1) -> Producer (returns Counter) -> WriteLine (reads the output of Producer) -> FlowDecision (Counter &lt; 3) -> back to SetVariable.
    /// Every activity is a direct child of the same flowchart, so every Producer record has the same container.
    /// </summary>
    private class LoopingProducerWorkflow(OutputAccessor accessor) : WorkflowBase
    {
        protected override void Build(IWorkflowBuilder builder)
        {
            var counter = builder.WithVariable<int>("Counter", 0);
            var increment = new SetVariable<int>(counter, context => counter.Get(context) + 1);
            var producer = new Inline<int>(context => counter.Get(context)) { Name = "Producer" };
            var writeLine = accessor == OutputAccessor.CSharpDelegate
                ? new WriteLine(new Input<string>(context => $"Producer = {context.GetOutput("Producer", null)}, Counter = {counter.Get(context)}"))
                : new WriteLine(JavaScriptExpression.Create("`Producer = ${getOutputFrom('Producer')}, Counter = ${getCounter()}`"));
            var decision = new FlowDecision(context => counter.Get(context) < 3);

            builder.Root = new Flowchart
            {
                Start = increment,
                Activities = { increment, producer, writeLine, decision },
                Connections =
                {
                    new(increment, producer),
                    new(producer, writeLine),
                    new(writeLine, decision),
                    new(new(decision, "True"), new Endpoint(increment))
                }
            };
        }
    }

    /// <summary>
    /// SetVariable (Counter = Counter + 1) -> Producer (its result is ten times its own previous output plus Counter) -> WriteLine (reads the output of Producer) -> FlowDecision (Counter &lt; 3) -> back to SetVariable.
    /// The Producer reads its own output while evaluating, i.e. before its current execution has recorded anything, so it must see its previous execution's output (https://github.com/elsa-workflows/elsa-core/issues/9482).
    /// </summary>
    private class SelfReadingProducerWorkflow(OutputAccessor accessor) : WorkflowBase
    {
        protected override void Build(IWorkflowBuilder builder)
        {
            var counter = builder.WithVariable<int>("Counter", 0);
            var increment = new SetVariable<int>(counter, context => counter.Get(context) + 1);
            IActivity producer = accessor == OutputAccessor.JavaScript
                ? new SelfEchoActivity
                {
                    Name = "Producer",
                    Value = new Input<string>(JavaScriptExpression.Create("`${(getOutputFrom('Producer') ?? 0) * 10 + getCounter()}`"))
                }
                : new Inline<int>(context => SelfRead(context) * 10 + counter.Get(context)) { Name = "Producer" };
            var writeLine = new WriteLine(JavaScriptExpression.Create("`Producer = ${getOutputFrom('Producer')}`"));
            var decision = new FlowDecision(context => counter.Get(context) < 3);

            builder.Root = new Flowchart
            {
                Start = increment,
                Activities = { increment, producer, writeLine, decision },
                Connections =
                {
                    new(increment, producer),
                    new(producer, writeLine),
                    new(writeLine, decision),
                    new(new(decision, "True"), new Endpoint(increment))
                }
            };
        }

        private int SelfRead(ActivityExecutionContext context)
        {
            var previous = accessor == OutputAccessor.CSharpGetResult
                ? context.GetResult(context.Activity)
                : context.ExpressionExecutionContext.GetOutput("Producer", null);

            return previous is int value ? value : 0;
        }
    }

    /// <summary>
    /// ForEach over [1, 2] with a Sequence body containing a Producer that reads its own Result (code-first) before it produces one.
    /// Every iteration runs the Producer in a new Sequence, so no iteration has a previous output in scope.
    /// </summary>
    private class LoopBodySelfReadWorkflow(List<object?> ownOutputSeenByProducer) : WorkflowBase
    {
        protected override void Build(IWorkflowBuilder builder)
        {
            var producer = new Inline<int>(context =>
            {
                ownOutputSeenByProducer.Add(context.GetResult(context.Activity));
                return 1;
            });

            builder.Root = new ForEach<int>([1, 2]) { Body = new Sequence { Activities = { producer } } };
        }
    }

    /// <summary>
    /// An activity whose result echoes its input, so that a JavaScript expression can read the activity's own output from within the activity.
    /// </summary>
    private class SelfEchoActivity : CodeActivity<string>
    {
        public Input<string> Value { get; set; } = new(string.Empty);

        protected override ValueTask ExecuteAsync(ActivityExecutionContext context)
        {
            context.Set(Result, Value.Get(context));
            return ValueTask.CompletedTask;
        }
    }
}
