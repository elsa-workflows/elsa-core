namespace Elsa.Dispatch.Wolverine.Spike.Messages;

public sealed record DispatchWorkflowDefinitionMessage(string DefinitionVersionId, string? InstanceId);

public sealed record DispatchWorkflowInstanceMessage(string InstanceId, string? BookmarkId);

public sealed record DispatchStimulusMessage(string? ActivityTypeName, string? StimulusHash);

public sealed record CancelWorkflowMessage(string WorkflowInstanceId);

public sealed record RunAlterationJobMessage(string JobId);

public sealed record TriggerChangeTokenSignalMessage(string Key);

public sealed record WorkflowDefinitionPublishedMessage(string DefinitionVersionId, bool UsableAsActivity);
