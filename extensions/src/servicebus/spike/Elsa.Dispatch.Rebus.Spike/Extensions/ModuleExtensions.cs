using Elsa.Dispatch.Rebus.Spike.Features;
using Elsa.Features.Services;

namespace Elsa.Extensions;

public static class RebusDispatchModuleExtensions
{
    public static IModule UseRebusDispatch(this IModule module, Action<RebusDispatchFeature>? configure = null) =>
        module.Use(configure);
}
