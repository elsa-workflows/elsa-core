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
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Messages;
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

    [Theory]
    [InlineData("missing-activity-instance", "FailOnce", "No existing activity execution context was found and no activity ID was specified")]
    [InlineData(null, "MissingActivity", "Activity with ID MissingActivity not found")]
    public async Task Retry_WhenIncidentTargetCannotBeResolved_Then_AlterationFailsAndInstanceStaysFaulted(string? activityInstanceId, string activityId, string expectedError)
    {
        var instanceIds = await StartFaultedInstancesAsync(1);
        var instance = Assert.Single(await FindInstancesAsync(instanceIds));

        // Point the incident at a target that cannot be scheduled: an unknown activity instance, or an unknown
        // activity ID when the incident has no activity instance ID and falls back to the node ID.
        instance.WorkflowState.Incidents =
        [
            new ActivityIncident(activityId, activityId, nameof(FailOnceActivity), "Transient test failure", null, DateTimeOffset.UtcNow, activityInstanceId)
        ];
        await Services.GetRequiredService<IWorkflowInstanceStore>().SaveAsync(instance);

        var response = await HttpClient.PostAsJsonAsync("/alterations/workflows/retry", new { workflowInstanceIds = instanceIds });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        Assert.Contains(expectedError, body);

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

        public int RegisterAttempt(string workflowInstanceId) => _attempts.AddOrUpdate(workflowInstanceId, 1, (_, attempts) => attempts + 1);
        public int GetAttempts(string workflowInstanceId) => _attempts.TryGetValue(workflowInstanceId, out var attempts) ? attempts : 0;
    }

    public sealed class FailOnceActivity : CodeActivity
    {
        protected override void Execute(ActivityExecutionContext context)
        {
            var attempts = context.GetRequiredService<RetryProbe>().RegisterAttempt(context.WorkflowExecutionContext.Id);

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
