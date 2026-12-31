using System.Reflection;
using CShells.Features;
using Elsa.Common.ShellFeatures;
using Elsa.ExternalAuthentication.Contracts;
using Elsa.ExternalAuthentication.OpenIdConnect.Features;
using Elsa.ExternalAuthentication.OpenIdConnect.Services;
using Elsa.ExternalAuthentication.ShellFeatures;
using Elsa.Features.Services;
using Elsa.Identity.ShellFeatures;
using Elsa.Secrets.ShellFeatures;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using ElsaSecretsExternalAuthenticationShellFeature = Elsa.ExternalAuthentication.Secrets.ShellFeatures.ElsaSecretsExternalAuthenticationFeature;
using OpenIdConnectExternalAuthenticationShellFeature = Elsa.ExternalAuthentication.OpenIdConnect.ShellFeatures.OpenIdConnectExternalAuthenticationFeature;

namespace Elsa.ExternalAuthentication.UnitTests.Features;

public class OpenIdConnectExternalAuthenticationFeatureTests
{
    [Fact]
    public void ClassicFeatureRegistersTheOpenIdConnectAdapter()
    {
        var services = new ServiceCollection();
        var module = Substitute.For<IModule>();
        module.Services.Returns(services);
        var feature = new OpenIdConnectExternalAuthenticationFeature(module);

        feature.Apply();

        AssertOpenIdConnectAdapterRegistered(services);
    }

    [Fact]
    public void ShellFeatureRegistersTheOpenIdConnectAdapter()
    {
        var services = new ServiceCollection();
        var feature = new OpenIdConnectExternalAuthenticationShellFeature();

        feature.ConfigureServices(services);

        AssertOpenIdConnectAdapterRegistered(services);
    }

    [Fact]
    public void ExternalAuthenticationShellFeaturesDependOnIdentityAndOrderItFirst()
    {
        var attribute = typeof(ExternalAuthenticationShellFeature)
            .GetCustomAttributes(typeof(ShellFeatureAttribute), inherit: false)
            .Cast<ShellFeatureAttribute>()
            .Single();

        Assert.Contains(typeof(IdentityFeature), attribute.DependsOn);

        var features = FeatureDiscovery.DiscoverFeatures(
        [
            typeof(SystemClockFeature).Assembly,
            Assembly.Load("Elsa.Api.Common"),
            typeof(IdentityFeature).Assembly,
            typeof(SecretsFeature).Assembly,
            typeof(ExternalAuthenticationShellFeature).Assembly,
            typeof(OpenIdConnectExternalAuthenticationShellFeature).Assembly,
            typeof(ElsaSecretsExternalAuthenticationShellFeature).Assembly
        ]).ToDictionary(feature => feature.Id, StringComparer.OrdinalIgnoreCase);

        var resolver = new FeatureDependencyResolver();

        foreach (var entryFeatureId in new[] { "OpenIdConnectExternalAuthentication", "ElsaSecretsExternalAuthentication" })
        {
            var ordered = resolver.GetOrderedFeatures([entryFeatureId], features).ToList();
            var identityIndex = ordered.FindIndex(id => string.Equals(id, "Identity", StringComparison.OrdinalIgnoreCase));
            var externalAuthIndex = ordered.FindIndex(id => string.Equals(id, "ExternalAuthentication", StringComparison.OrdinalIgnoreCase));
            var entryIndex = ordered.FindIndex(id => string.Equals(id, entryFeatureId, StringComparison.OrdinalIgnoreCase));

            Assert.True(identityIndex >= 0, $"Expected Identity to be included for {entryFeatureId}.");
            Assert.True(externalAuthIndex > identityIndex, $"Expected Identity before ExternalAuthentication for {entryFeatureId}.");
            Assert.True(entryIndex > externalAuthIndex, $"Expected ExternalAuthentication before {entryFeatureId}.");
        }
    }

    private static void AssertOpenIdConnectAdapterRegistered(IServiceCollection services)
    {
        Assert.Contains(services, descriptor =>
            descriptor.ServiceType == typeof(IExternalAuthenticationAdapter) &&
            descriptor.ImplementationType == typeof(OpenIdConnectExternalAuthenticationAdapter));
        Assert.Contains(services, descriptor =>
            descriptor.ServiceType == typeof(IAdapterSettingsMigration) &&
            descriptor.ImplementationType == typeof(OpenIdConnectSettingsV1Migration));
    }
}
