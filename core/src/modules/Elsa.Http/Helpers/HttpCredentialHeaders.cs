namespace Elsa.Http;

/// <summary>
/// Names omitted from HTTP Endpoint header output and from the JavaScript/Liquid request view.
/// </summary>
internal static class HttpCredentialHeaders
{
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization", "Proxy-Authorization", "Cookie", "Cookie2", "Set-Cookie", "Set-Cookie2",
        "X-Forwarded-Client-Cert", "X-ARR-ClientCert", "X-Goog-IAP-JWT-Assertion", "X-MS-CLIENT-PRINCIPAL"
    };

    public static bool IsCredentialHeader(string name) =>
        Names.Contains(name) ||
        name.Contains("api-key", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("apikey", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("token", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("secret", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("signature", StringComparison.OrdinalIgnoreCase);
}
