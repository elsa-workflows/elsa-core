using Elsa.Mediator.Contracts;
using Elsa.Workflows.Notifications;

namespace Elsa.Workflows.IntegrationTests.Scenarios.ActivityCompletedNotification;

/// <summary>Records every <see cref="ActivityCompleted"/> notification together with the status the activity had when it was published.</summary>
class Observer : INotificationHandler<ActivityCompleted>
{
    private readonly Spy _spy;

    public Observer(Spy spy) => _spy = spy;

    public Task HandleAsync(ActivityCompleted notification, CancellationToken cancellationToken)
    {
        var context = notification.ActivityExecutionContext;
        _spy.Notifications.Add(new(context.Activity.GetType(), context.Id, context.Status));
        return Task.CompletedTask;
    }
}

record ObservedCompletion(Type ActivityType, string ExecutionId, ActivityStatus StatusWhenPublished);

class Spy
{
    public List<ObservedCompletion> Notifications { get; } = [];
}
