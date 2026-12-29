using System.Diagnostics.CodeAnalysis;
using Bunit;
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
/// Labels can be deleted from the list, with a confirmation, and the table reloads afterwards.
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
    }

    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;
    async Task IAsyncLifetime.DisposeAsync() => await base.DisposeAsync();

    [Fact]
    public void RowDelete_ConfirmsAndRemovesTheLabel()
    {
        var cut = RenderList("labels:view", "labels:delete");

        _popovers.OpenMenu(cut.Find("tbody .mud-menu button")).Single(x => x.TextContent.Trim() == "Delete").Click();
        Confirm("Delete");

        cut.WaitForAssertion(() => Assert.DoesNotContain("Urgent", cut.Markup));
        Assert.Equal(["urgent"], _api.DeletedIds);
        Assert.Contains("Backlog", cut.Markup);
    }

    [Fact]
    public void RowDelete_CancelLeavesTheLabel()
    {
        var cut = RenderList("labels:view", "labels:delete");

        _popovers.OpenMenu(cut.Find("tbody .mud-menu button")).Single(x => x.TextContent.Trim() == "Delete").Click();
        Confirm("Cancel");

        cut.WaitForAssertion(() => Assert.Contains("Urgent", cut.Markup));
        Assert.Empty(_api.DeletedIds);
    }

    [Fact]
    public void BulkDelete_ConfirmsAndRemovesTheSelectedLabels()
    {
        var cut = RenderList("labels:view", "labels:delete");

        cut.Find("tbody .mud-checkbox input").Change(true);
        _popovers.OpenMenu(cut.FindAll("button").Single(x => x.TextContent.Contains("Bulk actions")))
            .Single(x => x.TextContent.Trim() == "Delete")
            .Click();
        Confirm("Delete");

        cut.WaitForAssertion(() => Assert.DoesNotContain("Urgent", cut.Markup));
        Assert.Equal(["urgent"], _api.DeletedIds);
        Assert.Contains("Backlog", cut.Markup);
    }

    [Fact]
    public void BulkDelete_CancelLeavesTheLabels()
    {
        var cut = RenderList("labels:view", "labels:delete");

        cut.Find("tbody .mud-checkbox input").Change(true);
        _popovers.OpenMenu(cut.FindAll("button").Single(x => x.TextContent.Contains("Bulk actions")))
            .Single(x => x.TextContent.Trim() == "Delete")
            .Click();
        Confirm("Cancel");

        cut.WaitForAssertion(() => Assert.Contains("Urgent", cut.Markup));
        Assert.Empty(_api.DeletedIds);
    }

    private IRenderedComponent<LabelsPage> RenderList(params string[] grants)
    {
        var cut = Render<LabelsPage>(parameters => parameters.AddCascadingValue(StubPermissionService.Grants(grants)));
        cut.WaitForAssertion(() => Assert.Contains("Urgent", cut.Markup));
        return cut;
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

    private sealed class LabelsApi(IEnumerable<Label> initial) : ILabelsApi
    {
        private readonly List<Label> _labels = [..initial];
        public List<string> DeletedIds { get; } = [];

        public Task<ListLabelsResponse> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ListLabelsResponse { Items = _labels.ToList(), TotalCount = _labels.Count });

        public Task<Label> GetAsync(string id, CancellationToken cancellationToken = default) =>
            Task.FromResult(_labels.Single(x => x.Id == id));

        public Task DeleteAsync(string id, CancellationToken cancellationToken = default)
        {
            DeletedIds.Add(id);
            _labels.RemoveAll(x => x.Id == id);
            return Task.CompletedTask;
        }

        public Task UpdateAsync(string id, LabelInputModel model, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Label> CreateAsync(LabelInputModel? inputModel, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
