using Bunit;
using Elsa.Api.Client.Resources.ActivityDescriptors.Models;
using Elsa.Studio.Contracts;
using Elsa.Studio.Localization;
using Elsa.Studio.Testing;
using Elsa.Studio.Workflows.ActivityPickers.Accordion;
using Elsa.Studio.Workflows.Domain.Contracts;
using Elsa.Studio.Workflows.UI.Contracts;
using Elsa.Studio.Workflows.UI.Models;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using Xunit;

namespace Elsa.Studio.Workflows.Tests.ActivityPickers;

public sealed class AccordionActivityPickerTests : BunitContext, IAsyncLifetime
{
    public AccordionActivityPickerTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddSingleton<ILocalizer, TestLocalizer>();
        Services.AddSingleton<IMediator, NoOpMediator>();
        Services.AddSingleton<IActivityRegistry>(new ActivityRegistryStub(
        [
            new ActivityDescriptor
            {
                Name = "WriteLine",
                DisplayName = "Write Line",
                TypeName = "Elsa.WriteLine",
                Category = "Flow",
                IsBrowsable = true
            }
        ]));
        Services.AddSingleton<IActivityDisplaySettingsRegistry>(new ActivityDisplaySettingsRegistryStub());
    }

    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;
    async Task IAsyncLifetime.DisposeAsync() => await base.DisposeAsync();

    [Fact]
    public void ActivitiesTabIsNarrowerThanMudBlazorDefaultSoTheLabelFitsA1280Pane()
    {
        Render<MudPopoverProvider>();
        var cut = Render<ActivityPicker>(parameters => parameters
            .Add(x => x.CategoryDisplayResolver, category => category));
        var tabs = cut.FindComponent<MudTabs>();

        Assert.Equal("100px", tabs.Instance.MinimumTabWidth);
        Assert.Contains("Activities", cut.Find(".mud-tab").TextContent);
        Assert.Contains("min-width:100px", (cut.Find(".mud-tab").GetAttribute("style") ?? string.Empty).Replace(" ", ""), StringComparison.OrdinalIgnoreCase);
    }

    private sealed class ActivityRegistryStub(IEnumerable<ActivityDescriptor> activities) : IActivityRegistry
    {
        public Task RefreshAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task EnsureLoadedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public IEnumerable<ActivityDescriptor> List() => activities;
        public ActivityDescriptor? Find(string activityType, int? version = null) => activities.FirstOrDefault(x => x.TypeName == activityType);
        public IEnumerable<ActivityDescriptor> FindAll(string activityType) => activities.Where(x => x.TypeName == activityType);
        public void MarkStale()
        {
        }
    }

    private sealed class ActivityDisplaySettingsRegistryStub : IActivityDisplaySettingsRegistry
    {
        public ActivityDisplaySettings GetSettings(string activityType) => new("#0EA5E9");
        public void MarkStale()
        {
        }
    }

    private sealed class NoOpMediator : IMediator
    {
        public void Subscribe<TNotification, THandler>(THandler handler)
            where TNotification : INotification
            where THandler : INotificationHandler<TNotification>
        {
        }

        public void Unsubscribe<TNotification, THandler>(THandler handler)
            where TNotification : INotification
            where THandler : INotificationHandler<TNotification>
        {
        }

        public void Unsubscribe(INotificationHandler handler)
        {
        }

        public Task NotifyAsync<TNotification>(TNotification notification, CancellationToken cancellationToken = default)
            where TNotification : INotification => Task.CompletedTask;
    }
}
