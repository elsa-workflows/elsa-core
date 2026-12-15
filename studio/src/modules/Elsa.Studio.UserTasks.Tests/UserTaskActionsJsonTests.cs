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

    [Fact]
    public void TryRead_JsonElementString_IsTheMainCase()
    {
        // What the server returns after any save: the array as JSON text inside a string.
        var value = Element(JsonValue.Create(EditorActions)!.ToJsonString());

        Assert.True(UserTaskActionsJson.TryRead(Literal(value), out var rows));

        Assert.Equal(["approved", "rejected", "escalated"], rows.Select(x => x.Key));
        Assert.Equal(["Approve", "", "Escalate"], rows.Select(x => x.Label));
    }

    [Fact]
    public void TryRead_PlainString_IsParsed()
    {
        Assert.True(UserTaskActionsJson.TryRead(Literal(EditorActions), out var rows));
        Assert.Equal(["approved", "rejected", "escalated"], rows.Select(x => x.Key));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void TryRead_EmptyOrBlankString_IsAnEmptyList(string text)
    {
        Assert.True(UserTaskActionsJson.TryRead(Literal(text), out var rows));
        Assert.Empty(rows);
        Assert.True(UserTaskActionsJson.TryRead(Literal(Element(JsonValue.Create(text)!.ToJsonString())), out rows));
        Assert.Empty(rows);
    }

    [Fact]
    public void TryRead_JsonElementArray_IsRead()
    {
        Assert.True(UserTaskActionsJson.TryRead(Literal(Element(EditorActions)), out var rows));
        Assert.Equal(["approved", "rejected", "escalated"], rows.Select(x => x.Key));
    }

    [Fact]
    public void TryRead_JsonArray_IsRead()
    {
        Assert.True(UserTaskActionsJson.TryRead(Literal(JsonNode.Parse(EditorActions)), out var rows));
        Assert.Equal(["approved", "rejected", "escalated"], rows.Select(x => x.Key));
    }

    // A property name that repeats exactly is not valid input for the codec; it must be unreadable, never an exception.
    private const string RepeatedName = """[{"key":"a","key":"b"}]""";

    [Fact]
    public void TryRead_RepeatedPropertyName_IsUnreadableInEveryShape()
    {
        Assert.False(UserTaskActionsJson.TryRead(Literal(RepeatedName), out _));
        Assert.False(UserTaskActionsJson.TryRead(Literal(Element(JsonValue.Create(RepeatedName)!.ToJsonString())), out _));
        Assert.False(UserTaskActionsJson.TryRead(Literal(Element(RepeatedName)), out _));

        JsonNode? node;

        try
        {
            node = JsonNode.Parse(RepeatedName);
        }
        catch (Exception)
        {
            return; // The runtime already refuses the text, so no JsonArray can hold it.
        }

        Assert.False(UserTaskActionsJson.TryRead(Literal(node), out _));
    }

    [Fact]
    public void TryRead_NullValue_IsAnEmptyList()
    {
        Assert.True(UserTaskActionsJson.TryRead(Literal(null), out var rows));
        Assert.Empty(rows);
        Assert.True(UserTaskActionsJson.TryRead(Literal(Element("null")), out rows));
        Assert.Empty(rows);
    }

    [Fact]
    public void TryRead_EmptyArray_IsAnEmptyList()
    {
        Assert.True(UserTaskActionsJson.TryRead(Literal(Element("[]")), out var rows));
        Assert.Empty(rows);
    }

    [Theory]
    [InlineData("{\"key\":\"a\"}")]
    [InlineData("\"just text\"")]
    [InlineData("42")]
    [InlineData("true")]
    [InlineData("[{\"key\":\"a\"")]
    public void TryRead_TextThatIsNotAnArray_IsUnreadable(string text)
    {
        Assert.False(UserTaskActionsJson.TryRead(Literal(text), out _));
        Assert.False(UserTaskActionsJson.TryRead(Literal(Element(JsonValue.Create(text)!.ToJsonString())), out _));
    }

    [Theory]
    [InlineData("{\"key\":\"a\"}")]
    [InlineData("42")]
    [InlineData("true")]
    public void TryRead_ValueThatIsNotAnArrayOrText_IsUnreadable(string json)
    {
        Assert.False(UserTaskActionsJson.TryRead(Literal(Element(json)), out _));
    }

    [Fact]
    public void TryRead_OtherClrValue_IsUnreadable()
    {
        Assert.False(UserTaskActionsJson.TryRead(Literal(42), out _));
        Assert.False(UserTaskActionsJson.TryRead(Literal(new object()), out _));
    }

    // Reading the items

    [Theory]
    [InlineData("\"approved\"")]
    [InlineData("42")]
    [InlineData("null")]
    [InlineData("[]")]
    public void TryRead_ItemThatIsNotAnObject_MakesTheWholeValueUnreadable(string item)
    {
        Assert.False(UserTaskActionsJson.TryRead(Literal(Element($"[{{\"key\":\"ok\"}},{item}]")), out var rows));
        Assert.Empty(rows);
    }

    [Theory]
    [InlineData("{\"key\":\"a\",\"Key\":\"b\"}")]
    [InlineData("{\"key\":\"a\",\"label\":\"x\",\"Label\":\"y\"}")]
    public void TryRead_VariantsOfKeyOrLabelThatDifferByCase_AreUnreadable(string item)
    {
        Assert.False(TryReadItem(item, out _));
    }

    [Fact]
    public void TryRead_MissingKey_IsARowWithAnEmptyKey()
    {
        Assert.True(TryReadItem("{\"label\":\"x\"}", out var row));
        Assert.Equal("", row!.Key);
        Assert.Equal("x", row.Label);
    }

    [Theory]
    [InlineData("42")]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[]")]
    public void TryRead_KeyThatIsNotAString_IsUnreadable(string key)
    {
        Assert.False(TryReadItem($"{{\"key\":{key}}}", out _));
    }

    [Fact]
    public void TryRead_KeyAndLabelAreReadWithoutRegardToCase()
    {
        // Default serializer options write Key and Label; the workflow serializer writes key and label.
        Assert.True(TryReadItem("{\"Key\":\"a\",\"Label\":\"A\"}", out var row));
        Assert.Equal("a", row!.Key);
        Assert.Equal("A", row.Label);
    }

    [Fact]
    public void TryRead_LegacyInputLabelWithALiteralString_ReadsItsValue()
    {
        Assert.True(TryReadItem("{\"key\":\"a\",\"label\":{\"typeName\":\"String\",\"expression\":{\"type\":\"Literal\",\"value\":\"Approve\"}}}", out var row));
        Assert.Equal("Approve", row!.Label);
    }

    [Theory]
    [InlineData("{\"expression\":{\"type\":\"JavaScript\",\"value\":\"getName()\"}}")]
    [InlineData("{\"expression\":{\"type\":\"Literal\",\"value\":42}}")]
    [InlineData("{\"expression\":{\"type\":\"Literal\"}}")]
    [InlineData("{\"expression\":\"text\"}")]
    [InlineData("{}")]
    public void TryRead_LegacyInputLabelThatIsNotALiteralString_IsEmpty(string label)
    {
        Assert.True(TryReadItem($"{{\"key\":\"a\",\"label\":{label}}}", out var row));
        Assert.Equal("", row!.Label);
    }

    [Theory]
    [InlineData("42")]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("[\"x\"]")]
    public void TryRead_LabelOfAnotherType_IsEmpty(string label)
    {
        Assert.True(TryReadItem($"{{\"key\":\"a\",\"label\":{label}}}", out var row));
        Assert.Equal("", row!.Label);
    }

    [Theory]
    [InlineData("{\"queue\":\"managers\",\"level\":2}")]
    [InlineData("\"text\"")]
    [InlineData("[1,2]")]
    [InlineData("null")]
    [InlineData("7")]
    public void TryRead_Metadata_OfAnyType_IsKeptInTheSource(string metadata)
    {
        Assert.True(TryReadItem($"{{\"key\":\"a\",\"metadata\":{metadata}}}", out var row));

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(metadata), row!.Source["metadata"]));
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

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Problems_EmptyKey_NamesTheRows(string blank)
    {
        var problem = Assert.Single(UserTaskActionsJson.Problems([Row("a"), Row(blank), Row(blank)]));

        Assert.Equal(UserTaskActionProblemKind.EmptyKey, problem.Kind);
        Assert.Equal([1, 2], problem.Rows);
    }

    [Fact]
    public void Problems_DuplicateKey_IgnoresCaseAndTrimsAndNamesTheRows()
    {
        var problem = Assert.Single(UserTaskActionsJson.Problems(Rows("a", "b", "A ", "c")));

        Assert.Equal(UserTaskActionProblemKind.DuplicateKey, problem.Kind);
        Assert.Equal("a", problem.Key, ignoreCase: true);
        Assert.Equal([0, 2], problem.Rows);
    }

    [Fact]
    public void Problems_ThreeEqualKeys_AreOneProblem()
    {
        var problem = Assert.Single(UserTaskActionsJson.Problems(Rows("a", "A", "a")));

        Assert.Equal([0, 1, 2], problem.Rows);
    }

    [Theory]
    [InlineData("Timeout")]
    [InlineData("cancelled")]
    [InlineData(" CANCELLED ")]
    public void Problems_ReservedKey_IsReportedIgnoringCase(string key)
    {
        var problem = Assert.Single(UserTaskActionsJson.Problems(Rows("ok", key)));

        Assert.Equal(UserTaskActionProblemKind.ReservedKey, problem.Kind);
        Assert.Equal(key.Trim(), problem.Key, ignoreCase: true);
        Assert.Equal([1], problem.Rows);
    }

    [Fact]
    public void Problems_DoneIsNotAProblem()
    {
        Assert.Empty(UserTaskActionsJson.Problems(Rows("Done")));
    }

    [Fact]
    public void Problems_ReportsEveryKindOnce()
    {
        var problems = UserTaskActionsJson.Problems(Rows("", "a", "A", "Timeout"));

        Assert.Equal(
            [UserTaskActionProblemKind.EmptyKey, UserTaskActionProblemKind.DuplicateKey, UserTaskActionProblemKind.ReservedKey],
            problems.Select(x => x.Kind).OrderBy(x => x));
    }

    // CanCommit (rule Q8): an edit is refused only when it creates or worsens a problem of the edited row.

    private static List<UserTaskActionRow> With(List<UserTaskActionRow> rows, int index, string key, string? label = null)
    {
        var copy = rows.Select(x => new UserTaskActionRow { Key = x.Key, Label = x.Label }).ToList();
        copy[index].Key = key;
        if (label != null) copy[index].Label = label;
        return copy;
    }

    [Fact]
    public void CanCommit_ChangingOnlyTheLabelOfARowWithAStoredDuplicate_IsAllowed()
    {
        var before = Rows("a", "A");

        Assert.True(UserTaskActionsJson.CanCommit(before, With(before, 0, "a", "New label"), 0));
    }

    [Fact]
    public void CanCommit_ChangingTheKeyThatFixesTheStoredDuplicate_IsAllowed()
    {
        var before = Rows("a", "A");

        Assert.True(UserTaskActionsJson.CanCommit(before, With(before, 0, "b"), 0));
    }

    [Fact]
    public void CanCommit_ChangingACleanRowIntoADuplicate_IsRefused()
    {
        var before = Rows("a", "b");

        Assert.False(UserTaskActionsJson.CanCommit(before, With(before, 1, "A"), 1));
    }

    [Fact]
    public void CanCommit_ChangingARowWithAStoredDuplicateToEmpty_IsRefused()
    {
        var before = Rows("a", "A");

        Assert.False(UserTaskActionsJson.CanCommit(before, With(before, 0, ""), 0));
    }

    [Fact]
    public void CanCommit_ChangingACleanRowToAReservedKey_IsRefused()
    {
        var before = Rows("a", "b");

        Assert.False(UserTaskActionsJson.CanCommit(before, With(before, 0, "timeout"), 0));
    }

    [Fact]
    public void CanCommit_KeepingAStoredReservedKey_IsAllowed()
    {
        var before = Rows("Timeout", "b");

        Assert.True(UserTaskActionsJson.CanCommit(before, With(before, 0, "Timeout", "Label"), 0));
    }

    [Fact]
    public void CanCommit_AStoredDuplicateOfAnotherKey_DoesNotAllowANewOneOnTheSameRow()
    {
        var before = Rows("a", "A", "b");

        Assert.False(UserTaskActionsJson.CanCommit(before, With(before, 2, "a"), 2));
    }

    [Fact]
    public void CanCommit_ProblemsOfOtherRowsDoNotMatter()
    {
        var before = Rows("a", "A", "b");

        Assert.True(UserTaskActionsJson.CanCommit(before, With(before, 2, "c"), 2));
    }

    [Fact]
    public void CanCommit_ANewRowWithADuplicateKey_IsRefused()
    {
        var before = Rows("a");
        var after = Rows("a", "A");

        Assert.False(UserTaskActionsJson.CanCommit(before, after, 1));
    }

    [Fact]
    public void CanCommit_ANewRowWithAnEmptyOrReservedKey_IsRefused()
    {
        var before = Rows("a");

        Assert.False(UserTaskActionsJson.CanCommit(before, Rows("a", ""), 1));
        Assert.False(UserTaskActionsJson.CanCommit(before, Rows("a", "Cancelled"), 1));
    }

    [Fact]
    public void CanCommit_ANewCleanRow_IsAllowed()
    {
        var before = Rows("a");

        Assert.True(UserTaskActionsJson.CanCommit(before, Rows("a", "b"), 1));
    }

    [Fact]
    public void CanCommit_ANewRowIntoAListWithAStoredProblemElsewhere_IsAllowed()
    {
        var before = Rows("a", "A");

        Assert.True(UserTaskActionsJson.CanCommit(before, Rows("a", "A", "b"), 2));
    }
}
