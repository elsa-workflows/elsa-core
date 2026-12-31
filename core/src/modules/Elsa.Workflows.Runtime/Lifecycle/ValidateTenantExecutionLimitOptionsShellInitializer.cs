using CShells.Lifecycle;
using Elsa.Workflows.Runtime.Options;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Runtime.Lifecycle;

/// <summary>
/// Forces <see cref="TenantExecutionLimitOptions"/> resolution (and therefore validation) when a shell is
/// activated, so an invalid limit fails shell activation instead of first failing a dispatch or execution.
/// Generic-host <c>ValidateOnStart</c> does not cover shells activated after host startup.
/// </summary>
public sealed class ValidateTenantExecutionLimitOptionsShellInitializer(IOptions<TenantExecutionLimitOptions> options) : IShellInitializer
{
    /// <inheritdoc />
    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        _ = options.Value;
        return Task.CompletedTask;
    }
}
