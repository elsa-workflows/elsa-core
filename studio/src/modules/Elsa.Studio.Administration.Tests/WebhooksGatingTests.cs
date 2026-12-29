using Elsa.Studio.Authorization;
using Elsa.Studio.Contracts;
using Elsa.Studio.Http.Webhooks;
using Elsa.Studio.Http.Webhooks.Extensions;
using Elsa.Studio.Http.Webhooks.Menu;
using Elsa.Studio.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using WebhooksPage = Elsa.Studio.Http.Webhooks.Pages.Index;

namespace Elsa.Studio.Administration.Tests;

public sealed class WebhooksGatingTests
{
    [Fact]
    public async Task WebhooksMenu_ReturnsNoItems_BecauseThereIsNoManagementApi()
    {
        Assert.Empty(await new WebhooksMenu(new TestLocalizer()).GetMenuItemsAsync());
    }

    [Fact]
    public void AddWebhooksModule_StillRegistersFeatureAndMenuProvider()
    {
        var services = new ServiceCollection();

        Assert.Same(services, services.AddWebhooksModule());

        Assert.Contains(services, descriptor =>
            descriptor.ServiceType == typeof(IFeature)
            && descriptor.ImplementationType == typeof(Feature)
            && descriptor.Lifetime == ServiceLifetime.Scoped);
        Assert.Contains(services, descriptor =>
            descriptor.ServiceType == typeof(IMenuProvider)
            && descriptor.ImplementationType == typeof(WebhooksMenu)
            && descriptor.Lifetime == ServiceLifetime.Scoped);
    }

    [Fact]
    public void WebhooksPage_DeclaresTheViewPermission()
    {
        var required = Assert.Single(RequirePermissionAttribute.GetRequiredPermissions(typeof(WebhooksPage)));

        Assert.Equal(WebhookPermissions.Webhooks, required.Resource);
        Assert.Equal(PermissionVerbs.View, required.Verb);
    }
}
