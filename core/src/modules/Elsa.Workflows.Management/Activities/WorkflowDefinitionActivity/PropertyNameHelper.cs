using Humanizer;

namespace Elsa.Workflows.Management.Activities.WorkflowDefinitionActivity;

internal static class PropertyNameHelper
{
    private const string CollisionSuffix = "Output";

    public static string GetSafePropertyName(Type type, string name)
    {
        var isReservedName = IsReservedName(type, name);
        return isReservedName ? PrefixPropertyName(name) : name;
    }

    /// <summary>
    /// Returns the declared output names that would serialize to the same synthetic property / JSON property name
    /// as an input. Uses the same safe-name and camel-cased comparison as <see cref="GetSafeOutputPropertyNames"/>.
    /// </summary>
    public static List<string> GetCollidingInputOutputNames(Type type, IEnumerable<string> inputNames, IEnumerable<string> outputNames)
    {
        var inputPropertyNames = inputNames
            .Select(x => GetSafePropertyName(type, x).Camelize())
            .ToHashSet(StringComparer.Ordinal);

        return outputNames
            .Where(x => inputPropertyNames.Contains(GetSafePropertyName(type, x).Camelize()))
            .Distinct()
            .ToList();
    }

    /// <summary>
    /// Returns a safe property name for every output. A workflow-as-activity can declare an input and an output with the
    /// same name. Because both are stored under their property name in <see cref="IActivity.SyntheticProperties"/> and
    /// written as a JSON property, an output that collides with an input claims a suffixed name first, derived from the
    /// input names only, so its name stays stable when a later version declares an output with that name. The remaining
    /// outputs keep their current name unless it collides with an input or with a name already claimed.
    /// </summary>
    public static List<string> GetSafeOutputPropertyNames(Type type, IReadOnlyList<string> inputNames, IReadOnlyList<string> outputNames)
    {
        var inputPropertyNames = inputNames.Select(x => GetSafePropertyName(type, x).Camelize()).ToHashSet(StringComparer.Ordinal);
        var baseNames = outputNames.Select(x => GetSafePropertyName(type, x)).ToList();
        var safeNames = new string[outputNames.Count];
        var usedPropertyNames = new HashSet<string>(inputPropertyNames, StringComparer.Ordinal);

        // Outputs that collide with an input claim their disambiguated name first. The name is derived from the input
        // names only, so it stays the same when a later version declares an output that happens to have that name;
        // that later output is the one that gets a suffix.
        for (var i = 0; i < baseNames.Count; i++)
        {
            if (inputPropertyNames.Contains(baseNames[i].Camelize()))
                safeNames[i] = GetUniquePropertyName(baseNames[i], usedPropertyNames);
        }

        // Remaining outputs reserve their own names before any suffix is handed out. Otherwise an earlier output
        // whose own name was taken could claim the unchanged name of a later output, silently re-pointing that
        // later output's stored binding to the earlier output.
        for (var i = 0; i < baseNames.Count; i++)
        {
            if (safeNames[i] == null && !usedPropertyNames.Contains(baseNames[i].Camelize()))
            {
                safeNames[i] = baseNames[i];
                usedPropertyNames.Add(baseNames[i].Camelize());
            }
        }

        // Outputs whose own name is taken get a suffix.
        for (var i = 0; i < baseNames.Count; i++)
        {
            if (safeNames[i] == null)
                safeNames[i] = GetUniquePropertyName(baseNames[i], usedPropertyNames);
        }

        return safeNames.ToList();
    }

    public static string GetUnsafePropertyName(Type type, string name)
    {
        var unsafeName = RemovePropertyNamePrefix(name);
        var isReservedName = IsReservedName(type, unsafeName);
        return isReservedName ? unsafeName : name;
    }

    private static string GetUniquePropertyName(string baseName, HashSet<string> usedPropertyNames)
    {
        var safeName = baseName;

        for (var suffix = 1; usedPropertyNames.Contains(safeName.Camelize()); suffix++)
            safeName = $"{baseName}{CollisionSuffix}{(suffix == 1 ? "" : suffix.ToString())}";

        usedPropertyNames.Add(safeName.Camelize());
        return safeName;
    }

    private static string PrefixPropertyName(string name) => $"_{name}";
    private static string RemovePropertyNamePrefix(string name) => name.TrimStart('_');
    private static bool IsReservedName(Type type, string name) => type.GetProperty(name) != null;
}
