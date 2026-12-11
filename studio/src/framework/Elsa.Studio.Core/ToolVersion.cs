using System.Reflection;

namespace Elsa.Studio;

/// <summary>
/// Represents the version of the tool.
/// </summary>
public static class ToolVersion
{
    // Used by builds that don't stamp a version. Declared before Version, which depends on it during static initialization.
    private static readonly Version FallbackVersion = new(3, 10, 0, 0);

    /// <summary>
    /// The version of the tool, recorded on workflow definitions saved by Studio. When the build stamped a
    /// release version into this assembly (via <c>-p:Version</c>), that version is used; otherwise 3.10.0.0.
    /// </summary>
    public static readonly Version Version = GetVersion(GetInformationalVersion());

    /// <summary>
    /// Gets the display version of the tool, i.e. <see cref="Version"/> as major.minor.
    /// </summary>
    /// <returns>The result of the operation.</returns>
    public static string GetDisplayVersion() => Version.ToString(2);

    internal static string GetDisplayVersion(string? informationalVersion) => GetVersion(informationalVersion).ToString(2);

    internal static Version GetVersion(string? informationalVersion)
    {
        // Drop the "+" build metadata and any "-" prerelease suffix (e.g. -preview, -rc):
        // "3.11.2+abc123" or "3.11.0-rc.1+abc123" -> "3.11.2" / "3.11.0".
        var numericVersion = (informationalVersion ?? "").Split('+')[0].Split('-')[0];

        // Builds that don't stamp a version keep the SDK default "1.0.0"; use the known version instead.
        if (!Version.TryParse(numericVersion, out var stampedVersion) || stampedVersion.Major < 3)
            return FallbackVersion;

        return stampedVersion;
    }

    private static string? GetInformationalVersion() =>
        typeof(ToolVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
}
