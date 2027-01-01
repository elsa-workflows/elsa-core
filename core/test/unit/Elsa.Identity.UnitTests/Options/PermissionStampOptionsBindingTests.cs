using CShells;
using CShells.Configuration;
using Elsa.Features.Services;
using Elsa.Identity.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using ModuleIdentityFeature = Elsa.Identity.Features.IdentityFeature;
using ShellIdentityFeature = Elsa.Identity.ShellFeatures.IdentityFeature;

namespace Elsa.Identity.UnitTests.Options;

public class PermissionStampOptionsBindingTests
{
    [Fact]
    public void ModuleFeatureBindsPermissionStampOptionsFromConfiguration()
    {
        // Arrange
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Identity:PermissionStamp:IsEnabled"] = "true",
                ["Identity:PermissionStamp:CacheLifetime"] = "00:00:15",
                ["Identity:PermissionStamp:RequireStamp"] = "true"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        var module = Substitute.For<IModule>();
        module.Services.Returns(services);
        new ModuleIdentityFeature(module).Apply();

        // Act
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<PermissionStampOptions>>().Value;

        // Assert
        Assert.True(options.IsEnabled);
        Assert.Equal(TimeSpan.FromSeconds(15), options.CacheLifetime);
        Assert.True(options.RequireStamp);
    }

    [Fact]
    public void ModuleFeatureResolvesPermissionStampOptionsWithoutConfiguration()
    {
        // Arrange
        var services = new ServiceCollection();
        var module = Substitute.For<IModule>();
        module.Services.Returns(services);
        new ModuleIdentityFeature(module).Apply();

        // Act
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<PermissionStampOptions>>().Value;

        // Assert
        Assert.False(options.IsEnabled);
        Assert.Equal(TimeSpan.FromSeconds(30), options.CacheLifetime);
        Assert.False(options.RequireStamp);
    }

    [Fact]
    public void ModuleFeatureKeepsPermissionStampDisabledByDefault()
    {
        // Arrange
        var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        var module = Substitute.For<IModule>();
        module.Services.Returns(services);
        new ModuleIdentityFeature(module).Apply();

        // Act
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<PermissionStampOptions>>().Value;

        // Assert
        Assert.False(options.IsEnabled);
        Assert.Equal(TimeSpan.FromSeconds(30), options.CacheLifetime);
        Assert.False(options.RequireStamp);
    }

    [Fact]
    public void ShellFeatureBindsPermissionStampOptionsFromConfiguration()
    {
        // Arrange
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Identity:PermissionStamp:IsEnabled"] = "true",
                ["Identity:PermissionStamp:CacheLifetime"] = "00:00:10",
                ["Identity:PermissionStamp:RequireStamp"] = "true"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton(new ShellConfiguration(new ShellSettings { Id = "shell-a" }, configuration));
        new ShellIdentityFeature().ConfigureServices(services);

        // Act
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<PermissionStampOptions>>().Value;

        // Assert
        Assert.True(options.IsEnabled);
        Assert.Equal(TimeSpan.FromSeconds(10), options.CacheLifetime);
        Assert.True(options.RequireStamp);
    }
}
