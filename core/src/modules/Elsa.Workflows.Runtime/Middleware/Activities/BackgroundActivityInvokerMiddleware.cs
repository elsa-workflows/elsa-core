using System.Text.Json;
using Elsa.Expressions.Helpers;
using Elsa.Extensions;
using Elsa.Mediator.Contracts;
using Elsa.Workflows.Attributes;
using Elsa.Workflows.CommitStates;
using Elsa.Workflows.Exceptions;
using Elsa.Workflows.Helpers;
using Elsa.Workflows.Middleware.Activities;
using Elsa.Workflows.Models;
using Elsa.Workflows.Options;
using Elsa.Workflows.Pipelines.ActivityExecution;
using Elsa.Workflows.Runtime.Notifications;
using Elsa.Workflows.Runtime.Stimuli;
using Elsa.Workflows.State;
using JetBrains.Annotations;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Runtime.Middleware.Activities;

/// <summary>
/// Collects the current activity for scheduling for execution from a background job if the activity is of kind <see cref="ActivityKind.Job"/> or <see cref="Task"/>.
/// </summary>
[UsedImplicitly]
public class BackgroundActivityInvokerMiddleware(
    ActivityMiddlewareDelegate next,
    ILogger<BackgroundActivityInvokerMiddleware> logger,
    IIdentityGenerator identityGenerator,
    IBackgroundActivityScheduler backgroundActivityScheduler,
    ICommitStrategyRegistry commitStrategyRegistry,
    IMediator mediator,
    IOptions<CommitStateOptions> commitStateOptions)
    : DefaultActivityInvokerMiddleware(next, commitStrategyRegistry, commitStateOptions, logger)
{
    internal static string GetBackgroundActivityOutputKey(string activityNodeId) => $"__BackgroundActivityOutput:{activityNodeId}";
    internal static string GetBackgroundActivityOutcomesKey(string activityNodeId) => $"__BackgroundActivityOutcomes:{activityNodeId}";
    internal static string GetBackgroundActivityCompletedKey(string activityNodeId) => $"__BackgroundActivityCompleted:{activityNodeId}";
    internal static string GetBackgroundActivityJournalDataKey(string activityNodeId) => $"__BackgroundActivityJournalData:{activityNodeId}";
    internal static string GetBackgroundActivityScheduledActivitiesKey(string activityNodeId) => $"__BackgroundActivityScheduledActivities:{activityNodeId}";
    internal static string GetBackgroundActivityBookmarksKey(string activityNodeId) => $"__BackgroundActivityBookmarks:{activityNodeId}";
    internal static string GetBackgroundActivityPropertiesKey(string activityNodeId) => $"__BackgroundActivityProperties:{activityNodeId}";
    internal static string GetBackgroundActivityFaultKey(string activityNodeId) => $"__BackgroundActivityFault:{activityNodeId}";
    internal const string BackgroundActivityBookmarkName = "BackgroundActivity";

    /// <inheritdoc />
    protected override async ValueTask ExecuteActivityAsync(ActivityExecutionContext context)
    {
        var shouldRunInBackground = GetShouldRunInBackground(context);

        if (shouldRunInBackground)
            await ScheduleBackgroundActivityAsync(context);
        else
        {
            // This part is either executed from the background or in the foreground when the activity is resumed.
            var isResuming = !GetIsBackgroundExecution(context) && context.ActivityDescriptor.Kind is ActivityKind.Task or ActivityKind.Job;

            // Check before executing, so the activity never runs again in the foreground after it faulted in the background.
            if (isResuming)
            {
                RethrowBackgroundFaultIfAny(context);
            }

            await base.ExecuteActivityAsync(context);

            if (isResuming)
            {
                CaptureOutputIfAny(context);
                CaptureJournalData(context);
                CaptureBookmarkData(context);
                CapturePropertiesIfAny(context);
                await CompleteBackgroundActivityOutcomesAsync(context);
                await CompleteBackgroundActivityAsync(context);
                await CompleteBackgroundActivityScheduledActivitiesAsync(context);
                await mediator.SendAsync(new BackgroundActivityExecutionCompleted(context), context.CancellationToken);
            }
        }
    }

    /// <summary>
    /// Schedules the current activity for execution in the background.
    /// </summary>
    private async Task ScheduleBackgroundActivityAsync(ActivityExecutionContext context)
    {
        var cancellationToken = context.CancellationToken;
        var workflowInstanceId = context.WorkflowExecutionContext.Id;
        var activityNodeId = context.NodeId;
        var bookmarkId = identityGenerator.GenerateId();
        var scheduledBackgroundActivity = new ScheduledBackgroundActivity(workflowInstanceId, activityNodeId, bookmarkId);
        var jobId = await backgroundActivityScheduler.CreateAsync(scheduledBackgroundActivity, cancellationToken);
        var stimulus = new BackgroundActivityStimulus
        {
            JobId = jobId
        };
        var bookmarkOptions = new CreateBookmarkArgs
        {
            BookmarkId = bookmarkId,
            BookmarkName = BackgroundActivityBookmarkName,
            Stimulus = stimulus,
            AutoComplete = false
        };
        context.CreateBookmark(bookmarkOptions);

        context.DeferTask(async () =>
        {
            await backgroundActivityScheduler.ScheduleAsync(jobId, cancellationToken);
        });
    }

    /// <summary>
    /// Determines whether the current activity should be executed in the background.
    /// </summary>
    private static bool GetShouldRunInBackground(ActivityExecutionContext context)
    {
        var activity = context.Activity;
        var activityDescriptor = context.ActivityDescriptor;
        var kind = activityDescriptor.Kind;

        return !GetIsBackgroundExecution(context)
               && context.WorkflowExecutionContext.ExecuteDelegate == null
               && (kind is ActivityKind.Job || GetTaskRunAsynchronously(context));
    }

    private static bool GetTaskRunAsynchronously(ActivityExecutionContext context)
    {
        var activity = context.Activity;
        var activityDescriptor = context.ActivityDescriptor;
        var kind = activityDescriptor.Kind;

        if (kind is not ActivityKind.Task)
            return false;
        
        var runAsynchronously = activity.GetRunAsynchronously();
        return runAsynchronously ?? activityDescriptor.RunAsynchronously;
    }

    private static bool GetIsBackgroundExecution(ActivityExecutionContext context) => context.TransientProperties.ContainsKey(BackgroundActivityExecutionContextExtensions.IsBackgroundExecution);

    /// <summary>
    /// If the activity threw while it ran in the background, rethrows the exception in the workflow so that the exception
    /// handling middleware faults the activity, offers the fault to its ancestors and applies the incident strategy.
    /// </summary>
    private void RethrowBackgroundFaultIfAny(ActivityExecutionContext context)
    {
        var workflowExecutionContext = context.WorkflowExecutionContext;
        var faultKey = GetBackgroundActivityFaultKey(context.NodeId);

        if (!workflowExecutionContext.Properties.Remove(faultKey, out var storedFault) || storedFault is not string faultJson)
        {
            return;
        }

        var faultState = context.GetRequiredService<IPayloadSerializer>().Deserialize<ExceptionState>(faultJson);

        // Apply what the activity wrote before it threw, as a foreground fault would leave it.
        CaptureOutputIfAny(context);
        CaptureJournalData(context);
        CapturePropertiesIfAny(context);

        // The exception skips the bookkeeping that DefaultActivityInvokerMiddleware does after a successful execution, so do it here.
        workflowExecutionContext.ExecuteDelegate = null;

        if (workflowExecutionContext.ResumedBookmarkContext?.Bookmark is { AutoBurn: true } resumedBookmark)
        {
            workflowExecutionContext.Bookmarks.Remove(resumedBookmark);
        }

        throw ReconstructExceptionIfAny(faultState) ?? new BackgroundActivityException(faultState);
    }

    /// <summary>
    /// Rebuilds the original exception from its captured state when its identity-carrying properties were preserved, so
    /// that fault handlers that inspect the exception type see the same type as they would for a foreground fault
    /// (#9256). Returns null when the state cannot be reconstructed; the caller then raises the background wrapper.
    /// </summary>
    private static Exception? ReconstructExceptionIfAny(ExceptionState faultState)
    {
        if (faultState.Type != typeof(FaultException)
            || faultState.Metadata is not { } metadata
            || !metadata.TryGetValue(nameof(FaultException.Code), out var code)
            || !metadata.TryGetValue(nameof(FaultException.Category), out var category)
            || !metadata.TryGetValue(nameof(FaultException.Type), out var type))
        {
            return null;
        }

        return new ReconstructedFaultException(faultState, code, category, type, faultState.Message);
    }

    /// <summary>
    /// If the input contains captured output from the background activity invoker, apply that to the execution context.
    /// </summary>
    private static void CaptureOutputIfAny(ActivityExecutionContext context)
    {
        var activity = context.Activity;
        var inputKey = GetBackgroundActivityOutputKey(activity.NodeId);
        var capturedOutput = context.WorkflowExecutionContext.GetProperty<IDictionary<string, object>>(inputKey);

        context.WorkflowExecutionContext.Properties.Remove(inputKey);

        if (capturedOutput == null)
            return;

        foreach (var outputEntry in capturedOutput)
        {
            var outputDescriptor = context.ActivityDescriptor.Outputs.FirstOrDefault(x => x.Name == outputEntry.Key);

            if (outputDescriptor == null)
                continue;

            if (outputDescriptor.IsDictionaryWithValueOfOutput)
            {
                CaptureDictionaryOutput(context, outputDescriptor, outputEntry.Value);
                continue;
            }

            var output = (Output?)outputDescriptor.ValueGetter(activity);
            context.Set(output, outputEntry.Value, outputDescriptor.Name);
        }
    }

    /// <summary>
    /// Applies the captured entries of a dictionary output to the outputs with the same keys, recording each under its composite name.
    /// </summary>
    private static void CaptureDictionaryOutput(ActivityExecutionContext context, OutputDescriptor outputDescriptor, object? capturedValue)
    {
        var outputs = InputOutputCollections.ReadDictionary<Output>(outputDescriptor.ValueGetter(context.Activity));

        // A non-serializable output is captured as a placeholder string, so it has no entries to restore.
        if (outputs == null || outputDescriptor.IsSerializable == false)
        {
            return;
        }

        var capturedEntries = capturedValue.ConvertTo<Dictionary<string, object?>>();

        if (capturedEntries == null)
        {
            return;
        }

        foreach (var (key, value) in capturedEntries)
        {
            if (outputs.TryGetValue(key, out var output) && output != null)
            {
                context.Set(output, value, DictionaryEntryNames.GetOutputName(outputDescriptor.Name, key));
            }
        }
    }

    private void CaptureJournalData(ActivityExecutionContext context)
    {
        var activity = context.Activity;
        var journalDataKey = GetBackgroundActivityJournalDataKey(activity.NodeId);
        var journalData = context.WorkflowExecutionContext.GetProperty<IDictionary<string, object>>(journalDataKey);

        context.WorkflowExecutionContext.Properties.Remove(journalDataKey);

        if (journalData == null)
            return;

        foreach (var journalEntry in journalData)
            context.JournalData[journalEntry.Key] = journalEntry.Value;
    }

    private void CaptureBookmarkData(ActivityExecutionContext context)
    {
        var activity = context.Activity;
        var bookmarksKey = GetBackgroundActivityBookmarksKey(activity.NodeId);
        context.WorkflowExecutionContext.Properties.TryGetValue(bookmarksKey, out var storedBookmarks);
        var bookmarks = ReadBackgroundBookmarks(storedBookmarks, context.GetRequiredService<IPayloadSerializer>());
        if (bookmarks != null)
        {
            context.AddBookmarks(bookmarks);
        }

        context.WorkflowExecutionContext.Properties.Remove(bookmarksKey);
    }

    /// <summary>
    /// Reads the bookmarks a background activity stored in the workflow properties. They are stored as JSON text written
    /// by <see cref="IPayloadSerializer"/>, which keeps each bookmark payload's type. Workflows saved before #8804 hold
    /// the bookmarks as a collection instead, which reads back as a property bag after a persisted round-trip.
    /// </summary>
    internal static ICollection<Bookmark>? ReadBackgroundBookmarks(object? storedBookmarks, IPayloadSerializer payloadSerializer)
    {
        if (storedBookmarks is null or ICollection<Bookmark>)
        {
            return (ICollection<Bookmark>?)storedBookmarks;
        }

        using var document = storedBookmarks is string json ? JsonDocument.Parse(json) : null;
        var element = document?.RootElement ?? payloadSerializer.SerializeToElement(storedBookmarks); // Pre-#8804 shape: a property bag.

        // A list written as an object is wrapped as {"_items": [...], "_type": ...}. A pre-#8804 property bag holds that
        // wrapper itself, so serializing it again adds a second layer.
        while (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("_items", out var items))
        {
            element = items;
        }

        return payloadSerializer.Deserialize<List<Bookmark>>(element);
    }

    private void CapturePropertiesIfAny(ActivityExecutionContext context)
    {
        var activity = context.Activity;
        var propertiesKey = GetBackgroundActivityPropertiesKey(activity.NodeId);
        var capturedProperties = context.WorkflowExecutionContext.GetProperty<IDictionary<string, object>>(propertiesKey);

        context.WorkflowExecutionContext.Properties.Remove(propertiesKey);

        if (capturedProperties == null)
            return;

        foreach (var property in capturedProperties)
            context.Properties[property.Key] = property.Value;
    }

    private async Task CompleteBackgroundActivityOutcomesAsync(ActivityExecutionContext context)
    {
        var outcomesKey = GetBackgroundActivityOutcomesKey(context.NodeId);
        var outcomes = context.WorkflowExecutionContext.GetProperty<ICollection<string>>(outcomesKey);

        if (outcomes != null)
        {
            await context.CompleteActivityWithOutcomesAsync(outcomes.ToArray());
        }

        // Remove the outcomes from the workflow execution context.
        context.WorkflowExecutionContext.Properties.Remove(outcomesKey);
    }

    private async Task CompleteBackgroundActivityAsync(ActivityExecutionContext context)
    {
        var completedKey = GetBackgroundActivityCompletedKey(context.NodeId);
        var completed = context.WorkflowExecutionContext.GetProperty<bool?>(completedKey);

        if (completed is true)
        {
            await context.CompleteActivityAsync();
        }

        // Remove the outcomes from the workflow execution context.
        context.WorkflowExecutionContext.Properties.Remove(completedKey);
    }

    private async Task CompleteBackgroundActivityScheduledActivitiesAsync(ActivityExecutionContext context)
    {
        var scheduledActivitiesKey = GetBackgroundActivityScheduledActivitiesKey(context.NodeId);
        var scheduledActivitiesJson = context.WorkflowExecutionContext.GetProperty<string>(scheduledActivitiesKey);
        var scheduledActivities = scheduledActivitiesJson != null ? JsonSerializer.Deserialize<ICollection<ScheduledActivity>>(scheduledActivitiesJson) : null;

        if (scheduledActivities != null)
        {
            foreach (var scheduledActivity in scheduledActivities)
            {
                var activityNode = scheduledActivity.ActivityNodeId != null ? context.WorkflowExecutionContext.FindActivityByNodeId(scheduledActivity.ActivityNodeId) : null;
                var owner = scheduledActivity.OwnerActivityInstanceId != null ? context.WorkflowExecutionContext.ActivityExecutionContexts.FirstOrDefault(x => x.Id == scheduledActivity.OwnerActivityInstanceId) : null;
                var options = scheduledActivity.Options != null
                    ? new ScheduleWorkOptions
                    {
                        ExistingActivityExecutionContext = scheduledActivity.Options.ExistingActivityInstanceId != null ? context.WorkflowExecutionContext.ActivityExecutionContexts.FirstOrDefault(x => x.Id == scheduledActivity.Options.ExistingActivityInstanceId) : null,
                        Variables = scheduledActivity.Options?.Variables,
                        CompletionCallback = !string.IsNullOrEmpty(scheduledActivity.Options?.CompletionCallback) && owner != null ? owner.Activity.GetActivityCompletionCallback(scheduledActivity.Options.CompletionCallback) : null,
                        PreventDuplicateScheduling = scheduledActivity.Options?.PreventDuplicateScheduling ?? false,
                        Input = scheduledActivity.Options?.Input,
                        Tag = scheduledActivity.Options?.Tag
                    }
                    : null;
                await context.ScheduleActivityAsync(activityNode, owner, options);
            }
        }

        // Remove the scheduled activities from the workflow execution context.
        context.WorkflowExecutionContext.Properties.Remove(scheduledActivitiesKey);
    }
}