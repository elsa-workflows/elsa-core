using CShells.Lifecycle;
using Elsa.Common.Multitenancy;
using JetBrains.Annotations;

namespace Elsa.Common.ShellHandlers;

/// <summary>
/// Activates the shell's tenants when the shell becomes <see cref="ShellLifecycleState.Active"/> and deactivates
/// them when the shell terminates.
/// </summary>
/// <remarks>
/// This handler runs in <see cref="LifecyclePhase.Default"/>, which CShells always runs before
/// <see cref="LifecyclePhase.Start"/>. The MassTransit bus, and later the Rebus adapter, rely on that so tenants
/// are already active when the bus starts. Deactivation runs as an <see cref="IShellTerminator"/>, not an
/// <see cref="IDrainHandler"/>. Drain handlers run in parallel, so tenants could be deactivated while the workflow
/// drain was still using them. Terminators run after every drain handler has completed, while the shell's services
/// are still available. CShells runs terminators in mirror-reversed order (Start first, then Default), so the
/// MassTransit bus, which stops at Start 100, stops before this Default-phase deactivation.
/// </remarks>
[UsedImplicitly]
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
