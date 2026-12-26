using System.Text.Json;
using Elsa.Expressions.Contracts;
using Elsa.Workflows.Models;
using Humanizer;

namespace Elsa.Workflows.Serialization.Helpers;

/// <summary>
/// Helper class for writing synthetic properties of an activity to a JSON writer.
/// </summary>
public class SyntheticPropertiesWriter(IExpressionDescriptorRegistry expressionDescriptorRegistry)
{
    /// <summary>
    /// Writes synthetic properties of an activity to a JSON writer.
    /// </summary>
    public void WriteSyntheticProperties(Utf8JsonWriter writer, IActivity value, ActivityDescriptor activityDescriptor, JsonSerializerOptions options)
    {
        WriteSyntheticInputProperties(writer, value, activityDescriptor, options);
        WriteSyntheticOutputProperties(writer, value, activityDescriptor, options);
    }

    private void WriteSyntheticInputProperties(Utf8JsonWriter writer, IActivity value, ActivityDescriptor activityDescriptor, JsonSerializerOptions options)
    {
        var syntheticInputs = activityDescriptor.Inputs.Where(x => x.IsSynthetic).ToList();

        foreach (var inputDescriptor in syntheticInputs)
        {
            var inputName = inputDescriptor.Name;
            var propertyName = inputName.Camelize();

            if (!value.SyntheticProperties.TryGetValue(inputName, out var inputValue))
                continue;

            writer.WritePropertyName(propertyName);

            var input = GetSyntheticInput(value, inputDescriptor, inputValue);

            if (input == null)
            {
                writer.WriteNullValue();
                continue;
            }

            var expression = input.Expression;
            var expressionType = expression?.Type;
            var inputType = input.Type;
            var memoryReferenceId = input.MemoryBlockReference().Id;
            var expressionDescriptor = expressionType != null ? expressionDescriptorRegistry.Find(expressionType) : null;

            if (expressionDescriptor == null)
                throw new Exception($"Syntax descriptor with expression type {expressionType} not found in registry");

            var inputModel = new
            {
                TypeName = inputType,
                Expression = expression,
                MemoryReference = new
                {
                    Id = memoryReferenceId
                }
            };

            JsonSerializer.Serialize(writer, inputModel, inputModel.GetType(), options);
        }
    }

    private void WriteSyntheticOutputProperties(Utf8JsonWriter writer, IActivity value, ActivityDescriptor activityDescriptor, JsonSerializerOptions options)
    {
        var syntheticOutputs = activityDescriptor.Outputs.Where(x => x.IsSynthetic).ToList();

        // Write synthetic outputs. 
        foreach (var outputDescriptor in syntheticOutputs)
        {
            var outputName = outputDescriptor.Name;
            var propertyName = outputName.Camelize();

            if (!value.SyntheticProperties.TryGetValue(outputName, out var outputValue))
                continue;

            writer.WritePropertyName(propertyName);
            var output = GetSyntheticOutput(value, outputDescriptor, outputValue);

            if (output == null)
            {
                writer.WriteNullValue();
                continue;
            }

            var outputType = outputDescriptor.Type;
            var memoryReferenceId = output.MemoryBlockReference().Id;

            writer.WriteStartObject();
            writer.WritePropertyName("typeName");
            JsonSerializer.Serialize(writer, outputType, options);
            writer.WritePropertyName("memoryReference");
            writer.WriteStartObject();
            writer.WriteString("id", memoryReferenceId);
            writer.WriteEndObject();

            if (output.Converter != null)
            {
                writer.WritePropertyName("converter");
                writer.WriteStartObject();
                writer.WriteString("id", output.Converter.Id);

                if (output.Converter.Settings is { } settings)
                {
                    writer.WritePropertyName("settings");
                    settings.WriteTo(writer);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }
    }

    private static Input? GetSyntheticInput(IActivity activity, InputDescriptor inputDescriptor, object? value) => value switch
    {
        null => null,
        Input input => input,
        _ => throw new InvalidOperationException($"Synthetic input '{inputDescriptor.Name}' of activity '{activity.Type}' holds a value of type '{value.GetType()}'. Expected an '{nameof(Input)}'.")
    };

    private static Output? GetSyntheticOutput(IActivity activity, OutputDescriptor outputDescriptor, object? value) => value switch
    {
        null => null,
        Output output => output,
        _ => throw new InvalidOperationException($"Synthetic output '{outputDescriptor.Name}' of activity '{activity.Type}' holds a value of type '{value.GetType()}'. Expected an '{nameof(Output)}'.")
    };
}
