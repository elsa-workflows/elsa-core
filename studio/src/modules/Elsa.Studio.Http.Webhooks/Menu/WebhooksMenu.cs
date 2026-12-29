using Elsa.Studio.Contracts;
using Elsa.Studio.Localization;
using Elsa.Studio.Models;

namespace Elsa.Studio.Http.Webhooks.Menu;

/// <summary>
/// Reserved administration menu. Core exposes only inbound <c>POST /webhooks</c>,
/// not a sink/source management API, so this provider returns no items.
/// </summary>
public class WebhooksMenu(ILocalizer localizer) : IMenuProvider
{
    public ValueTask<IEnumerable<MenuItem>> GetMenuItemsAsync(CancellationToken cancellationToken = default)
    {
        _ = localizer;
        return new([]);
    }
}
