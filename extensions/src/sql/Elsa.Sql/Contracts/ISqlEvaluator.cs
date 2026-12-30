using Elsa.Expressions.Models;
using Elsa.Sql.Models;
using JetBrains.Annotations;

namespace Elsa.Sql.Contracts;

/// <summary>
/// Evaluates SQL expressions.
/// </summary>
[PublicAPI]
public interface ISqlEvaluator
{
    /// <summary>
    /// Evaluates a SQL expression.
    /// </summary>
    /// <param name="expression">The expression to evaluate.</param>
    /// <param name="context">The context in which the expression is evaluated.</param>
    /// <param name="options">A set of options.</param>
    /// <param name="cancellationToken">An optional cancellation token.</param>
    /// <returns>The <see cref="EvaluatedQuery"/> result.</returns>
    Task<EvaluatedQuery> EvaluateAsync(
        string expression,
        ExpressionExecutionContext context,
        ExpressionEvaluatorOptions options,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Evaluates a SQL expression using the given client and connection string.
    /// Existing implementations keep working via this default, which delegates to
    /// <see cref="EvaluateAsync(string, ExpressionExecutionContext, ExpressionEvaluatorOptions, CancellationToken)"/>.
    /// </summary>
    /// <param name="expression">The expression to evaluate.</param>
    /// <param name="context">The context in which the expression is evaluated.</param>
    /// <param name="options">A set of options.</param>
    /// <param name="client">The already evaluated database client name.</param>
    /// <param name="connectionString">The already evaluated connection string. Must not be persisted or logged.</param>
    /// <param name="cancellationToken">An optional cancellation token.</param>
    /// <returns>The <see cref="EvaluatedQuery"/> result.</returns>
    Task<EvaluatedQuery> EvaluateAsync(
        string expression,
        ExpressionExecutionContext context,
        ExpressionEvaluatorOptions options,
        string? client,
        string? connectionString,
        CancellationToken cancellationToken = default)
        => EvaluateAsync(expression, context, options, cancellationToken);
}