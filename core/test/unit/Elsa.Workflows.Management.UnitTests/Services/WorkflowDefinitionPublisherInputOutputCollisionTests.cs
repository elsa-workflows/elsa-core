using Elsa.Common;
using Elsa.Common.Models;
using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Mediator.Contracts;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Handlers.Notifications;
using Elsa.Workflows.Management.Models;
using Elsa.Workflows.Management.Notifications;
using Elsa.Workflows.Management.Options;
using Elsa.Workflows.Management.Services;
using Elsa.Workflows.Management.Stores;
using Elsa.Workflows.Models;
using Elsa.Testing.Shared.Multitenancy;
using NSubstitute;

namespace Elsa.Workflows.Management.UnitTests.Services;

public class WorkflowDefinitionPublisherInputOutputCollisionTests
{
    [Fact(DisplayName = "A previously published input/output collision is republished as a warning")]
    public async Task PublishAsync_WhenCollisionWasAlreadyPublished_Then_ReportsWarningAndPublishes()
    {
        var store = CreateStore();
        var published = CreateDefinition("consumer-v1", version: 1, isPublished: true, isLatest: true, inputNames: ["Data"], outputNames: ["Data"]);
        await store.SaveAsync(published);
        var draft = CreateDraft(published, "consumer-v2", version: 2);

        var result = await CreatePublisher(store).PublishAsync(draft);

        Assert.True(result.Succeeded);
        var warning = Assert.Single(result.ValidationErrors);
        Assert.True(warning.IsWarning);
        Assert.Equal(ValidateWorkflow.InputOutputNameCollisionCode, warning.Code);
        var latest = await store.FindAsync(new WorkflowDefinitionFilter { DefinitionId = "consumer", VersionOptions = VersionOptions.Latest });
        Assert.Equal("consumer-v2", latest!.Id);
        Assert.True(latest.IsPublished);
    }

