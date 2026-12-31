using System.Text.Json;
using Elsa.Common.Serialization;
using Elsa.Expressions.Contracts;
using Elsa.Expressions.Services;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Helpers;
using Elsa.Workflows.Management.Activities.WorkflowDefinitionActivity;
using Elsa.Workflows.Management.Providers;
using Elsa.Workflows.Management.Services;
using Elsa.Workflows.Models;
using Elsa.Workflows.Serialization.Configurators;
using Elsa.Workflows.Serialization.Converters;
using Elsa.Workflows.Serialization.Helpers;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Elsa.Workflows.Core.UnitTests.Serialization.Converters;

public sealed class ActivityJsonConverterTests
{
    [Fact]
    public void When_DeserializeKnownActivity_And_TypeNameSpecified_Then_FindsAndInstantiatesActivity()
    {
        // Arrange
        var activityRegistry = CreateActivityRegistry(WriteLineActivityTypeName, WriteLineActivity);
        var sut = CreateSut(activityRegistry);

        // Act
        var result = Execute(sut, WriteLineActivityJson_WithoutVersion);

        // Assert
        Assert.Same(WriteLineActivity, result);
    }

    [Fact]
    public void When_DeserializeKnownActivity_And_TypeNameSpecified_And_VersionSpecified_Then_FindsAndInstantiatesActivity()
    {
        // Arrange
        var activityRegistry = CreateActivityRegistry(WriteLineActivityTypeName, WriteLineActivity, version: 1);
        var sut = CreateSut(activityRegistry);

        // Act
        var result = Execute(sut, WriteLineActivityJson_WithVersion);

        // Assert
        Assert.Same(WriteLineActivity, result);
    }

    [Fact]
    public void When_DeserializeUnknownActivity_Then_ReturnsNotFoundActivity()
    {
        // Arrange
        var activityRegistry = Substitute.For<IActivityRegistry>();
        activityRegistry
            .Find(NotFoundActivityTypeName)
            .Returns(new ActivityDescriptor());

        var sut = CreateSut(activityRegistry);

        // Act
        var result = Execute(sut, UnknownActivityJson);

        // Assert
        Assert.IsType<NotFoundActivity>(result);
        var notFoundActivity = (NotFoundActivity)result;
        Assert.Equal(UnknownActivityTypeName, notFoundActivity.MissingTypeName);
        Assert.Equal(0, notFoundActivity.MissingTypeVersion);

        var expectedJsonDoc = JsonDocument.Parse(UnknownActivityJson);
        var actualJsonDoc = JsonDocument.Parse(notFoundActivity.OriginalActivityJson);
        Assert.Equal(expectedJsonDoc.RootElement.ToString(), actualJsonDoc.RootElement.ToString());
        Assert.True(notFoundActivity.Metadata.ContainsKey("displayText"));
        Assert.True(notFoundActivity.Metadata.ContainsKey("description"));
    }

    [Fact]
    public void When_DeserializeUnknownActivity_And_NotFoundDescriptorMissing_Then_ThrowsClearJsonException()
    {
        // Arrange
        var activityRegistry = Substitute.For<IActivityRegistry>();
        var sut = CreateSut(activityRegistry);

        // Act
        var exception = Assert.Throws<JsonException>(() => Execute(sut, UnknownActivityJson));

        // Assert
        Assert.Equal($"Could not deserialize activity type '{UnknownActivityTypeName}' because the '{nameof(NotFoundActivity)}' descriptor is not registered.", exception.Message);
    }

    [Fact]
    public void When_DeserializeWorkflowAsActivity_And_WorkflowDefinitionIdSpecified_Then_FindsAndInstantiatesActivity()
    {
        // Arrange
        var activityRegistry = CreateActivityRegistry_FindByCustomProperty(
            WorkflowDefinitionIdCustomPropertyName,
            WorkflowAsActivityDefinitionId
        );

        var sut = CreateSut(activityRegistry);

        // Act
        var result = Execute(sut, WorkflowAsActivityJson_WithDefinitionId);

        // Assert
        Assert.Same(WorkflowAsActivity, result);
    }

