using System.Reflection;
using Bunit;
using Elsa.Api.Client.Resources.WorkflowInstances.Enums;
using Elsa.Api.Client.Resources.WorkflowInstances.Models;
using Elsa.Studio.Contracts;
using Elsa.Studio.DomInterop.Contracts;
using Elsa.Studio.Localization;
using Elsa.Studio.Workflows.Components.WorkflowInstanceViewer.Components;
using Elsa.Studio.Workflows.Contracts;
using Elsa.Studio.Workflows.Domain.Contracts;
using Elsa.Studio.Workflows.UI.Contracts;
using Elsa.Studio.Testing;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Studio.Workflows.Tests;

/// <summary>
/// Pins that <see cref="WorkflowInstanceDesigner"/> leaves its elapsed timer off during a static (prerender) render
/// of a running instance. That timer re-renders every second, which kept a server prerender from ever reaching
/// quiescence: opening a running instance's page directly hung until the host timed the request out.
/// </summary>
public sealed class WorkflowInstanceDesignerPrerenderTests : BunitContext, IAsyncLifetime
{
    public WorkflowInstanceDesignerPrerenderTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton<ILocalizer>(new TestLocalizer());
        Services.AddSingleton<IActivityRegistry>(new ActivityRegistryStub());
        Services.AddSingleton<IRemoteFeatureProvider>(new RemoteFeatureProviderStub());
        Services.AddSingleton(DispatchProxy.Create<IActivityExecutionService, ThrowingProxy>());
        Services.AddSingleton(DispatchProxy.Create<IDiagramDesignerService, ThrowingProxy>());
        Services.AddSingleton(DispatchProxy.Create<IDomAccessor, ThrowingProxy>());
        Services.AddSingleton(DispatchProxy.Create<IActivityVisitor, ThrowingProxy>());
        Services.AddSingleton(DispatchProxy.Create<IWorkflowInstanceObserverFactory, ThrowingProxy>());
        Services.AddSingleton(DispatchProxy.Create<IWorkflowInstanceService, ThrowingProxy>());
        Services.AddSingleton(DispatchProxy.Create<IWorkflowDefinitionService, ThrowingProxy>());
    }

    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;
    async Task IAsyncLifetime.DisposeAsync() => await base.DisposeAsync();

    [Fact]
    public async Task StaticRenderOfRunningInstanceDoesNotStartElapsedTimer()
    {
        SetRendererInfo(new RendererInfo("Static", isInteractive: false));

        var cut = RenderRunningInstance();

        try
        {
            Assert.Null(GetElapsedTimer(cut.Instance));
        }
        finally
        {
            await ((IAsyncDisposable)cut.Instance).DisposeAsync();
        }
    }

    [Fact]
    public async Task InteractiveRenderOfRunningInstanceStartsElapsedTimer()
    {
        SetRendererInfo(new RendererInfo("Server", isInteractive: true));

        var cut = RenderRunningInstance();

        try
        {
            Assert.NotNull(GetElapsedTimer(cut.Instance));
        }
        finally
        {
            await ((IAsyncDisposable)cut.Instance).DisposeAsync();
        }
    }

    private IRenderedComponent<TestWorkflowInstanceDesigner> RenderRunningInstance()
    {
        var workflowInstance = new WorkflowInstance
        {
            Id = "instance-1",
            DefinitionId = "definition-1",
            Status = WorkflowStatus.Running
        };

        return Render<TestWorkflowInstanceDesigner>(parameters => parameters
            .Add(x => x.WorkflowInstance, workflowInstance));
    }

    private static Timer? GetElapsedTimer(WorkflowInstanceDesigner instance) =>
        (Timer?)typeof(WorkflowInstanceDesigner).GetField("_elapsedTimer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance);

    /// <summary>
    /// Renders nothing and skips the first-render JS work, so only the lifecycle under test runs.
    /// </summary>
    private sealed class TestWorkflowInstanceDesigner : WorkflowInstanceDesigner
    {
        protected override Task OnAfterRenderAsync(bool firstRender) => Task.CompletedTask;

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
        }

        internal override Task NotifyStateChangedAsync() => Task.CompletedTask;
    }

    private sealed class ActivityRegistryStub : IActivityRegistry
    {
        public Task RefreshAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task EnsureLoadedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public IEnumerable<Elsa.Api.Client.Resources.ActivityDescriptors.Models.ActivityDescriptor> List() => throw new NotSupportedException();
        public Elsa.Api.Client.Resources.ActivityDescriptors.Models.ActivityDescriptor? Find(string activityType, int? version = null) => throw new NotSupportedException();
        public IEnumerable<Elsa.Api.Client.Resources.ActivityDescriptors.Models.ActivityDescriptor> FindAll(string activityType) => throw new NotSupportedException();
        public void MarkStale() => throw new NotSupportedException();
    }

    private sealed class RemoteFeatureProviderStub : IRemoteFeatureProvider
    {
        public Task<bool> IsEnabledAsync(string featureName, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<IEnumerable<Elsa.Api.Client.Resources.Features.Models.FeatureDescriptor>> ListAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private class ThrowingProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            throw new InvalidOperationException($"Unexpected call to {targetMethod!.DeclaringType!.Name}.{targetMethod.Name}.");
    }
}
