using Elsa.Alterations.AlterationTypes;
using Elsa.Alterations.Core.Abstractions;
using Elsa.Alterations.Core.Contexts;
using JetBrains.Annotations;

namespace Elsa.Alterations.AlterationHandlers;

/// <summary>
/// Upgrades the version of the workflow instance.
/// </summary>
[UsedImplicitly]
public class CancelHandler : AlterationHandlerBase<Cancel>
{
    internal static readonly object AppliedKey = new();

    /// <inheritdoc />
    protected override ValueTask HandleAsync(AlterationContext context, Cancel alteration)
    {
        context.WorkflowExecutionContext.Cancel();
        context.WorkflowExecutionContext.TransientProperties[AppliedKey] = true;
        context.Succeed();
        return ValueTask.CompletedTask;
    }
}