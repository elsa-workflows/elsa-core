namespace Elsa.Studio.Labels.Models;

/// <summary>
/// The paged payload of <c>GET /labels</c>, which returns <c>totalCount</c> rather than <c>count</c>.
/// </summary>
public sealed class ListLabelsResponse
{
    /// <summary>
    /// The labels on this page.
    /// </summary>
    public ICollection<Label> Items { get; set; } = [];

    /// <summary>
    /// The total number of labels matching the request.
    /// </summary>
    public long TotalCount { get; set; }
}
