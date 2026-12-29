using Elsa.Expressions.Models;
using Elsa.Sql.Contracts;
using Elsa.Sql.Models;

namespace Elsa.Sql.UnitTests.Contracts;

public class ISqlEvaluatorCompatibilityTests
{
    [Fact]
    public async Task CustomImplementationOfOriginalSignature_SatisfiesContractAndIgnoresNewParameters()
    {
        ISqlEvaluator evaluator = new LegacySqlEvaluator();

        var result = await evaluator.EvaluateAsync(
            "SELECT {{Input.Id}}",
            null!,
            ExpressionEvaluatorOptions.Empty,
            "SqlServer",
            "Server=.;Database=secret;",
            CancellationToken.None);

        Assert.Equal("SELECT {{Input.Id}}", result.Query);
        Assert.Empty(result.Parameters);
    }

    /// <summary>
    /// A custom evaluator that only implements the original signature, as existing
    /// third-party implementations do. The new overload must remain optional via its default.
    /// </summary>
    private sealed class LegacySqlEvaluator : ISqlEvaluator
    {
        public Task<EvaluatedQuery> EvaluateAsync(
            string expression,
            ExpressionExecutionContext context,
            ExpressionEvaluatorOptions options,
            CancellationToken cancellationToken = default)
            => Task.FromResult(new EvaluatedQuery(expression));
    }
}
