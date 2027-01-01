using System.Reflection;
using System.Runtime.CompilerServices;
using Elsa.Testing.Shared.Authorization;
using Microsoft.AspNetCore.Builder;

namespace Elsa.UnitTests.Shared;

/// <summary>
/// Catches a host-building test class that skips <see cref="FastEndpointsHostTests"/>, which is what used to mean
/// forgetting <see cref="FastEndpointsResolver.Reset"/>.
/// </summary>
public class FastEndpointsHostConventionTests
{
    [Fact]
    public void HostBuildingTestClassesInheritTheSharedDisposePath()
    {
        var assembly = typeof(FastEndpointsHostTests).Assembly;

        foreach (var type in assembly.GetTypes())
        {
            if (type is not { IsClass: true, IsAbstract: false })
            {
                continue;
            }

            if (type.IsDefined(typeof(CompilerGeneratedAttribute)))
            {
                continue;
            }

            if (!DeclaresTests(type) || !HoldsAnEndpointHost(type))
            {
                continue;
            }

            Assert.True(
                typeof(FastEndpointsHostTests).IsAssignableFrom(type),
                $"{type.FullName} builds an endpoint host and must inherit {nameof(FastEndpointsHostTests)} so Reset runs on dispose.");

            var dispose = type.GetMethod(nameof(IAsyncLifetime.DisposeAsync), BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
            Assert.True(
                dispose is null,
                $"{type.FullName} must not hide {nameof(FastEndpointsHostTests)}.DisposeAsync.");

            var collection = type.GetCustomAttributesData()
                .FirstOrDefault(data => data.AttributeType == typeof(CollectionAttribute));
            Assert.True(
                collection is not null,
                $"{type.FullName} must join {nameof(FastEndpointsCollection)}.");
            Assert.Equal(nameof(FastEndpointsCollection), collection!.ConstructorArguments[0].Value);
        }
    }

    private static bool DeclaresTests(Type type)
    {
        return type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Any(method => method.IsDefined(typeof(FactAttribute)) || method.IsDefined(typeof(TheoryAttribute)));
    }

    private static bool HoldsAnEndpointHost(Type type)
    {
        return type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Any(field => field.FieldType == typeof(AuthorizationTestHost) || field.FieldType == typeof(WebApplication));
    }
}