    [Fact]
    public void When_DeserializeWorkflowAsActivity_And_WorkflowDefinitionVersionIdSpecified_Then_FindsAndInstantiatesActivity()
    {
        // Arrange
        var activityRegistry = CreateActivityRegistry_FindByCustomProperty(
            WorkflowDefinitionVersionIdCustomPropertyName,
            WorkflowAsActivityDefinitionVersionId
        );
        var sut = CreateSut(activityRegistry);

        // Act
        var result = Execute(sut, WorkflowAsActivityJson_WithVersionId);

        // Assert
        Assert.Same(WorkflowAsActivity, result);
    }

    [Fact]
    public void When_DeserializeWorkflowAsActivity_And_TypeNameSpecified_Then_FindsAndInstantiatesActivity()
    {
        // Arrange
        var activityRegistry = CreateActivityRegistry(WorkflowAsActivityTypeName, WorkflowAsActivity);
        var sut = CreateSut(activityRegistry);

        // Act
        var result = Execute(sut, WorkflowAsActivityJson_WithTypeNameOnly);

        // Assert
        Assert.Same(WorkflowAsActivity, result);
    }

    [Fact]
    public void When_TheSameOptionsAreReusedForTwoRoundTrips_Then_TheOutputIsUnchanged()
    {
        // Arrange
        var activityRegistry = CreateActivityRegistry(WriteLineActivityTypeName, WriteLineActivity);
        var sut = CreateSut(activityRegistry);
        var options = GetSerializerOptions(sut);

        // Act
        var activity = JsonSerializer.Deserialize<IActivity>(WriteLineActivityJson_WithoutVersion, options);
        var firstWrite = JsonSerializer.Serialize(activity, options);
        var secondWrite = JsonSerializer.Serialize(activity, options);

        var readBack = JsonSerializer.Deserialize<IActivity>(firstWrite, options);
        var thirdWrite = JsonSerializer.Serialize(readBack, options);

        // Assert
        Assert.Equal(firstWrite, secondWrite);
        Assert.Equal(firstWrite, thirdWrite);
    }

    [Fact]
    public void When_ADescriptorConfiguresSerializerOptions_Then_ItGetsItsOwnCopy_And_TheSharedOptionsStayUnchanged()
    {
        // Arrange
        var configuredActivity = new WriteLine("Hello world!") { Version = 1 };
        var plainActivity = new WriteLine("Hello world!") { Version = 2 };
        var activityRegistry = Substitute.For<IActivityRegistry>();

        // The configured descriptor switches the property naming policy, which the outer options leave at camelCase.
        var configuredDescriptor = new ActivityDescriptor
        {
            Constructor = _ => new(configuredActivity),
            ConfigureSerializerOptions = options =>
            {
                options.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
                return options;
            }
        };
        var plainDescriptor = new ActivityDescriptor { Constructor = _ => new(plainActivity) };

        activityRegistry.Find(WriteLineActivityTypeName, 1).Returns(configuredDescriptor);
        activityRegistry.Find(WriteLineActivityTypeName, 2).Returns(plainDescriptor);

        var sut = CreateSut(activityRegistry);
        var options = GetSerializerOptions(sut);

        // Act
        var configuredJson = JsonSerializer.Serialize<IActivity>(configuredActivity, options);
        var plainJson = JsonSerializer.Serialize<IActivity>(plainActivity, options);
        var configuredJsonAgain = JsonSerializer.Serialize<IActivity>(configuredActivity, options);

        // Assert
        Assert.Contains("custom_properties", configuredJson);

        // A plain descriptor's write never sees the configured naming policy: it keeps camelCase, so the
        // configured copy did not leak into the options the cache shares.
        Assert.Contains("customProperties", plainJson);
        Assert.DoesNotContain("custom_properties", plainJson);

        Assert.Contains("custom_properties", configuredJsonAgain);
    }

    static IActivity? Execute(ActivityJsonConverter sut, string json) =>
        JsonSerializer.Deserialize<IActivity>(json, GetSerializerOptions(sut));

