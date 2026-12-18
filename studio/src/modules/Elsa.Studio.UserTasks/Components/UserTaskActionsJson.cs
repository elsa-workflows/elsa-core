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
/// One blocking problem of the stored list and the (trimmed) key it is about.
/// </summary>
internal sealed record UserTaskActionProblem(UserTaskActionProblemKind Kind, string Key);

/// <summary>
/// Reads, writes and validates the stored action list of a user task: a Literal expression whose content is a JSON
/// array of { key, label?, metadata? }.
/// </summary>
internal static class UserTaskActionsJson
{
    private const string LiteralSyntax = "Literal";

    // The keys the server reserves for the Timeout and Cancelled outcomes (UserTaskDefinitionSnapshot.Normalize, case-insensitive).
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

        try
        {
            if (ToNode(expression.Value) is not JsonArray array)
                return false;

            var result = new List<UserTaskActionRow>();

            foreach (var item in array)
            {
                if (!TryReadItem(item, out var row))
                    return false;

                result.Add(row);
            }

            rows = result;
            return true;
        }
        catch (Exception e) when (e is JsonException or ArgumentException)
        {
            // Malformed content, such as a property name that repeats in an item or in a legacy label: reading it throws.
            return false;
        }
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

        if (keys.Any(x => x.Length == 0))
            problems.Add(new(UserTaskActionProblemKind.EmptyKey, ""));

        foreach (var group in keys.Where(x => x.Length > 0).GroupBy(x => x, StringComparer.OrdinalIgnoreCase).Where(x => x.Count() > 1))
            problems.Add(new(UserTaskActionProblemKind.DuplicateKey, group.First()));

        foreach (var reserved in ReservedKeys)
        {
            if (keys.FirstOrDefault(x => string.Equals(x, reserved, StringComparison.OrdinalIgnoreCase)) is { } key)
                problems.Add(new(UserTaskActionProblemKind.ReservedKey, key));
        }

        return problems;
    }

    /// <summary>
    /// The commit rule for a key that is new or changed: it must not be empty, reserved, or the key (without regard to case)
    /// of one of the <paramref name="otherRows"/>. An edit that leaves the key alone is not checked.
    /// </summary>
    public static bool IsKeyAllowed(IEnumerable<UserTaskActionRow> otherRows, string key)
    {
        key = key.Trim();

        return key.Length > 0
               && !ReservedKeys.Contains(key, StringComparer.OrdinalIgnoreCase)
               && !otherRows.Any(x => string.Equals(x.Key.Trim(), key, StringComparison.OrdinalIgnoreCase));
    }

    // Null and blank text are the empty list. Anything else becomes the node it holds, which the caller requires to be
    // an array; a value of any other type is not a node at all.
    private static JsonNode? ToNode(object? value) => value switch
    {
        null => new JsonArray(),
        JsonNode node => node,
        JsonElement { ValueKind: JsonValueKind.Null } => new JsonArray(),
        // What the server returns after a save is the array as JSON text.
        JsonElement { ValueKind: JsonValueKind.String } element => ParseText(element.GetString()),
        JsonElement element => JsonNode.Parse(element.GetRawText()),
        string text => ParseText(text),
        _ => null
    };

    private static JsonNode? ParseText(string? text) => string.IsNullOrWhiteSpace(text) ? new JsonArray() : JsonNode.Parse(text);

    private static bool TryReadItem(JsonNode? item, out UserTaskActionRow row)
    {
        row = null!;

        if (item is not JsonObject obj)
            return false;

        JsonNode? keyNode = null, labelNode = null;
        int keys = 0, labels = 0;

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
