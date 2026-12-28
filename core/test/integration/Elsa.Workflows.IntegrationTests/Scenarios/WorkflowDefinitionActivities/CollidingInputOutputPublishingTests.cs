using Elsa.Common.Models;
using Elsa.Extensions;
using Elsa.Testing.Shared;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Activities.Flowchart.Activities;
using Elsa.Workflows.Memory;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Activities.WorkflowDefinitionActivity;
using Elsa.Workflows.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Elsa.Workflows.IntegrationTests.Scenarios.WorkflowDefinitionActivities;

public class CollidingInputOutputPublishingTests
{
    // Scenarios/WorkflowDefinitionActivities/Workflows/child-with-output.json (published, declares only output "Output").
    private const string ChildWithOutputVersionId = "4da8180d0c9f7e3f";
    private readonly IServiceProvider _services;

    public CollidingInputOutputPublishingTests(ITestOutputHelper testOutputHelper)
    {
        _services = new TestApplicationBuilder(testOutputHelper)
            .WithWorkflowsFromDirectory("Scenarios", "WorkflowDefinitionActivities", "Workflows")
            .Build();
    }

    [Fact(DisplayName = "A new version that adds a case-only colliding input is rejected and keeps the consumer's stored output binding")]
    public async Task PublishAsync_WhenNewInputCollidesWithOutputOnlyByCase_RejectsPublishAndPreservesConsumerBinding()
    {
        await _services.PopulateRegistriesAsync();
        var workflowDefinitionService = _services.GetRequiredService<IWorkflowDefinitionService>();
        var publisher = _services.GetRequiredService<IWorkflowDefinitionPublisher>();
        var serializer = _services.GetRequiredService<IActivitySerializer>();
        var activityVisitor = _services.GetRequiredService<IActivityVisitor>();

        var childV1 = await workflowDefinitionService.FindWorkflowDefinitionAsync(ChildWithOutputVersionId);
        Assert.NotNull(childV1);
        var boundVariable = new Variable("BoundOutput");
        var childActivity = new WorkflowDefinitionActivity
        {
            Id = "child-activity-1",
            Name = "ChildWithOutput1",
            Type = "ChildWithOutput",
            Version = childV1.Version,
            WorkflowDefinitionId = childV1.DefinitionId,
            WorkflowDefinitionVersionId = childV1.Id
        };
        childActivity.SyntheticProperties["Output"] = new Output<string>(boundVariable);

        var consumer = await publisher.NewAsync(new Flowchart { Id = "Flowchart1", Activities = { childActivity } });
        consumer.Name = "OutputBindingConsumer";
        consumer.DefinitionId = "output-binding-consumer";
        consumer.Variables = [boundVariable];
        var created = await publisher.CreateInitialAsync(consumer, publish: true);

        Assert.True(created.Succeeded, string.Join(" ", created.ValidationErrors.Select(x => x.Message)));
        var publishedConsumer = await workflowDefinitionService.FindWorkflowDefinitionAsync(consumer.DefinitionId, VersionOptions.Published);
        Assert.NotNull(publishedConsumer);
        var bindingBefore = await GetChildOutputBindingAsync(serializer, activityVisitor, publishedConsumer.StringData!);
        Assert.Equal(boundVariable.Id, bindingBefore!.MemoryBlockReference().Id);

        // Add an input whose JSON property name is the same as the existing output "Output".
        var childV2 = (await publisher.GetDraftAsync(childV1.DefinitionId, VersionOptions.Published))!;
        childV2.Inputs = childV1.Inputs.ToList();
        childV2.Outputs = childV1.Outputs.ToList();
        childV2.Inputs.Add(new InputDefinition { Name = "output", Type = typeof(string) });

        var result = await publisher.PublishAsync(childV2);

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.ValidationErrors);
        Assert.False(error.IsWarning);
        Assert.Equal("InputOutputNameCollision", error.Code);
        Assert.Contains("Output", error.Message);

        var stillPublished = await workflowDefinitionService.FindWorkflowDefinitionAsync(childV1.DefinitionId, VersionOptions.Published);
        Assert.Equal(childV1.Id, stillPublished!.Id);
        var consumerAfter = await workflowDefinitionService.FindWorkflowDefinitionAsync(consumer.DefinitionId, VersionOptions.Published);
        Assert.Equal(publishedConsumer.StringData, consumerAfter!.StringData);
        var bindingAfter = await GetChildOutputBindingAsync(serializer, activityVisitor, consumerAfter.StringData!);
        Assert.Equal(boundVariable.Id, bindingAfter!.MemoryBlockReference().Id);
    }

    private static async Task<Output<string>?> GetChildOutputBindingAsync(IActivitySerializer serializer, IActivityVisitor activityVisitor, string stringData)
    {
        var root = serializer.Deserialize(stringData);
        var graph = await activityVisitor.VisitAsync(root);
        var childActivity = (WorkflowDefinitionActivity)graph.Flatten().Single(x => x.Activity is WorkflowDefinitionActivity).Activity;
        return childActivity.SyntheticProperties.TryGetValue("Output", out var binding) ? binding as Output<string> : null;
    }
}
