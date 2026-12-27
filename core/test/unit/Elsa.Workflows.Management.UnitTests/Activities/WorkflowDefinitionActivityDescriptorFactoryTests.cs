using Elsa.Workflows.Management.Activities.WorkflowDefinitionActivity;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Models;

namespace Elsa.Workflows.Management.UnitTests.Activities;

public class WorkflowDefinitionActivityDescriptorFactoryTests
{
    private readonly WorkflowDefinitionActivityDescriptorFactory _factory = new();

    [Fact]
    public void CreateDescriptor_WhenOutputSharesNameWithInput_Then_OutputUsesDistinctSyntheticProperty()
    {
        // Arrange
        var definition = CreateDefinition(
            [new InputDefinition { Name = "Data", Type = typeof(object), UIHint = "singleline" }],
            [new OutputDefinition { Name = "Data", Type = typeof(string), DisplayName = "Data" }]);

        // Act
        var descriptor = _factory.CreateDescriptor(definition);

        // Assert
        Assert.Equal("Data", Assert.Single(descriptor.Inputs).Name);
        var outputDescriptor = Assert.Single(descriptor.Outputs);
        Assert.Equal("DataOutput", outputDescriptor.Name);
        Assert.Equal("Data", outputDescriptor.DisplayName);
    }

    [Fact]
    public void CreateDescriptor_WhenOutputSharesNameWithInput_Then_SettingOutputDoesNotOverwriteInput()
    {
        // Arrange
        var definition = CreateDefinition(
            [new InputDefinition { Name = "Data", Type = typeof(object), UIHint = "singleline" }],
            [new OutputDefinition { Name = "Data", Type = typeof(string), DisplayName = "Data" }]);
        var descriptor = _factory.CreateDescriptor(definition);
        var activity = new Elsa.Workflows.Management.Activities.WorkflowDefinitionActivity.WorkflowDefinitionActivity();
        var input = new Input<object>("input value");
        var output = new Output<string>(new Elsa.Workflows.Memory.Variable("Result"));

        // Act
        descriptor.Inputs.Single().ValueSetter(activity, input);
        descriptor.Outputs.Single().ValueSetter(activity, output);

        // Assert
        Assert.Same(input, descriptor.Inputs.Single().ValueGetter(activity));
        Assert.Same(output, descriptor.Outputs.Single().ValueGetter(activity));
        Assert.IsType<Input<object>>(activity.SyntheticProperties["Data"]);
        Assert.IsType<Output<string>>(activity.SyntheticProperties["DataOutput"]);
    }

    [Fact]
    public void CreateDescriptor_WhenNamesDoNotCollide_Then_SyntheticPropertyNamesStayUnchanged()
    {
        // Arrange
        var definition = CreateDefinition(
            [new InputDefinition { Name = "Message", Type = typeof(string), UIHint = "singleline" }],
            [new OutputDefinition { Name = "Result", Type = typeof(string) }]);

        // Act
        var descriptor = _factory.CreateDescriptor(definition);

        // Assert
        Assert.Equal("Message", Assert.Single(descriptor.Inputs).Name);
        Assert.Equal("Result", Assert.Single(descriptor.Outputs).Name);
    }

    [Fact]
    public void CreateDescriptor_WhenLaterOutputUsesTheEscapedName_Then_CollidingOutputKeepsItsName()
    {
        // Arrange
        var definition = CreateDefinition(
            [new InputDefinition { Name = "Data", Type = typeof(object), UIHint = "singleline" }],
            [
                new OutputDefinition { Name = "Data", Type = typeof(string) },
                new OutputDefinition { Name = "DataOutput", Type = typeof(string) }
            ]);

        // Act
        var descriptor = _factory.CreateDescriptor(definition);

        // Assert: the colliding output keeps "DataOutput" as it was before the second output was declared,
        // so a consumer's stored binding still targets the declared "Data" output.
        Assert.Equal(new[] { "DataOutput", "DataOutputOutput" }, descriptor.Outputs.Select(x => x.Name));
    }

    private static WorkflowDefinition CreateDefinition(ICollection<InputDefinition> inputs, ICollection<OutputDefinition> outputs) => new()
    {
        Id = "child-v1",
        DefinitionId = "child",
        Name = "Child",
        Version = 1,
        IsPublished = true,
        Inputs = inputs,
        Outputs = outputs,
        Options = new() { UsableAsActivity = true }
    };
}
