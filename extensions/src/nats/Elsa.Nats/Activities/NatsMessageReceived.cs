using System.Runtime.CompilerServices;
using Elsa.Expressions.Models;
using Elsa.Extensions;
using Elsa.Nats.Models;
using Elsa.Nats.Options;
using Elsa.Nats.Stimuli;
using Elsa.Nats.UIHints;
using Elsa.Nats.Utilities;
using Elsa.Workflows;
using Elsa.Workflows.Attributes;
using Elsa.Workflows.Models;
using Elsa.Workflows.UIHints;

namespace Elsa.Nats.Activities;

/// <summary>
/// A trigger that executes when a message is received on one or more NATS subjects.
/// </summary>
[Activity(
    Namespace = "Elsa",
    Category = "NATS",
    DisplayName = "NATS Message Received",
    Description = "Executes when a message is received on one or more NATS subjects.")]
public class NatsMessageReceived : Trigger<object>
{
    internal const string InputKey = "TransportMessage";

    /// <inheritdoc />
    public NatsMessageReceived([CallerFilePath] string? source = null, [CallerLineNumber] int? line = null) : base(source, line)
    {
    }

    /// <summary>The NATS connection to subscribe on.</summary>
    [Input(
        DisplayName = "Connection Name",
        Description = "The NATS connection to subscribe on, as configured in the module options. Defaults to 'Default'.",
        UIHandler = typeof(NatsConnectionDropdownOptionsProvider),
        UIHint = InputUIHints.DropDown)]
    public Input<string?> ConnectionName { get; set; } = null!;

    /// <summary>One or more subject patterns to listen on. Supports the NATS '*' and '&gt;' wildcards.</summary>
    [Input(
        DisplayName = "Subjects",
        Description = "The subject patterns to subscribe to. Supports the NATS single-token (*) and multi-token (>) wildcards.",
        UIHint = InputUIHints.MultiText)]
    public Input<ICollection<string>> Subjects { get; set; } = null!;

    /// <summary>
    /// An optional queue group. When specified, the subscription joins the group so that
    /// messages are load-balanced across its members instead of delivered to every subscriber.
    /// </summary>
    [Input(
        DisplayName = "Queue Group",
        Description = "Optional queue group to subscribe with for load-balanced delivery.")]
    public Input<string?> QueueGroup { get; set; } = null!;

    /// <summary>The received NATS message.</summary>
    [Output(
        DisplayName = "Received NATS Message",
        Description = "An object representing the received NATS message consisting of Subject, Message, ReplyTo and Headers.")]
    public Output<NatsMessage> TransportMessage { get; set; } = null!;

    /// <inheritdoc />
    protected override async ValueTask ExecuteAsync(ActivityExecutionContext context)
    {
        if (context.IsTriggerOfWorkflow())
        {
            await ResumeAsync(context);
        }
        else
        {
            context.CreateBookmark(GetStimulus(context.ExpressionExecutionContext), ResumeAsync, includeActivityInstanceId: false);
        }
    }

    /// <inheritdoc />
    protected override object GetTriggerPayload(TriggerIndexingContext context) => GetStimulus(context.ExpressionExecutionContext);

    private async ValueTask ResumeAsync(ActivityExecutionContext context)
    {
        var receivedMessage = context.GetWorkflowInput<NatsMessage>(InputKey);

        context.Set(TransportMessage, receivedMessage);
        context.SetResult(receivedMessage.Message);

        await context.CompleteActivityAsync();
    }

    private NatsMessageReceivedStimulus GetStimulus(ExpressionExecutionContext context)
    {
        var connectionName = ConnectionName.GetOrDefault(context) ?? NatsOptions.DefaultConnectionName;
        var subjects = Subjects.GetOrDefault(context) ?? [];
        var queueGroup = QueueGroup.GetOrDefault(context);

        if (subjects.Count == 0)
        {
            throw new InvalidOperationException("At least one subject pattern must be specified.");
        }

        var invalidSubject = subjects.FirstOrDefault(s => !NatsSubjects.IsValidPattern(s));

        if (invalidSubject != null)
        {
            throw new InvalidOperationException(
                $"Invalid NATS subject pattern '{invalidSubject}'. Subjects are dot-separated tokens; '*' must be a whole token and '>' must be the final token.");
        }

        return new NatsMessageReceivedStimulus
        {
            ConnectionName = connectionName,
            Subjects = subjects.Distinct().ToList(),
            QueueGroup = string.IsNullOrWhiteSpace(queueGroup) ? null : queueGroup,
        };
    }
}
