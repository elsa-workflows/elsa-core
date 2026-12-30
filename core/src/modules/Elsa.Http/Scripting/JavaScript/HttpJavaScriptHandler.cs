using Elsa.Extensions;
using Elsa.Http.Resilience;
using Elsa.Expressions.JavaScript.Notifications;
using Elsa.Expressions.JavaScript.Options;
using Elsa.Expressions.JavaScript.TypeDefinitions.Builders;
using Elsa.Expressions.JavaScript.TypeDefinitions.Contracts;
using Elsa.Expressions.JavaScript.TypeDefinitions.Models;
using Elsa.Mediator.Contracts;
using JetBrains.Annotations;
using Microsoft.Extensions.Options;

namespace Elsa.Http.Scripting.JavaScript;

/// <summary>
/// Configures the JavaScript engine with additional .NET types that can be instantiated.
/// </summary>
[PublicAPI]
public class HttpJavaScriptHandler : INotificationHandler<EvaluatingJavaScript>, ITypeDefinitionProvider, IFunctionDefinitionProvider
{
    private readonly ITypeDescriber _typeDescriber;
    private readonly JintOptions _jintOptions;

    /// <summary>
    /// Initializes a new instance of the <see cref="HttpJavaScriptHandler"/> class.
    /// </summary>
    public HttpJavaScriptHandler(ITypeDescriber typeDescriber)
        : this(typeDescriber, Microsoft.Extensions.Options.Options.Create(new JintOptions()))
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="HttpJavaScriptHandler"/> class.
    /// </summary>
    public HttpJavaScriptHandler(ITypeDescriber typeDescriber, IOptions<JintOptions> jintOptions)
    {
        _typeDescriber = typeDescriber;
        _jintOptions = jintOptions.Value;
    }

    /// <inheritdoc />
    Task INotificationHandler<EvaluatingJavaScript>.HandleAsync(EvaluatingJavaScript notification, CancellationToken cancellationToken)
    {
        var engine = notification.Engine;
        engine.RegisterType<HttpHeaders>();
        engine.RegisterType<Downloadable>();
        engine.RegisterType<HttpResilienceStrategy>();

        var activityExecutionContext = notification.Context;

        engine.SetValue("createEventTriggerUrl", (Func<string, object?, string>)((eventName, lifetimeOrExpiryDate) =>
        {
            return lifetimeOrExpiryDate switch
            {
                TimeSpan lifetime => activityExecutionContext.GenerateEventTriggerUrl(eventName, lifetime),
                DateTimeOffset expiryDate => activityExecutionContext.GenerateEventTriggerUrl(eventName, expiryDate),
                _ => activityExecutionContext.GenerateEventTriggerUrl(eventName)
            };
        }));
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    ValueTask<IEnumerable<TypeDefinition>> ITypeDefinitionProvider.GetTypeDefinitionsAsync(TypeDefinitionContext context)
    {
        var definitions = GetTypeDefinitions(context);
        return new(definitions);
    }

    /// <inheritdoc />
    ValueTask<IEnumerable<FunctionDefinition>> IFunctionDefinitionProvider.GetFunctionDefinitionsAsync(TypeDefinitionContext context)
    {
        var definitions = GetFunctionDefinitions(context);
        return new(definitions);
    }
    
    private IEnumerable<TypeDefinition> GetTypeDefinitions(TypeDefinitionContext context)
    {
        yield return _typeDescriber.DescribeType(typeof(HttpHeaders));
        yield return _typeDescriber.DescribeType(typeof(Downloadable));
        yield return _typeDescriber.DescribeType(typeof(HttpResilienceStrategy));

        if (_jintOptions.AllowLiveHttpRequestAccess || _jintOptions.AllowClrAccess)
            yield break;

        var requestView = _typeDescriber.DescribeType(typeof(HttpRequestSnapshot));
        requestView.Name = "HttpRequest";
        yield return requestView;
        yield return _typeDescriber.DescribeType(typeof(HttpContextSnapshot));
        yield return _typeDescriber.DescribeType(typeof(HttpConnectionSnapshot));
        yield return _typeDescriber.DescribeType(typeof(HttpUserSnapshot));
        yield return _typeDescriber.DescribeType(typeof(HttpIdentitySnapshot));
        yield return _typeDescriber.DescribeType(typeof(HttpRequestStringDictionary));
    }

    private IEnumerable<FunctionDefinition> GetFunctionDefinitions(TypeDefinitionContext context)
    {
        yield return CreateFunctionDefinition(function => function.Name("createEventTriggerUrl").ReturnType("string").Parameter("eventName", "string"));
        yield return CreateFunctionDefinition(function => function.Name("createEventTriggerUrl").ReturnType("string").Parameter("eventName", "string").Parameter("lifetime", "TimeSpan"));
        yield return CreateFunctionDefinition(function => function.Name("createEventTriggerUrl").ReturnType("string").Parameter("eventName", "string").Parameter("expiresAt", "DateTimeOffset"));
    }

    private FunctionDefinition CreateFunctionDefinition(Action<FunctionDefinitionBuilder> setup)
    {
        var builder = new FunctionDefinitionBuilder();
        setup(builder);
        return builder.BuildFunctionDefinition();
    }
}