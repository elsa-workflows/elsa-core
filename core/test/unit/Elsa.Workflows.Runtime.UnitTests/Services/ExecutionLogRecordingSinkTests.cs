using Elsa.Mediator.Contracts;
using Elsa.Testing.Shared;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Notifications;
using Elsa.Workflows.Runtime.Options;
using Elsa.Workflows.Runtime.Services;
using Microsoft.Extensions.DependencyInjection;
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
}
