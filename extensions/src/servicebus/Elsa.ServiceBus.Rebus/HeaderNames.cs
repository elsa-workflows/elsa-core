namespace Elsa.ServiceBus.Rebus;

/// <summary>
/// Header names carried on Rebus messages.
/// </summary>
internal static class HeaderNames
{
    /// <summary>
    /// Identifies the tenant that sent the message. Omitted for the default tenant so unmarked messages stay unchanged.
    /// </summary>
    public const string TenantId = "TenantId";
}
