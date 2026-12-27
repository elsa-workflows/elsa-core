using Elsa.Workflows.Activities;
using Elsa.Workflows.Management.Handlers.Notifications;
using Elsa.Workflows.Management.Models;
using Elsa.Workflows.Management.Notifications;
using Elsa.Workflows.Models;

namespace Elsa.Workflows.Management.UnitTests.Handlers.Notifications;

public class ValidateWorkflowTests
{
    [Fact]
    public async Task HandleAsync_WhenWorkflowAsActivityDeclaresInputAndOutputWithSameName_Then_AddsValidationError()
    {
        // Arrange
        var workflow = new Workflow { Options = new() { UsableAsActivity = true } };
        workflow.Inputs.Add(new InputDefinition { Name = "Data", Type = typeof(object) });
        workflow.Outputs.Add(new OutputDefinition { Name = "Data", Type = typeof(string) });
        var errors = new List<WorkflowValidationError>();

        // Act
        await new ValidateWorkflow().HandleAsync(new WorkflowDefinitionValidating(workflow, errors), CancellationToken.None);

        // Assert
        var error = Assert.Single(errors);
        Assert.False(error.IsWarning);
        Assert.Equal("The following names are used by both an input and an output: Data. Rename the input or the output so that each name is unique.", error.Message);
    }

    [Theory]
    [InlineData("data", "Data")]
    [InlineData("output", "Output")]
    public async Task HandleAsync_WhenInputAndOutputNamesDifferOnlyByCase_Then_AddsValidationError(string inputName, string outputName)
    {
        // Arrange
        var workflow = new Workflow { Options = new() { UsableAsActivity = true } };
        workflow.Inputs.Add(new InputDefinition { Name = inputName, Type = typeof(string) });
        workflow.Outputs.Add(new OutputDefinition { Name = outputName, Type = typeof(string) });
        var errors = new List<WorkflowValidationError>();

        // Act
        await new ValidateWorkflow().HandleAsync(new WorkflowDefinitionValidating(workflow, errors), CancellationToken.None);

        // Assert
        var error = Assert.Single(errors);
        Assert.False(error.IsWarning);
        Assert.Equal(ValidateWorkflow.InputOutputNameCollisionCode, error.Code);
        Assert.Equal($"The following names are used by both an input and an output: {outputName}. Rename the input or the output so that each name is unique.", error.Message);
    }

    [Fact]
    public async Task HandleAsync_WhenNamesDoNotCollide_Then_AddsNoValidationError()
    {
        // Arrange
        var workflow = new Workflow { Options = new() { UsableAsActivity = true } };
        workflow.Inputs.Add(new InputDefinition { Name = "Message", Type = typeof(string) });
        workflow.Outputs.Add(new OutputDefinition { Name = "Result", Type = typeof(string) });
        var errors = new List<WorkflowValidationError>();

        // Act
        await new ValidateWorkflow().HandleAsync(new WorkflowDefinitionValidating(workflow, errors), CancellationToken.None);

        // Assert
        Assert.Empty(errors);
    }

    [Fact]
    public async Task HandleAsync_WhenWorkflowIsNotUsableAsActivity_Then_DoesNotReportInputOutputCollision()
    {
        // Arrange
        var workflow = new Workflow { Options = new() { UsableAsActivity = false } };
        workflow.Inputs.Add(new InputDefinition { Name = "Data", Type = typeof(object) });
        workflow.Outputs.Add(new OutputDefinition { Name = "Data", Type = typeof(string) });
        var errors = new List<WorkflowValidationError>();

        // Act
        await new ValidateWorkflow().HandleAsync(new WorkflowDefinitionValidating(workflow, errors), CancellationToken.None);

        // Assert
        Assert.Empty(errors);
    }

    [Fact]
    public async Task HandleAsync_WhenNamesAreDuplicatedWithinInputs_Then_StillReportsDuplicateNames()
    {
        // Arrange
        var workflow = new Workflow { Options = new() { UsableAsActivity = true } };
        workflow.Inputs.Add(new InputDefinition { Name = "Data", Type = typeof(object) });
        workflow.Inputs.Add(new InputDefinition { Name = "Data", Type = typeof(object) });
        var errors = new List<WorkflowValidationError>();

        // Act
        await new ValidateWorkflow().HandleAsync(new WorkflowDefinitionValidating(workflow, errors), CancellationToken.None);

        // Assert
        var error = Assert.Single(errors);
        Assert.Equal("The following inputs are defined more than once: Data", error.Message);
    }
}
