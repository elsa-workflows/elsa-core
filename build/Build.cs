using System;
using System.Collections.Generic;
using System.Linq;
using Nuke.Common;
using Nuke.Common.CI;
using Nuke.Common.CI.GitHubActions;
using Nuke.Common.Git;
using Nuke.Common.IO;
using Nuke.Common.ProjectModel;
using Nuke.Common.Tooling;
using Nuke.Common.Tools.Coverlet;
using Nuke.Common.Tools.DotNet;
using Nuke.Common.Utilities.Collections;
using Nuke.Components;
using Serilog;

[ShutdownDotNetAfterServerBuild]
partial class Build : NukeBuild, ITest, IPack
{
    public static int Main() => Execute<Build>(x => ((ICompile)x).Compile);

    [Parameter("Configuration to build - Default is 'Debug' (local) or 'Release' (server)")]
    readonly Configuration Configuration = IsLocalBuild ? Configuration.Debug : Configuration.Release;

    [GitRepository] readonly GitRepository GitRepository;

    IEnumerable<AbsolutePath> SourceDirectories => new[] { RootDirectory / "core" / "src", RootDirectory / "extensions" / "src", RootDirectory / "studio" / "src", RootDirectory / "apps" / "src" };

    public AbsolutePath PackagesDirectory => RootDirectory / "packages";
    public AbsolutePath TestResultDirectory => RootDirectory / "testresults";

    string TagVersion => GitRepository.Tags.SingleOrDefault(x => "v".StartsWith(x))?[1..];
    bool IsTaggedBuild => !string.IsNullOrWhiteSpace(TagVersion);

    string VersionSuffix;

    [Parameter] string Version;

    [Parameter] bool AnalyseCode;

    bool IsConsolidatedPackageProof => string.Equals(
        Environment.GetEnvironmentVariable("ConsolidatedPackageProof"), "true", StringComparison.OrdinalIgnoreCase);

    bool IsConsolidatedReleaseCandidate => string.Equals(
        Environment.GetEnvironmentVariable("ConsolidatedReleaseCandidate"), "true", StringComparison.OrdinalIgnoreCase);

    bool IsConsolidatedPackageBuild => IsConsolidatedPackageProof || IsConsolidatedReleaseCandidate;

    protected override void OnBuildInitialized()
    {
        VersionSuffix = !IsTaggedBuild
            ? $"preview-{DateTime.UtcNow:yyyyMMdd-HHmm}"
            : "";

        if (IsLocalBuild)
        {
            VersionSuffix = $"dev-{DateTime.UtcNow:yyyyMMdd-HHmm}";
        }

        Log.Information("BUILD SETUP:\nConfiguration: {Configuration}\nVersion Suffix: {VersionSuffix}\nVersion: {Version}\nTagged Build: {IsTaggedBuild}\nAnalyse Code: {AnalyseCode}",
            Configuration, VersionSuffix, Version, IsTaggedBuild, AnalyseCode);
    }

    Target Clean => _ => _
        .Before<IRestore>(x => x.Restore)
        .Executes(() =>
        {
            SourceDirectories.SelectMany(directory => directory.GlobDirectories("**/bin", "**/obj")).ForEach(x => x.DeleteDirectory());
            ((IHazArtifacts)this).ArtifactsDirectory.CreateOrCleanDirectory();

            TestResultDirectory.CreateOrCleanDirectory();
        });

    public Configure<DotNetRestoreSettings> RestoreSettings => _ => _
        .SetVerbosity(DotNetVerbosity.quiet)
        .When(_ => IsConsolidatedPackageBuild, settings => settings
            .SetProperty("Configuration", "Release")
            .SetProperty("Version", Version)
            .SetProperty("PackageVersion", Version)
            .SetProperty("ConsolidatedReleaseCandidate", IsConsolidatedReleaseCandidate ? "true" : "false"));

    public Configure<DotNetBuildSettings> CompileSettings => _ => _
        // ensure we don't generate too much output in CI run
        // 0  Turns off emission of all warning messages
        // 1  Displays severe warning messages
        .SetWarningLevel(IsServerBuild ? 0 : 1)
        .When(_ => IsConsolidatedPackageBuild, settings => settings
            .SetProperty("Configuration", "Release")
            .SetProperty("Version", Version)
            .SetProperty("PackageVersion", Version)
            .SetProperty("EmbedAllSources", "true")
            .SetProperty("ConsolidatedReleaseCandidate", IsConsolidatedReleaseCandidate ? "true" : "false"));

    public Configure<DotNetPackSettings> PackSettings => settings =>
        (string.IsNullOrWhiteSpace(Version) ? settings : settings.SetVersion(Version))
            .When(_ => IsConsolidatedPackageBuild, configured => configured
                .SetProperty("Configuration", "Release")
                .SetProperty("Version", Version)
                .SetProperty("PackageVersion", Version)
                .SetProperty("ConsolidatedReleaseCandidate", IsConsolidatedReleaseCandidate ? "true" : "false"));

    public IEnumerable<Project> TestProjects =>
        ((IHazSolution)this).Solution.AllProjects.Where(x => x.Name.EndsWith("Tests"));

    public Configure<DotNetTestSettings, Project> TestProjectSettings => (testSettings, project) => testSettings
        .EnableBlameHang()
        .SetBlameHangTimeout("10m")
        .SetBlameHangDumpType("mini")
        .When(_ => GitHubActions.Instance is not null, settings => settings
            .AddLoggers("GitHubActions;report-warnings=false")
            .AddLoggers($"trx;LogFilePrefix={project.Name}")
            .SetResultsDirectory(TestResultDirectory))
        .When(_ => AnalyseCode, settings => settings
            .SetCoverletOutputFormat(CoverletOutputFormat.opencover)
            .EnableCollectCoverage()
            .SetResultsDirectory(TestResultDirectory)
            .SetCoverletOutput($"{TestResultDirectory}/opencoverCoverage.xml")
            .AddProcessAdditionalArguments("--collect:\"XPlat Code Coverage;Format=opencover\"")
        );
}
