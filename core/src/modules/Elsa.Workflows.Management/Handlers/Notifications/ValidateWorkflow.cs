using Elsa.Mediator.Contracts;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management.Models;
using Elsa.Workflows.Management.Notifications;
using Elsa.Workflows.Models;

namespace Elsa.Workflows.Management.Handlers.Notifications;

public class ValidateWorkflow : INotificationHandler<WorkflowDefinitionValidating>
{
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

    // A workflow that is usable as an activity exposes its inputs and outputs as synthetic properties of the same name.
    // Reject a shared name at publish time instead of failing later in a consumer workflow.
    private void ValidateDistinctInputOutputNames(Workflow workflow, ICollection<WorkflowValidationError> validationErrors)
    {
        if (workflow.Options.UsableAsActivity != true)
            return;

        var inputNames = workflow.Inputs.Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
        var collidingNames = workflow.Outputs.Select(x => x.Name).Where(inputNames.Contains).Distinct().ToList();

        if (collidingNames.Any())
        {
            var message = $"The following names are used by both an input and an output: {string.Join(", ", collidingNames)}. Rename the input or the output so that each name is unique.";
            validationErrors.Add(new(message));
        }
    }
}
