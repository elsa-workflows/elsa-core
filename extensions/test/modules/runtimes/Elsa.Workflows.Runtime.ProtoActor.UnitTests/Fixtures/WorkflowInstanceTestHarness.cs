using Elsa.Workflows.Activities;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Options;
using Elsa.Workflows.Models;
using Elsa.Workflows.Options;
using Elsa.Workflows.Runtime.ProtoActor.Mappers;
using Elsa.Workflows.State;
using Google.Protobuf;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Proto;
using Proto.Cluster;
using Empty = Google.Protobuf.WellKnownTypes.Empty;
using ProtoActorMappers = Elsa.Workflows.Runtime.ProtoActor.Mappers.Mappers;
using ProtoCreateAndRunWorkflowInstanceRequest = Elsa.Workflows.Runtime.ProtoActor.ProtoBuf.CreateAndRunWorkflowInstanceRequest;
using ProtoCreateWorkflowInstanceRequest = Elsa.Workflows.Runtime.ProtoActor.ProtoBuf.CreateWorkflowInstanceRequest;
using ProtoImportWorkflowStateRequest = Elsa.Workflows.Runtime.ProtoActor.ProtoBuf.ImportWorkflowStateRequest;
using ProtoRunWorkflowInstanceRequest = Elsa.Workflows.Runtime.ProtoActor.ProtoBuf.RunWorkflowInstanceRequest;
using ProtoWorkflowInstanceActor = Elsa.Workflows.Runtime.ProtoActor.ProtoBuf.WorkflowInstanceActor;
using WorkflowInstanceActorImplementation = Elsa.Workflows.Runtime.ProtoActor.Actors.WorkflowInstance;
using WorkflowInstanceEntity = Elsa.Workflows.Management.Entities.WorkflowInstance;

namespace Elsa.Workflows.Runtime.ProtoActor.UnitTests.Fixtures;

internal sealed class WorkflowInstanceTestHarness : IAsyncDisposable
{
    public const string DefinitionId = "definition";
    public const string DefinitionVersionId = "definition-version";
    private const string DefaultInstanceId = "instance";
    private const int CreateMethodIndex = 0;
    private const int RunMethodIndex = 1;
    private const int CreateAndRunMethodIndex = 2;
    private const int CancelMethodIndex = 4;
    private const int ImportStateMethodIndex = 7;
    private const int InstanceExistsMethodIndex = 8;
    private const int RunIfPendingMethodIndex = 9;

    private readonly ActorSystem _actorSystem = new();
    private readonly ServiceProvider _serviceProvider;
    private readonly PID _workflowInstanceActor;
    private readonly Mock<IWorkflowStateSerializer> _workflowStateSerializer = new();
    private readonly string _instanceId;

