using Elsa.Alterations.Core.Contracts;
using Elsa.Alterations.Rebus.Messages;
using JetBrains.Annotations;
using Rebus.Handlers;

namespace Elsa.Alterations.Rebus.Handlers;

/// <summary>
/// Runs the alteration jobs that <see cref="Services.RebusAlterationJobDispatcher"/> sends to the work queue.
/// </summary>
/// <remarks>
/// A port of the MassTransit alteration job consumer. Delivery is at-least-once, as with MassTransit. A failure is rethrown, so
/// Rebus retries the message and finally moves it to the work error queue. A retry reruns the whole alteration job:
/// <c>DefaultAlterationJobRunner</c> does not skip a job that is running or done.
/// </remarks>
[UsedImplicitly]
public class RunAlterationJobHandler(IAlterationJobRunner alterationJobRunner) : IHandleMessages<RunAlterationJobMessage>
{
    /// <inheritdoc />
    public async Task Handle(RunAlterationJobMessage message)
    {
        await alterationJobRunner.RunAsync(message.JobId);
    }
}
