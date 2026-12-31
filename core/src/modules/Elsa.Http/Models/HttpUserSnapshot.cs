using System.Security.Claims;

namespace Elsa.Http;

/// <summary>
/// A read-only view of the user on an inbound HTTP request.
/// </summary>
internal sealed class HttpUserSnapshot
{
    public HttpUserSnapshot(ClaimsPrincipal user)
    {
        Identity = user.Identity is { } identity ? new HttpIdentitySnapshot(identity) : null;
    }

    public HttpIdentitySnapshot? Identity { get; }
}