    public WorkflowInstanceTestHarness(IServiceScopeFactory? executionScopeFactory = null, string instanceId = DefaultInstanceId)
    {
        _instanceId = instanceId;
        WorkflowGraph = CreateWorkflowGraph(DefinitionVersionId, 1);
        WorkflowDefinitionService
            .Setup(x => x.FindWorkflowGraphAsync(It.IsAny<WorkflowDefinitionHandle>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => WorkflowGraph);
        WorkflowInstanceManager
            .Setup(x => x.SaveAsync(It.IsAny<WorkflowState>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((WorkflowState state, CancellationToken _) => CreateWorkflowInstance(state));
        WorkflowRunner
            .Setup(x => x.RunAsync(It.IsAny<WorkflowGraph>(), It.IsAny<WorkflowState>(), It.IsAny<RunWorkflowOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((WorkflowGraph graph, WorkflowState state, RunWorkflowOptions? _, CancellationToken _) =>
                new RunWorkflowResult(null!, state, graph.Workflow, null, Journal.Empty));
        WorkflowCanceler
            .Setup(x => x.CancelWorkflowAsync(It.IsAny<WorkflowGraph>(), It.IsAny<WorkflowState>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((WorkflowGraph _, WorkflowState state, CancellationToken _) => state);

        var services = new ServiceCollection();
        services.AddSingleton(WorkflowRunner.Object);
        services.AddSingleton(WorkflowCanceler.Object);
        services.AddSingleton(WorkflowInstanceManager.Object);
        services.AddSingleton(WorkflowDefinitionService.Object);
        _serviceProvider = services.BuildServiceProvider();

        var scopeFactory = executionScopeFactory == null
            ? _serviceProvider.GetRequiredService<IServiceScopeFactory>()
            : new ActorScopeFactory(executionScopeFactory, this);
        var mappers = CreateMappers();
        var props = Props.FromProducer(() => new ProtoWorkflowInstanceActor(
            (context, _) => new WorkflowInstanceActorImplementation(context, scopeFactory, mappers)));
        _workflowInstanceActor = _actorSystem.Root.Spawn(
            props,
            context => context.Set(ClusterIdentity.Create("WorkflowInstanceActor-" + instanceId, ProtoWorkflowInstanceActor.Kind)));
    }

    public Mock<IWorkflowRunner> WorkflowRunner { get; } = new();
    public Mock<IWorkflowCanceler> WorkflowCanceler { get; } = new();
    public Mock<IWorkflowInstanceManager> WorkflowInstanceManager { get; } = new();
    public Mock<IWorkflowDefinitionService> WorkflowDefinitionService { get; } = new();
    public WorkflowGraph WorkflowGraph { get; set; }

    public static WorkflowState CreateState(string definitionVersionId = DefinitionVersionId, int definitionVersion = 1, string instanceId = DefaultInstanceId) => new()
    {
        Id = instanceId,
        DefinitionId = DefinitionId,
        DefinitionVersionId = definitionVersionId,
        DefinitionVersion = definitionVersion,
        Status = WorkflowStatus.Running,
        SubStatus = WorkflowSubStatus.Suspended
    };

    public static WorkflowGraph CreateWorkflowGraph(string definitionVersionId, int definitionVersion)
    {
        var workflow = new Workflow
        {
            Id = $"workflow-{definitionVersion}",
            Identity = new(DefinitionId, definitionVersion, definitionVersionId)
        };
        var root = new ActivityNode(workflow, "");
        return new(workflow, root, [root]);
    }

    public void SetupExistingInstance(WorkflowState state, string? tenantId = null) => WorkflowInstanceManager
        .Setup(x => x.FindByIdAsync(_instanceId, It.IsAny<CancellationToken>()))
        .ReturnsAsync(CreateWorkflowInstance(state, tenantId));

    public void SetupNewInstance(WorkflowState state, string? tenantId = null) => WorkflowInstanceManager
        .Setup(x => x.CreateAndCommitWorkflowInstanceAsync(WorkflowGraph.Workflow,
            It.Is<WorkflowInstanceOptions>(options => options.WorkflowInstanceId == state.Id), It.IsAny<CancellationToken>()))
        .ReturnsAsync(() =>
        {
            // Mirror the real manager + factory: the state is stamped with the owning tenant at creation,
            // so the first run already restores from a tenant-carrying state.
            if (!string.IsNullOrEmpty(tenantId))
                state.TenantId ??= tenantId;
            return CreateWorkflowInstance(state, tenantId);
        });

    public Task<object> CreateAsync(CancellationToken cancellationToken) => RequestAsync(
        CreateMethodIndex,
        new ProtoCreateWorkflowInstanceRequest
        {
            WorkflowInstanceId = _instanceId,
            WorkflowDefinitionHandle = new() { DefinitionVersionId = DefinitionVersionId },
            Input = new(),
            Properties = new()
        },
        cancellationToken);

    public Task<object> CreateAndRunAsync(CancellationToken cancellationToken) => RequestAsync(
        CreateAndRunMethodIndex,
        new ProtoCreateAndRunWorkflowInstanceRequest
        {
            WorkflowInstanceId = _instanceId,
            WorkflowDefinitionHandle = new() { DefinitionVersionId = DefinitionVersionId },
            Input = new(),
            Properties = new(),
            ActivityHandle = new()
        },
        cancellationToken);

    public Task<object> ImportStateAsync(WorkflowState state, CancellationToken cancellationToken)
    {
        var serializedState = Guid.NewGuid().ToString("N");
        _workflowStateSerializer.Setup(x => x.Deserialize(serializedState)).Returns(state);
        var request = new ProtoImportWorkflowStateRequest
        {
            SerializedWorkflowState = new() { Text = serializedState }
        };
        return RequestAsync(ImportStateMethodIndex, request, cancellationToken);
    }

    public Task<object> RunAsync(CancellationToken cancellationToken) => RequestAsync(
        RunMethodIndex,
        new ProtoRunWorkflowInstanceRequest { ActivityHandle = new() },
        cancellationToken);

    public Task<object> RunIfPendingAsync(string? deliveryId, CancellationToken cancellationToken)
    {
        var request = new ProtoRunWorkflowInstanceRequest { ActivityHandle = new() };
        if (deliveryId != null)
            request.StartDeliveryId = deliveryId;

        return RequestAsync(RunIfPendingMethodIndex, request, cancellationToken);
    }

    public Task<object> CancelAsync(CancellationToken cancellationToken) => RequestAsync(CancelMethodIndex, new Empty(), cancellationToken);

    public Task<object> InstanceExistsAsync(CancellationToken cancellationToken) =>
        RequestAsync(InstanceExistsMethodIndex, new Empty(), cancellationToken);

    public async ValueTask DisposeAsync()
    {
        await _actorSystem.Root.PoisonAsync(_workflowInstanceActor);
        await _actorSystem.ShutdownAsync();
        await _serviceProvider.DisposeAsync();
    }

    private async Task<object> RequestAsync(int methodIndex, IMessage message, CancellationToken cancellationToken)
    {
        using var future = _actorSystem.Root.GetFuture();
        _actorSystem.Root.Request(_workflowInstanceActor, new GrainRequestMessage(methodIndex, message), future.Pid);
        return await future.GetTask(cancellationToken);
    }

    public static WorkflowInstanceEntity CreateWorkflowInstance(WorkflowState state, string? tenantId = null) => new()
    {
        Id = state.Id,
        DefinitionId = state.DefinitionId,
        DefinitionVersionId = state.DefinitionVersionId,
        Version = state.DefinitionVersion,
        WorkflowState = state,
        Status = state.Status,
        SubStatus = state.SubStatus,
        TenantId = tenantId
    };

    // Override only services resolved by the actor itself. The real runner/canceler resolve their dependencies
    // from the inner scope, so their commits use the real manager and cannot trip the actor's trailing-save gate.
    private sealed class ActorScopeFactory(IServiceScopeFactory inner, WorkflowInstanceTestHarness harness) : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => new ActorScope(inner.CreateAsyncScope(), harness);
    }

    private sealed class ActorScope(AsyncServiceScope inner, WorkflowInstanceTestHarness harness) : IServiceScope, IAsyncDisposable, IServiceProvider
    {
        public IServiceProvider ServiceProvider => this;

        public object? GetService(Type serviceType) => serviceType == typeof(IWorkflowInstanceManager)
            ? harness.WorkflowInstanceManager.Object
            : serviceType == typeof(IWorkflowDefinitionService)
                ? harness.WorkflowDefinitionService.Object
                : inner.ServiceProvider.GetService(serviceType);

        public void Dispose() => inner.Dispose();
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    private ProtoActorMappers CreateMappers()
    {
        var activityHandleMapper = new ActivityHandleMapper();
        var workflowDefinitionHandleMapper = new WorkflowDefinitionHandleMapper();
        var exceptionMapper = new ExceptionMapper();
        var activityIncidentMapper = new ActivityIncidentMapper(exceptionMapper);
        var workflowStatusMapper = new WorkflowStatusMapper();
        var workflowSubStatusMapper = new WorkflowSubStatusMapper();

        return new(
            activityHandleMapper,
            workflowDefinitionHandleMapper,
            activityIncidentMapper,
            exceptionMapper,
            workflowStatusMapper,
            workflowSubStatusMapper,
            new(workflowDefinitionHandleMapper),
            new(),
            new(activityHandleMapper),
            new(workflowStatusMapper, workflowSubStatusMapper, activityIncidentMapper),
            new(workflowDefinitionHandleMapper, activityHandleMapper),
            new(activityHandleMapper),
            new(_workflowStateSerializer.Object));
    }
}
