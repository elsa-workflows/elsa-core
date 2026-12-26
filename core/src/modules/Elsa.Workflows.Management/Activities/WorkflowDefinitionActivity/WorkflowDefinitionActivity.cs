using System.ComponentModel;
using Elsa.Common.Models;
using Elsa.Extensions;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Memory;
using Elsa.Workflows.Models;
using Elsa.Workflows.Signals;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Management.Activities.WorkflowDefinitionActivity;

/// <summary>
/// Loads and executes an <see cref="WorkflowDefinition"/>.
/// </summary>
[Browsable(false)]
public class WorkflowDefinitionActivity : Composite, IInitializable
{
    private Dictionary<string, string> _outputDefinitionNames = new();
    private bool IsInitialized => Root.Id != null!;

    /// <summary>
    /// The definition ID of the workflow to schedule for execution.
    /// </summary>
    public string WorkflowDefinitionId { get; set; } = default!;

    /// <summary>
    /// The specific version ID of the workflow to schedule for execution. If not set, the <see cref="Version"/> number will be considered.
    /// </summary>
    public string? WorkflowDefinitionVersionId { get; set; }

    /// <summary>
    /// The latest published version number set by the provider. Tooling uses this to let the user know that a newer version is available.
    /// </summary>
    public int LatestAvailablePublishedVersion { get; set; }

    /// <summary>
    /// The latest published version ID set by the provider. Tooling uses this to let the user know that a newer version is available.
    /// </summary>
    public string? LatestAvailablePublishedVersionId { get; set; }

    async ValueTask IInitializable.InitializeAsync(InitializationContext context)
    {
        // This is not just for efficiency but also a necessity to avoid potential race conditions.
        // Such conditions can occur when multiple threads are simultaneously creating consuming workflows,
        // especially when cached workflows are being updated during the graph construction process.
        if (IsInitialized)
            return;

        var serviceProvider = context.ServiceProvider;
        var cancellationToken = context.CancellationToken;

        // Find the workflow definition and not the graph; the graph must be computed at runtime, since NodeIds will vary across graphs.
        var workflowDefinition = await GetWorkflowDefinitionAsync(serviceProvider, cancellationToken);

        if (workflowDefinition == null)
            throw new Exception($"Could not find workflow definition with ID {WorkflowDefinitionId}.");

        var activityDescriptor = await FindActivityDescriptorAsync(serviceProvider);

        if (activityDescriptor == null)
        {
            var logger = serviceProvider.GetRequiredService<ILogger<WorkflowDefinitionActivity>>();
            logger.LogWarning("Could not find activity descriptor for activity type {ActivityType}", Type);
        }
        else
        {
            _outputDefinitionNames = CreateOutputDefinitionNameMap(workflowDefinition, activityDescriptor);

            // Declare input and output variables.
            DeclareInputAsVariables(activityDescriptor, (_, variable) => Variables.Declare(variable));
            DeclareOutputAsVariables(activityDescriptor, (_, variable) => Variables.Declare(variable));
        }

        var workflowDefinitionService = serviceProvider.GetRequiredService<IWorkflowDefinitionService>();
        var workflowGraph = await workflowDefinitionService.MaterializeWorkflowAsync(workflowDefinition, cancellationToken);

        // Set the root activity.
        Root = workflowGraph.Workflow;
    }

    /// <inheritdoc />
    protected override async ValueTask ExecuteAsync(ActivityExecutionContext context)
    {
        await CopyInputOutputToVariablesAsync(context);
        await context.ScheduleActivityAsync(Root, OnChildCompletedAsync);
    }

