using Elsa.Common;
using Elsa.Scheduling.ScheduledTasks;
using Elsa.Scheduling.Services;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Scheduling.Schedules;

/// <summary>
/// A schedule that can be used to schedule a task at a specific instant.
/// </summary>
[PublicAPI] 
public class SpecificInstantSchedule : ISchedule
{
    /// <summary>
    /// Initializes a new instance of the <see cref="SpecificInstantSchedule"/> class.
    /// </summary>
    /// <param name="startAt">The date and time to schedule the task for.</param>
    public SpecificInstantSchedule(DateTimeOffset startAt)
    {
        StartAt = startAt;
    }

    /// <summary>
    /// The date and time to schedule the task for.
    /// </summary>
    public DateTimeOffset StartAt { get; init; }

    /// <inheritdoc />
    public IScheduledTask Schedule(ScheduleContext context)
    {
        var services = context.ServiceProvider;
        return new ScheduledSpecificInstantTask(
            context.Task,
            StartAt,
            services.GetRequiredService<ISystemClock>(),
            services.GetRequiredService<IServiceScopeFactory>(),
            services.GetRequiredService<ILogger<ScheduledSpecificInstantTask>>(),
            services.GetRequiredService<PastDueScheduleStaggerer>(),
            context.Tenant);
    }
}