using System.Reflection;
using Bunit;
using Elsa.Api.Client.Resources.WorkflowDefinitions.Models;
using Elsa.Api.Client.Resources.WorkflowDefinitions.Requests;
using Elsa.Api.Client.Shared.Models;
using Elsa.Studio.Contracts;
using Elsa.Studio.Extensions;
using Elsa.Studio.Localization;
using Elsa.Studio.Localization.Time;
using Elsa.Studio.Testing;
using Elsa.Studio.Workflows.Components.WorkflowDefinitionList;
using Elsa.Studio.Workflows.Domain.Contracts;
using Elsa.Studio.Workflows.Extensions;
using Elsa.Studio.Workflows.Tests.Support;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using MudExtensions.Services;
using Xunit;

namespace Elsa.Studio.Workflows.Tests;

/// <summary>
/// A superseded <c>ServerReload</c> must not restore an older page after its published-version lookup completes.
/// See #9357.
/// </summary>
public sealed class WorkflowDefinitionListServerReloadTests : BunitContext, IAsyncLifetime
{
    private const string PageOneName = "Definition page 1";
    private const string PageTwoName = "Definition page 2";
    private const string PageThreeName = "Definition page 3";

    private readonly WorkflowDefinitionServiceProxy _definitions = new();
    private readonly IRenderedComponent<MudPopoverProvider> _popovers;

    public WorkflowDefinitionListServerReloadTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddMudExtensions();
        Services.AddLogging();
        Services.AddCoreInternal();
        Services.AddRemoteBackend();
        Services.AddWorkflowsModule();
        Services.AddSingleton<ILocalizer, TestLocalizer>();
        Services.AddSingleton<ITimeFormatter, TestTimeFormatter>();
        Services.AddSingleton(CreateDefinitionService());
        Services.AddSingleton<IRemoteFeatureProvider>(new EnabledRemoteFeatureProvider());
        _popovers = Render<MudPopoverProvider>();
    }

    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;
    async Task IAsyncLifetime.DisposeAsync() => await base.DisposeAsync();

    [Fact]
    public async Task ServerReload_does_not_restore_an_older_page_when_a_superseded_published_lookup_completes()
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo("/workflows/definitions?page=1&pageSize=10");
        var cut = Render<WorkflowDefinitionList>(parameters => parameters.AddCascadingValue(StubPermissionService.Grants("workflows/*:*")));
        cut.WaitForAssertion(() => Assert.Contains(PageOneName, cut.Markup));

        var pageTwoPublished = _definitions.HoldNextPublishedLookup();
        cut.Find("button[aria-label='Next page']").Click();
        await pageTwoPublished.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        cut.Find("button[aria-label='Next page']").Click();
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("page=3", Services.GetRequiredService<NavigationManager>().Uri);
            Assert.Contains(PageThreeName, cut.Markup);
        });

        Assert.All(_definitions.PublishedCancellationTokens, token => Assert.False(token.Equals(CancellationToken.None)));
        Assert.Equal(_definitions.LatestCancellationTokens.Count, _definitions.PublishedCancellationTokens.Count);
        for (var i = 0; i < _definitions.LatestCancellationTokens.Count; i++)
            Assert.True(_definitions.LatestCancellationTokens[i].Equals(_definitions.PublishedCancellationTokens[i]));

        Assert.True(pageTwoPublished.Token.IsCancellationRequested);

        pageTwoPublished.Release.SetResult();
        await pageTwoPublished.Completed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains("page=3", Services.GetRequiredService<NavigationManager>().Uri);
        Assert.Contains(PageThreeName, cut.Markup);
        Assert.DoesNotContain(PageTwoName, cut.Markup);
    }

    private IWorkflowDefinitionService CreateDefinitionService()
    {
        var service = DispatchProxy.Create<IWorkflowDefinitionService, WorkflowDefinitionServiceProxy>();
        var proxy = (WorkflowDefinitionServiceProxy)(object)service;
        proxy.Attach(_definitions);
        return service;
    }

    public class WorkflowDefinitionServiceProxy : DispatchProxy
    {
        private static readonly Link[] PublishLinks = [new("/publish", "publish", "POST"), new("/bulk-publish", "bulk-publish", "POST")];
        private WorkflowDefinitionServiceProxy _state = null!;
        private PendingPublishedLookup? _nextPublishedHold;

        public List<CancellationToken> LatestCancellationTokens { get; } = [];
        public List<CancellationToken> PublishedCancellationTokens { get; } = [];

        public void Attach(WorkflowDefinitionServiceProxy state) => _state = state;

        public PendingPublishedLookup HoldNextPublishedLookup()
        {
            var pending = new PendingPublishedLookup();
            _nextPublishedHold = pending;
            return pending;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name != nameof(IWorkflowDefinitionService.ListAsync))
                throw new InvalidOperationException($"Unexpected call to {targetMethod.DeclaringType!.Name}.{targetMethod.Name}.");

            var request = (ListWorkflowDefinitionsRequest)args![0]!;
            var versionOptions = args.Length > 1 ? args[1] as VersionOptions? : null;
            var cancellationToken = args.Length > 2 ? (CancellationToken)args[2]! : default;

            if (versionOptions is { IsPublished: true } || request.DefinitionIds is { Count: > 0 })
                return _state.ListPublishedAsync(cancellationToken);

            return _state.ListLatestAsync(request, cancellationToken);
        }

        private Task<PagedListResponse<WorkflowDefinitionSummary>> ListLatestAsync(ListWorkflowDefinitionsRequest request, CancellationToken cancellationToken)
        {
            LatestCancellationTokens.Add(cancellationToken);

            var page = request.Page ?? 0;
            var name = page switch
            {
                1 => PageTwoName,
                2 => PageThreeName,
                _ => PageOneName
            };

            return Task.FromResult(CreatePage(page, name, isPublished: false, totalCount: 25));
        }

        private async Task<PagedListResponse<WorkflowDefinitionSummary>> ListPublishedAsync(CancellationToken cancellationToken)
        {
            PublishedCancellationTokens.Add(cancellationToken);

            var hold = Interlocked.Exchange(ref _nextPublishedHold, null);
            if (hold is null)
                return CreatePage(0, "Published", isPublished: true, totalCount: 0);

            hold.Token = cancellationToken;
            hold.Started.TrySetResult();
            try
            {
                await hold.Release.Task;
                // Complete even if the token is already cancelled, so the ServerReload guard is what
                // stops TryUpdateUrlFromState — not the service call itself throwing.
                return CreatePage(1, PageTwoName, isPublished: true, totalCount: 1);
            }
            finally
            {
                hold.Completed.TrySetResult();
            }
        }

        private static PagedListResponse<WorkflowDefinitionSummary> CreatePage(int page, string name, bool isPublished, long totalCount) => new()
        {
            Items =
            [
                new()
                {
                    Id = $"definition-p{page}:{(isPublished ? 1 : 2)}",
                    DefinitionId = $"definition-p{page}",
                    Name = name,
                    Version = isPublished ? 1 : 2,
                    IsPublished = isPublished,
                    IsLatest = !isPublished,
                    Links = PublishLinks
                }
            ],
            TotalCount = totalCount,
            Links = PublishLinks
        };
    }

    public sealed class PendingPublishedLookup
    {
        public CancellationToken Token { get; set; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
