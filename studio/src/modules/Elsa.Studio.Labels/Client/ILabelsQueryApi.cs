using Elsa.Studio.Labels.Models;
using Refit;

namespace Elsa.Studio.Labels.Client;

/// <summary>
/// Paged <c>GET /labels</c> contract. Refit 10 cannot implement a default-interface
/// <c>[Get]</c> method (the stub is generated, then <c>RequestBuilder</c> throws
/// "No suitable Method found"), so paging lives here instead of on <see cref="ILabelsApi"/>.
/// </summary>
public interface ILabelsQueryApi
{
    /// <summary>
    /// Lists a page of labels. The endpoint takes zero-based <c>page</c> and <c>pageSize</c>
    /// and returns <c>totalCount</c>.
    /// </summary>
    [Get("/labels")]
    Task<ListLabelsResponse> ListAsync(int page, int pageSize, CancellationToken cancellationToken = default);
}