    private async ValueTask OnChildCompletedAsync(ActivityCompletedContext context)
    {
        var activityExecutionContext = context.TargetContext;

        // Do we have a "complete composite" signal that triggered the completion?
        var completeCompositeSignal = context.WorkflowExecutionContext.TransientProperties.TryGetValue(nameof(CompleteCompositeSignal), out var signal) ? (CompleteCompositeSignal)signal : default;

        // If we do, make sure to remove it from the transient properties.
        if (completeCompositeSignal != null)
        {
            var logger = context.GetRequiredService<ILogger<WorkflowDefinitionActivity>>();
            logger.LogDebug("Received a complete composite signal and removing it from the transient properties");
            context.WorkflowExecutionContext.TransientProperties.Remove(nameof(CompleteCompositeSignal));
        }

        // Copy any collected outputs into the synthetic properties.
        foreach (var outputDescriptor in activityExecutionContext.ActivityDescriptor.Outputs)
        {
            var output = (Output?)outputDescriptor.ValueGetter(activityExecutionContext.Activity);
            // If direct output mapping is used, we can read the output value directly from the memory.
            var value = activityExecutionContext.Get(output) ?? activityExecutionContext.Get(GetOutputDefinitionName(outputDescriptor.Name));

            // Make sure to select a parent scope to avoid naming collisions between outputs defined on the current scope and outputs defined on parent scopes.
            var parentActivityExecutionContext = activityExecutionContext.ParentActivityExecutionContext?.GetAncestors()
                .Any(x => HasOutputDefinition(x, GetOutputDefinitionName(outputDescriptor.Name))) == true
                ? activityExecutionContext.ParentActivityExecutionContext ?? activityExecutionContext
                : activityExecutionContext;

            parentActivityExecutionContext.Set(output, value, outputDescriptor.Name);
        }

        // Complete this activity with the signal value.
        await activityExecutionContext.CompleteActivityAsync(completeCompositeSignal?.Value);
    }

    private async Task CopyInputOutputToVariablesAsync(ActivityExecutionContext context)
    {
        var serviceProvider = context.GetRequiredService<IServiceProvider>();
        var activityDescriptor = await FindActivityDescriptorAsync(serviceProvider);

        if (activityDescriptor == null)
        {
            var logger = serviceProvider.GetRequiredService<ILogger<WorkflowDefinitionActivity>>();
            logger.LogWarning("Could not find activity descriptor for activity type {ActivityType}", Type);
            return;
        }

        DeclareInputAsVariables(activityDescriptor, (descriptor, variable) =>
        {
            var inputName = descriptor.Name;
            var input = SyntheticProperties.TryGetValue(inputName, out var inputValue) ? (Input?)inputValue : default;
            var evaluatedExpression = input != null ? context.Get(input.MemoryBlockReference()) : default;

            context.ExpressionExecutionContext.Memory.Declare(variable);
            variable.Set(context, evaluatedExpression);
        });

        DeclareOutputAsVariables(activityDescriptor, (_, variable) => context.ExpressionExecutionContext.Memory.Declare(variable));
    }

    private void DeclareInputAsVariables(ActivityDescriptor activityDescriptor, Action<InputDescriptor, Variable> configureVariable)
    {
        foreach (var inputDescriptor in activityDescriptor.Inputs)
        {
            var inputName = inputDescriptor.Name;
            var unsafeInputName = PropertyNameHelper.GetUnsafePropertyName(typeof(WorkflowDefinitionActivity), inputName);
            var variableType = typeof(Variable<>).MakeGenericType(inputDescriptor.Type);
            var variable = (Variable)Activator.CreateInstance(variableType)!;

            variable.Id = unsafeInputName;
            variable.Name = unsafeInputName;
            variable.StorageDriverType = inputDescriptor.StorageDriverType;

            configureVariable(inputDescriptor, variable);
        }
    }

    private void DeclareOutputAsVariables(ActivityDescriptor activityDescriptor, Action<OutputDescriptor, Variable> configureVariable)
    {
        foreach (var outputDescriptor in activityDescriptor.Outputs)
        {
            var outputName = outputDescriptor.Name;
            var unsafeOutputName = GetOutputDefinitionName(outputName);

            var variable = new Variable
            {
                Id = unsafeOutputName,
                Name = unsafeOutputName
            };

            configureVariable(outputDescriptor, variable);
        }
    }

