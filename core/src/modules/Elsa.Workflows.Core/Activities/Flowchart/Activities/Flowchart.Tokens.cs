using Elsa.Extensions;
using Elsa.Workflows.Activities.Flowchart.Extensions;
using Elsa.Workflows.Activities.Flowchart.Models;
using Elsa.Workflows.Options;
using Elsa.Workflows.Signals;

namespace Elsa.Workflows.Activities.Flowchart.Activities;

public partial class Flowchart
{
    private const string TokenStoreKey = "Flowchart.Tokens";

    private async ValueTask OnChildCompletedTokenBasedLogicAsync(ActivityCompletedContext ctx)
    {
        var flowContext = ctx.TargetContext;
        var completedActivity = ctx.ChildContext.Activity;
        var flowGraph = flowContext.GetFlowGraph();
        var tokens = GetTokenList(flowContext);

        // If the completed activity is a terminal node, complete the flowchart immediately.
        if (completedActivity is ITerminalNode)
        {
            tokens.Clear();
            await flowContext.CompleteActivityAsync();
            return;
        }

        // Emit tokens for active outcomes.
        var outcomes = (ctx.Result as Outcomes ?? Outcomes.Default).Names;
        var outboundConnections = flowGraph.GetOutboundConnections(completedActivity);
        var activeOutboundConnections = outboundConnections.Where(x => outcomes.Contains(x.Source.Port)).Distinct().ToList();

        foreach (var connection in activeOutboundConnections)
            tokens.Add(Token.Create(connection.Source.Activity, connection.Target.Activity, connection.Source.Port));

        // Consume inbound tokens to the completed activity.
        var inboundTokens = tokens.Where(t => t.ToActivityId == completedActivity.Id && t is { Consumed: false, Blocked: false }).ToList();
        foreach (var t in inboundTokens)
            t.Consume();

        // The activation wave for the completed activity is decided once it completes.
        // Clear blocked inbound tokens so future activations (e.g. via loop-back edges) are not swallowed by stale blocks.
        tokens.RemoveWhere(t => t.ToActivityId == completedActivity.Id && t.Blocked);

        // Schedule next activities based on merge modes.
        foreach (var connection in activeOutboundConnections)
        {
            var targetActivity = connection.Target.Activity;
            MergeMode? mergeMode;

            if (targetActivity is FlowJoin)
            {
                // Evaluate the join's Mode once and use that value for the whole decision.
                var joinMode = await GetMergeModeAsync(flowContext, targetActivity);

                // A FlowJoin in WaitAllActive mode waits for every branch that is still active upstream and ignores branches that
                // never activated (e.g. the untaken side of an exclusive decision). None of the merge modes below does both.
                if (joinMode == FlowJoinMode.WaitAllActive)
                {
                    if (IsWaitAllActiveJoinReady(flowContext, flowGraph, tokens, targetActivity))
                        await ScheduleWaitAllActiveJoinAsync(ctx, targetActivity);

                    continue;
                }

                mergeMode = joinMode.ToMergeMode();
            }
            else
            {
                mergeMode = targetActivity.GetMergeMode();
            }

            switch (mergeMode)
            {
                case MergeMode.Cascade:
                case MergeMode.Race:
                    // Check for existing blocked token on this specific connection.
                    var existingBlockedToken = tokens.FirstOrDefault(t =>
                        t.ToActivityId == targetActivity.Id &&
                        t.FromActivityId == connection.Source.Activity.Id &&
                        t.Outcome == connection.Source.Port &&
                        t.Blocked);

                    if (existingBlockedToken == null)
                    {
                        // Schedule the target.
                        var options = new ScheduleWorkOptions
                        {
                            CompletionCallback = OnChildCompletedTokenBasedLogicAsync,
                            SchedulingActivityExecutionId = ctx.ChildContext.Id
                        };
                        await flowContext.ScheduleActivityAsync(targetActivity, options);

                        // Cancel the losing branches only after the target is scheduled. Cancelling first leaves the flowchart
                        // without pending work, so its cancel handler completes it before the join runs (#8464).
                        if (mergeMode == MergeMode.Race)
                        {
                            await flowContext.CancelInboundAncestorsAsync(targetActivity);
                        }

                        // Block other inbound connections (adjust per mode if needed).
                        var otherInboundConnections = flowGraph.GetForwardInboundConnections(targetActivity)
                            .Where(x => x.Source.Activity != completedActivity)
                            .ToList();

                        foreach (var inboundConnection in otherInboundConnections)
                        {
                            var blockedToken = Token.Create(inboundConnection.Source.Activity, inboundConnection.Target.Activity, inboundConnection.Source.Port).Block();
                            tokens.Add(blockedToken);
                        }
                    }
                    else
                    {
                        if (mergeMode == MergeMode.Race)
                        {
                            await flowContext.CancelInboundAncestorsAsync(targetActivity);
                        }

                        // Consume the block without scheduling.
                        existingBlockedToken.Consume();
                    }

                    break;

                case MergeMode.Merge:
                    // Wait for tokens from all forward inbound connections.
                    // Unlike Converge, this ignores backward connections (loops).
                    // Schedule on arrival for <=1 forward inbound (e.g., loops, sequential).
                    var inboundConnectionsMerge = flowGraph.GetForwardInboundConnections(targetActivity);

                    if (inboundConnectionsMerge.Count > 1)
                    {
                        var hasAllTokens = inboundConnectionsMerge.All(inbound =>
                            tokens.Any(t =>
                                t is { Consumed: false, Blocked: false } &&
                                t.FromActivityId == inbound.Source.Activity.Id &&
                                t.ToActivityId == targetActivity.Id &&
                                t.Outcome == inbound.Source.Port
                            )
                        );

                        if (hasAllTokens)
                        {
                            var options = new ScheduleWorkOptions
                            {
                                CompletionCallback = OnChildCompletedTokenBasedLogicAsync,
                                SchedulingActivityExecutionId = ctx.ChildContext.Id
                            };
                            await flowContext.ScheduleActivityAsync(targetActivity, options);
                        }
                    }
                    else
                    {
                        var options = new ScheduleWorkOptions
                        {
                            CompletionCallback = OnChildCompletedTokenBasedLogicAsync,
                            SchedulingActivityExecutionId = ctx.ChildContext.Id
                        };
                        await flowContext.ScheduleActivityAsync(targetActivity, options);
                    }

                    break;

                case MergeMode.Converge:
                    // Strictest mode: Wait for tokens from ALL inbound connections (forward + backward).
                    // Requires every possible inbound path to execute before proceeding.
                    var allInboundConnectionsConverge = flowGraph.GetInboundConnections(targetActivity);

                    if (allInboundConnectionsConverge.Count > 1)
                    {
                        var hasAllTokens = allInboundConnectionsConverge.All(inbound =>
                            tokens.Any(t =>
                                t is { Consumed: false, Blocked: false } &&
                                t.FromActivityId == inbound.Source.Activity.Id &&
                                t.ToActivityId == targetActivity.Id &&
                                t.Outcome == inbound.Source.Port
                            )
                        );

                        if (hasAllTokens)
                        {
                            var options = new ScheduleWorkOptions
                            {
                                CompletionCallback = OnChildCompletedTokenBasedLogicAsync,
                                SchedulingActivityExecutionId = ctx.ChildContext.Id
                            };
                            await flowContext.ScheduleActivityAsync(targetActivity, options);
                        }
                    }
                    else
                    {
                        var options = new ScheduleWorkOptions
                        {
                            CompletionCallback = OnChildCompletedTokenBasedLogicAsync,
                            SchedulingActivityExecutionId = ctx.ChildContext.Id
                        };
                        await flowContext.ScheduleActivityAsync(targetActivity, options);
                    }

                    break;

                case MergeMode.Stream:
                default:
                    // Flows freely - approximation that proceeds when upstream completes, ignoring dead paths.
                    var inboundConnectionsStream = flowGraph.GetForwardInboundConnections(targetActivity);
                    var hasUnconsumed = inboundConnectionsStream.Any(inbound =>
                        tokens.Any(t => !t.Consumed && !t.Blocked && t.ToActivityId == inbound.Source.Activity.Id)
                    );

                    if (!hasUnconsumed)
                    {
                        var options = new ScheduleWorkOptions
                        {
                            CompletionCallback = OnChildCompletedTokenBasedLogicAsync,
                            SchedulingActivityExecutionId = ctx.ChildContext.Id
                        };
                        await flowContext.ScheduleActivityAsync(targetActivity, options);
                    }
                    break;
            }
        }

        // A WaitAllActive join can also become ready after a completion that does not target it, e.g. when a decision upstream
        // takes a path around the join. Revisit the joins that already hold a token and were not decided above.
        var waitingJoins = tokens
            .Where(t => t is { Consumed: false, Blocked: false })
            .Select(t => t.ToActivityId)
            .Distinct()
            .Select(id => Activities.FirstOrDefault(x => x.Id == id))
            .OfType<FlowJoin>()
            .Where(join => activeOutboundConnections.All(c => c.Target.Activity != join))
            .ToList();

        foreach (var join in waitingJoins)
        {
            if (IsWaitAllActiveJoinReady(flowContext, flowGraph, tokens, join) && await GetMergeModeAsync(flowContext, join) == FlowJoinMode.WaitAllActive)
                await ScheduleWaitAllActiveJoinAsync(ctx, join);
        }

        // Complete flowchart if no pending work.
        if (!flowContext.HasPendingWork())
        {
            tokens.Clear();
            await flowContext.CompleteActivityAsync();
        }

        // Purge consumed tokens for the completed activity.
        tokens.RemoveWhere(t => t.ToActivityId == completedActivity.Id && t.Consumed);
    }

