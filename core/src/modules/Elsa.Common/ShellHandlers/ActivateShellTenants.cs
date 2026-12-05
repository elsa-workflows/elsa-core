using CShells.Lifecycle;
using Elsa.Common.Multitenancy;
using JetBrains.Annotations;

namespace Elsa.Common.ShellHandlers;

/// <summary>
/// Activates the shell's tenants when the shell becomes <see cref="ShellLifecycleState.Active"/> and deactivates
/// them when the shell terminates.
/// </summary>
/// <remarks>
/// Ordered at <see cref="LifecyclePhase.Start"/> 0 so tenants are active before later Start-phase work, including
/// the MassTransit bus at Start 100. <see cref="LifecyclePhase.Default"/> always runs before
/// <see cref="LifecyclePhase.Start"/>, so this still comes after unordered Default initializers. Deactivation runs
/// as an <see cref="IShellTerminator"/>, not an <see cref="IDrainHandler"/>. Drain handlers run in parallel, so
/// tenants could be deactivated while the workflow drain and the service bus were still using them. Terminators run
/// after every drain handler has completed, while the shell's services are still available.
/// </remarks>
[UsedImplicitly]
[LifecycleOrder(LifecyclePhase.Start, 0)]
public sealed class ActivateShellTenants(ITenantService tenantService) : IShellInitializer, IShellTerminator
{
    /// <inheritdoc />
    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        return tenantService.ActivateTenantsAsync(cancellationToken);
    }

    /// <inheritdoc />
    public Task TerminateAsync(CancellationToken cancellationToken = default)
    {
        return tenantService.DeactivateTenantsAsync(cancellationToken);
    }
}
