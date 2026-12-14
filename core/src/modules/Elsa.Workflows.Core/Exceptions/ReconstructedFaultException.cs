using Elsa.Workflows.State;

namespace Elsa.Workflows.Exceptions;

/// <summary>
/// A <see cref="FaultException"/> that was reconstructed from its captured state when the activity that threw it ran
/// in the background, so fault handlers that inspect the exception type see the same coded fault as they would when
/// the activity runs in the foreground (#9256).
/// </summary>
/// <remarks>
/// Incidents recorded for this exception report the captured state, which keeps the original message and stack trace,
/// just as they do for a <see cref="BackgroundActivityException"/>.
/// </remarks>
public class ReconstructedFaultException(ExceptionState exceptionState, string code, string category, string type, string? message)
    : FaultException(code, category, type, message)
{
    /// <summary>
    /// The state of the fault that the activity threw in the background.
    /// </summary>
    public ExceptionState ExceptionState { get; } = exceptionState;

    /// <inheritdoc />
    public override string? StackTrace => ExceptionState.StackTrace;
}
