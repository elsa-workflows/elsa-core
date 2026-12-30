using System.Security.Principal;

namespace Elsa.Http;

/// <summary>
/// A read-only view of <see cref="IIdentity"/> for an inbound HTTP request.
/// </summary>
internal sealed class HttpIdentitySnapshot
{
    public HttpIdentitySnapshot(IIdentity identity)
    {
        Name = identity.Name;
        IsAuthenticated = identity.IsAuthenticated;
        AuthenticationType = identity.AuthenticationType;
    }

    public string? Name { get; }
    public bool IsAuthenticated { get; }
    public string? AuthenticationType { get; }
}
