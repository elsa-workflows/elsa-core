using Elsa.Common;
using Elsa.Common.RecurringTasks;
using JetBrains.Annotations;

namespace Elsa.Secrets.Management.Tasks;

/// <summary>
/// Expires active secrets whose expiry time has passed.
/// Runs once per cycle for all tenants and keeps the host-scoped single-node lock so only one node expires secrets at a time.
/// The default updater scans each active tenant in its own scope.
/// </summary>
[UsedImplicitly]
[RunOnceForAllTenants]
[SingleNodeTask(SingleNodeTaskScope.Host)]
public class UpdateExpiredSecretsRecurringTask(IExpiredSecretsUpdater expiredSecretsUpdater) : RecurringTask
{
    public override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await expiredSecretsUpdater.UpdateExpiredSecretsAsync(stoppingToken);
    }
}
