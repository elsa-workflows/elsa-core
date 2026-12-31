using Elsa.Common.Services;
using Elsa.Mediator.Contracts;
using Elsa.Testing.Shared;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Notifications;
using Elsa.Workflows.Runtime.Options;
using Elsa.Workflows.Runtime.Services;
using Elsa.Workflows.Runtime.Stores;
using Elsa.Workflows.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Elsa.Workflows.Runtime.UnitTests.Services;

public class ExecutionLogRecordingSinkTests
{
    private readonly INotificationSender _notificationSender = Substitute.For<INotificationSender>();

    [Fact]
    public async Task ActivitySink_WhenRecordingDisabled_PersistsNothing()
    {
        var activityExecutionStore = Substitute.For<IActivityExecutionStore>();
        var sink = CreateActivitySink(activityExecutionStore, enabled: false);
        var context = await CreateWorkflowContextAsync();

        context.WorkflowExecutionContext.AddActivityExecutionContext(context);
        context.Taint();

        await sink.PersistExecutionLogsAsync(context.WorkflowExecutionContext, CancellationToken.None);

        await activityExecutionStore.DidNotReceive().SaveManyAsync(Arg.Any<IEnumerable<ActivityExecutionRecord>>(), Arg.Any<CancellationToken>());
        await _notificationSender.DidNotReceive().SendAsync(Arg.Any<ActivityExecutionLogUpdated>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ActivitySink_WhenRecordingEnabled_PersistsTaintedRecords()
    {
        var activityExecutionStore = Substitute.For<IActivityExecutionStore>();
        var mapper = Substitute.For<IActivityExecutionMapper>();
        mapper.MapAsync(Arg.Any<ActivityExecutionContext>()).Returns(new ActivityExecutionRecord { Id = "rec-1" });
        var sink = CreateActivitySink(activityExecutionStore, enabled: true);
        var context = await CreateWorkflowContextAsync(services => services.AddScoped(_ => mapper));

        context.WorkflowExecutionContext.AddActivityExecutionContext(context);
        context.Taint();

        await sink.PersistExecutionLogsAsync(context.WorkflowExecutionContext, CancellationToken.None);

        await activityExecutionStore.Received(1).SaveManyAsync(
            Arg.Is<IEnumerable<ActivityExecutionRecord>>(records => records.Single().Id == "rec-1"),
            Arg.Any<CancellationToken>());
        await _notificationSender.Received(1).SendAsync(Arg.Any<ActivityExecutionLogUpdated>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WorkflowLogSink_WhenRecordingDisabled_PersistsNothing()
    {
        var store = Substitute.For<IWorkflowExecutionLogStore>();
        var extractor = Substitute.For<ILogRecordExtractor<WorkflowExecutionLogRecord>>();
        var sink = CreateWorkflowLogSink(store, extractor, enabled: false);
        var context = await CreateWorkflowContextAsync();

        await sink.PersistExecutionLogsAsync(context.WorkflowExecutionContext, CancellationToken.None);

        await extractor.DidNotReceive().ExtractLogRecordsAsync(Arg.Any<WorkflowExecutionContext>());
        await store.DidNotReceive().AddManyAsync(Arg.Any<IEnumerable<WorkflowExecutionLogRecord>>(), Arg.Any<CancellationToken>());
        await _notificationSender.DidNotReceive().SendAsync(Arg.Any<WorkflowExecutionLogUpdated>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WorkflowLogSink_WhenRecordingEnabled_PersistsExtractedRecords()
    {
        var store = Substitute.For<IWorkflowExecutionLogStore>();
        var extractor = Substitute.For<ILogRecordExtractor<WorkflowExecutionLogRecord>>();
        var record = new WorkflowExecutionLogRecord { Id = "log-1" };
        extractor.ExtractLogRecordsAsync(Arg.Any<WorkflowExecutionContext>()).Returns(new[] { record });
        var sink = CreateWorkflowLogSink(store, extractor, enabled: true);
        var context = await CreateWorkflowContextAsync();

        await sink.PersistExecutionLogsAsync(context.WorkflowExecutionContext, CancellationToken.None);

        await store.Received(1).AddManyAsync(
            Arg.Is<IEnumerable<WorkflowExecutionLogRecord>>(records => records.Single().Id == "log-1"),
            Arg.Any<CancellationToken>());
        await _notificationSender.Received(1).SendAsync(Arg.Any<WorkflowExecutionLogUpdated>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ObsoleteConstructors_WhenUsed_StillPersistRecords()
    {
        var activityExecutionStore = Substitute.For<IActivityExecutionStore>();
        var store = Substitute.For<IWorkflowExecutionLogStore>();
        var extractor = Substitute.For<ILogRecordExtractor<WorkflowExecutionLogRecord>>();
        extractor.ExtractLogRecordsAsync(Arg.Any<WorkflowExecutionContext>()).Returns(new[] { new WorkflowExecutionLogRecord { Id = "log-1" } });
        var mapper = Substitute.For<IActivityExecutionMapper>();
        mapper.MapAsync(Arg.Any<ActivityExecutionContext>()).Returns(new ActivityExecutionRecord { Id = "rec-1" });
        var context = await CreateWorkflowContextAsync(services => services.AddSingleton(mapper));

#pragma warning disable CS0618 // The legacy constructors must keep recording until removed.
        var activitySink = new StoreActivityExecutionLogSink(activityExecutionStore, _notificationSender);
        var workflowLogSink = new StoreWorkflowExecutionLogSink(store, extractor, _notificationSender);
#pragma warning restore CS0618

        context.WorkflowExecutionContext.AddActivityExecutionContext(context);
        context.Taint();

        await activitySink.PersistExecutionLogsAsync(context.WorkflowExecutionContext, CancellationToken.None);
        await workflowLogSink.PersistExecutionLogsAsync(context.WorkflowExecutionContext, CancellationToken.None);

        await activityExecutionStore.Received(1).SaveManyAsync(Arg.Any<IEnumerable<ActivityExecutionRecord>>(), Arg.Any<CancellationToken>());
        await store.Received(1).AddManyAsync(Arg.Any<IEnumerable<WorkflowExecutionLogRecord>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CommitAsync_WhenRecordingEnabled_PersistsRecordsAndSkipsTheSecondCommit()
    {
        var fixture = await CreateCommitFixtureAsync(new ExecutionLogRecordingOptions());
        var context = fixture.ActivityExecutionContext;
        context.WorkflowExecutionContext.AddExecutionLogEntry("Started");
        context.Taint();

        await fixture.Handler.CommitAsync(context.WorkflowExecutionContext, new WorkflowState { Id = context.WorkflowExecutionContext.Id });
        await fixture.Handler.CommitAsync(context.WorkflowExecutionContext, new WorkflowState { Id = context.WorkflowExecutionContext.Id });

        Assert.Single(fixture.ActivityStore.Queryable.Where(x => x.Id == "rec-1"));
        Assert.Single(fixture.WorkflowLogStore.Queryable.Where(x => x.EventName == "Started"));        Assert.False(context.IsDirty);
        await fixture.NotificationSender.Received(1).SendAsync(Arg.Any<ActivityExecutionLogUpdated>(), Arg.Any<CancellationToken>());
        await fixture.NotificationSender.Received(1).SendAsync(Arg.Any<WorkflowExecutionLogUpdated>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CommitAsync_WhenRecordingDisabled_StoresStayEmptyAndTaintStillClears()
    {
        var fixture = await CreateCommitFixtureAsync(new ExecutionLogRecordingOptions
        {
            IsActivityExecutionRecordingEnabled = false,
            IsWorkflowExecutionLogRecordingEnabled = false,
        });
        var context = fixture.ActivityExecutionContext;
        context.WorkflowExecutionContext.AddExecutionLogEntry("Started");
        context.Taint();

        await fixture.Handler.CommitAsync(context.WorkflowExecutionContext, new WorkflowState { Id = context.WorkflowExecutionContext.Id });
        Assert.False(context.IsDirty);

        // The taint was cleared despite the sink returning early, so a second commit does not re-enter the sinks.
        context.Taint();
        await fixture.Handler.CommitAsync(context.WorkflowExecutionContext, new WorkflowState { Id = context.WorkflowExecutionContext.Id });

        Assert.Empty(fixture.ActivityStore.Queryable);
        Assert.Empty(fixture.WorkflowLogStore.Queryable);
        await fixture.NotificationSender.DidNotReceive().SendAsync(Arg.Any<ActivityExecutionLogUpdated>(), Arg.Any<CancellationToken>());
        await fixture.NotificationSender.DidNotReceive().SendAsync(Arg.Any<WorkflowExecutionLogUpdated>(), Arg.Any<CancellationToken>());
    }

    private StoreActivityExecutionLogSink CreateActivitySink(IActivityExecutionStore store, bool enabled) =>
        new(store, _notificationSender, Microsoft.Extensions.Options.Options.Create(new ExecutionLogRecordingOptions { IsActivityExecutionRecordingEnabled = enabled }));

    private StoreWorkflowExecutionLogSink CreateWorkflowLogSink(
        IWorkflowExecutionLogStore store,
        ILogRecordExtractor<WorkflowExecutionLogRecord> extractor,
        bool enabled) =>
        new(store, extractor, _notificationSender, Microsoft.Extensions.Options.Options.Create(new ExecutionLogRecordingOptions { IsWorkflowExecutionLogRecordingEnabled = enabled }));

    private static async Task<ActivityExecutionContext> CreateWorkflowContextAsync(Action<IServiceCollection>? configureServices = default)
    {
        var fixture = new ActivityTestFixture(new WriteLine("Test"));
        if (configureServices != null)
            fixture.ConfigureServices(configureServices);
        return await fixture.BuildAsync();
    }

    private sealed record CommitRecordingFixture(
        ActivityExecutionContext ActivityExecutionContext,
        DefaultCommitStateHandler Handler,
        MemoryStore<ActivityExecutionRecord> ActivityStore,
        MemoryStore<WorkflowExecutionLogRecord> WorkflowLogStore,
        INotificationSender NotificationSender);

    /// <summary>
    /// Builds a real <see cref="DefaultCommitStateHandler"/> around the real store-backed sinks and in-memory stores,
    /// so the commit path can be verified end-to-end instead of against mocked sinks.
    /// </summary>
    private static async Task<CommitRecordingFixture> CreateCommitFixtureAsync(ExecutionLogRecordingOptions options)
    {
        var mapper = Substitute.For<IActivityExecutionMapper>();
        mapper.MapAsync(Arg.Any<ActivityExecutionContext>()).Returns(new ActivityExecutionRecord { Id = "rec-1" });

        var fixture = new ActivityTestFixture(new WriteLine("Test"));
        fixture.ConfigureServices(services => services.AddSingleton(mapper));
        var activityExecutionContext = await fixture.BuildAsync();
        activityExecutionContext.WorkflowExecutionContext.AddActivityExecutionContext(activityExecutionContext);

        var notificationSender = Substitute.For<INotificationSender>();
        var activityStore = new MemoryStore<ActivityExecutionRecord>();
        var workflowLogStore = new MemoryStore<WorkflowExecutionLogRecord>();
        var identityGenerator = Substitute.For<IIdentityGenerator>();
        identityGenerator.GenerateId().Returns(Guid.NewGuid().ToString("N"));

        var recordingOptions = Microsoft.Extensions.Options.Options.Create(options);
        var activitySink = new StoreActivityExecutionLogSink(new MemoryActivityExecutionStore(activityStore), notificationSender, recordingOptions);
        var extractor = new WorkflowExecutionLogRecordExtractor(identityGenerator);
        var workflowLogSink = new StoreWorkflowExecutionLogSink(new MemoryWorkflowExecutionLogStore(workflowLogStore), extractor, notificationSender, recordingOptions);
        var handler = new DefaultCommitStateHandler(
            Substitute.For<IWorkflowInstanceManager>(),
            Substitute.For<IBookmarksPersister>(),
            Substitute.For<IVariablePersistenceManager>(),
            new NoopWorkflowCommitTransaction(),
            new WorkflowCommitNotificationBuffer(Substitute.For<IMediator>(), Substitute.For<ILogger<WorkflowCommitNotificationBuffer>>()),
            notificationSender,
            activitySink,
            workflowLogSink);

        return new(activityExecutionContext, handler, activityStore, workflowLogStore, notificationSender);
    }
}
