namespace Elsa.Caching.Distributed.Rebus.Messages;

/// <summary>
/// Broadcast to every instance of the shell to trigger a change token.
/// </summary>
/// <param name="Key">The key of the change token to trigger.</param>
public record TriggerChangeTokenSignalMessage(string Key);
