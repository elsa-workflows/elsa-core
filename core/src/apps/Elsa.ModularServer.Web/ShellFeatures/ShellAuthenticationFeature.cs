using CShells.AspNetCore.Features;
using CShells.Features;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Elsa.ModularServer.Web.ShellFeatures;

/// <summary>
/// Runs authentication and authorization at the head of each shell's own middleware pipeline, so shell middleware such
/// as HTTP workflows sees the authenticated user.
/// </summary>
/// <remarks>
/// Since CShells 0.0.29 (cshells#124), shell middleware runs in a per-shell pipeline inside <c>MapShells()</c>, ahead of
/// the host's <c>UseAuthentication()</c>/<c>UseAuthorization()</c>. <c>WithAuthenticationAndAuthorization()</c> only
/// makes the scheme and policy providers shell-aware; it adds no middleware to that pipeline.
/// <para>
/// TODO: Remove this feature once CShells 0.0.32 ships valence-works/cshells#217
/// (https://github.com/valence-works/cshells/pull/217), where <c>WithAuthenticationAndAuthorization()</c> composes
/// authentication and authorization at the head of every per-shell pipeline (regression since cshells#124).
/// </para>
/// </remarks>
[ShellFeature(
    DisplayName = "Shell Authentication",
    Description = "Authenticates and authorizes requests inside the shell's middleware pipeline")]
[UsedImplicitly]
public sealed class ShellAuthenticationFeature : IMiddlewareShellFeature
{
    /// <summary>
    /// Runs before every other shell middleware. Feature middleware that depends on the user, such as
    /// <c>Elsa.Http.ShellFeatures.HttpFeature</c>, must use a higher order.
    /// </summary>
    public const int MiddlewareOrder = -1000;

    /// <inheritdoc />
    public int Order => MiddlewareOrder;

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
    }

    /// <inheritdoc />
    public void UseMiddleware(IApplicationBuilder app, IHostEnvironment? environment)
    {
        // The pipeline's ApplicationServices is the shell's own service provider. A shell without authentication
        // configured has no scheme provider or no schemes, and keeps serving anonymous requests without this step.
        if (!ShellHasAuthentication(app.ApplicationServices))
            return;

        app.UseAuthentication();

        // UseAuthorization() requires AddAuthorization() in the same container; IPolicyEvaluator is registered with it.
        if (app.ApplicationServices.GetService<IPolicyEvaluator>() != null)
            app.UseAuthorization();
    }

    private static bool ShellHasAuthentication(IServiceProvider shellServices)
    {
        var schemeProvider = shellServices.GetService<IAuthenticationSchemeProvider>();

        if (schemeProvider == null)
            return false;

        var schemes = schemeProvider.GetAllSchemesAsync().GetAwaiter().GetResult();
        return schemes.Any();
    }
}
