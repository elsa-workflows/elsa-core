using System.Reflection;

namespace Elsa.Studio;

/// <summary>
/// Represents the version of the tool. It is read from this assembly's informational version,
/// which the build sets via <c>-p:Version</c>, so the displayed version follows the released version.
/// </summary>
public static class ToolVersion
{
    /// <summary>
    /// The version of the tool.
    /// </summary>
    public static readonly Version Version = ReadAssemblyVersion();

    /// <summary>
    /// Gets the display version of the tool.
    /// </summary>
    /// <returns>The result of the operation.</returns>
    public static string GetDisplayVersion() => Version.ToString(2);

    private static Version ReadAssemblyVersion()
    {
        var informationalVersion = typeof(ToolVersion).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion ?? "";

        // "3.11.2+abc123" or "3.11.0-preview.4+abc123" -> "3.11.2" / "3.11.0".
        var numericVersion = informationalVersion.Split('+')[0].Split('-')[0];

        return Version.TryParse(numericVersion, out var version) ? version : new Version(0, 0);
    }
}
