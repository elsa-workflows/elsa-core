using Elsa.Extensions;
using Elsa.Testing.Shared;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Models;
using Elsa.Workflows.Notifications;
using Elsa.Workflows.Options;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Elsa.Workflows.IntegrationTests.Scenarios.ActivityCompletedNotification;

public class Tests
{
    private readonly IWorkflowRunner _workflowRunner;
    private readonly Spy _spy;

    public Tests(ITestOutputHelper testOutputHelper)
    {
        var services = new TestApplicationBuilder(testOutputHelper)
            .ConfigureServices(s =>
            {
                s.AddSingleton<Spy>();
                s.AddNotificationHandler<Observer, ActivityCompleted>();
            })
            .Build();

        _workflowRunner = services.GetRequiredService<IWorkflowRunner>();
        _spy = services.GetRequiredService<Spy>();
    }

    [Fact(DisplayName = "A synchronous activity publishes ActivityCompleted once")]
    public async Task SynchronousActivity_PublishesOnce()
    {
        await _workflowRunner.RunAsync(new Sync());

        var notification = Assert.Single(_spy.Notifications);
        Assert.Equal(typeof(Sync), notification.ActivityType);
    }

    [Fact(DisplayName = "A completed Sequence publishes ActivityCompleted once for itself and once for its child")]
    public async Task CompletedSequence_PublishesOnceForParentAndChild()
    {
        await _workflowRunner.RunAsync(new Sequence { Activities = { new Sync() } });

        Assert.Equal(1, CountOf<Sync>());
        Assert.Equal(1, CountOf<Sequence>());
        Assert.All(_spy.Notifications, x => Assert.Equal(ActivityStatus.Completed, x.StatusWhenPublished));
    }

    [Fact(DisplayName = "A suspended activity does not publish ActivityCompleted")]
    public async Task SuspendedActivity_DoesNotPublish()
    {
        await _workflowRunner.RunAsync(new Pause());

        Assert.Empty(_spy.Notifications);
    }

    [Fact(DisplayName = "An activity completed by a bookmark resume publishes ActivityCompleted once")]
    public async Task ResumedActivity_PublishesOnce()
    {
        var start = await _workflowRunner.RunAsync(new Pause());

        await ResumeAsync(start);

        var notification = Assert.Single(_spy.Notifications);
        Assert.Equal(typeof(Pause), notification.ActivityType);
    }

    [Fact(DisplayName = "A Sequence completed by a resumed child publishes ActivityCompleted once for itself and once for the child")]
    public async Task SequenceCompletedByResumedChild_PublishesOnceForParentAndChild()
    {
        var start = await _workflowRunner.RunAsync(new Sequence { Activities = { new Pause() } });

        await ResumeAsync(start);

        Assert.Equal(1, CountOf<Pause>());
        Assert.Equal(1, CountOf<Sequence>());
    }

    private async Task ResumeAsync(RunWorkflowResult start)
    {
        var options = new RunWorkflowOptions { BookmarkId = start.WorkflowState.Bookmarks.Single().Id };
        await _workflowRunner.RunAsync(start.Workflow, start.WorkflowState, options);
    }

    private int CountOf<TActivity>() => _spy.Notifications.Count(x => x.ActivityType == typeof(TActivity));
}
