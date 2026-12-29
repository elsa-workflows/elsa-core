namespace Elsa.Studio.Labels.Models;

/// <summary>
/// The JSON shape of <c>GET /labels</c>. That endpoint emits <c>totalCount</c>, not the shared
/// <c>ListResponse.Count</c> property, so the pager must read this type instead.
/// </summary>
public class ListLabelsResponse
{
    /// <summary>
    /// The labels on this page.
    /// </summary>
    public ICollection<Label> Items { get; set; } = [];

    /// <summary>
    /// The total number of labels matching the query, used by the table pager.
    /// </summary>
    public long TotalCount { get; set; }
}
