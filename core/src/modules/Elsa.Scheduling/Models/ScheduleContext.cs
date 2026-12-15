using Elsa.Common.Multitenancy;

namespace Elsa.Scheduling;

/// <summary>
/// The context for scheduling a task.
/// </summary>
/// <param name="ServiceProvider">The service provider.</param>
/// <param name="Task">The task to schedule.</param>
public record ScheduleContext(IServiceProvider ServiceProvider, ITask Task)
{
    /// <summary>
    /// The tenant that was ambient when the task was scheduled, or <c>null</c> for the default tenant.
    /// </summary>
    public Tenant? Tenant { get; init; }
}
