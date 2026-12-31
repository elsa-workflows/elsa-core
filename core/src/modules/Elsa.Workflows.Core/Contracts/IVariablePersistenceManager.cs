namespace Elsa.Workflows;

/// <summary>
/// Helps managing the persistence of variables.
/// </summary>
public interface IVariablePersistenceManager
{
    /// <summary>
    /// Loads the variables into the specified <see cref="WorkflowExecutionContext"/>.
    /// </summary>
    /// <param name="context"></param>
    /// <param name="excludeTags"></param>
    /// <returns></returns>
    Task LoadVariablesAsync(WorkflowExecutionContext context, IEnumerable<string>? excludeTags = default);

    /// <summary>
    /// Persists all persistable variables from the specified <see cref="WorkflowExecutionContext"/>. 
    /// </summary>
    Task SaveVariablesAsync(WorkflowExecutionContext context);

    /// <summary>
    /// Persists all persistable variables from the specified <see cref="WorkflowExecutionContext"/> using the given cancellation token.
    /// </summary>
    /// <remarks>
    /// The default implementation calls <see cref="SaveVariablesAsync(WorkflowExecutionContext)"/>, which uses the context's token.
    /// </remarks>
    Task SaveVariablesAsync(WorkflowExecutionContext context, CancellationToken cancellationToken) => SaveVariablesAsync(context);

    /// <summary>
    /// Deletes the specified variables from the <see cref="ActivityExecutionContext"/>.
    /// </summary>
    /// <param name="context"></param>
    /// <param name="includeTags"></param>
    /// <returns></returns>
    Task DeleteVariablesAsync(ActivityExecutionContext context, IEnumerable<string>? includeTags = default);
    
    /// <summary>
    /// Deletes the specified variables from the <see cref="WorkflowExecutionContext"/>.
    /// </summary>
    /// <param name="context"></param>
    /// <param name="includeTags"></param>
    /// <returns></returns>
    Task DeleteVariablesAsync(WorkflowExecutionContext context, IEnumerable<string>? includeTags = default);
}