using Elsa.Studio.Contracts;
using Elsa.Studio.Models;
using Elsa.Studio.UserTasks.Extensions;
using Elsa.Studio.UserTasks.Handlers;
using Elsa.Studio.UserTasks.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Studio.UserTasks.Tests;

/// <summary>
/// The <c>user-task-actions</c> hint is a contract with the server (<c>UserTask.ActionDefinitions</c>), so the
/// tests spell the literal instead of reading it from the constant.
/// </summary>
public class UserTaskActionsHandlerTests
{
    private readonly UserTaskActionsHandler _handler = new();

    [Theory]
    [InlineData("user-task-actions")]
    [InlineData("User-Task-Actions")]
    public void SupportsTheActionsHint_WithoutRegardToCase(string hint)
    {
        Assert.True(_handler.GetSupportsUIHint(hint));
        Assert.Equal("user-task-actions", UserTaskInputUIHints.Actions);
    }

    [Theory]
    [InlineData("dropdown")]
    [InlineData("dictionary")]
    [InlineData("")]
    public void DoesNotSupportOtherHints(string hint) => Assert.False(_handler.GetSupportsUIHint(hint));

    [Fact]
    public void KeepsTheLiteralSyntax() => Assert.Equal("Literal", _handler.UISyntax);

    [Fact]
    public void AddUserTasksModule_RegistersTheHandlerAsAnUIHintHandler()
    {
        var services = new ServiceCollection().AddUserTasksModule(new BackendApiConfig());

        Assert.Contains(services, x => x.ServiceType == typeof(IUIHintHandler) && x.ImplementationType == typeof(UserTaskActionsHandler));
    }
}
