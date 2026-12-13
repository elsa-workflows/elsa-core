using CShells.Configuration;
using CShells.FastEndpoints.Features;
using CShells.Features;
using Elsa.Extensions;
using Elsa.ExternalAuthentication.Options;
using Elsa.Identity.ShellFeatures;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.ExternalAuthentication.ShellFeatures;

// The external authentication services resolve Identity's IUserProvider, so declaring the dependency makes a
// shell without Identity pull Identity in at build time instead of failing requests with a bare 503 (#9384).
[ShellFeature(
    DisplayName = "External Authentication",
    Description = "Provides brokered external authentication and identity provider connection management.",
    DependsOn = ["SystemClock", "ElsaFastEndpoints", typeof(IdentityFeature)])]
[UsedImplicitly]
public sealed class ExternalAuthenticationShellFeature : IFastEndpointsShellFeature
{
    public string ConfigurationSectionName { get; set; } = "ExternalAuthentication";

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddExternalAuthenticationServices();
        services.AddOptions<ExternalAuthenticationOptions>()
            .Configure<ShellConfiguration>((options, configuration) => configuration.GetSection(ConfigurationSectionName).BindExternalAuthenticationOptions(options));
    }
}
