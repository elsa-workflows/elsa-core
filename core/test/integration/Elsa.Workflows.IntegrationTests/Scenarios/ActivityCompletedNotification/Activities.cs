using Elsa.Workflows.Activities;

namespace Elsa.Workflows.IntegrationTests.Scenarios.ActivityCompletedNotification;

/// <summary>An activity that completes synchronously.</summary>
class Sync : CodeActivity;

/// <summary>An activity that suspends on a bookmark and completes when it is resumed.</summary>
class Pause : Activity
{
    protected override void Execute(ActivityExecutionContext context) => context.CreateBookmark(Resume);

    private ValueTask Resume(ActivityExecutionContext context) => context.CompleteActivityAsync();
}
