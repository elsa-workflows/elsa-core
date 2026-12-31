using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Expressions.Contracts;
using Elsa.Extensions;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Helpers;
using Elsa.Workflows.Models;
using Elsa.Workflows.Serialization.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Serialization.Converters;

/// <summary>
/// (De)serializes objects of type <see cref="IActivity"/>.
/// </summary>
public class ActivityJsonConverter(
    IActivityRegistry activityRegistry,
    IExpressionDescriptorRegistry expressionDescriptorRegistry,
    ActivityWriter activityWriter,
    IServiceProvider serviceProvider)
    : JsonConverter<IActivity>
{
    /*
     * The copies of the incoming options this converter hands to the (de)serializer, cached per
     * incoming options instance. System.Text.Json only shares metadata between options that hold
     * the same converter instances, so cloning per read or write rebuilt the metadata for every
     * activity of every call (see #9460). Each instance of this converter keeps its own cache, so
     * each host or tenant keeps its own copy and never shares the stale converters of #8131.
     */
    private readonly ConditionalWeakTable<JsonSerializerOptions, JsonSerializerOptions> _readerOptions = new();
    private readonly ConditionalWeakTable<JsonSerializerOptions, JsonSerializerOptions> _writerOptions = new();

    /// <inheritdoc />
    public override IActivity Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (!JsonDocument.TryParseValue(ref reader, out var doc))
            throw new JsonException("Failed to parse JsonDocument");

        var activityRoot = doc.RootElement;
        var activityTypeName = GetActivityDetails(activityRoot, out var activityTypeVersion, out var activityDescriptor);
        var notFoundActivityTypeName = ActivityTypeNameHelper.GenerateTypeName<NotFoundActivity>();

        // If the activity type is a NotFoundActivity, try to extract the original activity type name and version.
        if (activityTypeName.Equals(notFoundActivityTypeName) && activityRoot.TryGetProperty("originalActivityJson", out var originalActivityJson))
        {
            activityRoot = JsonDocument.Parse(originalActivityJson.GetString()!).RootElement;
            activityTypeName = GetActivityDetails(activityRoot, out activityTypeVersion, out activityDescriptor);
        }

        var clonedOptions = _readerOptions.GetValue(options, GetClonedOptions);
        // If the activity type is not found, create a NotFoundActivity instead.
        if (activityDescriptor == null)
        {
            var notFoundActivityDescriptor = activityRegistry.Find<NotFoundActivity>();

            if (notFoundActivityDescriptor == null)
                throw new JsonException($"Could not deserialize activity type '{activityTypeName}' because the '{nameof(NotFoundActivity)}' descriptor is not registered.");

            var notFoundActivityResult = JsonActivityConstructorContextHelper.CreateActivity<NotFoundActivity>(notFoundActivityDescriptor, activityRoot, clonedOptions);
            LogExceptionsIfAny(notFoundActivityResult);

            var notFoundActivity = notFoundActivityResult.Activity;
            notFoundActivity.Type = notFoundActivityTypeName;
            notFoundActivity.Version = 1;
            notFoundActivity.MissingTypeName = activityTypeName;
            notFoundActivity.MissingTypeVersion = activityTypeVersion;
            notFoundActivity.OriginalActivityJson = activityRoot.ToString();

            // Extract metadata from doc.RootElement rather than activityRoot.
            // In round-trip scenarios, activityRoot may have been reassigned to the inner originalActivityJson (see line 37),
            // but we want the metadata from the current activity being deserialized, which represents the NotFoundActivity
            // placeholder's position and annotations in the designer.
            if (doc.RootElement.TryGetProperty("metadata", out var outerMetadataElement))
            {
                var outerMetadata = JsonSerializer.Deserialize<IDictionary<string, object>>(outerMetadataElement.GetRawText(), clonedOptions);
                if (outerMetadata != null)
                {
                    notFoundActivity.Metadata = outerMetadata;
                }
            }

            // Set display text and description after metadata assignment to ensure they always reflect the current state
            notFoundActivity.SetDisplayText($"Not Found: {activityTypeName}");
            notFoundActivity.SetDescription($"Could not find activity type {activityTypeName} with version {activityTypeVersion}");

            return notFoundActivity;
        }

        var context = JsonActivityConstructorContextHelper.Create(activityDescriptor, activityRoot, clonedOptions);
        var activityResult = activityDescriptor.Constructor(context);
        LogExceptionsIfAny(activityResult);

        return activityResult.Activity;
    }

    void LogExceptionsIfAny(ActivityConstructionResult result)
    {
        if (!result.HasExceptions)
            return;

        var logger = serviceProvider.GetRequiredService<ILogger<ActivityJsonConverter>>();
        foreach (var exception in result.Exceptions)
            logger.LogWarning("An exception was thrown while constructing activity with id '{activityId}': {Message}", result.Activity.Id, exception.Message);
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, IActivity value, JsonSerializerOptions options)
    {
        var activityDescriptor = activityRegistry.Find(value.Type, value.Version);

        // Give the activity descriptor a chance to customize the serializer options. A descriptor
        // that does so always gets a fresh copy, so it never mutates the options shared through the
        // cache, which becomes read-only after its first use.
        var clonedOptions = activityDescriptor?.ConfigureSerializerOptions != null
            ? activityDescriptor.ConfigureSerializerOptions(GetClonedWriterOptions(options))
            : _writerOptions.GetValue(options, GetClonedWriterOptions);

        activityWriter.WriteActivity(writer, value, clonedOptions);
    }

    private string GetActivityDetails(JsonElement activityRoot, out int activityTypeVersion, out ActivityDescriptor? activityDescriptor)
    {
        if (!activityRoot.TryGetProperty("type", out var activityTypeNameElement))
            throw new JsonException("Failed to extract activity type property");

        var activityTypeName = activityTypeNameElement.GetString()!;
        activityDescriptor = null;
        activityTypeVersion = 0;

        // First, we check whether the activity type name is a 'well-known' activity; not a workflow-as-activity

        // If the activity type version is specified, use that to find the activity descriptor.
        if (activityRoot.TryGetProperty("version", out var activityVersionElement))
        {
            activityTypeVersion = activityVersionElement.GetInt32();
            activityDescriptor = activityRegistry.Find(activityTypeName, activityTypeVersion);
        }

        // If a version is not specified, or activity with specified version is not found: use the latest version of the activity descriptor.
        if (activityDescriptor == null)
        {
            activityDescriptor = activityRegistry.Find(activityTypeName);
            activityTypeVersion = activityDescriptor?.Version ?? 0;
        }

        // This is a special case when working with the WorkflowDefinitionActivity: workflowDefinitionVersionId should be used to find the workflow-as-activity.
        if (activityRoot.TryGetProperty("workflowDefinitionVersionId", out var workflowDefinitionVersionIdElement))
        {
            var activityDescriptorOverride = FindActivityDescriptorByCustomProperty("WorkflowDefinitionVersionId", workflowDefinitionVersionIdElement);
            if (activityDescriptorOverride is null)
                return activityTypeName;

            activityDescriptor = activityDescriptorOverride;
            activityTypeVersion = activityDescriptor.Version;
        }
        // This is also a special case when working with the WorkflowDefinitionActivity: if no 'well-known' activity could be found, it might be a workflow-as-activity with a workflowDefinitionId
        else if (activityDescriptor is null
                 && activityRoot.TryGetProperty("workflowDefinitionId", out var workflowDefinitionIdElement)
                 && workflowDefinitionIdElement.ValueKind == JsonValueKind.String)
        {
            activityDescriptor = FindActivityDescriptorByCustomProperty("WorkflowDefinitionId", workflowDefinitionIdElement);
            activityTypeVersion = activityDescriptor?.Version ?? 0;
        }

        return activityTypeName;
    }

    private ActivityDescriptor? FindActivityDescriptorByCustomProperty(string customPropertyName, JsonElement valueElement)
    {
        if (valueElement.ValueKind != JsonValueKind.String)
            return null;

        var searchValue = valueElement.GetString();
        return activityRegistry.Find(x => x.CustomProperties.TryGetValue(customPropertyName, out var value) && (string?)value == searchValue);
    }

    private JsonSerializerOptions GetClonedOptions(JsonSerializerOptions options)
    {
        var clonedOptions = new JsonSerializerOptions(options);
        clonedOptions.Converters.Add(new InputJsonConverterFactory(serviceProvider));
        clonedOptions.Converters.Add(new OutputJsonConverterFactory(serviceProvider));
        clonedOptions.Converters.Add(new ExpressionJsonConverterFactory(expressionDescriptorRegistry));
        return clonedOptions;
    }

    private JsonSerializerOptions GetClonedWriterOptions(JsonSerializerOptions options)
    {
        var clonedOptions = GetClonedOptions(options);
        clonedOptions.Converters.Add(new JsonIgnoreCompositeRootConverterFactory(serviceProvider.GetRequiredService<ActivityWriter>()));
        return clonedOptions;
    }
}
