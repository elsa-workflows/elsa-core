using Elsa.Extensions;
using Elsa.Mediator.Contracts;
using Elsa.Workflows.Runtime;

namespace Elsa.Workflows.Runtime.Notifications;

/// <summary>
/// Signals that a queued child-workflow dispatch was accepted but activation was denied.
/// <see cref="ActivityInstanceId"/> names the waiting activity when the dispatch recorded one, and is absent for a
/// dispatch from before that id was stored.
/// </summary>
internal sealed record DispatchWorkflowActivationDenied(
    string ParentWorkflowInstanceId,
    string WorkflowInstanceId,
    string ActivityTypeName,
    string StimulusHash,
    string? ActivityInstanceId = null,
    string? BookmarkId = null) : INotification;

/// <summary>
/// Carries an internal bookmark-resume route through queued definition dispatch without persisting it on a child instance.
/// </summary>
internal static class DispatchWorkflowActivationDeniedRoute
{
    private const string ActivityTypeNameKey = "__elsa.internal.dispatch-activation-denied.activity-type-name";
    private const string StimulusHashKey = "__elsa.internal.dispatch-activation-denied.stimulus-hash";

    public static void Add(IDictionary<string, object> properties, string activityTypeName, string stimulusHash)
    {
        properties[ActivityTypeNameKey] = activityTypeName;
        properties[StimulusHashKey] = stimulusHash;
    }

    public static bool IsForActivityType(IDictionary<string, object>? properties, string activityTypeName) =>
        properties is not null
        && properties.TryGetValue(ActivityTypeNameKey, out var value)
        && value is string recorded
        && recorded == activityTypeName;

    public static IDictionary<string, object>? SanitizeAndRead(IDictionary<string, object>? properties, out (string ActivityTypeName, string StimulusHash, string? ActivityInstanceId, string? BookmarkId)? route)
    {
        route = null;

        if (properties == null)
            return null;

        if (!properties.ContainsKey(ActivityTypeNameKey) && !properties.ContainsKey(StimulusHashKey))
            return properties;

        // Do not mutate the caller's property bag: it may be shared with dispatch notification handlers.
        var sanitizedProperties = new Dictionary<string, object>(properties);
        var hasActivityTypeName = sanitizedProperties.Remove(ActivityTypeNameKey, out var activityTypeNameValue);
        var hasStimulusHash = sanitizedProperties.Remove(StimulusHashKey, out var stimulusHashValue);

        if (hasActivityTypeName && hasStimulusHash && activityTypeNameValue is string activityTypeName && !string.IsNullOrWhiteSpace(activityTypeName) && stimulusHashValue is string stimulusHash && !string.IsNullOrWhiteSpace(stimulusHash))
            route = (activityTypeName, stimulusHash, WaitingActivityInstanceId(properties), WaitingBookmarkId(properties));

        return sanitizedProperties;
    }

    /// <summary>
    /// The activity instance the dispatch is waiting on, when it recorded one. The stimulus hash stays the parent id
    /// only, so this is what lets a denial resume that activity and not a sibling that shares the hash. A dispatch
    /// from before the id was stored returns null, and the resume stays hash-only.
    /// </summary>
    private static string? WaitingActivityInstanceId(IDictionary<string, object> properties) =>
        properties.TryGetValue<string>(WorkflowDispatchProperties.WaitingActivityInstanceId, out var waitingActivityInstanceId)
        && !string.IsNullOrWhiteSpace(waitingActivityInstanceId)
            ? waitingActivityInstanceId
            : null;

    private static string? WaitingBookmarkId(IDictionary<string, object> properties) =>
        properties.TryGetValue<string>(WorkflowDispatchProperties.WaitingBookmarkId, out var waitingBookmarkId)
        && !string.IsNullOrWhiteSpace(waitingBookmarkId)
            ? waitingBookmarkId
            : null;
}
