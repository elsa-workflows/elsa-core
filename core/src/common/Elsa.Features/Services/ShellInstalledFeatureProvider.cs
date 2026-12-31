using CShells;
using CShells.Features;
using Elsa.Features.Contracts;
using Elsa.Features.Models;

namespace Elsa.Features.Services;

/// <summary>
/// Shell-based implementation of <see cref="IInstalledFeatureProvider"/> that reads from CShells feature descriptors.
/// </summary>
/// <remarks>
/// The shell's DI container holds the descriptors of every feature discovered in the host, so they are narrowed down to
/// <see cref="ShellSettings.EnabledFeatures"/>, which includes features enabled as a dependency of another feature.
/// </remarks>
public class ShellInstalledFeatureProvider : IInstalledFeatureProvider
{
    private readonly IEnumerable<ShellFeatureDescriptor> _shellFeatures;
    private readonly ShellSettings? _shellSettings;

    /// <summary>
    /// Initializes a new instance of the <see cref="ShellInstalledFeatureProvider"/> class.
    /// </summary>
    public ShellInstalledFeatureProvider(IEnumerable<ShellFeatureDescriptor> shellFeatures, ShellSettings shellSettings)
    {
        _shellFeatures = shellFeatures;
        _shellSettings = shellSettings;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ShellInstalledFeatureProvider"/> class that reports every discovered feature, enabled or not.
    /// </summary>
    [Obsolete("Use the constructor that accepts ShellSettings instead. Removed in the next major version.")]
    public ShellInstalledFeatureProvider(IEnumerable<ShellFeatureDescriptor> shellFeatures)
    {
        _shellFeatures = shellFeatures;
    }

    /// <inheritdoc />
    public IEnumerable<FeatureDescriptor> List()
    {
        return GetEnabledFeatures().Select(MapToElsaFeatureDescriptor);
    }

    /// <inheritdoc />
    public FeatureDescriptor? Find(string fullName)
    {
        var shellFeature = GetEnabledFeatures().FirstOrDefault(sf => MapToFullName(sf) == fullName);

        return shellFeature != null ? MapToElsaFeatureDescriptor(shellFeature) : null;
    }

    private IEnumerable<ShellFeatureDescriptor> GetEnabledFeatures()
    {
        var features = _shellFeatures.Where(sf => sf.StartupType != null);

        if (_shellSettings == null)
            return features;

        var enabledFeatures = _shellSettings.EnabledFeatures.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return features.Where(sf => enabledFeatures.Contains(sf.Id));
    }

    private static FeatureDescriptor MapToElsaFeatureDescriptor(ShellFeatureDescriptor shell)
    {
        // Extract namespace and name from shell feature
        var type = shell.StartupType!;
        var ns = type.Namespace ?? "Unknown";
        var name = shell.Id;

        // Try to get display name and description from metadata
        // These can be set via ShellFeatureAttribute properties
        var displayName = shell.Metadata.TryGetValue("DisplayName", out var dn)
            ? dn.ToString() ?? name
            : name;

        var description = shell.Metadata.TryGetValue("Description", out var desc)
            ? desc.ToString() ?? string.Empty
            : string.Empty;

        return new FeatureDescriptor(name, ns, displayName, description);
    }

    private static string MapToFullName(ShellFeatureDescriptor shell)
    {
        var ns = shell.StartupType?.Namespace ?? "Unknown";
        return $"{ns}.{shell.Id}";
    }
}
