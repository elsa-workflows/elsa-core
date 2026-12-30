using System.Dynamic;
using Elsa.Extensions;
using Elsa.Expressions.JavaScript.Interop;
using Elsa.Expressions.JavaScript.Options;
using Elsa.Expressions.JavaScript.TypeDefinitions.Abstractions;
using Elsa.Expressions.JavaScript.TypeDefinitions.Contracts;
using Elsa.Expressions.JavaScript.TypeDefinitions.Models;
using Elsa.Workflows.Management.Options;
using JetBrains.Annotations;
using Microsoft.Extensions.Options;

namespace Elsa.Expressions.JavaScript.Providers;

/// <summary>
/// Produces <see cref="TypeDefinition"/>s for variable types.
/// </summary>
[UsedImplicitly]
internal class VariableTypeDefinitionProvider(ITypeDescriber typeDescriber, IOptions<ManagementOptions> options, IOptions<JintOptions> jintOptions) : TypeDefinitionProvider
{
    protected override IEnumerable<TypeDefinition> GetTypeDefinitions(TypeDefinitionContext context)
    {
        var excludedTypes = new Func<Type, bool>[]
        {
            type => type == typeof(ExpandoObject),
            type => type.IsPrimitive,
            type => type.ContainsGenericParameters,
            type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IDictionary<,>),
            type => type == typeof(object),
            type => type == typeof(string)
        };

        var variableTypes =
            from variableDescriptor in options.Value.VariableDescriptors
            let variableType = variableDescriptor.Type
            where (variableType.IsClass || variableType.IsInterface || variableType.IsEnum) && !excludedTypes.Any(x => x(variableType))
            select variableType;

        var describeLiveHttpTypes = jintOptions.Value.AllowLiveHttpRequestAccess || jintOptions.Value.AllowClrAccess;
        var describeLiveDataSetTypes = jintOptions.Value.AllowLiveDataSetAccess || jintOptions.Value.AllowClrAccess;

        foreach (var variableType in variableTypes.Distinct())
        {
            if (!describeLiveHttpTypes && AspNetHttpTypes.IsHttpRequestOrResponse(variableType))
                continue;

            if (!describeLiveDataSetTypes && DataSetScriptTypes.IsDescribedClrType(variableType))
                continue;

            yield return typeDescriber.DescribeType(variableType);
        }
    }
}