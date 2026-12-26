using System.Runtime.CompilerServices;
using System.Text;
using Elsa.Nats.Contracts;
using Elsa.Nats.Models;
using Elsa.Nats.UIHints;
using Elsa.Nats.Utilities;
using Elsa.Workflows;
using Elsa.Workflows.Activities.Flowchart.Attributes;
using Elsa.Workflows.Attributes;
using Elsa.Workflows.Models;
using Elsa.Workflows.UIHints;
using Microsoft.Extensions.Logging;
using NATS.Client.Core;

namespace Elsa.Nats.Activities;

/// <summary>
/// Sends a request message via NATS and awaits the reply.
/// </summary>
[Activity(
    Namespace = "Elsa",
    Category = "NATS",
    DisplayName = "Request NATS message",
    Description = "Sends a request via NATS and awaits the reply on an auto-generated inbox subject.")]
[FlowNode(OutcomeSuccess, OutcomeFailure)]
public class RequestNatsMessage : Activity<NatsMessage?>
{
    private const string OutcomeSuccess = "Success";
    private const string OutcomeFailure = "Failure";

    /// <inheritdoc />
    public RequestNatsMessage([CallerFilePath] string? source = null, [CallerLineNumber] int? line = null) : base(source, line)
    {
    }

    /// <summary>The name of the NATS connection to send the request on.</summary>
    [Input(
        DisplayName = "Connection Name",
        Description = "The name of the NATS connection to use, as configured in the module options. Defaults to 'Default'.",
        UIHandler = typeof(NatsConnectionDropdownOptionsProvider),
        UIHint = InputUIHints.DropDown)]
    public Input<string?> ConnectionName { get; set; } = default!;

    /// <summary>The subject of the responder to send the request to. Wildcards are not allowed.</summary>
    [Input(
        DisplayName = "Subject",
        Description = "The subject of the responder to send the request to.")]
    public Input<string> Subject { get; set; } = default!;

    /// <summary>The request payload to send.</summary>
    [Input(
        DisplayName = "Message",
        Description = "The request message to send.",
        UIHint = InputUIHints.MultiLine)]
    public Input<string> Message { get; set; } = default!;

    /// <summary>Optional message headers.</summary>
    [Input(
        DisplayName = "Headers",
        Description = "Optional headers to include with the request.")]
    public Input<IDictionary<string, object>?> Headers { get; set; } = default!;

    /// <summary>
    /// Optional timeout awaiting the reply. Defaults to the connection's request timeout (5 seconds in the NATS client).
    /// </summary>
    [Input(
        DisplayName = "Timeout",
        Description = "How long to wait for a reply before completing with the Failure outcome.")]
    public Input<TimeSpan?> Timeout { get; set; } = default!;

    /// <summary>The reply message, when a responder replied.</summary>
    [Output(
        DisplayName = "Response",
        Description = "The reply message received from the responder.")]
    public Output<NatsMessage?> Response { get; set; } = null!;

    /// <inheritdoc />
    protected override async ValueTask ExecuteAsync(ActivityExecutionContext context)
    {
        var logger = context.GetRequiredService<ILogger<RequestNatsMessage>>();
        var connectionFactory = context.GetRequiredService<INatsConnectionFactory>();

        var connectionName = context.Get(ConnectionName);
        var subject = context.Get(Subject);
        var message = context.Get(Message);
        var headers = context.Get(Headers);
        var timeout = context.Get(Timeout);

        context.Set(Response, (NatsMessage?)null);

        if (!NatsSubjects.IsValidPublishSubject(subject))
        {
            context.AddExecutionLogEntry("Precondition Failed", "The subject is required and must not contain wildcards or empty tokens.");
            context.Set(Result, null);
            await context.CompleteActivityWithOutcomesAsync(OutcomeFailure);
            return;
        }

        if (message == null)
        {
            context.AddExecutionLogEntry("Precondition Failed", "The message is required (cannot be null).");
            context.Set(Result, null);
            await context.CompleteActivityWithOutcomesAsync(OutcomeFailure);
            return;
        }

        bool success;

        try
        {
            var connection = await connectionFactory.CreateConnectionAsync(connectionName, context.CancellationToken);
            var replyOpts = timeout != null ? new NatsSubOpts { Timeout = timeout.Value } : null;

            using var timeoutSource = timeout != null
                ? CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken)
                : null;
            timeoutSource?.CancelAfter(timeout!.Value);

            var reply = await connection.RequestAsync<byte[], byte[]>(
                subject: subject!,
                data: Encoding.UTF8.GetBytes(message),
                headers: NatsMsgExtensions.ToNatsHeaders(headers),
                requestOpts: null,
                replyOpts: replyOpts,
                cancellationToken: timeoutSource?.Token ?? context.CancellationToken);

            if (reply.HasNoResponders)
            {
                logger.LogWarning("No responders for NATS request subject '{Subject}'", subject);
                context.Set(Result, null);
                context.JournalData.Add("Subject", subject!);
                context.JournalData.Add("Error", "No responders");
                success = false;
            }
            else
            {
                reply.EnsureSuccess();

                var response = reply.ToNatsMessage();

                context.Set(Result, response);
                context.Set(Response, response);
                context.JournalData.Add("Subject", subject!);
                context.JournalData.Add("ReplySubject", response.Subject);
                context.JournalData.Add("MessageLength", message.Length);
                success = true;
            }
        }
        catch (OperationCanceledException ex) when (timeout != null && !context.CancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Timed out awaiting NATS reply on subject '{Subject}'", subject);
            context.Set(Result, null);
            context.JournalData["Subject"] = subject!;
            context.JournalData["Error"] = "Timed out waiting for a reply";
            success = false;
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to send NATS request to subject '{Subject}'", subject);
            context.Set(Result, null);
            context.JournalData["Subject"] = subject!;
            context.JournalData["Error"] = ex.Message;
            success = false;
        }

        await context.CompleteActivityWithOutcomesAsync(success ? OutcomeSuccess : OutcomeFailure);
    }
}
