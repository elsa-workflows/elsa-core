using Elsa.Common;
using Elsa.Scheduling.ScheduledTasks;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Scheduling.Schedules;

/// <summary>
/// A CRON schedule.
/// </summary>
[PublicAPI]
public class CronSchedule : ISchedule
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CronSchedule"/> class.
    /// </summary>
    /// <param name="cronExpression">The CRON expression.</param>
    public CronSchedule(string cronExpression)
    {
        CronExpression = cronExpression;
    }

    /// <summary>
    /// The CRON expression.
    /// </summary>
    public string CronExpression { get; init; }

    /// <summary>
    /// Creates a <see cref="ScheduledCronTask"/>.
    /// </summary>
    public IScheduledTask Schedule(ScheduleContext context)
    {
        var services = context.ServiceProvider;
        return new ScheduledCronTask(
            context.Task,
            CronExpression,
            services.GetRequiredService<ICronParser>(),
            services.GetRequiredService<IServiceScopeFactory>(),
            services.GetRequiredService<ISystemClock>(),
            services.GetRequiredService<ILogger<ScheduledCronTask>>(),
            context.Tenant);
    }
}