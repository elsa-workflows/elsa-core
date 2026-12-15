using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Expressions.Helpers;
using Elsa.Expressions.Models;
using Elsa.Extensions;
using Elsa.Workflows;
using Elsa.Workflows.Management;
using Elsa.Workflows.Models;
using Elsa.UserTasks.Activities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using UserTask = Elsa.UserTasks.Activities.UserTask;

namespace Elsa.UserTasks.UnitTests;

public class UserTaskActionDefinitionJsonTests
{
    [Fact]
    public void LiteralActionDefinitions_WithPlainStringLabels_CanBeConverted()
    {
        var json = JsonSerializer.Deserialize<JsonElement>("""[{"key":"approved","label":"Approve"},{"key":"rejected","label":"Reject"}]""");

        var actions = ((IEnumerable<UserTaskActionDefinition>)json.ConvertTo(typeof(IReadOnlyCollection<UserTaskActionDefinition>))!).ToArray();

        Assert.Equal(["approved", "rejected"], actions.Select(x => x.Key));
        Assert.Equal(["Approve", "Reject"], actions.Select(x => x.Label.Expression!.Value as string));
    }

    [Fact]
    public void ActionDefinition_RoundTripsLiteralLabelAsPlainString()
    {
        var json = JsonSerializer.Serialize(new UserTaskActionDefinition("approved", "Approve"));

        var roundTripped = JsonSerializer.Deserialize<UserTaskActionDefinition>(json)!;

        Assert.Contains("\"Label\":\"Approve\"", json);
        Assert.Equal("Approve", roundTripped.Label.Expression!.Value);
    }

    [Theory]
    [InlineData("""{"key":"approved","label":{"typeName":"String","expression":{"type":"Literal","value":"Approve"}}}""")]
    [InlineData("""{"Key":"approved","Label":{"TypeName":"String","Expression":{"Type":"Literal","Value":"Approve"}}}""")]
    public void ActionDefinition_ReadsLegacyInputShapedLiteralLabel(string json)
    {
        var action = JsonSerializer.Deserialize<UserTaskActionDefinition>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

        Assert.Equal("Approve", action.Label.Expression!.Value);
    }

    [Fact]
    public void ActionDefinition_ReadsLegacyInputShapedExpressionLabelAsNull()
    {
        const string json = """{"key":"approved","label":{"typeName":"String","expression":{"type":"JavaScript","value":"'Approve'"}}}""";

        var action = JsonSerializer.Deserialize<UserTaskActionDefinition>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

        Assert.Null(action.Label);
    }

    [Fact]
    public void ActionDefinition_WritesExpressionLabelAsNull()
    {
        var action = new UserTaskActionDefinition
        {
            Key = "approved",
            Label = new Input<string>(new Expression("JavaScript", "'Approve'"))
        };

        var json = JsonSerializer.Serialize(action);

        Assert.Contains("\"Label\":null", json);
        Assert.Null(JsonSerializer.Deserialize<UserTaskActionDefinition>(json)!.Label);
    }

    [Theory]
    [InlineData("""{"key":"approved"}""")]
    [InlineData("""{"key":"approved","label":null}""")]
    [InlineData("""{"key":"approved","label":""}""")]
    [InlineData("""{"key":"approved","label":"   "}""")]
    [InlineData("""{"key":"approved","label":42}""")]
    [InlineData("""{"key":"approved","label":true}""")]
    [InlineData("""{"key":"approved","label":["Approve"]}""")]
    public void ResolveLabel_FallsBackToKey_WhenLabelIsMissingBlankOrInvalid(string json)
    {
        var action = JsonSerializer.Deserialize<UserTaskActionDefinition>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

        // Literal and missing labels are resolved without evaluating an expression, so no execution context is needed.
        Assert.Equal("approved", action.ResolveLabel(null!));
    }

    // The action list the Studio editor writes, as text. Hand-written on purpose, with one action that has a label, one
    // without and one with metadata. The Studio test UserTaskActionsJsonTests (Elsa.Studio.UserTasks.Tests) checks that
    // the editor's codec writes exactly this content, so keep the two in step.
    private const string EditorActions = """[{"key":"approved","label":"Approve"},{"key":"rejected"},{"key":"escalated","label":"Escalate","metadata":{"queue":"managers","level":2}}]""";

    /// <summary>
    /// The editor sends the list as a JSON array; the server returns it as JSON text after a save. Both mean the same.
    /// </summary>
    [Theory(DisplayName = "An activity's action definitions keep their meaning through the activity serializer, whether the value is an array or JSON text")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActivitySerializer_RoundTripsEditorActions(bool valueAsString)
    {
        await using var serviceProvider = await BuildProviderAsync();
        var serializer = serviceProvider.GetRequiredService<IActivitySerializer>();

        var value = valueAsString ? JsonValue.Create(EditorActions)!.ToJsonString() : EditorActions;
        var activity = (UserTask)serializer.Deserialize(ActivityJson(value));
        var reserialized = JsonNode.Parse(serializer.Serialize(activity))!;

        // Compare the meaning, not the format: the stored value may be an array or the same array as text.
        var stored = reserialized["actionDefinitions"]!["expression"]!["value"]!;
        var storedActions = stored is JsonValue text && text.TryGetValue<string>(out var json) ? JsonNode.Parse(json)! : stored;
        Assert.Equal("Literal", (string?)reserialized["actionDefinitions"]!["expression"]!["type"]);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(EditorActions), storedActions), $"The actions changed meaning: {stored.ToJsonString()}");

        var actions = ((IEnumerable<UserTaskActionDefinition>)activity.ActionDefinitions.Expression!.Value.ConvertTo(typeof(IReadOnlyCollection<UserTaskActionDefinition>))!).ToArray();

        Assert.Equal(["approved", "rejected", "escalated"], actions.Select(x => x.Key));
        Assert.Equal(["Approve", "rejected", "Escalate"], actions.Select(x => x.ResolveLabel(null!)));
        Assert.Null(actions[0].Metadata);
        Assert.Equal(["queue", "level"], actions[2].Metadata!.Keys);
        Assert.Equal("managers", actions[2].Metadata!["queue"]?.ToString());
        Assert.Equal("2", actions[2].Metadata!["level"]?.ToString());
    }

    private static async Task<ServiceProvider> BuildProviderAsync()
    {
        var services = new ServiceCollection();
        services.AddElsa(elsa => elsa.UseUserTasks());
        var serviceProvider = services.BuildServiceProvider();

        // The serializer resolves "Elsa.UserTask" through the activity registry.
        await serviceProvider.GetRequiredService<IActivityRegistryPopulator>().PopulateRegistryAsync();
        return serviceProvider;
    }

    private static string ActivityJson(string actionsValue) =>
        """{"id":"task1","type":"Elsa.UserTask","version":1,"title":{"typeName":"String","expression":{"type":"Literal","value":"Approve order"}},"actionDefinitions":{"typeName":"ICollection","expression":{"type":"Literal","value":__ACTIONS__}}}""".Replace("__ACTIONS__", actionsValue);
}
