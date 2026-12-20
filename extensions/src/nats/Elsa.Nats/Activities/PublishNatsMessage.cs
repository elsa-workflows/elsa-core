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

namespace Elsa.Nats.Activities;

/// <summary>
/// Publishes a message via NATS onto a specified subject.
/// </summary>
[Activity(
    Namespace = "Elsa",
    Category = "NATS",
    DisplayName = "Publish NATS message",
    Description = "Publishes a message via NATS onto a specified subject.")]
[FlowNode(OutcomeSuccess, OutcomeFailure)]
public class PublishNatsMessage : Activity<bool>
{
    private const string OutcomeSuccess = "Success";
    private const string OutcomeFailure = "Failure";

    /// <inheritdoc />
    public PublishNatsMessage([CallerFilePath] string? source = null, [CallerLineNumber] int? line = null) : base(source, line)
    {
    }

    /// <summary>The name of the NATS connection to publish on.</summary>
    [Input(
        DisplayName = "Connection Name",
        Description = "The name of the NATS connection to use, as configured in the module options. Defaults to 'Default'.",
        UIHandler = typeof(NatsConnectionDropdownOptionsProvider),
        UIHint = InputUIHints.DropDown)]
    public Input<string?> ConnectionName { get; set; } = default!;

    /// <summary>The subject to publish to. Wildcards are not allowed when publishing.</summary>
    [Input(
        DisplayName = "Subject",
        Description = "The subject to publish to.")]
    public Input<string> Subject { get; set; } = default!;

    /// <summary>The message payload to publish.</summary>
    [Input(
        DisplayName = "Message",
        Description = "The message to publish.",
        UIHint = InputUIHints.MultiLine)]
    public Input<string> Message { get; set; } = default!;

    /// <summary>Optional message headers.</summary>
    [Input(
        DisplayName = "Headers",
        Description = "Optional headers to include with the message.")]
    public Input<IDictionary<string, object>?> Headers { get; set; } = default!;

    /// <summary>
    /// An optional reply-to subject. Set this when publishing a reply to a <see cref="NatsMessageReceived"/>
    /// message whose <c>ReplyTo</c> was populated by a requester.
    /// </summary>
    [Input(
        DisplayName = "Reply To",
        Description = "Optional reply subject. Use the ReplyTo value of a received request message to respond to it.")]
    public Input<string?> ReplyTo { get; set; } = default!;

    /// <inheritdoc />
    protected override async ValueTask ExecuteAsync(ActivityExecutionContext context)
    {
        var logger = context.GetRequiredService<ILogger<PublishNatsMessage>>();
        var connectionFactory = context.GetRequiredService<INatsConnectionFactory>();

        var connectionName = context.Get(ConnectionName);
        var subject = context.Get(Subject);
        var message = context.Get(Message);
        var headers = context.Get(Headers);
        var replyTo = context.Get(ReplyTo);

        if (!NatsSubjects.IsValidPublishSubject(subject))
        {
            context.AddExecutionLogEntry("Precondition Failed", "The subject is required and must not contain wildcards or empty tokens.");
            context.Set(Result, false);
            await context.CompleteActivityWithOutcomesAsync(OutcomeFailure);
            return;
        }

        if (message == null)
        {
            context.AddExecutionLogEntry("Precondition Failed", "The message is required (cannot be null).");
            context.Set(Result, false);
            await context.CompleteActivityWithOutcomesAsync(OutcomeFailure);
            return;
        }

        try
        {
            var connection = await connectionFactory.CreateConnectionAsync(connectionName, context.CancellationToken);

            await connection.PublishAsync<byte[]>(
                subject: subject!,
                data: Encoding.UTF8.GetBytes(message),
                headers: NatsMsgExtensions.ToNatsHeaders(headers),
                replyTo: string.IsNullOrWhiteSpace(replyTo) ? null : replyTo,
                cancellationToken: context.CancellationToken);

            context.Set(Result, true);
            context.JournalData.Add("Subject", subject!);
            context.JournalData.Add("MessageLength", message.Length);

            await context.CompleteActivityWithOutcomesAsync(OutcomeSuccess);
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to publish NATS message to subject '{Subject}'", subject);
            context.Set(Result, false);
            context.JournalData.Add("Subject", subject!);
            context.JournalData.Add("Error", ex.Message);

            await context.CompleteActivityWithOutcomesAsync(OutcomeFailure);
        }
    }
}
