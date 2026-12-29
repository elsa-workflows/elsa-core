using System.Net;
using System.Text;
using System.Text.Json;
using Elsa.Api.Client.Shared.Models;
using Elsa.Studio.Labels.Client;
using Elsa.Studio.Labels.Models;
using Refit;
using Xunit;

namespace Elsa.Studio.Administration.Tests;

/// <summary>
/// <c>GET /labels</c> returns <c>totalCount</c>. Shared <see cref="ListResponse{T}"/> binds that into
/// <see cref="ListResponse{T}.Count"/> when JSON <c>count</c> is absent, without changing how <c>count</c>
/// payloads deserialize or how <see cref="ListResponse{T}"/> serializes.
/// </summary>
public sealed class LabelListContractTests
{
    private const string LabelsListPayload = """
        {"items":[{"id":"urgent","name":"Urgent","normalizedName":"urgent"}],"totalCount":3}
        """;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task ILabelsApi_ListAsync_ReadsTotalCountFromTheLabelsListPayload()
    {
        var api = RestService.For<ILabelsApi>(new HttpClient(new StaticJsonHandler(LabelsListPayload))
        {
            BaseAddress = new Uri("https://elsa.example.test")
        });

        var result = await api.ListAsync();

        Assert.Equal(3, result.Count);
        Assert.Equal("Urgent", Assert.Single(result.Items).Name);
    }

    [Fact]
    public void SharedListResponse_BindsTotalCountWhenCountIsAbsent()
    {
        var result = JsonSerializer.Deserialize<ListResponse<Label>>(LabelsListPayload, JsonOptions)!;

        Assert.Equal(3, result.Count);
        Assert.Equal("Urgent", Assert.Single(result.Items).Name);
    }

    [Fact]
    public void SharedListResponse_StillBindsCount()
    {
        var result = JsonSerializer.Deserialize<ListResponse<Label>>("""{"items":[],"count":7}""", JsonOptions)!;

        Assert.Equal(7, result.Count);
        Assert.Empty(result.Items);
    }

    [Fact]
    public void SharedListResponse_PrefersCountWhenBothArePresent()
    {
        var result = JsonSerializer.Deserialize<ListResponse<Label>>("""{"items":[],"count":0,"totalCount":9}""", JsonOptions)!;

        Assert.Equal(0, result.Count);
    }

    [Fact]
    public void SharedListResponse_SerializesCountAndOmitsTotalCount()
    {
        var json = JsonSerializer.Serialize(new ListResponse<Label>([], 4), JsonOptions);

        Assert.Contains("\"count\":4", json);
        Assert.DoesNotContain("totalCount", json);
    }

    private sealed class StaticJsonHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
    }
}