    [Fact(DisplayName = "An added input that takes a published output's property name is rejected")]
    public async Task PublishAsync_WhenAddedInputTakesPublishedOutputPropertyName_Then_FailsValidation()
    {
        var store = CreateStore();
        var published = CreateDefinition("consumer-v1", version: 1, isPublished: true, isLatest: true, inputNames: ["Data"], outputNames: ["Data"]);
        await store.SaveAsync(published);
        var draft = CreateDraft(published, "consumer-v2", version: 2);
        draft.Inputs.Add(new InputDefinition { Name = "DataOutput", Type = typeof(string) });
        draft.Outputs.Clear();
        draft.Outputs.Add(new OutputDefinition { Name = "Data", Type = typeof(string) });

        var result = await CreatePublisher(store).PublishAsync(draft);

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.ValidationErrors, x => !x.IsWarning);
        Assert.Equal(ValidateWorkflow.InputTakesPublishedOutputPropertyCode, error.Code);
        Assert.Contains("'DataOutput'", error.Message);
        Assert.Contains("'Data'", error.Message);
    }

    [Fact(DisplayName = "An added output that takes a published escaped output's property name is rejected")]
    public async Task PublishAsync_WhenAddedOutputTakesPublishedEscapedOutputPropertyName_Then_FailsValidation()
    {
        var store = CreateStore();
        var published = CreateDefinition("consumer-v1", version: 1, isPublished: true, isLatest: true, inputNames: ["Data"], outputNames: ["Data", "DataOutput"]);
        await store.SaveAsync(published);
        var draft = CreateDraft(published, "consumer-v2", version: 2);
        draft.Outputs.Add(new OutputDefinition { Name = "DataOutputOutput", Type = typeof(string) });

        var result = await CreatePublisher(store).PublishAsync(draft);

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.ValidationErrors, x => !x.IsWarning && x.Code == ValidateWorkflow.OutputTakesPublishedOutputPropertyCode);
        Assert.Contains("'DataOutputOutput'", error.Message);
        Assert.Contains("'DataOutput'", error.Message);
    }

    [Fact(DisplayName = "An added output that does not take a published output's property name still publishes as a warning")]
    public async Task PublishAsync_WhenAddedOutputDoesNotTakePublishedOutputPropertyName_Then_PublishesWarning()
    {
        var store = CreateStore();
        var published = CreateDefinition("consumer-v1", version: 1, isPublished: true, isLatest: true, inputNames: ["Data"], outputNames: ["Data", "DataOutput"]);
        await store.SaveAsync(published);
        var draft = CreateDraft(published, "consumer-v2", version: 2);
        draft.Outputs.Add(new OutputDefinition { Name = "Extra", Type = typeof(string) });

        var result = await CreatePublisher(store).PublishAsync(draft);

        Assert.True(result.Succeeded, string.Join(" ", result.ValidationErrors.Select(error => error.Message)));
        var warning = Assert.Single(result.ValidationErrors);
        Assert.True(warning.IsWarning);
        Assert.Equal(ValidateWorkflow.InputOutputNameCollisionCode, warning.Code);
    }

    [Fact(DisplayName = "An added input that does not take a published output's property name still publishes as a warning")]
    public async Task PublishAsync_WhenAddedInputDoesNotTakePublishedOutputPropertyName_Then_PublishesWarning()
    {
        var store = CreateStore();
        var published = CreateDefinition("consumer-v1", version: 1, isPublished: true, isLatest: true, inputNames: ["Data"], outputNames: ["Data"]);
        await store.SaveAsync(published);
        var draft = CreateDraft(published, "consumer-v2", version: 2);
        draft.Inputs.Add(new InputDefinition { Name = "Extra", Type = typeof(string) });

        var result = await CreatePublisher(store).PublishAsync(draft);

        Assert.True(result.Succeeded);
        var warning = Assert.Single(result.ValidationErrors);
        Assert.True(warning.IsWarning);
        Assert.Equal(ValidateWorkflow.InputOutputNameCollisionCode, warning.Code);
    }

    [Fact(DisplayName = "An added input that takes the property name of a removed output is allowed")]
    public async Task PublishAsync_WhenInputTakesPropertyNameOfRemovedOutput_Then_Publishes()
    {
        var store = CreateStore();
        var published = CreateDefinition("consumer-v1", version: 1, isPublished: true, isLatest: true, inputNames: ["Data"], outputNames: ["Data"]);
        await store.SaveAsync(published);
        var draft = CreateDraft(published, "consumer-v2", version: 2);
        draft.Inputs.Add(new InputDefinition { Name = "DataOutput", Type = typeof(string) });
        draft.Outputs.Clear();
        draft.Outputs.Add(new OutputDefinition { Name = "Result", Type = typeof(string) });

        var result = await CreatePublisher(store).PublishAsync(draft);

        Assert.True(result.Succeeded, string.Join(" ", result.ValidationErrors.Select(error => error.Message)));
        Assert.Empty(result.ValidationErrors);
    }

    [Fact(DisplayName = "A new definition with an input/output collision is rejected")]
    public async Task PublishAsync_WhenCollisionIsNew_Then_FailsValidation()
    {
        var store = CreateStore();
        var definition = CreateDefinition("consumer-v1", version: 1, isPublished: false, isLatest: true, inputNames: ["Data"], outputNames: ["Data"]);

        var result = await CreatePublisher(store).PublishAsync(definition);

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.ValidationErrors);
        Assert.False(error.IsWarning);
        Assert.Equal(ValidateWorkflow.InputOutputNameCollisionCode, error.Code);
    }

    [Fact(DisplayName = "A new collision added to a previously published definition is rejected")]
    public async Task PublishAsync_WhenNewCollisionIsAddedToPreviouslyPublishedDefinition_Then_FailsValidation()
    {
        var store = CreateStore();
        var published = CreateDefinition("consumer-v1", version: 1, isPublished: true, isLatest: true, inputNames: ["Data"], outputNames: ["Data"]);
        await store.SaveAsync(published);
        var draft = CreateDraft(published, "consumer-v2", version: 2);
        draft.Inputs.Add(new InputDefinition { Name = "Extra", Type = typeof(string) });
        draft.Outputs.Add(new OutputDefinition { Name = "Extra", Type = typeof(string) });

        var result = await CreatePublisher(store).PublishAsync(draft);

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.ValidationErrors);
        Assert.False(error.IsWarning);
        Assert.Contains("Data, Extra", error.Message);
    }

    [Fact(DisplayName = "The compatibility baseline is the publishing tenant's published version, not an older shared one")]
    public async Task PublishAsync_WhenTenantPublishedCollisionExists_Then_UsesTenantBaselineOverSharedDefinition()
    {
        // An older shared "*" definition without a collision is returned first, like the EF store's oldest-first read;
        // the tenant's own published override has the collision.
        var shared = CreateDefinition("shared-v1", version: 1, isPublished: true, isLatest: true, inputNames: ["Other"], outputNames: ["Result"]);
        shared.TenantId = Tenant.AgnosticTenantId;
        var published = CreateDefinition("consumer-v1", version: 1, isPublished: true, isLatest: true, inputNames: ["Data"], outputNames: ["Data"]);
        published.TenantId = "tenant-a";
        var draft = CreateDraft(published, "consumer-v2", version: 2);
        draft.TenantId = "tenant-a";

        var store = Substitute.For<IWorkflowDefinitionStore>();
        store.FindManyAsync(Arg.Is<WorkflowDefinitionFilter>(x => x.VersionOptions != null && x.VersionOptions.Value.IsPublished), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<IEnumerable<WorkflowDefinition>>([shared, published]));
        store.FindManyAsync(Arg.Is<WorkflowDefinitionFilter>(x => x.VersionOptions != null && x.VersionOptions.Value.IsLatestOrPublished), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<IEnumerable<WorkflowDefinition>>([published]));

        var result = await CreatePublisher(store).PublishAsync(draft);

        Assert.True(result.Succeeded, string.Join(" ", result.ValidationErrors.Select(error => error.Message)));
        var warning = Assert.Single(result.ValidationErrors);
        Assert.True(warning.IsWarning);
        Assert.Equal(ValidateWorkflow.InputOutputNameCollisionCode, warning.Code);
    }

    private static MemoryWorkflowDefinitionStore CreateStore() => new(new MemoryStore<WorkflowDefinition>());

    private static WorkflowDefinition CreateDefinition(string id, int version, bool isPublished, bool isLatest, IReadOnlyCollection<string> inputNames, IReadOnlyCollection<string> outputNames)
    {
        var definition = new WorkflowDefinition
        {
            Id = id,
            DefinitionId = "consumer",
            Name = "Consumer",
            Version = version,
            IsPublished = isPublished,
            IsLatest = isLatest,
            MaterializerName = "Json",
            Options = new WorkflowOptions { UsableAsActivity = true }
        };

        foreach (var name in inputNames)
            definition.Inputs.Add(new InputDefinition { Name = name, Type = typeof(string) });
        foreach (var name in outputNames)
            definition.Outputs.Add(new OutputDefinition { Name = name, Type = typeof(string) });

        return definition;
    }

    private static WorkflowDefinition CreateDraft(WorkflowDefinition published, string id, int version)
    {
        var draft = published.ShallowClone();
        draft.Id = id;
        draft.Version = version;
        draft.IsPublished = false;
        draft.IsLatest = true;
        draft.Inputs = published.Inputs.ToList();
        draft.Outputs = published.Outputs.ToList();
        return draft;
    }

    private static WorkflowDefinitionPublisher CreatePublisher(IWorkflowDefinitionStore store)
    {
        var workflowDefinitionService = Substitute.For<IWorkflowDefinitionService>();
        workflowDefinitionService
            .MaterializeWorkflowAsync(Arg.Any<WorkflowDefinition>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var definition = call.Arg<WorkflowDefinition>();
                var workflow = new Workflow
                {
                    Id = definition.Id,
                    Identity = new(definition.DefinitionId, definition.Version, definition.Id),
                    Publication = new(definition.IsLatest, definition.IsPublished),
                    Options = definition.Options,
                    Inputs = definition.Inputs,
                    Outputs = definition.Outputs,
                    Root = new Sequence()
                };
                var rootNode = new ActivityNode(workflow, "Root");
                return new WorkflowGraph(workflow, rootNode, [rootNode]);
            });

        return new(
            workflowDefinitionService,
            store,
            new StubWorkflowValidator(),
            Substitute.For<IIdentityGenerator>(),
            Substitute.For<IActivitySerializer>(),
            Substitute.For<IMediator>(),
            Substitute.For<ISystemClock>(),
            Microsoft.Extensions.Options.Options.Create(new ManagementOptions()));
    }

    private sealed class StubWorkflowValidator : IWorkflowValidator
    {
        public async Task<IEnumerable<WorkflowValidationError>> ValidateAsync(Workflow workflow, CancellationToken cancellationToken = default)
        {
            var validationErrors = new List<WorkflowValidationError>();
            await new ValidateWorkflow().HandleAsync(new WorkflowDefinitionValidating(workflow, validationErrors), cancellationToken);
            return validationErrors;
        }
    }
}
