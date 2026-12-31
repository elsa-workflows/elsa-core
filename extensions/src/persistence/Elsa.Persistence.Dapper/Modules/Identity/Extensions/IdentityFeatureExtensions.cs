using Elsa.Persistence.Dapper.Modules.Identity.Features;
using Elsa.Identity.Features;

// ReSharper disable once CheckNamespace
namespace Elsa.Extensions;

/// <summary>
/// Provides extensions for <see cref="IdentityFeature"/> 
/// </summary>
public static class IdentityFeatureExtensions
{
    /// <summary>
    /// Sets up the Dapper persistence provider for the User, Application, Role and revoked-session stores. 
    /// </summary>
    public static IdentityFeature UseDapper(this IdentityFeature feature, Action<DapperIdentityPersistenceFeature>? configure = null)
    {
        feature.Module.Configure(configure);
        return feature;
    }
}