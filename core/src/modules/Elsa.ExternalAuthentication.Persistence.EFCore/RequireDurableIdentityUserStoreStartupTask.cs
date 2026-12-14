using Elsa.Common;
using Elsa.Common.RecurringTasks;
using Elsa.Persistence.EFCore.Modules.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.ExternalAuthentication.Persistence.EFCore;

/// <summary>
/// External authentication persistence stores external identity links durably, and every link refers to an Elsa user.
/// When the shell has no durable Identity user store, those users live in memory and vanish on restart, leaving the
/// persisted links pointing at nothing and breaking token issuance for returning users. Fails startup with guidance
/// instead of booting into that dangling-link state.
/// </summary>
[Order(-200)] // Before RunMigrationsStartupTask(-100): a shell without a durable user store must fail on this check, not on migrations.
public sealed class RequireDurableIdentityUserStoreStartupTask(IServiceProvider serviceProvider) : IStartupTask
{
    public Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        if (serviceProvider.GetService<IDbContextFactory<IdentityElsaDbContext>>() is null)
            throw new InvalidOperationException(
                "External authentication persistence stores external identity links that refer to Elsa users, but this shell has no durable Identity user store: " +
                "the default in-memory user store does not survive a restart, so the persisted links would outlive their users and break token issuance for returning users. " +
                "Enable the identity persistence feature matching the external authentication persistence provider in this shell (for example SqliteIdentityPersistence alongside " +
                "SqliteExternalAuthenticationPersistence) and give both a connection string, or configure shared persistence settings.");
        return Task.CompletedTask;
    }
}
