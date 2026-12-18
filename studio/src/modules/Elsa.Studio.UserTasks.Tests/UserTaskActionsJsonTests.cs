using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Api.Client.Resources.Scripting.Models;
using Elsa.Studio.UserTasks.Components;
using Xunit;

namespace Elsa.Studio.UserTasks.Tests;

/// <summary>
/// Covers the codec the user task actions editor uses to read and write the stored action list. The stored value is a
/// Literal expression whose content is a JSON array of { key, label?, metadata? }.
/// </summary>
public class UserTaskActionsJsonTests
{
    // The action list the editor writes, as text. Hand-written on purpose, and the same text as the EditorActions
    // fixture in the server tests (Elsa.UserTasks.UnitTests/UserTaskActionDefinitionJsonTests.cs, and the BPMN scenario in
    // Elsa.Bpmn.Interchange.IntegrationTests/.../BpmnUserTaskTests.cs). Keep the three in step.
    private const string EditorActions = """[{"key":"approved","label":"Approve"},{"key":"rejected"},{"key":"escalated","label":"Escalate","metadata":{"queue":"managers","level":2}}]""";

    private static Expression Literal(object? value) => new() { Type = "Literal", Value = value };

    private static JsonElement Element(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static List<UserTaskActionRow> Read(string itemsJson)
    {
        Assert.True(UserTaskActionsJson.TryRead(Literal(Element(itemsJson)), out var rows));
        return rows;
    }

    private static bool TryReadItem(string itemJson, out UserTaskActionRow? row)
    {
        var ok = UserTaskActionsJson.TryRead(Literal(Element($"[{itemJson}]")), out var rows);
        row = ok ? rows.Single() : null;
        return ok;
    }

    private static UserTaskActionRow Row(string key, string label = "") => new() { Key = key, Label = label };

    private static List<UserTaskActionRow> Rows(params string[] keys) => keys.Select(x => Row(x)).ToList();

    // Reading the expression

    [Fact]
    public void TryRead_NullExpression_IsAnEmptyList()
    {
        Assert.True(UserTaskActionsJson.TryRead(null, out var rows));
        Assert.Empty(rows);
    }

    [Fact]
    public void TryRead_ExpressionWithoutType_IsAnEmptyList()
    {
        Assert.True(UserTaskActionsJson.TryRead(new Expression { Type = null!, Value = Element("[{\"key\":\"a\"}]") }, out var rows));
        Assert.Empty(rows);
    }

    [Theory]
    [InlineData("Object")]
    [InlineData("JavaScript")]
    [InlineData("CSharp")]
    public void TryRead_NonLiteralType_IsUnreadable(string type)
    {
        Assert.False(UserTaskActionsJson.TryRead(new Expression { Type = type, Value = "[]" }, out var rows));
        Assert.Empty(rows);
    }

    // The shapes a value can have: Core returns the array as JSON text, the designer may hold the array itself.
    public static TheoryData<object?> ValidShapes() => new()
    {
        Element(JsonValue.Create(EditorActions)!.ToJsonString()), // string JsonElement: what the server returns after a save
        EditorActions,
        Element(EditorActions),
        JsonNode.Parse(EditorActions)
    };

    [Theory]
    [MemberData(nameof(ValidShapes))]
    public void TryRead_EveryShapeOfTheSameList_IsRead(object? value)
    {
        Assert.True(UserTaskActionsJson.TryRead(Literal(value), out var rows));

        Assert.Equal(["approved", "rejected", "escalated"], rows.Select(x => x.Key));
        Assert.Equal(["Approve", "", "Escalate"], rows.Select(x => x.Label));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("[]")]
    public void TryRead_EmptyShapes_AreAnEmptyList(string? text)
    {
        Assert.True(UserTaskActionsJson.TryRead(Literal(text), out var rows));
        Assert.Empty(rows);
        Assert.True(UserTaskActionsJson.TryRead(Literal(Element(JsonSerializer.Serialize(text))), out rows));
        Assert.Empty(rows);
    }

    [Theory]
    [InlineData("{\"key\":\"a\"}")]
    [InlineData("42")]
    [InlineData("[{\"key\":\"a\"")]
    [InlineData("[{\"key\":\"a\",\"key\":\"b\"}]")]
    public void TryRead_TextThatIsNotAList_IsUnreadable(string text)
    {
        Assert.False(UserTaskActionsJson.TryRead(Literal(text), out _));
        Assert.False(UserTaskActionsJson.TryRead(Literal(Element(JsonSerializer.Serialize(text))), out _));
    }

    [Fact]
    public void TryRead_NotAnArrayOrText_IsUnreadable()
    {
        Assert.False(UserTaskActionsJson.TryRead(Literal(Element("{\"key\":\"a\"}")), out _));
        Assert.False(UserTaskActionsJson.TryRead(Literal(JsonNode.Parse("{\"key\":\"a\"}")), out _));
        Assert.False(UserTaskActionsJson.TryRead(Literal(42), out _));
    }

    [Fact]
    public void TryRead_RepeatedPropertyName_IsUnreadableNotAnException()
    {
        // The repeated name sits in the outer object of the item, in the JsonElement form.
        Assert.False(UserTaskActionsJson.TryRead(Literal(Element("""[{"key":"a","key":"b"}]""")), out _));
    }

    [Fact]
    public void TryRead_RepeatedPropertyNameInALegacyLabel_IsUnreadableNotAnException()
    {
        var item = """[{"key":"a","label":{"expression":{"type":"Literal","type":"Literal","value":"A"}}}]""";

        Assert.False(UserTaskActionsJson.TryRead(Literal(item), out _));
        Assert.False(UserTaskActionsJson.TryRead(Literal(Element(item)), out _));
    }

    // Reading the items

    [Theory]
    [InlineData("\"approved\"")]
    [InlineData("null")]
    [InlineData("[]")]
    public void TryRead_ItemThatIsNotAnObject_MakesTheWholeValueUnreadable(string item)
    {
        Assert.False(UserTaskActionsJson.TryRead(Literal(Element($"[{{\"key\":\"ok\"}},{item}]")), out var rows));
        Assert.Empty(rows);
    }

    [Fact]
    public void TryRead_MissingKey_IsARowWithAnEmptyKey()
    {
        Assert.True(TryReadItem("{\"label\":\"x\"}", out var row));
        Assert.Equal("", row!.Key);
        Assert.Equal("x", row.Label);
    }

    [Fact]
    public void TryRead_KeyThatIsNotAString_IsUnreadable()
    {
        Assert.False(TryReadItem("{\"key\":42}", out _));
    }

    [Fact]
    public void TryRead_LegacyInputLabelWithALiteralString_ReadsItsValue()
    {
        Assert.True(TryReadItem("{\"key\":\"a\",\"label\":{\"typeName\":\"String\",\"expression\":{\"type\":\"Literal\",\"value\":\"Approve\"}}}", out var row));
        Assert.Equal("Approve", row!.Label);
    }

    [Theory]
    [InlineData("{\"expression\":{\"type\":\"JavaScript\",\"value\":\"getName()\"}}")]
    [InlineData("42")]
    [InlineData("{}")]
    public void TryRead_LabelThatIsNotAString_IsEmpty(string label)
    {
        Assert.True(TryReadItem($"{{\"key\":\"a\",\"label\":{label}}}", out var row));
        Assert.Equal("", row!.Label);
    }

    [Fact]
    public void TryRead_Metadata_IsKeptInTheSource()
    {
        Assert.True(TryReadItem("{\"key\":\"a\",\"metadata\":{\"queue\":\"managers\",\"level\":2}}", out var row));

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("{\"queue\":\"managers\",\"level\":2}"), row!.Source["metadata"]));
    }

    [Fact]
    public void TryRead_SourceIsACopyOfTheItem()
    {
        var array = JsonNode.Parse("""[{"key":"a","extra":{"x":1}}]""")!.AsArray();

        Assert.True(UserTaskActionsJson.TryRead(Literal(array), out var rows));

        Assert.NotSame(array[0], rows[0].Source);
        Assert.Null(rows[0].Source.Parent);
        rows[0].Source["extra"]!["x"] = 2;
        Assert.Equal(1, (int)array[0]!["extra"]!["x"]!);
    }

    // Writing

    [Fact]
    public void Write_ProducesTheTextTheServerTestsUse()
    {
        // Same content as the EditorActions fixture of the server tests (see the comment at the top of this class).
        var rows = new List<UserTaskActionRow>
        {
            Row("approved", "Approve"),
            Row("rejected"),
            new() { Key = "escalated", Label = "Escalate", Source = JsonNode.Parse("""{"metadata":{"queue":"managers","level":2}}""")!.AsObject() }
        };

        Assert.Equal(EditorActions, UserTaskActionsJson.Write(rows).ToJsonString());
    }

    [Fact]
    public void Write_AfterRead_KeepsTheFixtureAsItWas()
    {
        Assert.Equal(EditorActions, UserTaskActionsJson.Write(Read(EditorActions)).ToJsonString());
    }

    [Fact]
    public void Write_EmptyList_IsAnEmptyArray()
    {
        Assert.Equal("[]", UserTaskActionsJson.Write([]).ToJsonString());
    }

    [Theory]
    [InlineData("")]
    public void Write_OmitsAnEmptyLabel(string label)
    {
        var item = UserTaskActionsJson.Write([Row("a", label)])[0]!.AsObject();

        Assert.False(item.ContainsKey("label"));
        Assert.Equal("""[{"key":"a"}]""", UserTaskActionsJson.Write([Row("a", label)]).ToJsonString());
    }

    [Fact]
    public void Write_WritesKeyAndLabelExactlyAsStored_EvenWithSpaces()
    {
        Assert.Equal("""[{"key":"a"},{"key":"a "},{"key":" b","label":" L "}]""", UserTaskActionsJson.Write(Read("""[{"key":"a"},{"key":"a "},{"key":" b","label":" L "}]""")).ToJsonString());
    }

    [Fact]
    public void Write_AfterAMove_KeepsAStoredKeyWithASpace()
    {
        var rows = Read("""[{"key":"approved "},{"key":"rejected"}]""");
        (rows[0], rows[1]) = (rows[1], rows[0]);

        Assert.Equal("""[{"key":"rejected"},{"key":"approved "}]""", UserTaskActionsJson.Write(rows).ToJsonString());
    }

    [Fact]
    public void Write_PutsKeyThenLabelThenTheRestInTheirOriginalOrder()
    {
        var rows = Read("""[{"zeta":1,"label":"L","metadata":{"m":true},"alpha":[1],"key":"k"}]""");
        rows[0].Label = "L2";

        Assert.Equal("""[{"key":"k","label":"L2","zeta":1,"metadata":{"m":true},"alpha":[1]}]""", UserTaskActionsJson.Write(rows).ToJsonString());
    }

    [Fact]
    public void Write_UsesTheEditedKeyAndLabelAndDropsTheCaseVariants()
    {
        var rows = Read("""[{"Key":"a","Label":"A","metadata":{"m":1}}]""");
        rows[0].Key = "b";
        rows[0].Label = "";

        Assert.Equal("""[{"key":"b","metadata":{"m":1}}]""", UserTaskActionsJson.Write(rows).ToJsonString());
    }

    [Fact]
    public void Write_PreservesMetadataOfAnyTypeAndUnknownProperties()
    {
        const string json = """[{"key":"a","metadata":{"queue":"q","nested":{"n":[1,2]}},"extra":"x"},{"key":"b","metadata":"text"},{"key":"c","metadata":null}]""";

        var written = UserTaskActionsJson.Write(Read(json));

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(json), written));
    }

    [Fact]
    public void Write_RewritesTheLegacyLabelAsAString_OnlyForAChangedRow()
    {
        var rows = Read("""[{"key":"a","label":{"typeName":"String","expression":{"type":"Literal","value":"Approve"}}}]""");
        rows[0].Key = "b";

        Assert.Equal("""[{"key":"b","label":"Approve"}]""", UserTaskActionsJson.Write(rows).ToJsonString());
    }

    [Theory]
    [InlineData("""[{"key":"a","label":{"typeName":"String","expression":{"type":"Literal","value":"Approve"}}}]""")]
    [InlineData("""[{"key":"a","label":7,"metadata":{"m":1}}]""")]
    [InlineData("""[{"label":"No key","zeta":1}]""")]
    [InlineData("""[{"zeta":1,"Label":"L","metadata":{"m":true},"KEY":"k"}]""")]
    public void Write_AnUntouchedRow_IsWrittenExactlyAsStored(string json)
    {
        Assert.Equal(JsonNode.Parse(json)!.ToJsonString(), UserTaskActionsJson.Write(Read(json)).ToJsonString());
    }

    [Fact]
    public void Write_AChangedRow_IsNormalizedAndTheOthersStayAsStored()
    {
        var rows = Read("""[{"key":"a","label":7},{"key":"b","label":{"expression":{"type":"Literal","value":"B"}}},{"label":"x"}]""");
        rows[1].Label = "Bee";

        Assert.Equal("""[{"key":"a","label":7},{"key":"b","label":"Bee"},{"label":"x"}]""", UserTaskActionsJson.Write(rows).ToJsonString());
    }

    [Fact]
    public void Write_AfterAMove_KeepsEveryRowAsStored()
    {
        var rows = Read("""[{"key":"a","label":7},{"label":{"expression":{"type":"Literal","value":"B"}}},{"key":"c"}]""");
        (rows[0], rows[2]) = (rows[2], rows[0]);

        Assert.Equal("""[{"key":"c"},{"label":{"expression":{"type":"Literal","value":"B"}}},{"key":"a","label":7}]""", UserTaskActionsJson.Write(rows).ToJsonString());
    }

    [Fact]
    public void Write_CalledTwiceOnTheSameRows_DoesNotThrowAndLeavesTheSourceAlone()
    {
        var rows = Read(EditorActions);
        var sourcesBefore = rows.Select(x => x.Source.ToJsonString()).ToList();

        var first = UserTaskActionsJson.Write(rows).ToJsonString();
        var second = UserTaskActionsJson.Write(rows).ToJsonString();

        Assert.Equal(first, second);
        Assert.Equal(sourcesBefore, rows.Select(x => x.Source.ToJsonString()));
    }

    [Fact]
    public void Write_ReturnsNodesThatShareNothingWithTheSource()
    {
        var rows = Read("""[{"key":"a","metadata":{"m":1}}]""");

        var written = UserTaskActionsJson.Write(rows);
        written[0]!["metadata"]!["m"] = 2;

        Assert.Equal(1, (int)rows[0].Source["metadata"]!["m"]!);
    }

    // Problems

    [Fact]
    public void Problems_AValidList_HasNone()
    {
        Assert.Empty(UserTaskActionsJson.Problems(Rows("approved", "rejected", "Done")));
    }

    [Fact]
    public void Problems_ReportsEveryKind()
    {
        var problems = UserTaskActionsJson.Problems(Rows(" ", "a", "A ", "cancelled"));

        Assert.Equal(
            [UserTaskActionProblemKind.EmptyKey, UserTaskActionProblemKind.DuplicateKey, UserTaskActionProblemKind.ReservedKey],
            problems.Select(x => x.Kind));
    }

    // IsKeyAllowed: the rule for a new or changed key.

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("A")]
    [InlineData(" a ")]
    [InlineData("Timeout")]
    [InlineData("cancelled")]
    public void IsKeyAllowed_EmptyRepeatedOrReservedKey_IsRefused(string key)
    {
        Assert.False(UserTaskActionsJson.IsKeyAllowed(Rows("a", "b"), key));
    }

    [Fact]
    public void IsKeyAllowed_AFreeKey_IsAllowed()
    {
        Assert.True(UserTaskActionsJson.IsKeyAllowed(Rows("a", "b"), " c "));
    }
}
