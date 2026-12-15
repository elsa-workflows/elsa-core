using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Api.Client.Resources.Scripting.Models;

namespace Elsa.Studio.UserTasks.Components;

/// <summary>
/// One action of a user task as the actions editor shows it.
/// </summary>
internal sealed class UserTaskActionRow
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";

    /// <summary>The element as stored. Never mutated; <see cref="UserTaskActionsJson.Write"/> copies from it.</summary>
    public JsonObject Source { get; init; } = new();

    /// <summary>The key and label as <see cref="UserTaskActionsJson.TryRead"/> read them; null for a row that was not read. A row that still has both is written as stored.</summary>
    public (string Key, string Label)? Loaded { get; init; }
}

internal enum UserTaskActionProblemKind
{
    EmptyKey,
    DuplicateKey,
    ReservedKey
}

/// <summary>
/// One blocking problem and the indexes of the rows it involves. Two problems are the same when <see cref="Kind"/>
/// matches and <see cref="Key"/> (trimmed) matches without regard to case.
/// </summary>
internal sealed record UserTaskActionProblem(UserTaskActionProblemKind Kind, string Key, IReadOnlyList<int> Rows);

/// <summary>
/// Reads, writes and validates the stored action list of a user task: a Literal expression whose content is a JSON
/// array of { key, label?, metadata? }.
/// </summary>
internal static class UserTaskActionsJson
{
    private const string LiteralSyntax = "Literal";

    // The keys the server reserves for the Timeout and Cancelled outcomes (UserTaskModels.cs, case-insensitive).
    private static readonly string[] ReservedKeys = ["Timeout", "Cancelled"];

    /// <summary>
    /// Reads the actions from the expression. Returns false when the stored value is not a list of actions; the
    /// editor then shows it as it is and writes nothing.
    /// </summary>
    public static bool TryRead(Expression? expression, out List<UserTaskActionRow> rows)
    {
        rows = [];

        if (expression?.Type == null)
            return true;

        if (expression.Type != LiteralSyntax)
            return false;

        var items = expression.Value switch
        {
            null => null,
            // What the server returns after a save is the array as JSON text.
            string text => ParseText(text, out var ok) is { } parsed ? parsed : ok ? null : Unreadable,
            JsonElement element => FromElement(element),
            JsonNode node => FromNode(node),
            _ => Unreadable
        };

        if (ReferenceEquals(items, Unreadable))
            return false;

        if (items == null)
            return true;

        var result = new List<UserTaskActionRow>();

        foreach (var item in items)
        {
            if (!TryReadItem(item, out var row))
                return false;

            result.Add(row);
        }

        rows = result;
        return true;
    }

    /// <summary>
    /// Builds the array the editor stores. A row whose key and label are the ones that were read is a copy of the stored
    /// element, whatever its shape. Any other row is a new object with the key and label as the row holds them (the
    /// editor trims the row it confirms): key, label (only when not empty), then the other properties of the stored
    /// element, copied.
    /// </summary>
    public static JsonArray Write(IEnumerable<UserTaskActionRow> rows)
    {
        var array = new JsonArray();

        foreach (var row in rows)
        {
            if (row.Loaded == (row.Key, row.Label))
            {
                array.Add(row.Source.DeepClone());
                continue;
            }

            var item = new JsonObject { ["key"] = row.Key };

            if (row.Label.Length > 0)
                item["label"] = row.Label;

            foreach (var property in row.Source)
            {
                if (IsKey(property.Key, "key") || IsKey(property.Key, "label"))
                    continue;

                // A node that already has a parent cannot be added to another object.
                item[property.Key] = property.Value?.DeepClone();
            }

            array.Add(item);
        }

        return array;
    }

    /// <summary>
    /// The blocking problems of the whole list: empty, duplicate (without regard to case) and reserved keys.
    /// </summary>
    public static IReadOnlyList<UserTaskActionProblem> Problems(IReadOnlyList<UserTaskActionRow> rows)
    {
        var problems = new List<UserTaskActionProblem>();
        var keys = rows.Select(x => x.Key.Trim()).ToList();

        var empty = Indexes(keys, x => x.Length == 0);
        if (empty.Count > 0)
            problems.Add(new(UserTaskActionProblemKind.EmptyKey, "", empty));

        foreach (var group in keys.Select((key, index) => (key, index)).Where(x => x.key.Length > 0).GroupBy(x => x.key, StringComparer.OrdinalIgnoreCase).Where(x => x.Count() > 1))
            problems.Add(new(UserTaskActionProblemKind.DuplicateKey, group.First().key, group.Select(x => x.index).ToList()));

        foreach (var reserved in ReservedKeys)
        {
            var indexes = Indexes(keys, x => string.Equals(x, reserved, StringComparison.OrdinalIgnoreCase));
            if (indexes.Count > 0)
                problems.Add(new(UserTaskActionProblemKind.ReservedKey, keys[indexes[0]], indexes));
        }

        return problems;
    }

