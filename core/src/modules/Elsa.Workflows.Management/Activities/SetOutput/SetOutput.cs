using System.Runtime.CompilerServices;
using Elsa.Extensions;
using Elsa.Workflows.Attributes;
using Elsa.Workflows.UIHints;
using Elsa.Workflows.Models;
using JetBrains.Annotations;
using WorkflowDefinitionActivityType = Elsa.Workflows.Management.Activities.WorkflowDefinitionActivity.WorkflowDefinitionActivity;

namespace Elsa.Workflows.Management.Activities.SetOutput;

/// <summary>
/// Assigns a given value to a workflow definition's output.
/// </summary>
[Activity("Elsa", "Composition", "Assigns a given value to a the container's output.", Kind = ActivityKind.Action)]
[PublicAPI]
public class SetOutput : CodeActivity
{
    /// <inheritdoc />
    public SetOutput([CallerFilePath] string? source = null, [CallerLineNumber] int? line = null) : base(source, line)
    {
    }

    /// <summary>
    /// The name of the output to assign.
    /// </summary>
    [Input(
        DisplayName = "Output",
        Description = "The output to assign.",
        UIHint = InputUIHints.OutputPicker
    )]
    public Input<string> OutputName { get; set; } = null!;

    /// <summary>
    /// The value to assign to the output.
    /// </summary>
    [Input(Description = "The value to assign.")]
    public Input<object?> OutputValue { get; set; } = null!;

    /// <inheritdoc />
    protected override void Execute(ActivityExecutionContext context)
    {
        var outputName = OutputName.Get(context);
        var outputValue = OutputValue.GetOrDefault(context);
        var ancestorContext = context.ParentActivityExecutionContext?.GetAncestors().FirstOrDefault(x => FindOutputDescriptor(x, outputName) != null);

        if (ancestorContext != null)
            SetAncestorActivityOutput(context, ancestorContext, outputValue);
        else
            context.WorkflowExecutionContext.Output[outputName] = outputValue!;
    }

    private void SetAncestorActivityOutput(ActivityExecutionContext context, ActivityExecutionContext ancestorContext, object? outputValue)
    {
        var ancestorActivity = ancestorContext.Activity;
        var outputName = OutputName.Get(context);
        var ancestorOutputDescriptor = FindOutputDescriptor(ancestorContext, outputName);

        if (ancestorOutputDescriptor == null)
            return;
        
        var ancestorOutput = (Output)ancestorOutputDescriptor.ValueGetter(ancestorActivity)!;
        ancestorContext.Set(ancestorOutput, outputValue, ancestorOutputDescriptor.Name);

        // If the ancestor activity is the root workflow, we need to update the workflow execution context's output collection as well.
        if (ancestorContext.ParentActivityExecutionContext == null)
            context.WorkflowExecutionContext.Output[outputName] = outputValue!;
        else
        {
            // If this activity executes in a composite activity, we need to update the composite activity's output variable as well.
            var variable = context.ExpressionExecutionContext.GetVariable(outputName);

            if (variable != null)
                context.Set(variable, outputValue);

            // Also set the output on the composite activity's output property.
            var compositeActivityContext = ancestorContext;
            var compositeActivity = compositeActivityContext.Activity;
            var compositeOutputDescriptor = FindOutputDescriptor(compositeActivityContext, outputName);
            var compositeOutput = (Output?)compositeOutputDescriptor?.ValueGetter(compositeActivity);
                
            if(compositeOutput != null)
                ancestorContext.ParentActivityExecutionContext.Set(compositeOutput, outputValue);
        }
    }

    // A workflow-as-activity exposes an output under a disambiguated property name when it shares its name with an input.
    // For a workflow-as-activity, resolve the declared output name first; another output's descriptor may claim the
    // same descriptor name after reserved-property prefixing (for example declared outputs "Name" and "_Name").
    private static OutputDescriptor? FindOutputDescriptor(ActivityExecutionContext context, string outputName) =>
        FindOutputDescriptor(context.ActivityDescriptor, context.Activity, outputName);

    internal static OutputDescriptor? FindOutputDescriptor(ActivityDescriptor activityDescriptor, IActivity activity, string outputName)
    {
        if (activity is WorkflowDefinitionActivityType workflowDefinitionActivity)
        {
            var declared = workflowDefinitionActivity.FindOutputDescriptor(activityDescriptor, outputName);
            if (declared != null)
                return declared;
        }

        return activityDescriptor.Outputs.FirstOrDefault(x => x.Name == outputName);
    }
}
