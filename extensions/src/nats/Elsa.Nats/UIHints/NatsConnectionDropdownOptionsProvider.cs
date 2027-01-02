using System.Reflection;
using Elsa.Nats.Options;
using Elsa.Workflows.UIHints.Dropdown;
using Microsoft.Extensions.Options;

namespace Elsa.Nats.UIHints;

internal class NatsConnectionDropdownOptionsProvider(IOptions<NatsOptions> natsOptions) : DropDownOptionsProviderBase
{
    protected override ValueTask<ICollection<SelectListItem>> GetItemsAsync(PropertyInfo propertyInfo, object? context, CancellationToken cancellationToken)
    {
        var dropdownOptions = natsOptions.Value.Connections.Keys
            .Select(connectionName => new SelectListItem(connectionName, connectionName))
            .ToList();

        return ValueTask.FromResult<ICollection<SelectListItem>>(dropdownOptions);
    }
}
