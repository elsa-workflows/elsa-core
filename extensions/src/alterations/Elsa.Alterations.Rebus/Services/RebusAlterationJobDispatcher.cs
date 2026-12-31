using Elsa.Alterations.Core.Contracts;
using Elsa.Alterations.Rebus.Messages;
using Rebus.Bus;

namespace Elsa.Alterations.Rebus.Services;

/// <summary>
/// Dispatches an alteration job for execution on the shell's Rebus work bus, so exactly one instance of the shell runs it.
/// </summary>
/// <remarks>
/// A port of the MassTransit alteration job dispatcher, which sends the job to a single queue shared by all instances. The job
/// is sent to the competing work queue of the shell, so pausing the work bus at drain start also pauses alteration jobs.
/// </remarks>
public class RebusAlterationJobDispatcher(IBus workBus) : IAlterationJobDispatcher
{
    /// <inheritdoc />
    public async ValueTask DispatchAsync(string jobId, CancellationToken cancellationToken = default)
    {
        await workBus.SendLocal(new RunAlterationJobMessage(jobId)).WaitAsync(cancellationToken);
    }
}
