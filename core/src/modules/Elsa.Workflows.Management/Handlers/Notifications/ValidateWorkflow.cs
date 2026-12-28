using Elsa.Mediator.Contracts;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management.Activities.WorkflowDefinitionActivity;
using Elsa.Workflows.Management.Models;
using Elsa.Workflows.Management.Notifications;
using Elsa.Workflows.Models;
using WorkflowDefinitionActivityType = Elsa.Workflows.Management.Activities.WorkflowDefinitionActivity.WorkflowDefinitionActivity;

namespace Elsa.Workflows.Management.Handlers.Notifications;

public class ValidateWorkflow : INotificationHandler<WorkflowDefinitionValidating>
{
    internal const string InputOutputNameCollisionCode = "InputOutputNameCollision";
    internal const string InputTakesPublishedOutputPropertyCode = "InputTakesPublishedOutputProperty";
    internal const string OutputTakesPublishedOutputPropertyCode = "OutputTakesPublishedOutputProperty";

    public Task HandleAsync(WorkflowDefinitionValidating notification, CancellationToken cancellationToken)
    {
        var workflow = notification.Workflow;
        var inputs = workflow.Inputs;
        var outputs = workflow.Outputs;
        
        ValidateUniqueNames(inputs, "inputs", notification.ValidationErrors);
        ValidateUniqueNames(outputs, "outputs", notification.ValidationErrors);
        ValidateDistinctInputOutputNames(workflow, notification.ValidationErrors);
        
        return Task.CompletedTask;
    }
    
    private void ValidateUniqueNames(IEnumerable<ArgumentDefinition> variables, string variableType, ICollection<WorkflowValidationError> validationErrors)
    {
        var duplicateNames = variables.GroupBy(x => x.Name).Where(x => x.Count() > 1).Select(x => x.Key).ToList();
        if (duplicateNames.Any())
        {
            var message = $"The following {variableType} are defined more than once: {string.Join(", ", duplicateNames)}";
            validationErrors.Add(new(message));
        }
    }

    // A workflow that is usable as an activity exposes its inputs and outputs as synthetic properties.
    // Input and output names that serialize to the same JSON property name collide, including names that
    // differ only by case. Reject a shared name at publish time instead of failing later in a consumer.
    private void ValidateDistinctInputOutputNames(Workflow workflow, ICollection<WorkflowValidationError> validationErrors)
    {
        if (workflow.Options.UsableAsActivity != true)
            return;

        var collidingNames = PropertyNameHelper.GetCollidingInputOutputNames(
            typeof(WorkflowDefinitionActivityType),
            workflow.Inputs.Select(x => x.Name),
            workflow.Outputs.Select(x => x.Name));

        if (collidingNames.Any())
        {
            var message = $"The following names are used by both an input and an output: {string.Join(", ", collidingNames)}. Rename the input or the output so that each name is unique.";
            validationErrors.Add(new(message) { Code = InputOutputNameCollisionCode });
        }
    }
}
