using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using Bunit;
using Elsa.Studio.Contracts;
using Elsa.Studio.Localization;
using Elsa.Studio.Testing;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using Refit;
using Xunit;
using LabelsPage = Elsa.Studio.Labels.UI.Pages.Labels;

namespace Elsa.Studio.Administration.Tests;

/// <summary>
/// The Labels table pager reads the list total from the backend JSON, not from the number of rows already rendered.
/// </summary>
public sealed class LabelsPagerTests : BunitContext, IAsyncLifetime
{
    public LabelsPagerTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddSingleton<ILocalizer>(new TestLocalizer());
        Services.AddSingleton<IBackendApiClientProvider>(new LabelsListBackend());
        Render<MudPopoverProvider>();
    }

    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;
    async Task IAsyncLifetime.DisposeAsync() => await base.DisposeAsync();

    [Fact]
    public void LabelsList_ShowsTheBackendTotalCountInThePager()
    {
        var cut = Render<LabelsPage>(parameters => parameters.AddCascadingValue(StubPermissionService.Grants("labels:view")));

        cut.WaitForAssertion(() => Assert.Contains("Urgent", cut.Markup));
        Assert.DoesNotContain("0-0 of 0", cut.Markup);
        Assert.Contains("of 3", cut.Markup);
    }

    private sealed class LabelsListBackend : IBackendApiClientProvider
    {
        public Uri Url => new("https://elsa.example.test/");

        public ValueTask<T> GetApiAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T>(CancellationToken cancellationToken = default) where T : class =>
            new(RestService.For<T>(new HttpClient(new Handler()) { BaseAddress = Url }));

        private sealed class Handler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = request,
                    Content = new StringContent(
                        """{"items":[{"id":"urgent","name":"Urgent","normalizedName":"urgent"}],"totalCount":3}""",
                        Encoding.UTF8,
                        "application/json")
                });
        }
    }
}
