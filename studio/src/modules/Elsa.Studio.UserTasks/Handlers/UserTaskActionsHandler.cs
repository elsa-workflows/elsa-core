using Elsa.Studio.Contracts;
using Elsa.Studio.Models;
using Elsa.Studio.UserTasks.Components;
using Elsa.Studio.UserTasks.Models;
using Microsoft.AspNetCore.Components;

namespace Elsa.Studio.UserTasks.Handlers;

/// <summary>
/// Renders the <c>user-task-actions</c> UI hint, the list editor of a user task's actions.
/// </summary>
internal class UserTaskActionsHandler : IUIHintHandler
{
    public bool GetSupportsUIHint(string uiHint) => string.Equals(uiHint, UserTaskInputUIHints.Actions, StringComparison.OrdinalIgnoreCase);

    // The editor stores a Literal expression whose content is a JSON array.
    public string UISyntax => WellKnownSyntaxNames.Literal;

    public RenderFragment DisplayInputEditor(DisplayInputEditorContext context)
    {
        return builder =>
        {
            builder.OpenComponent(0, typeof(UserTaskActionsEditor));
            builder.AddAttribute(1, nameof(UserTaskActionsEditor.EditorContext), context);
            builder.CloseComponent();
        };
    }
}
