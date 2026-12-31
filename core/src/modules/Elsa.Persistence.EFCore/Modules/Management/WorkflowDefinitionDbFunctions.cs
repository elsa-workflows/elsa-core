using System.Reflection;

namespace Elsa.Persistence.EFCore.Modules.Management;

/// <summary>
/// Database functions that a provider in this repository can map to change how <see cref="EFCoreWorkflowDefinitionStore"/>
/// compares stored values. Internal, so it is not a public extension point.
/// </summary>
internal static class WorkflowDefinitionDbFunctions
{
    internal static readonly MethodInfo JsonTextEqualsMethod = typeof(WorkflowDefinitionDbFunctions).GetMethod(nameof(JsonTextEquals))!;

    /// <summary>
    /// Compares a stored JSON document exactly with the expected one, as the provider serializes them.
    /// </summary>
    /// <remarks>
    /// A provider whose <c>StringData</c> column is a native JSON type maps this function in the management model,
    /// because a JSON object does not compare with a text bind. Such a provider normalizes both documents the same way
    /// before comparing them, so the comparison is exact on the database's own serialization, not on the client's text.
    /// That is the text a caller loads and hashes, such as the BPMN ETag, so the two agree. Keep it exact: do not
    /// replace it with a value comparison such as <c>JSON_EQUAL</c>, which ignores key order, or with a plain text bind,
    /// which never matches a JSON column. When the function is not mapped, the store compares <c>StringData</c> as text.
    /// The function can only be used inside a query.
    /// </remarks>
    public static bool JsonTextEquals(string? stored, string? expected) =>
        throw new InvalidOperationException($"{nameof(JsonTextEquals)} can only be used in a database query.");
}
