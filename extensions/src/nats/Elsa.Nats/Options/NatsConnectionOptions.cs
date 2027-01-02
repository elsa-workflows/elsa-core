using NATS.Client.Core;

namespace Elsa.Nats.Options;

/// <summary>
/// Connection settings for a single NATS server.
/// </summary>
public class NatsConnectionOptions
{
    /// <summary>The URL of the NATS server, for example <c>nats://localhost:4222</c>. Use a <c>tls://</c> URL for TLS connections.</summary>
    public string Url { get; set; } = "nats://localhost:4222";

    /// <summary>An optional client name reported to the NATS server.</summary>
    public string? Name { get; set; }

    /// <summary>Username used for authentication, if the server requires it.</summary>
    public string? Username { get; set; }

    /// <summary>Password used for authentication, if the server requires it.</summary>
    public string? Password { get; set; }

    /// <summary>Token used for authentication, if the server requires it.</summary>
    public string? Token { get; set; }

    /// <summary>
    /// When <c>true</c>, the server's certificate is accepted even if it cannot be
    /// validated against a trusted root. Use only in development/testing environments.
    /// </summary>
    public bool AllowUntrustedCertificates { get; set; }

    /// <summary>Optional timeout for request/reply operations. Defaults to the NATS client default (5 seconds).</summary>
    public TimeSpan? RequestTimeout { get; set; }

    /// <summary>Optional timeout for establishing the initial connection.</summary>
    public TimeSpan? ConnectTimeout { get; set; }

    /// <summary>
    /// Maximum number of reconnect attempts after a lost connection.
    /// The NATS client default is unlimited (<c>-1</c>).
    /// </summary>
    public int? MaxReconnectRetry { get; set; }

    /// <summary>
    /// When <c>true</c>, keep retrying the initial connection instead of failing when the server is unavailable.
    /// </summary>
    public bool? RetryOnInitialConnect { get; set; }

    /// <summary>Converts these settings into NATS client options.</summary>
    public NatsOpts GenerateNatsOpts()
    {
        var defaults = NatsOpts.Default;

        return new NatsOpts
        {
            Url = Url,
            Name = string.IsNullOrEmpty(Name) ? defaults.Name : Name,
            AuthOpts = new NatsAuthOpts
            {
                Username = Username,
                Password = Password,
                Token = Token,
            },
            TlsOpts = AllowUntrustedCertificates
                ? new NatsTlsOpts { InsecureSkipVerify = true }
                : defaults.TlsOpts,
            RequestTimeout = RequestTimeout ?? defaults.RequestTimeout,
            ConnectTimeout = ConnectTimeout ?? defaults.ConnectTimeout,
            MaxReconnectRetry = MaxReconnectRetry ?? defaults.MaxReconnectRetry,
            RetryOnInitialConnect = RetryOnInitialConnect ?? defaults.RetryOnInitialConnect,
        };
    }
}
