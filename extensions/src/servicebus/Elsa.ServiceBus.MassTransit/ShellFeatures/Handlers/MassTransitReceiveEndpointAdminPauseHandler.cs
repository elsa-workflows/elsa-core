using Elsa.Mediator.Contracts;
using Elsa.ServiceBus.MassTransit.ShellFeatures.IngressSources;
using Elsa.Workflows.Runtime.Notifications;
using JetBrains.Annotations;

namespace Elsa.ServiceBus.MassTransit.ShellFeatures.Handlers;

/// <summary>
/// Forwards runtime administrative pause and resume to <see cref="MassTransitReceiveEndpointIngressSource"/>.
/// <c>WorkflowRuntimeAdminService</c> flips <c>IQuiescenceSignal</c> and publishes these notifications; it does not
/// call <c>IIngressSource.PauseAsync</c> itself. Passive sources observe the signal; MassTransit must stop receive
/// endpoints explicitly so admin pause, not only drain, stops consumption.
/// </summary>
[UsedImplicitly]
public class MassTransitReceiveEndpointAdminPauseHandler(MassTransitReceiveEndpointIngressSource source) :
    INotificationHandler<RuntimePauseRequested>,
    INotificationHandler<RuntimeResumeRequested>
{
    /// <inheritdoc />
    public Task HandleAsync(RuntimePauseRequested notification, CancellationToken cancellationToken) =>
        source.PauseAsync(cancellationToken).AsTask();

    /// <inheritdoc />
    public Task HandleAsync(RuntimeResumeRequested notification, CancellationToken cancellationToken) =>
        source.ResumeAsync(cancellationToken).AsTask();
}
