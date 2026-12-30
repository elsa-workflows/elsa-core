using System.Collections.ObjectModel;
using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace Elsa.Http.UnitTests;

public class HttpRequestSnapshotTests
{
    [Fact]
    public void Constructor_OmitsCredentialHeaders_AndKeepsOrdinaryHeaders()
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers.Authorization = "secret";
        httpContext.Request.Headers.Cookie = "secret";
        httpContext.Request.Headers["X-Api-Key"] = "secret";
        httpContext.Request.Headers["X-Request-Id"] = "abc";

        var snapshot = new HttpRequestSnapshot(httpContext.Request);

        Assert.False(snapshot.Headers.ContainsKey("Authorization"));
        Assert.False(snapshot.Headers.ContainsKey("Cookie"));
        Assert.False(snapshot.Headers.ContainsKey("X-Api-Key"));
        Assert.Equal("abc", snapshot.Headers["X-Request-Id"]);
        Assert.Equal("abc", snapshot.Headers["x-request-id"]);
        Assert.True(snapshot.Headers.TryGetValue("X-REQUEST-ID", out var value));
        Assert.Equal("abc", value);
    }

    [Fact]
    public void Constructor_CopiesRouteValues_AsStrings()
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.RouteValues["id"] = 42;
        httpContext.Request.RouteValues["name"] = "widget";

        var snapshot = new HttpRequestSnapshot(httpContext.Request);

        Assert.Equal("42", snapshot.RouteValues["id"]);
        Assert.Equal("widget", snapshot.RouteValues["NAME"]);
    }

    [Fact]
    public void MissingHeader_ReturnsNull()
    {
        var snapshot = new HttpRequestSnapshot(new DefaultHttpContext().Request);
        Assert.Null(snapshot.Headers["Authorization"]);
        Assert.False(snapshot.Headers.ContainsKey("Authorization"));
    }

    [Fact]
    public void Headers_AreReadOnly_IncludingKeysAndValues()
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["X-Request-Id"] = "abc";
        var snapshot = new HttpRequestSnapshot(httpContext.Request);

        Assert.True(((IDictionary<string, string>)snapshot.Headers).IsReadOnly);
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, string>)snapshot.Headers).Add("x", "y"));
        Assert.Throws<NotSupportedException>(() => ((ICollection<string>)snapshot.Headers.Keys).Add("x"));
        Assert.Throws<NotSupportedException>(() => ((ICollection<string>)snapshot.Headers.Values).Add("y"));
        Assert.IsAssignableFrom<ReadOnlyDictionary<string, string>>(snapshot.Headers);
    }

    [Fact]
    public void UserIdentity_UsesUsualShape()
    {
        var httpContext = new DefaultHttpContext();
        var identity = new ClaimsIdentity("test");
        identity.AddClaim(new Claim(ClaimTypes.Name, "alice"));
        httpContext.User = new ClaimsPrincipal(identity);

        var snapshot = new HttpRequestSnapshot(httpContext.Request);

        Assert.Equal("alice", snapshot.HttpContext?.User.Identity?.Name);
        Assert.True(snapshot.HttpContext?.User.Identity?.IsAuthenticated);
    }

    [Fact]
    public void PathQueryHostAndRemoteAddress_MatchRequest()
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Path = "/widgets/1";
        httpContext.Request.QueryString = new QueryString("?q=red");
        httpContext.Request.Host = new HostString("example.com");
        httpContext.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.5");

        var snapshot = new HttpRequestSnapshot(httpContext.Request);

        Assert.Equal("/widgets/1", snapshot.Path.Value);
        Assert.Equal("?q=red", snapshot.QueryString.Value);
        Assert.Equal("example.com", snapshot.Host.Value);
        Assert.Equal(IPAddress.Parse("203.0.113.5"), snapshot.HttpContext?.Connection.RemoteIpAddress);
    }
}
