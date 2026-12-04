using System.Reflection;
using Bunit;
using Elsa.Api.Client.RealTime.Messages;
using Elsa.Api.Client.Resources.ActivityDescriptors.Models;
using Elsa.Api.Client.Resources.WorkflowInstances.Enums;
using Elsa.Api.Client.Resources.WorkflowInstances.Models;
using Elsa.Studio.Localization;
using Elsa.Studio.Testing;
using Elsa.Studio.Workflows.Components.WorkflowInstanceViewer.Components;
using Elsa.Studio.Workflows.Contracts;
using Elsa.Studio.Workflows.Domain.Contracts;
using Elsa.Studio.Workflows.Models;
using Elsa.Studio.Workflows.UI.Contracts;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Studio.Workflows.Tests;

/// <summary>
/// Pins that <see cref="Journal"/> does not open an instance observer during a static (prerender) render of a running
/// instance. The prerendered component is discarded, so such an observer only cost an extra connection per visit.
/// </summary>
public sealed class JournalPrerenderTests : BunitContext, IAsyncLifetime
{
    private readonly CountingObserverFactory _observerFactory = new();

    public JournalPrerenderTests()
    {
        Services.AddSingleton<ILocalizer>(new TestLocalizer());
        Services.AddSingleton<IActivityRegistry>(new ActivityRegistryStub());
        Services.AddSingleton<IWorkflowInstanceObserverFactory>(_observerFactory);
        Services.AddSingleton(DispatchProxy.Create<IWorkflowInstanceService, ThrowingProxy>());
        Services.AddSingleton(DispatchProxy.Create<IActivityDisplaySettingsRegistry, ThrowingProxy>());
    }

    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;
    async Task IAsyncLifetime.DisposeAsync() => await base.DisposeAsync();

    [Fact]
    public async Task StaticRenderOfRunningInstanceDoesNotCreateObserver()
    {
        SetRendererInfo(new RendererInfo("Static", isInteractive: false));

        await SetRunningInstanceAsync();

        Assert.Equal(0, _observerFactory.CreateCount);
    }

    [Fact]
    public async Task InteractiveRenderOfRunningInstanceCreatesObserver()
    {
        SetRendererInfo(new RendererInfo("Server", isInteractive: true));

        await SetRunningInstanceAsync();

        Assert.Equal(1, _observerFactory.CreateCount);
    }

    private async Task SetRunningInstanceAsync()
    {
        var workflowInstance = new WorkflowInstance
        {
            Id = "instance-1",
            DefinitionId = "definition-1",
            Status = WorkflowStatus.Running
        };

        var cut = Render<TestJournal>();

        try
        {
            await cut.InvokeAsync(() => cut.Instance.SetWorkflowInstanceAsync(workflowInstance));
        }
        finally
        {
            await ((IAsyncDisposable)cut.Instance).DisposeAsync();
        }
    }

    /// <summary>
    /// Renders nothing, so only the lifecycle under test runs.
    /// </summary>
    private sealed class TestJournal : Journal
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
        }
    }

    private sealed class CountingObserverFactory : IWorkflowInstanceObserverFactory
    {
        public int CreateCount { get; private set; }

        public Task<IWorkflowInstanceObserver> CreateAsync(string workflowInstanceId)
        {
            CreateCount++;
            return Task.FromResult<IWorkflowInstanceObserver>(new ObserverStub());
        }

        public Task<IWorkflowInstanceObserver> CreateAsync(WorkflowInstanceObserverContext context) => throw new NotSupportedException();
    }

    private sealed class ObserverStub : IWorkflowInstanceObserver
    {
        public event Func<WorkflowExecutionLogUpdatedMessage, Task> WorkflowJournalUpdated { add { } remove { } }
        public event Func<ActivityExecutionLogUpdatedMessage, Task> ActivityExecutionLogUpdated { add { } remove { } }
        public event Func<WorkflowInstanceUpdatedMessage, Task> WorkflowInstanceUpdated { add { } remove { } }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class ActivityRegistryStub : IActivityRegistry
    {
        public Task RefreshAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task EnsureLoadedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public IEnumerable<ActivityDescriptor> List() => throw new NotSupportedException();
        public ActivityDescriptor? Find(string activityType, int? version = null) => throw new NotSupportedException();
        public IEnumerable<ActivityDescriptor> FindAll(string activityType) => throw new NotSupportedException();
        public void MarkStale() => throw new NotSupportedException();
    }

    private class ThrowingProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            throw new InvalidOperationException($"Unexpected call to {targetMethod!.DeclaringType!.Name}.{targetMethod.Name}.");
    }
}
