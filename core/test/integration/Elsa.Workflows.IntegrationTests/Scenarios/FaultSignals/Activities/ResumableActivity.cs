using Elsa.Workflows.Models;

namespace Elsa.Workflows.IntegrationTests.Scenarios.FaultSignals.Activities;

/// <summary>
/// An activity that blocks on a bookmark and completes when resumed, used to exercise the exits the activity invoker
/// can take on a resume before the resume callback itself runs.
/// </summary>
public class ResumableActivity : Activity
{
    private bool _isBlocked;

    /// <summary>
    /// An input that is evaluated every time the activity is invoked, including on resume.
    /// </summary>
    public Input<string?> Value { get; set; } = new((string?)null);

    /// <summary>
    /// What <see cref="CanExecuteAsync"/> answers once the activity is blocked on its bookmark.
    /// </summary>
    public bool CanExecuteOnResume { get; set; } = true;

    /// <summary>
    /// The number of times the resume callback ran.
    /// </summary>
    public int ResumeCount { get; private set; }

    protected override ValueTask<bool> CanExecuteAsync(ActivityExecutionContext context) => new(!_isBlocked || CanExecuteOnResume);

    protected override ValueTask ExecuteAsync(ActivityExecutionContext context)
    {
        _isBlocked = true;
        context.CreateBookmark(OnResumeAsync);
        return default;
    }

    private async ValueTask OnResumeAsync(ActivityExecutionContext context)
    {
        ResumeCount++;
        await context.CompleteActivityAsync();
    }
}
