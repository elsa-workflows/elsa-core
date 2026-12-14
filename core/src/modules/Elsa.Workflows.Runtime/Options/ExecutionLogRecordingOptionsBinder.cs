using Microsoft.Extensions.Configuration;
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
}
