using System.Reflection;

namespace Elsa.Agents.Api.UnitTests;

/// <summary>
/// The Agents endpoints must declare their permissions through the catalog-based helpers, which route
/// through <see cref="Elsa.Authorization.IPermissionEvaluator"/> and therefore honor wildcard grants
/// (#8800). The legacy <c>ConfigurePermissions</c> helper keeps FastEndpoints' exact-string check, which
/// is what left <c>ai/*</c> covering nothing. The IL scan mirrors the fail-closed endpoint gate in
/// Elsa.Testing.Shared, which reflection over <c>Configure()</c> is its established technique for.
/// </summary>
public class AgentEndpointPermissionMigrationTests
{
    private static readonly string[] CatalogDeclarations = ["RequirePermission", "RequireAnyPermission"];

    [Fact]
    public void EveryEndpointRequiresCatalogPermissions()
    {
        var endpoints = FindEndpoints(typeof(Elsa.Agents.Api.Endpoints.Agents.List.Endpoint).Assembly).ToArray();

        // A reflection gate that silently matches nothing passes forever.
        Assert.True(
            endpoints.Length > 0,
            "No Elsa endpoints found in Elsa.Agents.Api. The gate is not looking where it thinks it is.");

        var offenders = endpoints.Where(DoesNotUseCatalogPermissions).Select(x => x.FullName).OrderBy(x => x, StringComparer.Ordinal).ToArray();

        Assert.True(
            offenders.Length == 0,
            $"{offenders.Length} endpoint(s) still declare legacy string permissions: {string.Join(", ", offenders)}. "
            + "RequirePermission/RequireAnyPermission go through the permission evaluator, so wildcard grants like ai/*:* cover them.");
    }

    private static bool DoesNotUseCatalogPermissions(Type endpointType)
    {
        var configure = endpointType.GetMethod("Configure", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);

        if (configure is null)
            return true;

        return !ReferencesAny(configure, CatalogDeclarations);
    }

    private static IEnumerable<Type> FindEndpoints(Assembly assembly)
    {
        return assembly.GetTypes()
            .Where(x => x is { IsClass: true, IsAbstract: false })
            .Where(IsElsaEndpoint);
    }

    private static bool IsElsaEndpoint(Type type)
    {
        for (var baseType = type.BaseType; baseType is not null; baseType = baseType.BaseType)
        {
            if (baseType.FullName?.StartsWith("Elsa.Abstractions.ElsaEndpoint", StringComparison.Ordinal) == true)
                return true;
        }

        return false;
    }

    private static bool ReferencesAny(MethodInfo configure, string[] names)
    {
        var body = configure.GetMethodBody();

        if (body is null)
            return false;

        var module = configure.Module;
        var il = body.GetILAsByteArray() ?? [];

        for (var i = 0; i < il.Length - 4; i++)
        {
            // 0x28 call, 0x6F callvirt.
            if (il[i] is not (0x28 or 0x6F))
                continue;

            try
            {
                var called = module.ResolveMethod(BitConverter.ToInt32(il, i + 1));

                if (called is not null && names.Contains(called.Name, StringComparer.Ordinal))
                    return true;
            }
            catch (Exception ex) when (ex is ArgumentException or BadImageFormatException or MissingMethodException)
            {
                // The bytes at this offset are not a resolvable method token; keep scanning.
            }
        }

        return false;
    }
}