    private static bool IsWaitAllActiveJoinReady(ActivityExecutionContext flowContext, FlowGraph flowGraph, List<Token> tokens, IActivity join)
    {
        return !IsScheduled(flowContext, join) && !HasActiveUpstreamWork(flowContext, flowGraph, tokens, join);
    }

    private async ValueTask ScheduleWaitAllActiveJoinAsync(ActivityCompletedContext ctx, IActivity join)
    {
        var options = new ScheduleWorkOptions
        {
            CompletionCallback = OnChildCompletedTokenBasedLogicAsync,
            SchedulingActivityExecutionId = ctx.ChildContext.Id
        };
        await ctx.TargetContext.ScheduleActivityAsync(join, options);
    }

    /// <summary>
    /// Rule: the join waits for reached-but-unfinished work on a forward path to it, and for scheduled or running work that
    /// reaches it only over a loop-back while one of its forward inbound connections has not delivered a token yet.
    /// </summary>
    private static bool HasActiveUpstreamWork(ActivityExecutionContext flowContext, FlowGraph flowGraph, List<Token> tokens, IActivity join)
    {
        // Activities the join reaches over forward connections run after the join, in this activation or a later loop iteration.
        var downstream = new HashSet<IActivity> { join };
        var pending = new Queue<IActivity>();
        pending.Enqueue(join);

        while (pending.Count > 0)
        {
            foreach (var outbound in flowGraph.GetOutboundConnections(pending.Dequeue()).Where(c => IsForwardConnection(flowGraph, c)))
            {
                if (downstream.Add(outbound.Target.Activity))
                    pending.Enqueue(outbound.Target.Activity);
            }
        }

        // Walk inbound connections backwards from the join. A downstream activity is skipped when it is reached over a forward
        // connection (e.g. j2 after j1 in a loop), because it cannot run before the join. It is kept when it is reached over a
        // loop-back connection, because then it is part of a loop that returns to the join's inbound path
        // (e.g. Review -> Rework -> Review -> Join, even when the join also connects to Rework).
        var upstream = new HashSet<IActivity>();
        var toVisit = new Queue<IActivity>();
        toVisit.Enqueue(join);

        while (toVisit.Count > 0)
        {
            foreach (var inbound in flowGraph.GetInboundConnections(toVisit.Dequeue()))
            {
                var source = inbound.Source.Activity;

                if (downstream.Contains(source) && IsForwardConnection(flowGraph, inbound))
                    continue;

                if (upstream.Add(source))
                    toVisit.Enqueue(source);
            }
        }

        // Tokens waiting at the join itself are not upstream work.
        upstream.Remove(join);

        // Work on a forward path to the join always counts.
        // Work that reaches the join only over a loop-back counts only while it is scheduled or running and the join is still
        // missing a forward input (e.g. Rework suspended in a loop before Review -> Join has delivered). Once every forward input
        // has arrived, such work belongs to the join's next activation. When two sibling joins feed the loop decision, each
        // reaches the other's branches over the loop-back (b1 -> j2 -> decision -> fork -> a1 -> j1), so without these limits
        // each join would wait on the other (or on its suspended branch).
        var forwardAncestors = flowGraph.GetAncestorActivities(join);
        var activeTokens = tokens.Where(t => t is { Consumed: false, Blocked: false }).ToList();
        var targetedIds = activeTokens.Select(t => t.ToActivityId).ToHashSet();
        var joinHasEveryForwardInput = flowGraph.GetForwardInboundConnections(join).All(inbound =>
            activeTokens.Any(t =>
                t.ToActivityId == join.Id &&
                t.FromActivityId == inbound.Source.Activity.Id &&
                t.Outcome == inbound.Source.Port));

        return upstream.Any(activity =>
            targetedIds.Contains(activity.Id) &&
            (forwardAncestors.Contains(activity) || (!joinHasEveryForwardInput && IsScheduledOrRunning(flowContext, activity))));
    }

