using Elsa.Dispatch.Wolverine.Spike.Features;
using Elsa.Features.Services;

namespace Elsa.Extensions;

public static class WolverineDispatchModuleExtensions
{
    public static IModule UseWolverineDispatch(this IModule module, Action<WolverineDispatchFeature>? configure = null) =>
        module.Use(configure);
}
