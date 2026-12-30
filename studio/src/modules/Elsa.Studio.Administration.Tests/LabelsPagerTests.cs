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
/// The Labels table pager reads <c>totalCount</c> and asks <c>GET /labels</c> for the table's page.
/// </summary>
public sealed class LabelsPagerTests : BunitContext, IAsyncLifetime
{
    private readonly LabelsListBackend _backend = new();

    public LabelsPagerTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddSingleton<ILocalizer>(new TestLocalizer());
        Services.AddSingleton<IBackendApiClientProvider>(_backend);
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
        Assert.Contains("of 11", cut.Markup);
        Assert.Contains("page=0", _backend.LastQuery, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("pageSize=", _backend.LastQuery, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LabelsList_NextPage_RequestsTheSecondPage()
    {
        var cut = Render<LabelsPage>(parameters => parameters.AddCascadingValue(StubPermissionService.Grants("labels:view")));

        cut.WaitForAssertion(() => Assert.Contains("Urgent", cut.Markup));
        cut.Find("button[aria-label=\"Next page\"]").Click();

        cut.WaitForAssertion(() => Assert.Contains("PageTwo", cut.Markup));
        Assert.DoesNotContain("Urgent", cut.Markup);
        Assert.Contains("page=1", _backend.LastQuery, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("of 11", cut.Markup);
    }

    [Fact]
    public void LabelsList_ChangingPage_ClearsTheSelection()
    {
        var cut = Render<LabelsPage>(parameters => parameters.AddCascadingValue(StubPermissionService.Grants("labels:view")));

        cut.WaitForAssertion(() => Assert.Contains("Urgent", cut.Markup));
        cut.Find("tbody .mud-checkbox input").Change(true);
        cut.Find("button[aria-label=\"Next page\"]").Click();

        cut.WaitForAssertion(() => Assert.Contains("PageTwo", cut.Markup));
        cut.Find("button[aria-label=\"Previous page\"]").Click();

        cut.WaitForAssertion(() => Assert.Contains("Urgent", cut.Markup));
        var checkbox = cut.Find("tbody .mud-checkbox input");
        Assert.False(checkbox.HasAttribute("checked"));
        Assert.NotEqual("true", checkbox.GetAttribute("aria-checked"));
    }

    private sealed class LabelsListBackend : IBackendApiClientProvider
    {
        public Uri Url => new("https://elsa.example.test/");
        public string LastQuery { get; private set; } = "";

        public ValueTask<T> GetApiAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T>(CancellationToken cancellationToken = default) where T : class =>
            new(RestService.For<T>(new HttpClient(new Handler(this)) { BaseAddress = Url }));

        private sealed class Handler(LabelsListBackend owner) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                owner.LastQuery = request.RequestUri?.Query ?? "";
                var page = owner.LastQuery.Contains("page=1", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                var json = page == 1
                    ? """{"items":[{"id":"page-two","name":"PageTwo","normalizedName":"pagetwo"}],"totalCount":11}"""
                    : """{"items":[{"id":"urgent","name":"Urgent","normalizedName":"urgent"},{"id":"l1","name":"L1"},{"id":"l2","name":"L2"},{"id":"l3","name":"L3"},{"id":"l4","name":"L4"},{"id":"l5","name":"L5"},{"id":"l6","name":"L6"},{"id":"l7","name":"L7"},{"id":"l8","name":"L8"},{"id":"l9","name":"L9"}],"totalCount":11}""";

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = request,
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                });
            }
        }
    }
}
