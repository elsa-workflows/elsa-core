using System.Net;
using Elsa.Expressions.Liquid.Notifications;
using Elsa.Expressions.Liquid.Options;
using Elsa.Mediator.Contracts;
using Fluid;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace Elsa.Http.Scripting.Liquid;

/// <summary>
/// Registers the read-only HTTP request view with the Liquid member access strategy.
/// </summary>
internal sealed class ConfigureLiquidHttpRequestSnapshot(IOptions<FluidOptions> fluidOptions) : INotificationHandler<RenderingLiquidTemplate>
{
    public Task HandleAsync(RenderingLiquidTemplate notification, CancellationToken cancellationToken)
    {
        var memberAccessStrategy = notification.TemplateContext.Options.MemberAccessStrategy;

        if (fluidOptions.Value.AllowLiveHttpRequestAccess)
            return Task.CompletedTask;

        memberAccessStrategy.Register<HttpRequestSnapshot>();
        memberAccessStrategy.Register<HttpContextSnapshot>();
        memberAccessStrategy.Register<HttpConnectionSnapshot>();
        memberAccessStrategy.Register<HttpUserSnapshot>();
        memberAccessStrategy.Register<HttpIdentitySnapshot>();
        memberAccessStrategy.Register<PathString>();
        memberAccessStrategy.Register<QueryString>();
        memberAccessStrategy.Register<HostString>();
        memberAccessStrategy.Register<IPAddress>();
        memberAccessStrategy.Register<HttpRequestStringDictionary, string?>((headers, name) =>
            headers.TryGetValue(name, out var value) ? value : null);
        return Task.CompletedTask;
    }
}
