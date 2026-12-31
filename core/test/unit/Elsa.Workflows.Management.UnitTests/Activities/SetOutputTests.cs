using Elsa.Common.Models;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management.Activities.SetOutput;
using Elsa.Workflows.Management.Activities.WorkflowDefinitionActivity;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using ActivityDescriptor = Elsa.Workflows.Models.ActivityDescriptor;
using WorkflowDefinitionActivityActivity = Elsa.Workflows.Management.Activities.WorkflowDefinitionActivity.WorkflowDefinitionActivity;

namespace Elsa.Workflows.Management.UnitTests.Activities;

public class SetOutputTests
{
    private readonly WorkflowDefinitionActivityDescriptorFactory _descriptorFactory = new();

    [Fact]
    public async Task FindOutputDescriptor_WhenDeclaredOutputNameCollidesAfterReservedNamePrefixing_Then_ResolvesDeclaredOutput()
    {
        // Arrange: "Name" is a reserved Activity property, so its descriptor key becomes "_Name".
        // The declared output "_Name" then collides with it and gets the disambiguated key "_NameOutput".
        var definition = CreateDefinition(
            [new OutputDefinition { Name = "Name", Type = typeof(string) }, new OutputDefinition { Name = "_Name", Type = typeof(string) }]);
        var descriptor = _descriptorFactory.CreateDescriptor(definition);
        Assert.Equal(["_Name", "_NameOutput"], descriptor.Outputs.Select(x => x.Name));
        var activity = await CreateInitializedActivityAsync(definition, descriptor);

        // Act
        var outputDescriptor = SetOutput.FindOutputDescriptor(descriptor, activity, "_Name");

        // Assert
        Assert.NotNull(outputDescriptor);
        Assert.Equal("_NameOutput", outputDescriptor.Name);
    }

    [Fact]
    public async Task FindOutputDescriptor_WhenDeclaredOutputNameMatchesReservedName_Then_ResolvesThatOutput()
    {
        // Arrange
        var definition = CreateDefinition(
            [new OutputDefinition { Name = "Name", Type = typeof(string) }, new OutputDefinition { Name = "_Name", Type = typeof(string) }]);
        var descriptor = _descriptorFactory.CreateDescriptor(definition);
        var activity = await CreateInitializedActivityAsync(definition, descriptor);

        // Act
        var outputDescriptor = SetOutput.FindOutputDescriptor(descriptor, activity, "Name");

        // Assert
        Assert.NotNull(outputDescriptor);
        Assert.Equal("_Name", outputDescriptor.Name);
    }

    [Fact]
    public void FindOutputDescriptor_WhenActivityIsNotWorkflowDefinitionActivity_Then_MatchesDescriptorName()
    {
        // Arrange
        var descriptor = new ActivityDescriptor
        {
            Name = "Sequence",
            TypeName = "Elsa.Sequence",
            Outputs = { new OutputDescriptor { Name = "Result", Type = typeof(string) } }
        };
        var activity = new Sequence();

        // Act
        var outputDescriptor = SetOutput.FindOutputDescriptor(descriptor, activity, "Result");

        // Assert
        Assert.NotNull(outputDescriptor);
        Assert.Equal("Result", outputDescriptor.Name);
    }

    // Output descriptors are paired with declared outputs by position, so leave the input list empty.
    private static WorkflowDefinition CreateDefinition(IEnumerable<OutputDefinition> outputs)
    {
        var definition = new WorkflowDefinition
        {
            Id = "child-v1",
            DefinitionId = "child",
            Name = "Child",
            Version = 1,
            IsPublished = true,
            Options = new() { UsableAsActivity = true }
        };

        foreach (var output in outputs)
            definition.Outputs.Add(output);

        return definition;
    }

    private static async Task<WorkflowDefinitionActivityActivity> CreateInitializedActivityAsync(WorkflowDefinition definition, ActivityDescriptor descriptor)
    {
        var workflowDefinitionService = Substitute.For<IWorkflowDefinitionService>();
        workflowDefinitionService
            .FindWorkflowDefinitionAsync(Arg.Any<WorkflowDefinitionFilter>(), Arg.Any<CancellationToken>())
            .Returns(definition);
        workflowDefinitionService
            .MaterializeWorkflowAsync(definition, Arg.Any<CancellationToken>())
            .Returns(new WorkflowGraph(new Workflow(), new ActivityNode(new Workflow(), "Root"), []));

        var activityRegistryLookup = Substitute.For<IActivityRegistryLookupService>();
        activityRegistryLookup.FindAsync(Arg.Any<string>(), Arg.Any<int>()).Returns(descriptor);

        var services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IWorkflowDefinitionService)).Returns(workflowDefinitionService);
        services.GetService(typeof(IActivityRegistryLookupService)).Returns(activityRegistryLookup);
        services.GetService(typeof(Microsoft.Extensions.Logging.ILogger<WorkflowDefinitionActivityActivity>)).Returns(NullLogger<WorkflowDefinitionActivityActivity>.Instance);

        var activity = new WorkflowDefinitionActivityActivity
        {
            Type = descriptor.TypeName,
            Version = definition.Version,
            WorkflowDefinitionId = definition.DefinitionId,
            WorkflowDefinitionVersionId = definition.Id
        };

        await ((IInitializable)activity).InitializeAsync(new InitializationContext(services, CancellationToken.None));
        return activity;
    }
}