    static IActivityRegistry CreateActivityRegistry(string typeName, IActivity activity, int? version = null)
    {
        var descriptor = new ActivityDescriptor { Constructor = _ => new(activity) };
        var activityRegistry = Substitute.For<IActivityRegistry>();

        if (version.HasValue)
            activityRegistry.Find(typeName, version.Value).Returns(descriptor);
        else
            activityRegistry.Find(typeName).Returns(descriptor);

        return activityRegistry;
    }

    static IActivityRegistry CreateActivityRegistry_FindByCustomProperty(string customPropertyName, string customPropertyValue)
    {
        var descriptor = new ActivityDescriptor
        {
            Constructor = _ => new(WorkflowAsActivity),
            CustomProperties = { [customPropertyName] = customPropertyValue }
        };

        var activityRegistry = Substitute.For<IActivityRegistry>();

        // Mock type name lookups to return null, ensuring the custom property lookup path is tested
        activityRegistry.Find(Arg.Any<string>()).Returns((ActivityDescriptor?)null);
        activityRegistry.Find(Arg.Any<string>(), Arg.Any<int>()).Returns((ActivityDescriptor?)null);

        activityRegistry
            .Find(Arg.Any<Func<ActivityDescriptor, bool>>())
            .Returns(callInfo => callInfo.Arg<Func<ActivityDescriptor, bool>>()(descriptor) ? descriptor : null);

        return activityRegistry;
    }

    static JsonSerializerOptions GetSerializerOptions(ActivityJsonConverter sut) => new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters =
        {
            sut,
            new TypeJsonConverter(),
            new PolymorphicObjectConverterFactory()
        },
        TypeInfoResolver = new ModifiableJsonTypeInfoResolver(new CustomConstructorConfigurator().GetModifiers())
    };

    private const string UnknownActivityTypeName = "Some.Unknown.Activity";
    private const string WorkflowAsActivityTypeName = "Test-SubWorkflow";
    private const string WorkflowDefinitionIdCustomPropertyName = "WorkflowDefinitionId";
    private const string WorkflowDefinitionVersionIdCustomPropertyName = "WorkflowDefinitionVersionId";
    private const string WorkflowAsActivityDefinitionId = "bd94124913202141";
    private const string WorkflowAsActivityDefinitionVersionId = "aaa1112fff2443";
    private static readonly WriteLine WriteLineActivity = new("Hello world!");
    private static readonly string WriteLineActivityTypeName = ActivityTypeNameHelper.GenerateTypeName<WriteLine>();
    private static readonly string NotFoundActivityTypeName = ActivityTypeNameHelper.GenerateTypeName<NotFoundActivity>();

    private const string WriteLineActivityJson_WithVersion = 
"""
 {
     "text": {
         "typeName": "String",
         "expression": {
             "type": "Literal",
             "value": "Hello world!"
         }
     },
     "id": "b54b024aa7469287",
     "nodeId": "Workflow1:51139b0cc83d3b07:b54b024aa7469287",
     "name": "WriteLine1",
     "type": "Elsa.WriteLine",
     "version": 1,
     "customProperties": {
         "canStartWorkflow": false,
         "runAsynchronously": false
     },
     "metadata": {}
 }
 """;

    private const string UnknownActivityJson = 
"""
{
   "text": {
       "typeName": "String",
       "expression": {
           "type": "Literal",
           "value": "Hello world!"
       }
   },
   "id": "b54b024aa7469287",
   "nodeId": "Workflow1:51139b0cc83d3b07:b54b024aa7469287",
   "name": "Unknown1",
   "type": "Some.Unknown.Activity",
   "customProperties": {
       "canStartWorkflow": false,
       "runAsynchronously": false
   },
   "metadata": {}
}
""";

    private const string WriteLineActivityJson_WithoutVersion = 
"""
{
    "text": {
        "typeName": "String",
        "expression": {
            "type": "Literal",
            "value": "Hello world!"
        }
    },
    "id": "b54b024aa7469287",
    "nodeId": "Workflow1:51139b0cc83d3b07:b54b024aa7469287",
    "name": "WriteLine1",
    "type": "Elsa.WriteLine",
    "customProperties": {
        "canStartWorkflow": false,
        "runAsynchronously": false
    },
    "metadata": {}
}
""";

    private const string WorkflowAsActivityJson_WithVersionId = 
