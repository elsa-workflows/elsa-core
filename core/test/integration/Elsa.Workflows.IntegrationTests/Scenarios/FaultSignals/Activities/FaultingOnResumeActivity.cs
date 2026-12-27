namespace Elsa.Workflows.IntegrationTests.Scenarios.FaultSignals.Activities;

/// <summary>
/// An activity that blocks on a bookmark and throws from the bookmark's resume callback, used to fault an activity while
/// it is being resumed.
/// </summary>
public class FaultingOnResumeActivity : Activity
{
    /// <summary>
    /// The number of times the resume callback ran.
    /// </summary>
    public int ResumeCount { get; private set; }

    protected override ValueTask ExecuteAsync(ActivityExecutionContext context)
    {
        context.CreateBookmark(OnResumeAsync);
        return default;
    }

    private ValueTask OnResumeAsync(ActivityExecutionContext context)
    {
        ResumeCount++;
        throw new InvalidOperationException("Whoops on resume!");
    }
}
