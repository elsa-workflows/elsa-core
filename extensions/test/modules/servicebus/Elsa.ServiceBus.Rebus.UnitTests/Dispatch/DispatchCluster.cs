using System.Collections.Concurrent;
using Elsa.ServiceBus.Rebus.ShellFeatures;
using Elsa.Workflows;
using Elsa.Workflows.Management;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Messages;
using Elsa.Workflows.Runtime.Requests;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Elsa.ServiceBus.Rebus.UnitTests.Dispatch;

/// <summary>
/// The services that every instance of a test cluster shares: a workflow runtime that counts the runs of each workflow instance,
/// and the Rebus workflow dispatcher feature.
/// </summary>
internal sealed class DispatchCluster
{
    private readonly ConcurrentDictionary<string, int> _runs = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource> _ran = new();
    private readonly IWorkflowRuntime _runtime = Substitute.For<IWorkflowRuntime>();
    private readonly ConcurrentDictionary<string, RunWorkflowInstanceRequest> _requests = new();
    private readonly IPayloadSerializer _payloadSerializer;

    /// <param name="payloadSerializer">
    /// The serializer the dispatcher and handler share. Without one, a stand-in carries the request as its instance ID, which is all
    /// most tests need to tell the runs apart.
    /// </param>
    public DispatchCluster(IPayloadSerializer? payloadSerializer = null)
    {
        _payloadSerializer = payloadSerializer ?? Substitute.For<IPayloadSerializer>();
        if (payloadSerializer == null)
        {
            _payloadSerializer.Serialize(Arg.Any<object>()).Returns(call => ((DispatchWorkflowInstanceRequest)call.Arg<object>()).InstanceId);
            _payloadSerializer.Deserialize<DispatchWorkflowInstanceRequest>(Arg.Any<string>()).Returns(call => new DispatchWorkflowInstanceRequest(call.Arg<string>()));
        }

        _runtime.CreateClientAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var id = call.Arg<string?>()!;
            var client = Substitute.For<IWorkflowClient>();
            client.RunInstanceAsync(Arg.Any<RunWorkflowInstanceRequest>(), Arg.Any<CancellationToken>()).Returns(run =>
            {
                _requests[id] = run.Arg<RunWorkflowInstanceRequest>();
                _runs.AddOrUpdate(id, 1, (key, count) => count + 1);
                Ran(id).TrySetResult();
                return Task.FromResult(new RunWorkflowInstanceResponse { WorkflowInstanceId = id });
            });
            return new ValueTask<IWorkflowClient>(client);
        });
    }

    public int Runs(string id) => _runs.GetValueOrDefault(id);

    public int TotalRuns => _runs.Values.Sum();

    /// <summary>The request the workflow instance was last run with.</summary>
    public RunWorkflowInstanceRequest? Request(string id) => _requests.GetValueOrDefault(id);

    public TaskCompletionSource Ran(string id) => _ran.GetOrAdd(id, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));

    public void Configure(IServiceCollection services)
    {
        services.AddSingleton(_runtime);
        services.AddSingleton(_payloadSerializer);
        services.AddSingleton(Substitute.For<IWorkflowDefinitionService>());
        services.AddSingleton(Substitute.For<IWorkflowInstanceManager>());
        services.AddSingleton(Substitute.For<IStimulusHasher>());
        services.AddSingleton(Substitute.For<ITriggerStore>());
        services.AddSingleton(Substitute.For<IBookmarkStore>());
        new RebusWorkflowDispatcherFeature().ConfigureServices(services);
    }
}