    private static bool IsScheduledOrRunning(ActivityExecutionContext flowContext, IActivity activity)
    {
        return IsScheduled(flowContext, activity) || flowContext.Children.Any(x => x.Activity == activity && x.Status == ActivityStatus.Running);
    }

    /// <summary>
    /// A connection is forward when it is part of the forward traversal from the start. Unlike IsBackwardConnection, this does
    /// not compute whether a backward connection is a valid loop.
    /// </summary>
    private static bool IsForwardConnection(FlowGraph flowGraph, Connection connection) =>
        flowGraph.GetForwardInboundConnections(connection.Target.Activity).Contains(connection);

    private static bool IsScheduled(ActivityExecutionContext flowContext, IActivity activity)
    {
        return flowContext.WorkflowExecutionContext.Scheduler.List().Any(workItem => workItem.Owner == flowContext && workItem.Activity == activity);
    }

    private async ValueTask OnTokenFlowActivityCanceledAsync(CancelSignal signal, SignalContext context)
    {
        var flowchartContext = context.ReceiverActivityExecutionContext;
        var cancelledActivityContext = context.SenderActivityExecutionContext;

        // Remove all tokens from and to this activity.
        var tokenList = GetTokenList(flowchartContext);
        tokenList.RemoveWhere(x => x.FromActivityId == cancelledActivityContext.Activity.Id || x.ToActivityId == cancelledActivityContext.Activity.Id);
        await CompleteIfNoPendingWorkAsync(flowchartContext);
    }

    internal List<Token> GetTokenList(ActivityExecutionContext context)
    {
        if (context.Properties.TryGetValue(TokenStoreKey, out var obj) && obj is List<Token> list)
            return list;

        var newList = new List<Token>();
        context.Properties[TokenStoreKey] = newList;
        return newList;
    }
}