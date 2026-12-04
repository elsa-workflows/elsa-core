using Rebus.Retry.FailFast;

namespace Elsa.Dispatch.Rebus.Spike;

public sealed class UnknownTenantFailFastChecker : IFailFastChecker
{
    public bool ShouldFailFast(string messageId, Exception exception) => exception is UnknownTenantException;
}
