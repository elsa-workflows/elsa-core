using Elsa.Extensions;
using Elsa.Features.Services;
using Elsa.Nats.Features;

namespace Elsa.Extensions;

/// <summary>
/// Provides extension methods for configuring NATS services.
/// </summary>
public static class ModuleExtensions
{
    /// <summary>
    /// Installs the NATS module.
    /// </summary>
    public static IModule UseNats(this IModule module, Action<NatsFeature>? configure = null)
    {
        return module.Use(configure);
    }
}
