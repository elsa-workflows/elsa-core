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
    /// written as a JSON property, an output that shares its JSON property name with an input (or with another output)
    /// gets a suffix so that it neither overwrites the input nor produces a duplicate JSON property. Outputs that do not
    /// collide keep their current name.
    /// </summary>
    public static List<string> GetSafeOutputPropertyNames(Type type, IReadOnlyList<string> inputNames, IReadOnlyList<string> outputNames)
    {
        var reservedPropertyNames = inputNames.Select(x => x.Camelize()).ToHashSet(StringComparer.Ordinal);
        var baseNames = outputNames.Select(x => GetSafePropertyName(type, x)).ToList();
        var safeNames = new string[outputNames.Count];

        // Outputs that do not collide keep their own name.
        for (var i = 0; i < baseNames.Count; i++)
        {
            if (reservedPropertyNames.Add(baseNames[i].Camelize()))
                safeNames[i] = baseNames[i];
        }

        // Colliding outputs get a suffix that avoids the inputs, the kept names and the other colliding names.
        for (var i = 0; i < baseNames.Count; i++)
        {
            if (safeNames[i] != null)
                continue;

            var baseName = baseNames[i];
            var safeName = baseName;

            for (var suffix = 1; reservedPropertyNames.Contains(safeName.Camelize()); suffix++)
                safeName = $"{baseName}{CollisionSuffix}{(suffix == 1 ? "" : suffix.ToString())}";

            reservedPropertyNames.Add(safeName.Camelize());
            safeNames[i] = safeName;
        }

        return safeNames.ToList();
    }

    public static string GetUnsafePropertyName(Type type, string name)
    {
        var unsafeName = RemovePropertyNamePrefix(name);
        var isReservedName = IsReservedName(type, unsafeName);
        return isReservedName ? unsafeName : name;
    }

    private static string PrefixPropertyName(string name) => $"_{name}";
    private static string RemovePropertyNamePrefix(string name) => name.TrimStart('_');
    private static bool IsReservedName(Type type, string name) => type.GetProperty(name) != null;
}
