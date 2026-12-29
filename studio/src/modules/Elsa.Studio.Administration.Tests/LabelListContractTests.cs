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
/// <c>GET /labels</c> returns <c>totalCount</c>. <see cref="ILabelsQueryApi"/> reads that contract.
/// Shared <see cref="ListResponse{T}"/> and <see cref="ILabelsApi.ListAsync(CancellationToken)"/> stay unchanged.
/// </summary>
public sealed class LabelListContractTests
{
    private const string LabelsListPayload = """
        {"items":[{"id":"urgent","name":"Urgent","normalizedName":"urgent"}],"totalCount":3}
        """;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Refit_ILabelsQueryApi_CallsTheEndpointAndReadsTotalCount()
    {
        var handler = new RecordingHandler(LabelsListPayload);
        var api = RestService.For<ILabelsQueryApi>(new HttpClient(handler)
        {
            BaseAddress = new Uri("https://elsa.example.test")
        });

        var result = await api.ListAsync(1, 10);

        Assert.NotNull(handler.Request);
        Assert.Equal(HttpMethod.Get, handler.Request.Method);
        Assert.Equal("/labels", handler.Request.RequestUri!.AbsolutePath);
        Assert.Contains("page=1", handler.Request.RequestUri.Query, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("pageSize=10", handler.Request.RequestUri.Query, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, result.TotalCount);
        Assert.Equal("Urgent", Assert.Single(result.Items).Name);
    }

    [Fact]
    public async Task Refit_ILabelsApi_ListAsync_DoesNotBindTotalCount()
    {
        var api = RestService.For<ILabelsApi>(new HttpClient(new RecordingHandler(LabelsListPayload))
        {
            BaseAddress = new Uri("https://elsa.example.test")
        });

        var result = await api.ListAsync();

        Assert.Equal(0, result.Count);
        Assert.Equal("Urgent", Assert.Single(result.Items).Name);
    }

    [Fact]
    public void SharedListResponse_DoesNotBindTotalCount()
    {
        var result = JsonSerializer.Deserialize<ListResponse<Label>>(LabelsListPayload, JsonOptions)!;

        Assert.Equal(0, result.Count);
        Assert.Equal("Urgent", Assert.Single(result.Items).Name);
    }

    [Fact]
    public void SharedListResponse_StillBindsCount()
    {
        var result = JsonSerializer.Deserialize<ListResponse<Label>>("""{"items":[],"count":7}""", JsonOptions)!;

        Assert.Equal(7, result.Count);
        Assert.Empty(result.Items);
    }

    private sealed class RecordingHandler(string json) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }
}