    /// <summary>
    /// The commit rule for an edit: true when every problem involving <c>after[index]</c> already involved
    /// <c>before[index]</c>. A new row has index == before.Count, so it has no problems before and must enter clean.
    /// </summary>
    public static bool CanCommit(IReadOnlyList<UserTaskActionRow> before, IReadOnlyList<UserTaskActionRow> after, int index)
    {
        var previous = index < before.Count ? Problems(before).Where(x => x.Rows.Contains(index)).ToList() : [];

        return Problems(after)
            .Where(x => x.Rows.Contains(index))
            .All(now => previous.Any(old => old.Kind == now.Kind && string.Equals(old.Key, now.Key, StringComparison.OrdinalIgnoreCase)));
    }

    private static readonly IReadOnlyList<JsonNode?> Unreadable = new List<JsonNode?>();

    private static List<int> Indexes(List<string> keys, Func<string, bool> match) =>
        keys.Select((key, index) => (key, index)).Where(x => match(x.key)).Select(x => x.index).ToList();

    // Null = the empty list. ok is false when the text is not valid JSON.
    private static IReadOnlyList<JsonNode?>? ParseText(string text, out bool ok)
    {
        ok = true;

        if (string.IsNullOrWhiteSpace(text))
            return null;

        try
        {
            return FromNode(JsonNode.Parse(text));
        }
        catch (JsonException)
        {
            ok = false;
            return null;
        }
    }

    private static IReadOnlyList<JsonNode?>? FromElement(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String => ParseText(element.GetString()!, out var ok) is { } parsed ? parsed : ok ? null : Unreadable,
        JsonValueKind.Array => FromNode(JsonNode.Parse(element.GetRawText())),
        _ => Unreadable
    };

    private static IReadOnlyList<JsonNode?> FromNode(JsonNode? node) => node switch
    {
        JsonArray array => array.ToList(),
        _ => Unreadable
    };

    private static bool TryReadItem(JsonNode? item, out UserTaskActionRow row)
    {
        row = null!;

        if (item is not JsonObject obj)
            return false;

        JsonNode? keyNode = null, labelNode = null;
        int keys = 0, labels = 0;

        try
        {
            foreach (var property in obj)
            {
                if (IsKey(property.Key, "key"))
                {
                    keys++;
                    keyNode = property.Value;
                }
                else if (IsKey(property.Key, "label"))
                {
                    labels++;
                    labelNode = property.Value;
                }
            }
        }
        catch (ArgumentException)
        {
            // The object repeats a property name exactly; reading it for the first time throws.
            return false;
        }

        // The write would merge the variants and lose one of them.
        if (keys > 1 || labels > 1)
            return false;

        string key = "";

        if (keys == 1)
        {
            if (!TryGetString(keyNode, out key))
                return false;
        }

        var label = ReadLabel(labelNode);
        row = new UserTaskActionRow { Key = key, Label = label, Source = (JsonObject)obj.DeepClone(), Loaded = (key, label) };
        return true;
    }

    // A plain string, or the old Input shape, which the server reads only when it is a Literal string expression.
    private static string ReadLabel(JsonNode? label)
    {
        if (TryGetString(label, out var text))
            return text;

        if (label is JsonObject input
            && Find(input, "expression") is JsonObject expression
            && Find(expression, "type") is { } type && TryGetString(type, out var typeName) && typeName == LiteralSyntax
            && TryGetString(Find(expression, "value"), out var value))
            return value;

        return "";
    }

    private static JsonNode? Find(JsonObject obj, string name) =>
        obj.FirstOrDefault(x => IsKey(x.Key, name)).Value;

    private static bool TryGetString(JsonNode? node, out string value)
    {
        value = "";

        if (node is JsonValue json && json.TryGetValue<string>(out var text) && text != null)
        {
            value = text;
            return true;
        }

        return false;
    }

    private static bool IsKey(string name, string expected) => string.Equals(name, expected, StringComparison.OrdinalIgnoreCase);
}
