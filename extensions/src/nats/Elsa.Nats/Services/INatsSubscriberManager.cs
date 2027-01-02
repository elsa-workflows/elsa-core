using Elsa.Workflows.Runtime.Entities;

namespace Elsa.Nats.Services;

/// <summary>
/// Manages <see cref="NatsSubscriber"/> instances and keeps their subject subscriptions
/// in sync with the registered workflow triggers and bookmarks.
/// </summary>
internal interface INatsSubscriberManager
{
    /// <summary>
    /// Reads all stored triggers and bookmarks for <c>NatsMessageReceived</c> and
    /// binds them to the appropriate subscribers, creating subscriber connections as needed.
    /// </summary>
    Task UpdateSubscriptionsAsync(CancellationToken cancellationToken = default);

    /// <summary>Binds a set of new or updated triggers to their subscribers.</summary>
    Task BindTriggersAsync(IEnumerable<StoredTrigger> triggers, CancellationToken cancellationToken = default);

    /// <summary>Removes a set of triggers from their subscribers.</summary>
    Task UnbindTriggersAsync(IEnumerable<StoredTrigger> triggers, CancellationToken cancellationToken = default);

    /// <summary>Binds a set of new or updated bookmarks to their subscribers.</summary>
    Task BindBookmarksAsync(IEnumerable<StoredBookmark> bookmarks, CancellationToken cancellationToken = default);

    /// <summary>Removes a set of bookmarks from their subscribers.</summary>
    Task UnbindBookmarksAsync(IEnumerable<StoredBookmark> bookmarks, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes all trigger and bookmark bindings owned by the specified tenant.
    /// Other tenants' bindings and the underlying connections are left untouched.
    /// </summary>
    Task UnbindTenantAsync(string tenantId, CancellationToken cancellationToken = default);
}
