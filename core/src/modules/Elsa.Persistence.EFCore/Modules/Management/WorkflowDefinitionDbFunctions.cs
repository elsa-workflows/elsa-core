using System.Reflection;

namespace Elsa.Persistence.EFCore.Modules.Management;

/// <summary>
/// Database functions that a provider can map to change how <see cref="EFCoreWorkflowDefinitionStore"/> compares stored values.
/// </summary>
public static class WorkflowDefinitionDbFunctions
{
    internal static readonly MethodInfo JsonTextEqualsMethod = typeof(WorkflowDefinitionDbFunctions).GetMethod(nameof(JsonTextEquals))!;

    /// <summary>
    /// Compares the text of a stored JSON document exactly with the expected text.
    /// </summary>
    /// <remarks>
    /// A provider whose <c>StringData</c> column is a native JSON type maps this function in the management model,
    /// because a JSON object does not compare with a text bind. The comparison must stay exact rather than by value:
    /// callers verify the text they loaded, and a rewrite that only reorders keys changes that text. When the function
    /// is not mapped, the store compares <c>StringData</c> as text. The function can only be used inside a query.
    /// </remarks>
    public static bool JsonTextEquals(string? stored, string? expected) =>
        throw new InvalidOperationException($"{nameof(JsonTextEquals)} can only be used in a database query.");
}
