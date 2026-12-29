using ConsoleLogStreaming.Core.Options;
using Elsa.Diagnostics.ConsoleLogs.Extensions;
using Elsa.Diagnostics.ConsoleLogs.Services;
using Elsa.Extensions;
using Elsa.Features.Abstractions;
using Elsa.Features.Services;

namespace Elsa.Diagnostics.ConsoleLogs.Features;

public class ConsoleLogsFeature(IModule module) : FeatureBase(module)
{
    public Action<ConsoleLogOptions>? ConfigureOptions { get; set; }

    public override void Configure()
    {
        Module.AddFastEndpointsAssembly<ConsoleLogsFeature>();
    }

    public override void ConfigureHostedServices()
    {
        ConfigureHostedService<ConsoleLogCaptureHostedService>();
    }

    public override void Apply()
    {
        Services.AddConsoleLogsServices(ConfigureOptions);
        Module.AddFastEndpointsFromModule();
    }
}
