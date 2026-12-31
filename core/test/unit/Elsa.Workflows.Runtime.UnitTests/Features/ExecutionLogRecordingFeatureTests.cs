using Elsa.Extensions;
using Elsa.Workflows.Runtime.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Runtime.UnitTests.Features;

public class ExecutionLogRecordingFeatureTests
{
    [Fact]
    public void UseWorkflowRuntime_ByDefault_EnablesBothRecordings()
    {
        var options = BuildOptions(_ => { });

        Assert.True(options.IsActivityExecutionRecordingEnabled);
        Assert.True(options.IsWorkflowExecutionLogRecordingEnabled);
    }

    [Fact]
    public void DisableExecutionLogs_DisablesBothRecordings()
    {
        var options = BuildOptions(feature => feature.DisableExecutionLogs());

        Assert.False(options.IsActivityExecutionRecordingEnabled);
        Assert.False(options.IsWorkflowExecutionLogRecordingEnabled);
    }

    [Fact]
    public void DisableActivityExecutionRecording_DisablesOnlyActivityRecording()
    {
        var options = BuildOptions(feature => feature.DisableActivityExecutionRecording());

        Assert.False(options.IsActivityExecutionRecordingEnabled);
        Assert.True(options.IsWorkflowExecutionLogRecordingEnabled);
    }

    [Fact]
    public void DisableWorkflowExecutionLogRecording_DisablesOnlyWorkflowLogRecording()
    {
        var options = BuildOptions(feature => feature.DisableWorkflowExecutionLogRecording());

        Assert.True(options.IsActivityExecutionRecordingEnabled);
        Assert.False(options.IsWorkflowExecutionLogRecordingEnabled);
    }

    [Fact]
    public void UseWorkflowRuntime_BindsOptionsFromConfigurationSection()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{ExecutionLogRecordingOptions.ConfigurationSectionName}:{nameof(ExecutionLogRecordingOptions.IsActivityExecutionRecordingEnabled)}"] = "false",
                [$"{ExecutionLogRecordingOptions.ConfigurationSectionName}:{nameof(ExecutionLogRecordingOptions.IsWorkflowExecutionLogRecordingEnabled)}"] = "false",
            })
            .Build();
        var options = BuildOptions(_ => { }, configuration);

        Assert.False(options.IsActivityExecutionRecordingEnabled);
        Assert.False(options.IsWorkflowExecutionLogRecordingEnabled);
    }

    [Fact]
    public void UseWorkflowRuntime_CodeConfigurationOverridesConfigurationSection()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                // The section explicitly re-enables activity recording; the code call below must still win.
                [$"{ExecutionLogRecordingOptions.ConfigurationSectionName}:{nameof(ExecutionLogRecordingOptions.IsActivityExecutionRecordingEnabled)}"] = "true",
                [$"{ExecutionLogRecordingOptions.ConfigurationSectionName}:{nameof(ExecutionLogRecordingOptions.IsWorkflowExecutionLogRecordingEnabled)}"] = "false",
            })
            .Build();
        var options = BuildOptions(feature => feature.DisableActivityExecutionRecording(), configuration);

        Assert.False(options.IsActivityExecutionRecordingEnabled);
        Assert.False(options.IsWorkflowExecutionLogRecordingEnabled);
    }

    [Fact]
    public void DisableCallsMadeAfterApply_StillApplyWhenOptionsResolve()
    {
        var services = new ServiceCollection();
        var module = services.CreateModule();
        Elsa.Workflows.Runtime.Features.WorkflowRuntimeFeature? feature = null;
        module.UseWorkflowRuntime(f => feature = f);
        module.Apply();

        // AddElsa applies the module before it returns; a Disable* call made after it must still take effect.
        feature!.DisableWorkflowExecutionLogRecording();

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<ExecutionLogRecordingOptions>>().Value;

        Assert.True(options.IsActivityExecutionRecordingEnabled);
        Assert.False(options.IsWorkflowExecutionLogRecordingEnabled);
    }

    private static ExecutionLogRecordingOptions BuildOptions(Action<Elsa.Workflows.Runtime.Features.WorkflowRuntimeFeature> configure, IConfiguration? configuration = default)
    {
        var services = new ServiceCollection();
        var module = services.CreateModule();

        if (configuration != null)
            services.AddSingleton<IConfiguration>(configuration);

        module.UseWorkflowRuntime(configure);
        module.Apply();

        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<ExecutionLogRecordingOptions>>().Value;
    }
}
