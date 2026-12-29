using System.Text.Json.Serialization;
using Elsa.Api.Client.Converters;

namespace Elsa.Api.Client.Shared.Models;

/// <summary>
/// Represents a generic list response that offers a unified format for returning list of things from API endpoints.
/// </summary>
/// <remarks>
/// Deserialization prefers JSON <c>count</c>. When that property is absent, <c>totalCount</c> is used so
/// endpoints such as <c>GET /labels</c> populate <see cref="Count"/> without a dedicated response type.
/// Serialization still emits <c>count</c> only.
/// </remarks>
[JsonConverter(typeof(ListResponseJsonConverterFactory))]
public record ListResponse<T>(ICollection<T> Items, long Count);