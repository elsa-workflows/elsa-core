namespace Elsa.Alterations.Rebus.Messages;

/// <summary>
/// Sent to the work queue to run an alteration job.
/// </summary>
/// <param name="JobId">The ID of the alteration job.</param>
public record RunAlterationJobMessage(string JobId);
