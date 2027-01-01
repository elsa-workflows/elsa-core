using Elsa.Expressions.JavaScript.Options;
using Elsa.Expressions.JavaScript.TypeDefinitions.Abstractions;
using Elsa.Expressions.JavaScript.TypeDefinitions.Contracts;
using Elsa.Expressions.JavaScript.TypeDefinitions.Models;
using Microsoft.Extensions.Options;

namespace Elsa.Http.Scripting.JavaScript;

/// <summary>
/// Emits JavaScript type definitions for the read-only HTTP request view.
/// </summary>
internal sealed class HttpRequestScriptTypeDefinitionProvider(ITypeDescriber typeDescriber, IOptions<JintOptions> jintOptions) : TypeDefinitionProvider
{
    protected override IEnumerable<TypeDefinition> GetTypeDefinitions(TypeDefinitionContext context)
    {
        if (jintOptions.Value.AllowLiveHttpRequestAccess || jintOptions.Value.AllowClrAccess)
            yield break;

        var requestView = typeDescriber.DescribeType(typeof(HttpRequestSnapshot));
        requestView.Name = "HttpRequest";
        yield return requestView;
        yield return typeDescriber.DescribeType(typeof(HttpContextSnapshot));
        yield return typeDescriber.DescribeType(typeof(HttpConnectionSnapshot));
        yield return typeDescriber.DescribeType(typeof(HttpUserSnapshot));
        yield return typeDescriber.DescribeType(typeof(HttpIdentitySnapshot));
        yield return typeDescriber.DescribeType(typeof(HttpRequestStringDictionary));
    }
}
