using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Elsa;
using Elsa.Alterations.Endpoints.Workflows.Retry;
using Elsa.Alterations.Extensions;
using Elsa.Common.Models;
using Elsa.Extensions;
using Elsa.Testing.Shared;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Activities.Flowchart.Activities;
using Elsa.Workflows.Activities.Flowchart.Models;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Models;
using Elsa.Workflows.Options;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Messages;
using Elsa.Workflows.Signals;
using FastEndpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Alterations.IntegrationTests;

[Collection(EndpointSecurityTestCollection.Name)]
public class RetryEndpointTests : IAsyncLifetime
{
    private readonly RetryProbe _probe = new();
    private WebApplication? _app;
    private HttpClient? _httpClient;
    private bool _wasSecurityEnabled;

    private HttpClient HttpClient => _httpClient ?? throw new InvalidOperationException("The test HTTP client has not been initialized.");
    private IServiceProvider Services => _app?.Services ?? throw new InvalidOperationException("The test host has not been initialized.");

    public async Task InitializeAsync()
    {
        _wasSecurityEnabled = EndpointSecurityOptions.SecurityIsEnabled;
        EndpointSecurityOptions.SecurityIsEnabled = false;

        try
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddLogging();
            builder.Services.AddSingleton(_probe);
            builder.Services.AddFastEndpoints(o =>
            {
                o.Assemblies = [typeof(Retry).Assembly];
                o.DisableAutoDiscovery = true;
                o.Filter = endpointType => endpointType == typeof(Retry);
            });
            builder.Services.AddElsa(elsa => elsa
                .AddActivitiesFrom<WriteLine>()
                .UseScheduling()
                .UseCSharp(options => options.AllowHostCodeExecution = true)
                .UseJavaScript()
                .UseLiquid()
                .UseWorkflowManagement()
                .UseWorkflows()
                .UseAlterations()
                .AddWorkflow<FailOnceWorkflow>()
                .AddWorkflow<FailTwiceWorkflow>()
                .AddWorkflow<FaultedRootWorkflow>()
                .AddWorkflow<FailOnceFlowchartWorkflow>()
                .AddWorkflow<FailOnceCustomContainerWorkflow>()
                .AddWorkflow<CompletedWorkflow>()
                .AddActivitiesFrom<FailOnceActivity>());

            _app = builder.Build();
            _app.UseFastEndpoints();

            await _app.StartAsync();
            _httpClient = _app.GetTestClient();
            await Services.PopulateRegistriesAsync();
        }
        catch
        {
            EndpointSecurityOptions.SecurityIsEnabled = _wasSecurityEnabled;
            await DisposeAppAsync(false);
            throw;
        }
    }

    public async Task DisposeAsync()
    {
        EndpointSecurityOptions.SecurityIsEnabled = _wasSecurityEnabled;
        await DisposeAppAsync(true);
    }

    [Fact]
    public async Task Retry_WhenTwoInstancesAreFaulted_Then_RetriesEachInstanceOnceAndCompletes()
    {
        var instanceIds = await StartFaultedInstancesAsync(2);
        Assert.All(instanceIds, id => Assert.Equal(1, _probe.GetAttempts(id)));

        var response = await HttpClient.PostAsJsonAsync("/alterations/workflows/retry", new { workflowInstanceIds = instanceIds });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);

        using var document = JsonDocument.Parse(body);
        var results = document.RootElement.GetProperty("results").EnumerateArray().ToList();
        Assert.Equal(instanceIds.Count, results.Count);
        Assert.Equal(instanceIds.OrderBy(x => x), results.Select(x => x.GetProperty("workflowInstanceId").GetString()!).OrderBy(x => x));
        Assert.All(results, result =>
        {
            Assert.True(result.GetProperty("isSuccessful").GetBoolean());
            Assert.True(result.GetProperty("workflowHasScheduledWork").GetBoolean());
        });

        // The endpoint dispatches the retried instances, which run the retried activity a second time and finish.
        await WaitUntilAsync(async () =>
        {
            var instances = await FindInstancesAsync(instanceIds);
            return instances.All(x => x.Status == WorkflowStatus.Finished && x.SubStatus == WorkflowSubStatus.Finished) && instanceIds.All(id => _probe.GetAttempts(id) == 2);
        });
    }

    [Fact]
    public async Task Retry_WhenInstanceCompleted_Then_ReportsUnsuccessfulWithoutRetrying()
    {
        var runtime = Services.GetRequiredService<IWorkflowRuntime>();
        var client = await runtime.CreateClientAsync();
        var run = await client.CreateAndRunInstanceAsync(new CreateAndRunWorkflowInstanceRequest
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(CompletedWorkflow), VersionOptions.Published)
        });
        Assert.Equal(WorkflowStatus.Finished, run.Status);
        Assert.Equal(WorkflowSubStatus.Finished, run.SubStatus);

        var response = await HttpClient.PostAsJsonAsync("/alterations/workflows/retry", new { workflowInstanceIds = new[] { run.WorkflowInstanceId } });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);

        using var document = JsonDocument.Parse(body);
        var result = Assert.Single(document.RootElement.GetProperty("results").EnumerateArray());
        Assert.Equal(run.WorkflowInstanceId, result.GetProperty("workflowInstanceId").GetString());
        Assert.False(result.GetProperty("isSuccessful").GetBoolean());
        Assert.False(result.GetProperty("workflowHasScheduledWork").GetBoolean());

        var instance = Assert.Single(await FindInstancesAsync([run.WorkflowInstanceId]));
        Assert.Equal(WorkflowStatus.Finished, instance.Status);
        Assert.Equal(WorkflowSubStatus.Finished, instance.SubStatus);
    }

    [Fact]
    public async Task Retry_WhenFinishedInstanceHasAnIncident_Then_FailsTheAlterationInsteadOfReportingSuccess()
    {
        var instanceIds = await StartFaultedInstancesAsync(1);
        var instance = Assert.Single(await FindInstancesAsync(instanceIds));

        // Simulate an instance that finished (not faulted) while a recorded incident is still present in its state.
        instance.WorkflowState.SubStatus = WorkflowSubStatus.Finished;
        instance.SubStatus = WorkflowSubStatus.Finished;
        await Services.GetRequiredService<IWorkflowInstanceStore>().SaveAsync(instance);

        var response = await HttpClient.PostAsJsonAsync("/alterations/workflows/retry", new { workflowInstanceIds = instanceIds });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        Assert.Contains("cannot be retried", body);

        using var document = JsonDocument.Parse(body);
        var result = Assert.Single(document.RootElement.GetProperty("results").EnumerateArray());
        Assert.False(result.GetProperty("isSuccessful").GetBoolean());
        Assert.False(result.GetProperty("workflowHasScheduledWork").GetBoolean());

        Assert.Equal(1, _probe.GetAttempts(instance.Id));
        var reloaded = Assert.Single(await FindInstancesAsync(instanceIds));
        Assert.Equal(WorkflowStatus.Finished, reloaded.Status);
        Assert.Equal(WorkflowSubStatus.Finished, reloaded.SubStatus);
    }

    [Fact]
    public async Task Retry_WhenInstanceCancelled_Then_FailsTheAlterationInsteadOfRetrying()
    {
        var instanceIds = await StartFaultedInstancesAsync(1);
        var instance = Assert.Single(await FindInstancesAsync(instanceIds));

        // Simulate a cancelled instance that still carries an incident.
        instance.WorkflowState.SubStatus = WorkflowSubStatus.Cancelled;
        instance.SubStatus = WorkflowSubStatus.Cancelled;
        await Services.GetRequiredService<IWorkflowInstanceStore>().SaveAsync(instance);

        var response = await HttpClient.PostAsJsonAsync("/alterations/workflows/retry", new { workflowInstanceIds = instanceIds });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        Assert.Contains("Cancelled and cannot be retried", body);

        using var document = JsonDocument.Parse(body);
        var result = Assert.Single(document.RootElement.GetProperty("results").EnumerateArray());
        Assert.False(result.GetProperty("isSuccessful").GetBoolean());
        Assert.False(result.GetProperty("workflowHasScheduledWork").GetBoolean());

        Assert.Equal(1, _probe.GetAttempts(instance.Id));
        var reloaded = Assert.Single(await FindInstancesAsync(instanceIds));
        Assert.Equal(WorkflowStatus.Finished, reloaded.Status);
        Assert.Equal(WorkflowSubStatus.Cancelled, reloaded.SubStatus);
    }

    [Fact]
    public async Task Retry_WhenIncidentActivityInstanceIsMissing_Then_SkipsItAndInstanceStaysFaulted()
    {
        var instanceIds = await StartFaultedInstancesAsync(1);
        var instance = Assert.Single(await FindInstancesAsync(instanceIds));

        // An incident whose activity execution context is no longer present cannot be retried. Completed execution
        // contexts are not persisted, so this is what remains in the state after an earlier retry succeeded.
        instance.WorkflowState.Incidents =
        [
            new ActivityIncident("FailOnce", "FailOnce", nameof(FailOnceActivity), "Transient test failure", null, DateTimeOffset.UtcNow, "missing-activity-instance")
        ];
        await Services.GetRequiredService<IWorkflowInstanceStore>().SaveAsync(instance);

        var response = await HttpClient.PostAsJsonAsync("/alterations/workflows/retry", new { workflowInstanceIds = instanceIds });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        Assert.DoesNotContain("No existing activity execution context", body);
        Assert.Contains("No retryable incidents were found", body);

        using var document = JsonDocument.Parse(body);
        var result = Assert.Single(document.RootElement.GetProperty("results").EnumerateArray());
        Assert.False(result.GetProperty("isSuccessful").GetBoolean());
        Assert.False(result.GetProperty("workflowHasScheduledWork").GetBoolean());

        Assert.Equal(1, _probe.GetAttempts(instance.Id));
        var reloaded = Assert.Single(await FindInstancesAsync(instanceIds));
        Assert.Equal(WorkflowStatus.Finished, reloaded.Status);
        Assert.Equal(WorkflowSubStatus.Faulted, reloaded.SubStatus);
        Assert.NotNull(reloaded.WorkflowState.FinishedAt);
    }

    [Fact]
    public async Task Retry_WhenIncidentFallsBackToMissingActivityId_Then_AlterationFailsAndInstanceStaysFaulted()
    {
        var instanceIds = await StartFaultedInstancesAsync(1);
        var instance = Assert.Single(await FindInstancesAsync(instanceIds));

        // An incident without an activity instance ID falls back to scheduling by node ID, which fails for an unknown node.
        instance.WorkflowState.Incidents =
        [
            new ActivityIncident("MissingActivity", "MissingActivity", nameof(FailOnceActivity), "Transient test failure", null, DateTimeOffset.UtcNow)
        ];
        await Services.GetRequiredService<IWorkflowInstanceStore>().SaveAsync(instance);

        var response = await HttpClient.PostAsJsonAsync("/alterations/workflows/retry", new { workflowInstanceIds = instanceIds });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        Assert.Contains("Activity with ID MissingActivity not found", body);

        using var document = JsonDocument.Parse(body);
        var result = Assert.Single(document.RootElement.GetProperty("results").EnumerateArray());
        Assert.False(result.GetProperty("isSuccessful").GetBoolean());
        Assert.False(result.GetProperty("workflowHasScheduledWork").GetBoolean());

        Assert.Equal(1, _probe.GetAttempts(instance.Id));
        var reloaded = Assert.Single(await FindInstancesAsync(instanceIds));
        Assert.Equal(WorkflowStatus.Finished, reloaded.Status);
        Assert.Equal(WorkflowSubStatus.Faulted, reloaded.SubStatus);
        Assert.NotNull(reloaded.WorkflowState.FinishedAt);
    }

    [Fact]
    public async Task Retry_WhenIncidentHasNoActivityInstanceId_Then_FallsBackToActivityId()
    {
        var instanceIds = await StartFaultedInstancesAsync(1);
        var instance = Assert.Single(await FindInstancesAsync(instanceIds));

        // Simulate an incident recorded without an activity instance ID, which falls back to scheduling by activity ID.
        var incident = Assert.Single(instance.WorkflowState.Incidents);
        instance.WorkflowState.Incidents =
        [
            new ActivityIncident(incident.ActivityId, incident.ActivityNodeId, incident.ActivityType, incident.Message, incident.Exception, incident.Timestamp)
        ];
        await Services.GetRequiredService<IWorkflowInstanceStore>().SaveAsync(instance);

        var response = await HttpClient.PostAsJsonAsync("/alterations/workflows/retry", new { workflowInstanceIds = instanceIds });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);

        using var document = JsonDocument.Parse(body);
        var result = Assert.Single(document.RootElement.GetProperty("results").EnumerateArray());
        Assert.True(result.GetProperty("isSuccessful").GetBoolean());
        Assert.True(result.GetProperty("workflowHasScheduledWork").GetBoolean());

        // The fallback path schedules a new activity instance by node ID, which runs the activity and finishes.
        await WaitUntilAsync(async () =>
        {
            var reloaded = Assert.Single(await FindInstancesAsync(instanceIds));
            return _probe.GetAttempts(instance.Id) == 2 && reloaded.Status == WorkflowStatus.Finished && reloaded.SubStatus == WorkflowSubStatus.Finished;
        });
    }

    [Fact]
    public async Task Retry_WhenEarlierIncidentWasResolvedAndALaterActivityFaults_Then_RetriesOnlyTheFaultedActivity()
    {
        var runtime = Services.GetRequiredService<IWorkflowRuntime>();
        var client = await runtime.CreateClientAsync();
        var run = await client.CreateAndRunInstanceAsync(new CreateAndRunWorkflowInstanceRequest
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(FailTwiceWorkflow), VersionOptions.Published)
        });

        Assert.Equal(WorkflowStatus.Finished, run.Status);
        Assert.Equal(WorkflowSubStatus.Faulted, run.SubStatus);
        var instanceId = run.WorkflowInstanceId;
        Assert.Equal(1, _probe.GetActivityAttempts(instanceId, "First"));
        Assert.Equal(0, _probe.GetActivityAttempts(instanceId, "Second"));

        // First retry: the stored incident still points at the first activity, which succeeds; the second activity faults.
        var firstResponse = await HttpClient.PostAsJsonAsync("/alterations/workflows/retry", new { workflowInstanceIds = new[] { instanceId } });
        var firstBody = await firstResponse.Content.ReadAsStringAsync();
        Assert.True(firstResponse.StatusCode == HttpStatusCode.OK, firstBody);

        await WaitUntilAsync(async () =>
        {
            var instance = Assert.Single(await FindInstancesAsync([instanceId]));
            return instance.Status == WorkflowStatus.Finished
                   && instance.SubStatus == WorkflowSubStatus.Faulted
                   && _probe.GetActivityAttempts(instanceId, "First") == 2
                   && _probe.GetActivityAttempts(instanceId, "Second") == 1
                   && instance.WorkflowState.Incidents.Count == 2;
        });

        // The first activity's execution context is gone, but its incident remains in the state. The second retry
        // must skip it and schedule the activity that is actually faulted.
        var secondResponse = await HttpClient.PostAsJsonAsync("/alterations/workflows/retry", new { workflowInstanceIds = new[] { instanceId } });
        var secondBody = await secondResponse.Content.ReadAsStringAsync();
        Assert.True(secondResponse.StatusCode == HttpStatusCode.OK, secondBody);

        using (var document = JsonDocument.Parse(secondBody))
        {
            var result = Assert.Single(document.RootElement.GetProperty("results").EnumerateArray());
            Assert.True(result.GetProperty("isSuccessful").GetBoolean());
            Assert.True(result.GetProperty("workflowHasScheduledWork").GetBoolean());
        }

        await WaitUntilAsync(async () =>
        {
            var instance = Assert.Single(await FindInstancesAsync([instanceId]));
            return instance.Status == WorkflowStatus.Finished
                   && instance.SubStatus == WorkflowSubStatus.Finished
                   && _probe.GetActivityAttempts(instanceId, "Second") == 2;
        });

        Assert.Equal(2, _probe.GetActivityAttempts(instanceId, "First"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Retry_WhenNoParentAcceptsTheScheduleSignal_Then_AlterationFailsAndInstanceStaysFaulted(bool useActivityIdFallback)
    {
        var runtime = Services.GetRequiredService<IWorkflowRuntime>();
        var client = await runtime.CreateClientAsync();
        var run = await client.CreateAndRunInstanceAsync(new CreateAndRunWorkflowInstanceRequest
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(FaultedRootWorkflow), VersionOptions.Published)
        });

        Assert.Equal(WorkflowStatus.Finished, run.Status);
        Assert.Equal(WorkflowSubStatus.Faulted, run.SubStatus);
        var instanceId = run.WorkflowInstanceId;
        Assert.Equal(1, _probe.GetActivityAttempts(instanceId, "Root"));

        if (useActivityIdFallback)
        {
            // Drop the activity instance ID so the plan falls back to scheduling a new activity instance by node ID.
            var instance = Assert.Single(await FindInstancesAsync([instanceId]));
            var incident = Assert.Single(instance.WorkflowState.Incidents);
            instance.WorkflowState.Incidents =
            [
                new ActivityIncident(incident.ActivityId, incident.ActivityNodeId, incident.ActivityType, incident.Message, incident.Exception, incident.Timestamp)
            ];
            await Services.GetRequiredService<IWorkflowInstanceStore>().SaveAsync(instance);
        }

        var response = await HttpClient.PostAsJsonAsync("/alterations/workflows/retry", new { workflowInstanceIds = new[] { instanceId } });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        Assert.Contains("no parent activity accepted the schedule signal", body);

        using var document = JsonDocument.Parse(body);
        var result = Assert.Single(document.RootElement.GetProperty("results").EnumerateArray());
        Assert.False(result.GetProperty("isSuccessful").GetBoolean());
        Assert.False(result.GetProperty("workflowHasScheduledWork").GetBoolean());

        Assert.Equal(1, _probe.GetActivityAttempts(instanceId, "Root"));
        var reloaded = Assert.Single(await FindInstancesAsync([instanceId]));
        Assert.Equal(WorkflowStatus.Finished, reloaded.Status);
        Assert.Equal(WorkflowSubStatus.Faulted, reloaded.SubStatus);
        Assert.NotNull(reloaded.WorkflowState.FinishedAt);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Retry_WhenFaultedActivityIsDirectChildOfFlowchart_Then_SchedulesAndDispatches(bool useActivityIdFallback)
    {
        var runtime = Services.GetRequiredService<IWorkflowRuntime>();
        var client = await runtime.CreateClientAsync();
        var run = await client.CreateAndRunInstanceAsync(new CreateAndRunWorkflowInstanceRequest
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(FailOnceFlowchartWorkflow), VersionOptions.Published)
        });

        Assert.Equal(WorkflowStatus.Finished, run.Status);
        Assert.Equal(WorkflowSubStatus.Faulted, run.SubStatus);
        var instanceId = run.WorkflowInstanceId;
        Assert.Equal(1, _probe.GetActivityAttempts(instanceId, "Flow"));

        if (useActivityIdFallback)
        {
            // Drop the activity instance ID so the plan falls back to scheduling a new activity instance by node ID.
            var instance = Assert.Single(await FindInstancesAsync([instanceId]));
            var incident = Assert.Single(instance.WorkflowState.Incidents);
            instance.WorkflowState.Incidents =
            [
                new ActivityIncident(incident.ActivityId, incident.ActivityNodeId, incident.ActivityType, incident.Message, incident.Exception, incident.Timestamp)
            ];
            await Services.GetRequiredService<IWorkflowInstanceStore>().SaveAsync(instance);
        }

        var response = await HttpClient.PostAsJsonAsync("/alterations/workflows/retry", new { workflowInstanceIds = new[] { instanceId } });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);

        using var document = JsonDocument.Parse(body);
        var result = Assert.Single(document.RootElement.GetProperty("results").EnumerateArray());
        Assert.True(result.GetProperty("isSuccessful").GetBoolean(), body);
        Assert.True(result.GetProperty("workflowHasScheduledWork").GetBoolean(), body);

        await WaitUntilAsync(async () =>
        {
            var instance = Assert.Single(await FindInstancesAsync([instanceId]));
            return _probe.GetActivityAttempts(instanceId, "Flow") == 2 && instance.Status == WorkflowStatus.Finished && instance.SubStatus == WorkflowSubStatus.Finished;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Retry_WhenCustomContainerSchedulesWithoutClaimingSignal_Then_SchedulesAndDispatches(bool useActivityIdFallback)
    {
        var runtime = Services.GetRequiredService<IWorkflowRuntime>();
        var client = await runtime.CreateClientAsync();
        var run = await client.CreateAndRunInstanceAsync(new CreateAndRunWorkflowInstanceRequest
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(FailOnceCustomContainerWorkflow), VersionOptions.Published)
        });

        Assert.Equal(WorkflowStatus.Finished, run.Status);
        Assert.Equal(WorkflowSubStatus.Faulted, run.SubStatus);
        var instanceId = run.WorkflowInstanceId;
        Assert.Equal(1, _probe.GetActivityAttempts(instanceId, "Child"));

        if (useActivityIdFallback)
        {
            // Drop the activity instance ID so the plan falls back to scheduling a new activity instance by node ID.
            var instance = Assert.Single(await FindInstancesAsync([instanceId]));
            var incident = Assert.Single(instance.WorkflowState.Incidents);
            instance.WorkflowState.Incidents =
            [
                new ActivityIncident(incident.ActivityId, incident.ActivityNodeId, incident.ActivityType, incident.Message, incident.Exception, incident.Timestamp)
            ];
            await Services.GetRequiredService<IWorkflowInstanceStore>().SaveAsync(instance);
        }

        // The container schedules the child without calling StopPropagation, so the signal is not reported as claimed.
        var response = await HttpClient.PostAsJsonAsync("/alterations/workflows/retry", new { workflowInstanceIds = new[] { instanceId } });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);

        using var document = JsonDocument.Parse(body);
        var result = Assert.Single(document.RootElement.GetProperty("results").EnumerateArray());
        Assert.True(result.GetProperty("isSuccessful").GetBoolean(), body);
        Assert.True(result.GetProperty("workflowHasScheduledWork").GetBoolean(), body);

        await WaitUntilAsync(async () =>
        {
            var instance = Assert.Single(await FindInstancesAsync([instanceId]));
            return _probe.GetActivityAttempts(instanceId, "Child") == 2 && instance.Status == WorkflowStatus.Finished && instance.SubStatus == WorkflowSubStatus.Finished;
        });
    }

    private async Task<List<string>> StartFaultedInstancesAsync(int count)
    {
        var runtime = Services.GetRequiredService<IWorkflowRuntime>();
        var instanceIds = new List<string>();

        for (var i = 0; i < count; i++)
        {
            // A workflow client is bound to one workflow instance, so create a fresh client per instance.
            var client = await runtime.CreateClientAsync();
            var run = await client.CreateAndRunInstanceAsync(new CreateAndRunWorkflowInstanceRequest
            {
                WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(nameof(FailOnceWorkflow), VersionOptions.Published)
            });

            Assert.Equal(WorkflowStatus.Finished, run.Status);
            Assert.Equal(WorkflowSubStatus.Faulted, run.SubStatus);
            instanceIds.Add(run.WorkflowInstanceId);
        }

        return instanceIds;
    }

    private async Task<List<WorkflowInstance>> FindInstancesAsync(IEnumerable<string> instanceIds)
    {
        var store = Services.GetRequiredService<IWorkflowInstanceStore>();
        return (await store.FindManyAsync(new WorkflowInstanceFilter { Ids = instanceIds.ToList() })).ToList();
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);

        while (DateTime.UtcNow < deadline)
        {
            if (await condition())
                return;

            await Task.Delay(100);
        }

        Assert.Fail("The condition was not met within the timeout.");
    }

    private async Task DisposeAppAsync(bool stopApp)
    {
        _httpClient?.Dispose();
        _httpClient = null;

        if (_app == null)
            return;

        if (stopApp)
            await _app.StopAsync();

        await _app.DisposeAsync();
        _app = null;
    }

    public sealed class RetryProbe
    {
        private readonly ConcurrentDictionary<string, int> _attempts = new();
        private readonly ConcurrentDictionary<(string WorkflowInstanceId, string ActivityId), int> _activityAttempts = new();

        public int RegisterAttempt(ActivityExecutionContext context)
        {
            var workflowInstanceId = context.WorkflowExecutionContext.Id;
            var activityId = context.Activity.Id;
            _attempts.AddOrUpdate(workflowInstanceId, 1, (_, attempts) => attempts + 1);
            return _activityAttempts.AddOrUpdate((workflowInstanceId, activityId), 1, (_, attempts) => attempts + 1);
        }

        public int GetAttempts(string workflowInstanceId) => _attempts.TryGetValue(workflowInstanceId, out var attempts) ? attempts : 0;
        public int GetActivityAttempts(string workflowInstanceId, string activityId) => _activityAttempts.TryGetValue((workflowInstanceId, activityId), out var attempts) ? attempts : 0;
    }

    public sealed class FailOnceActivity : CodeActivity
    {
        protected override void Execute(ActivityExecutionContext context)
        {
            var attempts = context.GetRequiredService<RetryProbe>().RegisterAttempt(context);

            if (attempts == 1)
                throw new InvalidOperationException("Transient test failure");
        }
    }

    public sealed class FailOnceWorkflow : WorkflowBase
    {
        protected override void Build(IWorkflowBuilder builder)
        {
            builder.Root = new Sequence
            {
                Activities =
                {
                    new FailOnceActivity { Id = "FailOnce" },
                    new WriteLine("Done")
                }
            };
        }
    }

    public sealed class FailTwiceWorkflow : WorkflowBase
    {
        protected override void Build(IWorkflowBuilder builder)
        {
            builder.Root = new Sequence
            {
                Activities =
                {
                    new FailOnceActivity { Id = "First" },
                    new FailOnceActivity { Id = "Second" },
                    new WriteLine("Done")
                }
            };
        }
    }

    public sealed class FaultedRootWorkflow : WorkflowBase
    {
        protected override void Build(IWorkflowBuilder builder)
        {
            builder.Root = new FailOnceActivity { Id = "Root" };
        }
    }

    public sealed class FailOnceFlowchartWorkflow : WorkflowBase
    {
        protected override void Build(IWorkflowBuilder builder)
        {
            var failOnce = new FailOnceActivity { Id = "Flow" };
            var end = new End { Id = "End" };
            builder.Root = new Flowchart
            {
                Activities = { failOnce, end },
                Connections = { new Connection(failOnce, end) }
            };
        }
    }

    public sealed class NoStopPropagationContainer : Container
    {
        public NoStopPropagationContainer()
        {
            OnSignalReceived<ScheduleChildActivity>(OnScheduleChildActivityAsync);
        }

        protected override async ValueTask ScheduleChildrenAsync(ActivityExecutionContext context)
        {
            await context.ScheduleActivityAsync(Activities.First(), OnChildCompleted);
        }

        private async ValueTask OnChildCompleted(ActivityCompletedContext context)
        {
            await context.TargetContext.CompleteActivityAsync();
        }

        private async ValueTask OnScheduleChildActivityAsync(ScheduleChildActivity signal, SignalContext context)
        {
            var containerContext = context.ReceiverActivityExecutionContext;
            var childActivity = signal.ActivityExecutionContext?.Activity ?? signal.Activity;

            if (childActivity == null || !Activities.Contains(childActivity))
                return;

            // Deliberately does not call context.StopPropagation(): a custom container can schedule the child
            // without claiming the signal.
            await containerContext.ScheduleActivityAsync(childActivity, new ScheduleWorkOptions
            {
                ExistingActivityExecutionContext = signal.ActivityExecutionContext,
                CompletionCallback = OnChildCompleted,
                Input = signal.Input
            });
        }
    }

    public sealed class FailOnceCustomContainerWorkflow : WorkflowBase
    {
        protected override void Build(IWorkflowBuilder builder)
        {
            builder.Root = new NoStopPropagationContainer
            {
                Activities = { new FailOnceActivity { Id = "Child" } }
            };
        }
    }

    public sealed class CompletedWorkflow : WorkflowBase
    {
        protected override void Build(IWorkflowBuilder builder)
        {
            builder.Root = new Sequence
            {
                Activities = { new WriteLine("Completed") }
            };
        }
    }
}