    /// <summary>
    /// Returns the descriptor of the output declared by the workflow definition with the specified name.
    /// </summary>
    internal OutputDescriptor? FindOutputDescriptor(ActivityDescriptor activityDescriptor, string outputDefinitionName) =>
        activityDescriptor.Outputs.FirstOrDefault(x => GetOutputDefinitionName(x.Name) == outputDefinitionName);

    /// <summary>
    /// Returns the name declared by the workflow definition for the specified synthetic output property name.
    /// An output that shares its name with an input is exposed under a disambiguated property name, but its variable
    /// and definition name remain the declared one.
    /// </summary>
    internal string GetOutputDefinitionName(string outputPropertyName) =>
        _outputDefinitionNames.TryGetValue(outputPropertyName, out var outputDefinitionName)
            ? outputDefinitionName
            : PropertyNameHelper.GetUnsafePropertyName(typeof(WorkflowDefinitionActivity), outputPropertyName);

    private static bool HasOutputDefinition(ActivityExecutionContext context, string outputDefinitionName)
    {
        var activityDescriptor = context.ActivityDescriptor;
        return context.Activity is WorkflowDefinitionActivity workflowDefinitionActivity
            ? workflowDefinitionActivity.FindOutputDescriptor(activityDescriptor, outputDefinitionName) != null
            : activityDescriptor.Outputs.Any(x => x.Name == outputDefinitionName);
    }

    private static Dictionary<string, string> CreateOutputDefinitionNameMap(WorkflowDefinition workflowDefinition, ActivityDescriptor activityDescriptor)
    {
        if (workflowDefinition.Outputs.Count != activityDescriptor.Outputs.Count)
            return new();

        return workflowDefinition.Outputs
            .Zip(activityDescriptor.Outputs)
            .ToDictionary(x => x.Second.Name, x => x.First.Name);
    }

    internal async Task<WorkflowDefinition?> GetWorkflowDefinitionAsync(IServiceProvider serviceProvider, CancellationToken cancellationToken)
    {
        var workflowDefinitionService = serviceProvider.GetRequiredService<IWorkflowDefinitionService>();
        var hasVersionId = !string.IsNullOrWhiteSpace(WorkflowDefinitionVersionId);
        var filter = new WorkflowDefinitionFilter
        {
            DefinitionId = WorkflowDefinitionId
        };

        if (hasVersionId)
            filter.Id = WorkflowDefinitionVersionId;
        else
            filter.VersionOptions = VersionOptions.SpecificVersion(Version);

        var workflowDefinition = await workflowDefinitionService.FindWorkflowDefinitionAsync(filter, cancellationToken);

        // An import into another tenant gives the child a new version id, so the pinned version id can miss while the pinned version number still resolves.
        // An open draft is work in progress and must not run in place of the published version.
        if (workflowDefinition == null && hasVersionId)
        {
            var pinnedVersion = await workflowDefinitionService.FindWorkflowDefinitionAsync(new WorkflowDefinitionFilter
            {
                DefinitionId = WorkflowDefinitionId,
                VersionOptions = VersionOptions.SpecificVersion(Version)
            }, cancellationToken);

            if (pinnedVersion is { IsLatest: true, IsPublished: false })
                pinnedVersion = null;

            workflowDefinition = pinnedVersion;
        }

        return workflowDefinition
               ?? await workflowDefinitionService.FindWorkflowDefinitionAsync(new WorkflowDefinitionFilter
               {
                   DefinitionId = WorkflowDefinitionId,
                   VersionOptions = VersionOptions.Published
               }, cancellationToken)
               ?? await workflowDefinitionService.FindWorkflowDefinitionAsync(new WorkflowDefinitionFilter
               {
                   DefinitionId = WorkflowDefinitionId,
                   VersionOptions = VersionOptions.Latest
               }, cancellationToken);
    }

    private async Task<ActivityDescriptor?> FindActivityDescriptorAsync(IServiceProvider serviceProvider)
    {
        var activityRegistryLookup = serviceProvider.GetRequiredService<IActivityRegistryLookupService>();
        return await activityRegistryLookup.FindAsync(Type, Version) ?? await activityRegistryLookup.FindAsync(Type);
    }
}