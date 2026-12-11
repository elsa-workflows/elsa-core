using System.Reflection;

namespace Elsa.Studio;

/// <summary>
/// Represents the version of the tool.
/// </summary>
public static class ToolVersion
{
    /// <summary>
    /// The version of the tool, recorded on workflow definitions saved by Studio.
    /// </summary>
    public static readonly Version Version = new(3, 10, 0, 0);

    /// <summary>
    /// Gets the display version of the tool. When the build stamped a release version into this
    /// assembly (via <c>-p:Version</c>), that version is shown; otherwise <see cref="Version"/>.
    /// </summary>
    /// <returns>The result of the operation.</returns>
    public static string GetDisplayVersion()
    {
        var informationalVersion = typeof(ToolVersion).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        return GetDisplayVersion(informationalVersion);
    }

    internal static string GetDisplayVersion(string? informationalVersion)
    {
        // Drop the "+" build metadata and any "-" prerelease suffix (e.g. -preview, -rc):
        // "3.11.2+abc123" or "3.11.0-rc.1+abc123" -> "3.11.2" / "3.11.0".
        var numericVersion = (informationalVersion ?? "").Split('+')[0].Split('-')[0];

        // Builds that don't stamp a version keep the SDK default "1.0.0"; show the known version instead.
        if (!Version.TryParse(numericVersion, out var stampedVersion) || stampedVersion.Major < 3)
            return Version.ToString(2);

        return stampedVersion.ToString(2);
    }
}
