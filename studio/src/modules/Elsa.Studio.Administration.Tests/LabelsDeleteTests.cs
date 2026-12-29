using System.Diagnostics.CodeAnalysis;
using System.Net;
using Bunit;
using Elsa.Api.Client.Shared.Models;
using Elsa.Studio.Contracts;
using Elsa.Studio.Labels.Client;
using Elsa.Studio.Labels.Models;
using Elsa.Studio.Localization;
using Elsa.Studio.Testing;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using Xunit;
using LabelsPage = Elsa.Studio.Labels.UI.Pages.Labels;

namespace Elsa.Studio.Administration.Tests;

/// <summary>
/// Labels can be bulk-deleted from the list, with a confirmation, and the table reloads afterwards.
/// </summary>
public sealed class LabelsDeleteTests : BunitContext, IAsyncLifetime
{
    private static readonly Label Urgent = new() { Id = "urgent", Name = "Urgent" };
    private static readonly Label Backlog = new() { Id = "backlog", Name = "Backlog" };
    private readonly LabelsApi _api = new([Urgent, Backlog]);
    private readonly IRenderedComponent<MudPopoverProvider> _popovers;
    private readonly IRenderedComponent<MudDialogProvider> _dialogs;

    public LabelsDeleteTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddSingleton<ILocalizer>(new TestLocalizer());
        Services.AddSingleton<IBackendApiClientProvider>(new ApiProvider(_api));
        _popovers = Render<MudPopoverProvider>();
        _dialogs = Render<MudDialogProvider>();
        Render<MudSnackbarProvider>();
    }

    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;
    async Task IAsyncLifetime.DisposeAsync() => await base.DisposeAsync();

    [Fact]
    public void BulkDelete_ConfirmsAndRemovesTheSelectedLabels()
    {
        var cut = RenderList("labels:view", "labels:delete");

        cut.Find("tbody .mud-checkbox input").Change(true);
        OpenBulkDelete(cut);
        Confirm("Delete");

        cut.WaitForAssertion(() => Assert.DoesNotContain("Urgent", cut.Markup));
        Assert.Equal(["urgent"], _api.DeletedIds);
        Assert.Contains("Backlog", cut.Markup);
    }

    [Fact]
    public void BulkDelete_ConfirmsAndRemovesEverySelectedLabel()
    {
        var cut = RenderList("labels:view", "labels:delete");

        cut.Find("thead .mud-checkbox input").Change(true);

        OpenBulkDelete(cut);
        Confirm("Delete");

        cut.WaitForAssertion(() => Assert.DoesNotContain("Urgent", cut.Markup));
        Assert.DoesNotContain("Backlog", cut.Markup);
        Assert.Equal(["backlog", "urgent"], _api.DeletedIds.OrderBy(id => id).ToArray());
    }

    [Fact]
    public void BulkDelete_CancelLeavesTheLabels()
    {
        var cut = RenderList("labels:view", "labels:delete");

        cut.Find("tbody .mud-checkbox input").Change(true);
        OpenBulkDelete(cut);
        Confirm("Cancel");

        cut.WaitForAssertion(() => Assert.Contains("Urgent", cut.Markup));
        Assert.Empty(_api.DeletedIds);
    }

    [Fact]
    public void BulkDelete_RetryAfterPartialFailure_DeletesTheRemainingLabels()
    {
        _api.FailOnDeleteCall = 2;
        var cut = RenderList("labels:view", "labels:delete");

        cut.Find("thead .mud-checkbox input").Change(true);
        OpenBulkDelete(cut);
        Confirm("Delete");

        cut.WaitForAssertion(() => Assert.Single(_api.DeletedIds));
        var deleted = _api.DeletedIds[0];
        var remaining = deleted == Urgent.Id ? Backlog : Urgent;
        Assert.DoesNotContain(deleted == Urgent.Id ? "Urgent" : "Backlog", cut.Markup);
        Assert.Contains(remaining.Name!, cut.Markup);

        OpenBulkDelete(cut);
        Confirm("Delete");

        cut.WaitForAssertion(() => Assert.DoesNotContain("Urgent", cut.Markup));
        Assert.DoesNotContain("Backlog", cut.Markup);
        Assert.Equal(2, _api.DeletedIds.Count);
        Assert.Empty(_api.MissingDeleteIds);
        Assert.Equal(["backlog", "urgent"], _api.DeletedIds.OrderBy(id => id).ToArray());
    }

    [Fact]
    public void BulkDelete_ChangingPage_DoesNotDeleteOffPageSelections()
    {
        SeedSecondPage();
        _api.Add(new Label { Id = "extra", Name = "Extra" });
        var cut = RenderList("labels:view", "labels:delete");

        cut.WaitForAssertion(() => Assert.Contains("Urgent", cut.Markup));
        cut.Find("tbody .mud-checkbox input").Change(true);
        cut.Find("button[aria-label=\"Next page\"]").Click();

        cut.WaitForAssertion(() => Assert.Contains("PageTwo", cut.Markup));
        cut.Find("tbody .mud-checkbox input").Change(true);
        OpenBulkDelete(cut);
        Confirm("Delete");

        cut.WaitForAssertion(() => Assert.DoesNotContain("PageTwo", cut.Markup));
        Assert.Equal(["page-two"], _api.DeletedIds);
        Assert.Contains("Extra", cut.Markup);
        cut.Find("button[aria-label=\"Previous page\"]").Click();
        cut.WaitForAssertion(() => Assert.Contains("Urgent", cut.Markup));
    }

    [Fact]
    public void BulkDelete_LastPageEmptied_StepsBackToThePreviousPage()
    {
        SeedSecondPage();
        var cut = RenderList("labels:view", "labels:delete");

        cut.WaitForAssertion(() => Assert.Contains("Urgent", cut.Markup));
        cut.Find("button[aria-label=\"Next page\"]").Click();

        cut.WaitForAssertion(() => Assert.Contains("PageTwo", cut.Markup));
        cut.Find("tbody .mud-checkbox input").Change(true);
        OpenBulkDelete(cut);
        Confirm("Delete");

        cut.WaitForAssertion(() => Assert.Contains("Urgent", cut.Markup));
        Assert.DoesNotContain("PageTwo", cut.Markup);
        Assert.Contains("of 10", cut.Markup);
        Assert.Equal(["page-two"], _api.DeletedIds);
    }

    [Fact]
    public void BulkDelete_Sorting_KeepsTheVisibleSelection()
    {
        var cut = RenderList("labels:view", "labels:delete");

        cut.Find("tbody .mud-checkbox input").Change(true);
        cut.FindAll("thead .mud-table-sort-label").First(x => x.TextContent.Contains("Name")).Click();

        cut.WaitForAssertion(() =>
        {
            var checkbox = cut.Find("tbody .mud-checkbox input");
            Assert.True(checkbox.HasAttribute("checked") || checkbox.GetAttribute("aria-checked") == "true");
        });

        OpenBulkDelete(cut);
        Confirm("Delete");

        cut.WaitForAssertion(() => Assert.DoesNotContain("Urgent", cut.Markup));
        Assert.Equal(["urgent"], _api.DeletedIds);
        Assert.Contains("Backlog", cut.Markup);
    }

    private void SeedSecondPage()
    {
        for (var i = 1; i <= 8; i++)
        {
            _api.Add(new Label { Id = $"l{i}", Name = $"L{i}" });
        }

        _api.Add(new Label { Id = "page-two", Name = "PageTwo" });
    }

    private IRenderedComponent<LabelsPage> RenderList(params string[] grants)
    {
        var cut = Render<LabelsPage>(parameters => parameters.AddCascadingValue(StubPermissionService.Grants(grants)));
        cut.WaitForAssertion(() => Assert.Contains("Urgent", cut.Markup));
        return cut;
    }

    private void OpenBulkDelete(IRenderedComponent<LabelsPage> cut)
    {
        _popovers.OpenMenu(cut.FindAll("button").Single(x => x.TextContent.Contains("Bulk actions")))
            .Single(x => x.TextContent.Trim() == "Delete")
            .Click();
    }

    private void Confirm(string label) => _dialogs.WaitForAssertion(() =>
    {
        var button = _dialogs.FindAll("button").Single(x => x.TextContent.Trim() == label);
        button.Click();
    });

    private sealed class ApiProvider(LabelsApi api) : IBackendApiClientProvider
    {
        public Uri Url => new("https://elsa.example.test");

        public ValueTask<T> GetApiAsync<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T>(CancellationToken cancellationToken = default) where T : class =>
            new(api is T match ? match : throw new InvalidOperationException(typeof(T).Name));
    }

    private sealed class LabelsApi(IEnumerable<Label> initial) : ILabelsApi, ILabelsQueryApi
    {
        private readonly List<Label> _labels = [..initial];
        public List<string> DeletedIds { get; } = [];
        public List<string> MissingDeleteIds { get; } = [];
        public int? FailOnDeleteCall { get; set; }

        public void Add(Label label) => _labels.Add(label);

        public Task<ListResponse<Label>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ListResponse<Label>(_labels.Select(Copy).ToList(), _labels.Count));

        public Task<ListLabelsResponse> ListAsync(int page, int pageSize, CancellationToken cancellationToken = default)
        {
            var items = _labels.Skip(page * pageSize).Take(pageSize).Select(Copy).ToList();
            return Task.FromResult(new ListLabelsResponse
            {
                Items = items,
                TotalCount = _labels.Count
            });
        }

        public Task<Label> GetAsync(string id, CancellationToken cancellationToken = default) =>
            Task.FromResult(_labels.Single(x => x.Id == id));

        public Task DeleteAsync(string id, CancellationToken cancellationToken = default)
        {
            if (_labels.All(x => x.Id != id))
            {
                MissingDeleteIds.Add(id);
                throw ApiExceptions.Create(HttpStatusCode.NotFound);
            }

            if (FailOnDeleteCall == DeletedIds.Count + 1)
            {
                FailOnDeleteCall = null;
                throw ApiExceptions.Create(HttpStatusCode.InternalServerError);
            }

            DeletedIds.Add(id);
            _labels.RemoveAll(x => x.Id == id);
            return Task.CompletedTask;
        }

        public Task UpdateAsync(string id, LabelInputModel model, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Label> CreateAsync(LabelInputModel? inputModel, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        private static Label Copy(Label label) => new()
        {
            Id = label.Id,
            Name = label.Name
        };
    }
}
