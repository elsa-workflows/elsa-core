using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Runtime.Options;

/// <summary>
/// Binds <see cref="ExecutionLogRecordingOptions"/> from its configuration section when a host provides one.
/// Registered before any code-based configuration, so settings made in code take precedence over the section.
/// </summary>
internal class ExecutionLogRecordingOptionsBinder(IConfiguration? configuration) : IConfigureOptions<ExecutionLogRecordingOptions>
{
    /// <inheritdoc />
    public void Configure(ExecutionLogRecordingOptions options)
    {
        configuration?.GetSection(ExecutionLogRecordingOptions.ConfigurationSectionName).Bind(options);
    }

    /// <summary>
    /// Returns the host's configuration, or null when the host does not provide one. Resolving is guarded because a shell host can expose an
    /// <see cref="IConfiguration"/> whose forwarding registration fails until the host registers one; such a host then only skips the
    /// binding from configuration.
    /// </summary>
    public static IConfiguration? TryGetConfiguration(IServiceProvider serviceProvider)
    {
        try
        {
            return serviceProvider.GetService<IConfiguration>();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return null;
        }
    }
}