"""
{
    "workflowDefinitionVersionId": "aaa1112fff2443",
    "id": "5fc551ed366fe9fd",
    "nodeId": "Workflow2:cad9d2186550a8d7:5fc551ed366fe9fd",
    "name": "Test-SubWorkflow1",
    "type": "Test-SubWorkflow",
    "customProperties": {
        "canStartWorkflow": false,
        "runAsynchronously": false,
        "logPersistenceMode": {
            "default": "Inherit",
            "inputs": {},
            "outputs": {}
        },
        "logPersistenceConfig": {
            "default": null,
            "internalState": null,
            "inputs": {},
            "outputs": {}
        }
    },
    "metadata": {}
}
""";

    private const string WorkflowAsActivityJson_WithDefinitionId = 
"""
{
   "workflowDefinitionId": "bd94124913202141",
   "id": "5fc551ed366fe9fd",
   "nodeId": "Workflow2:cad9d2186550a8d7:5fc551ed366fe9fd",
   "name": "Test-SubWorkflow1",
   "type": "Test-SubWorkflow",
   "customProperties": {
       "canStartWorkflow": false,
       "runAsynchronously": false,
       "logPersistenceMode": {
           "default": "Inherit",
           "inputs": {},
           "outputs": {}
       },
       "logPersistenceConfig": {
           "default": null,
           "internalState": null,
           "inputs": {},
           "outputs": {}
       }
   },
   "metadata": {}
}
""";

    private const string WorkflowAsActivityJson_WithTypeNameOnly = 
"""
{
   "id": "5fc551ed366fe9fd",
   "nodeId": "Workflow2:cad9d2186550a8d7:5fc551ed366fe9fd",
   "name": "Test-SubWorkflow1",
   "type": "Test-SubWorkflow",
   "customProperties": {
       "canStartWorkflow": false,
       "runAsynchronously": false,
       "logPersistenceMode": {
           "default": "Inherit",
           "inputs": {},
           "outputs": {}
       },
       "logPersistenceConfig": {
           "default": null,
           "internalState": null,
           "inputs": {},
           "outputs": {}
       }
   },
   "metadata": {}
}
""";

    private static readonly IActivity WorkflowAsActivity = new WorkflowDefinitionActivity
    {
        WorkflowDefinitionId = WorkflowAsActivityDefinitionId,
        WorkflowDefinitionVersionId = WorkflowAsActivityDefinitionVersionId
    };

    private static ActivityJsonConverter CreateSut(IActivityRegistry activityRegistry)
    {
        var expressionDescriptorRegistry = new ExpressionDescriptorRegistry([new DefaultExpressionDescriptorProvider()]);
        var serviceProvider = Substitute.For<IServiceProvider>();
        serviceProvider
            .GetService(typeof(ILogger<ActivityJsonConverter>))!
            .Returns(CreateLogger<ActivityJsonConverter>());

        // Serializing resolves the writer through the service provider (see GetClonedWriterOptions),
        // so the mock must hand back the same writer the sut was constructed with.
        var activityWriter = new ActivityWriter(
            activityRegistry,
            new(expressionDescriptorRegistry),
            CreateLogger<ActivityWriter>()
        );
        serviceProvider
            .GetService(typeof(ActivityWriter))!
            .Returns(activityWriter);

        // The Input/Output converter factories create their converters through the service provider too.
        serviceProvider
            .GetService(typeof(IExpressionDescriptorRegistry))!
            .Returns(expressionDescriptorRegistry);
        serviceProvider
            .GetService(typeof(ISerializationTypeRegistry))!
            .Returns(new SerializationTypeRegistry(Microsoft.Extensions.Options.Options.Create(new SerializationTypeOptions())));

        return new(
            activityRegistry,
            expressionDescriptorRegistry,
            activityWriter,
            serviceProvider
        );
    }

    private static ILogger<T> CreateLogger<T>() => LoggerFactory.Create(_ => { }).CreateLogger<T>();
}
