using Elsa.Workflows;

namespace Elsa.Expressions.Liquid.Helpers;

/// <summary>
/// A model that is passed to Liquid templates when rendering an activity.
/// </summary>
[Obsolete("Not used by Elsa. Removed in the next major version.")]
public record LiquidActivityModel(ActivityExecutionContext ActivityExecutionContext, string? ActivityName, string? ActivityId)
{
}